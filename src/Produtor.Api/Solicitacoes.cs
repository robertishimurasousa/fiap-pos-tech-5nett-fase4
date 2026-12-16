using System.Diagnostics;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Contratos;
using MassTransit;
using Microsoft.Extensions.Options;
using RabbitMQ.Client.Exceptions;

namespace Produtor.Api;

internal static class Solicitacoes
{
    // O endereço queue: direciona o envio à fila compartilhada com o consumidor.
    private static readonly Uri Destino = new($"queue:{SolicitacaoResultadoAcademico.Fila}");

    // Recebe o POST, publica a solicitação válida e devolve o ID que permite acompanhar o processamento.
    internal static async Task<IResult> CriarAsync(
        RequisicaoSolicitacao entrada,
        ISendEndpointProvider mensageria,
        IOptions<OpcoesEnvio> opcoes,
        ILoggerFactory loggerFactory,
        CancellationToken cancelamento)
    {
        // Rejeita entradas inválidas antes de criar o ID ou enviar ao broker.
        if (entrada is not { Nota1: >= 0 and <= 10, Nota2: >= 0 and <= 10 })
        {
            return ValidarNotas(entrada);
        }

        var mensagem = new SolicitacaoResultadoAcademico(Guid.NewGuid(), entrada.Nota1.Value, entrada.Nota2.Value);
        Activity.Current?.SetTag("fiap.solicitacao.id", mensagem.SolicitacaoId.ToString());
        var logger = loggerFactory.CreateLogger(typeof(Solicitacoes));
        // O mesmo prazo limita a espera pelo endpoint do MassTransit e pelo envio ao RabbitMQ.
        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
        prazo.CancelAfter(TimeSpan.FromSeconds(opcoes.Value.PrazoEnvioSegundos));

        try
        {
            var fila = await mensageria.GetSendEndpoint(Destino).WaitAsync(prazo.Token);
            await fila.Send(mensagem, contexto =>
            {
                // O ID correlaciona a chamada HTTP, a mensagem e o resultado armazenado.
                contexto.CorrelationId = mensagem.SolicitacaoId;
                // Mandatory faz o broker devolver a publicação quando ela não pode ser roteada.
                contexto.GetPayload<RabbitMqSendContext>().Mandatory = true;
            }, prazo.Token);
        }
        // O 503 representa uma falha ou ausência de confirmação do envio. O cancelamento do cliente é propagado.
        catch (Exception erro) when (!cancelamento.IsCancellationRequested &&
            (erro is MassTransitException or RabbitMQClientException or TimeoutException ||
             erro is OperationCanceledException && prazo.IsCancellationRequested))
        {
            logger.LogWarning("Envio da solicitação {SolicitacaoId} sem confirmação do RabbitMQ ({TipoErro}).",
                mensagem.SolicitacaoId, erro.GetType().Name);
            return Results.Problem(
                title: "Envio da solicitação sem confirmação",
                detail: "O RabbitMQ está indisponível ou não confirmou o envio dentro do prazo.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        // O 202 confirma o aceite pelo broker. O resultado fica disponível em outra requisição.
        logger.LogInformation("Solicitação {SolicitacaoId} confirmada pelo RabbitMQ.", mensagem.SolicitacaoId);
        return Results.Accepted(value: new SolicitacaoAceita(mensagem.SolicitacaoId));
    }

    // Organiza os erros por campo no formato de problema retornado com HTTP 400.
    private static IResult ValidarNotas(RequisicaoSolicitacao entrada)
    {
        var erros = new Dictionary<string, string[]>();
        if (entrada.Nota1 is not (>= 0 and <= 10))
        {
            erros["nota1"] = ["Informe uma nota numérica entre 0 e 10."];
        }
        if (entrada.Nota2 is not (>= 0 and <= 10))
        {
            erros["nota2"] = ["Informe uma nota numérica entre 0 e 10."];
        }
        return Results.ValidationProblem(erros);
    }
}

// As notas anuláveis permitem distinguir um campo ausente de uma nota igual a zero.
[JsonNumberHandling(JsonNumberHandling.Strict)]
internal sealed record RequisicaoSolicitacao(
    [property: Required, Range(0, 10), Description("Primeira nota do aluno.")] decimal? Nota1,
    [property: Required, Range(0, 10), Description("Segunda nota do aluno.")] decimal? Nota2);

// Contrato do aceite HTTP. O UUID é a chave de consulta na API consumidora.
internal sealed record SolicitacaoAceita(Guid SolicitacaoId);

// Configuração ligada à seção Mensageria. O valor padrão é usado quando o ambiente não fornece um prazo.
internal sealed class OpcoesEnvio
{
    public int PrazoEnvioSegundos { get; init; } = 5;
}
