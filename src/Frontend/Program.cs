using System.Diagnostics;
using Observabilidade;
using Frontend;

var builder = WebApplication.CreateBuilder(args);
builder.AdicionarRastreamento("fiap-frontend");
builder.Services.AddHealthChecks();
// Os clientes nomeados usam o DNS interno do ambiente e mantêm as APIs atrás do frontend.
builder.Services.AddHttpClient("produtor", cliente =>
{
    cliente.BaseAddress = new Uri(builder.Configuration["Apis:Produtor"] ?? "http://127.0.0.1:5081");
    // O prazo do frontend comporta a espera máxima configurável pela confirmação do envio.
    cliente.Timeout = TimeSpan.FromSeconds(35);
});
builder.Services.AddHttpClient("consumidor", cliente =>
{
    cliente.BaseAddress = new Uri(builder.Configuration["Apis:Consumidor"] ?? "http://127.0.0.1:5082");
    // O limite vale para uma consulta HTTP. O navegador agenda as tentativas seguintes.
    cliente.Timeout = TimeSpan.FromSeconds(5);
});

var app = builder.Build();

// Permite localizar o envio no Tempo sem alterar o JSON de resposta.
app.Use(async (contexto, proximo) =>
{
    if (contexto.Request.Path == "/api/solicitacoes" && Activity.Current is { Recorded: true } atividade)
        contexto.Response.Headers["X-Trace-Id"] = atividade.TraceId.ToString();

    await proximo(contexto);
});

// O middleware entrega a página inicial e os recursos estáticos da pasta wwwroot.
app.UseFileServer(new FileServerOptions
{
    StaticFileOptions =
    {
        // O navegador revalida o arquivo estático antes de reutilizá-lo do cache.
        OnPrepareResponse = arquivo => arquivo.Context.Response.Headers.CacheControl = "no-cache"
    }
});
app.MapHealthChecks("/health");
// Estas duas rotas são a interface HTTP usada pelo navegador na mesma origem da página.
app.MapPost("/api/solicitacoes", ApisResultados.EnviarAsync);
app.MapGet("/api/resultados/{solicitacaoId:guid}", ApisResultados.ConsultarAsync);
app.Run();
