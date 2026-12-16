using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Observabilidade;

public static class Rastreamento
{
    public static readonly ActivitySource Atividades = new("Fiap.Fase4");

    public static void AdicionarRastreamento(this IHostApplicationBuilder builder, string servico,
        string? fonteMensageria = null)
    {
        // Compose e o Dev Container podem funcionar sem coletor.
        if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]) &&
            string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"]))
            return;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(recurso => recurso.AddService(servico))
            .WithTracing(traces =>
            {
                traces.AddSource(Atividades.Name)
                    .AddAspNetCoreInstrumentation(opcoes =>
                        opcoes.Filter = contexto => contexto.Request.Path.Value is not ("/health" or "/ready"))
                    .AddHttpClientInstrumentation()
                    .AddOtlpExporter();

                if (fonteMensageria is not null)
                    traces.AddSource(fonteMensageria);
            });
    }
}
