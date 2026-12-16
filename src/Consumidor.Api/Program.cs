using Observabilidade;
using Consumidor.Api;
using Contratos;
using MassTransit;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

const string tituloApi = "FIAP Fase 4 — API Consumidora";

var builder = WebApplication.CreateBuilder(args);
builder.AdicionarRastreamento("fiap-consumidor", MassTransit.Logging.DiagnosticHeaders.DefaultListenerName);
// A documentação expõe a consulta por ID no ambiente em que estiver habilitada.
var documentacaoHabilitada = builder.Configuration.GetValue("Documentacao:Habilitada", builder.Environment.IsDevelopment());
if (documentacaoHabilitada)
{
    builder.Services.AddOpenApi(opcoes =>
    {
        opcoes.AddDocumentTransformer((documento, _, _) =>
        {
            documento.Info.Title = tituloApi;
            return Task.CompletedTask;
        });
        // Mantém a média declarada como número JSON na resposta documentada pelo OpenAPI.
        opcoes.AddSchemaTransformer((esquema, contexto, _) =>
        {
            if (contexto.JsonTypeInfo.Type == typeof(decimal))
            {
                esquema.Type = JsonSchemaType.Number;
                esquema.Pattern = null;
            }
            return Task.CompletedTask;
        });
    });
}
// A mesma aplicação também roda como Job para declarar a fila antes de iniciar o consumo.
var provisionarTopologia = builder.Configuration.GetValue<bool>("RabbitMq:SomenteTopologia");
builder.Services.AddHealthChecks();
builder.Services.AddSingleton<RepositorioResultados>();
builder.Services.AddOptions<RabbitMqTransportOptions>().BindConfiguration("RabbitMq");
// Registra a classe que o MassTransit aciona para processar o contrato compartilhado.
builder.Services.AddMassTransit(mensageria =>
{
    mensageria.AddConsumer<ConsumidorResultadoAcademico>();
    mensageria.UsingRabbitMq((contexto, rabbitMq) =>
    {
        rabbitMq.DeployTopologyOnly = provisionarTopologia;
        rabbitMq.ReceiveEndpoint(SolicitacaoResultadoAcademico.Fila, fila =>
        {
            // A fila continua disponível ao produtor durante a pausa do consumidor.
            fila.Durable = true;
            fila.AutoDelete = false;
            // O produtor envia diretamente para esta fila, sem roteamento por tipo de mensagem.
            fila.ConfigureConsumeTopology = false;
            if (!provisionarTopologia)
            {
                fila.ConfigureConsumer<ConsumidorResultadoAcademico>(contexto);
            }
        });
    });
});

var app = builder.Build();

if (provisionarTopologia)
{
    // Provisiona a topologia e encerra o processo. A API e o SQLite iniciam no modo normal.
    await using var host = app;
    using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await host.Services.GetRequiredService<IBusControl>().DeployAsync(limite.Token);
    return;
}

// Prepara o banco antes de o host iniciar o consumo e receber consultas HTTP.
app.Services.GetRequiredService<RepositorioResultados>().Preparar();
if (documentacaoHabilitada)
{
    app.MapOpenApi();
    app.MapScalarApiReference(opcoes => opcoes.WithTitle(tituloApi).DisableAgent());
}

// Separa a saúde do processo da prontidão do endpoint de recepção do MassTransit.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/ready", new HealthCheckOptions
{
    ResultStatusCodes = { [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable }
});
// O UUID recebido no aceite é a chave de consulta do resultado já persistido.
app.MapGet("/resultados/{solicitacaoId:guid}", (Guid solicitacaoId, RepositorioResultados repositorio) =>
    repositorio.Consultar(solicitacaoId) is { } resultado ? Results.Ok(resultado) : Results.NotFound())
    .WithName("ConsultarResultado")
    .WithTags("Resultados")
    .WithSummary("Consulta um resultado acadêmico")
    .WithDescription("Use o solicitacaoId retornado pela API produtora. Enquanto o resultado ainda não estiver disponível, a API retorna 404.")
    .Produces<ResultadoAcademico>()
    .Produces(StatusCodes.Status404NotFound);
app.Run();
