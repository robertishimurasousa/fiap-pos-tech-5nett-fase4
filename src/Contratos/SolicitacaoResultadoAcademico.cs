using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contratos;

/// <summary>
/// Mensagem compartilhada entre produtor e consumidor. O identificador acompanha as notas
/// da publicação no RabbitMQ até a consulta do resultado.
/// </summary>
/// <param name="SolicitacaoId">Identificador de correlação criado pelo produtor.</param>
/// <param name="Nota1">Primeira nota validada pelo produtor.</param>
/// <param name="Nota2">Segunda nota validada pelo produtor.</param>
public sealed record SolicitacaoResultadoAcademico(
    Guid SolicitacaoId,
    [property: JsonConverter(typeof(NotaJsonConverter))] decimal Nota1,
    [property: JsonConverter(typeof(NotaJsonConverter))] decimal Nota2)
{
    /// <summary>Nome usado pelo produtor no envio e pelo consumidor no endpoint de recepção.</summary>
    public static string Fila { get; } =
        Environment.GetEnvironmentVariable("Mensageria__Fila") ?? "processar-resultados";
}

// O contrato exige números JSON. O conversor padrão do MassTransit escreve decimais como texto.
internal sealed class NotaJsonConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDecimal(out var valor))
        {
            return valor;
        }
        throw new JsonException("A nota deve ser um número decimal em JSON.");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(value);
    }
}
