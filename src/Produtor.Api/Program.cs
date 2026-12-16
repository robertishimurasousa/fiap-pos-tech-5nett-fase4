using Observabilidade;
using MassTransit;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using Produtor.Api;

const string tituloApi = "FIAP Fase 4 — API Produtora";

var builder = WebApplication.CreateBuilder(args);
builder.AdicionarRastreamento("fiap-produtor", MassTransit.Logging.DiagnosticHeaders.DefaultListenerName);
// O OpenAPI descreve a API, e o Scalar apresenta esse contrato em uma interface opcional.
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
        // Descreve as notas como números JSON, de acordo com o contrato aceito pelo endpoint.
        opcoes.AddSchemaTransformer((esquema, contexto, _) =>
        {
            if (contexto.JsonTypeInfo.Type == typeof(decimal?))
            {
                esquema.Type = JsonSchemaType.Number;
                esquema.Pattern = null;
            }
            return Task.CompletedTask;
        });
    });
}
builder.Services.AddHealthChecks();
// Cada ambiente informa o endereço e as credenciais do RabbitMQ pela seção RabbitMq.
builder.Services.AddOptions<RabbitMqTransportOptions>().BindConfiguration("RabbitMq");
// A validação no startup impede que um prazo de envio fora da faixa chegue ao endpoint.
builder.Services.AddOptions<OpcoesEnvio>()
    .BindConfiguration("Mensageria")
    .Validate(opcoes => opcoes.PrazoEnvioSegundos is >= 1 and <= 30,
        "Mensageria:PrazoEnvioSegundos deve estar entre 1 e 30.")
    .ValidateOnStart();
// Inicia o barramento com a aplicação para que a prontidão reflita a conexão assim que possível.
builder.Services.AddMassTransit(mensageria =>
{
    mensageria.UsingRabbitMq((_, rabbitMq) =>
    {
        rabbitMq.AutoStart = true;
        var ambiente = builder.Configuration["Mensageria:Ambiente"];
        if (!string.IsNullOrWhiteSpace(ambiente))
        {
            // A fila exclusiva pertence a uma instância, inclusive durante um rollout.
            var instancia = Guid.NewGuid().ToString("N")[..8];
            rabbitMq.OverrideDefaultBusEndpointQueueName($"fiap-produtor-bus-{ambiente}-{instancia}");
        }
    });
});

var app = builder.Build();

if (documentacaoHabilitada)
{
    app.MapOpenApi();
    app.MapScalarApiReference(opcoes => opcoes.WithTitle(tituloApi).DisableAgent());
}

// A sonda /health verifica o processo. A sonda /ready inclui a conexão de mensageria.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/ready", new HealthCheckOptions
{
    ResultStatusCodes = { [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable }
});
// O fluxo HTTP encerra no aceite do envio. O cálculo fica a cargo do consumidor.
app.MapPost("/solicitacoes", Solicitacoes.CriarAsync)
    .WithName("CriarSolicitacao")
    .WithTags("Solicitações")
    .WithSummary("Solicita o cálculo do resultado acadêmico")
    .WithDescription("Aceita duas notas entre 0 e 10. Quando o RabbitMQ confirma o envio, retorna o ID para consulta na API consumidora.")
    .Produces<SolicitacaoAceita>(StatusCodes.Status202Accepted)
    .ProducesValidationProblem()
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
app.Run();
