using System.Diagnostics;
using Contratos;
using MassTransit;

namespace Consumidor.Api;

// O MassTransit chama este consumidor ao receber o contrato SolicitacaoResultadoAcademico.
internal sealed class ConsumidorResultadoAcademico(
    RepositorioResultados repositorio,
    ILogger<ConsumidorResultadoAcademico> logger) : IConsumer<SolicitacaoResultadoAcademico>
{
    // Converte as notas da mensagem em resultado e mantém o ID para consulta e logs.
    public Task Consume(ConsumeContext<SolicitacaoResultadoAcademico> contexto)
    {
        contexto.CancellationToken.ThrowIfCancellationRequested();
        var mensagem = contexto.Message;
        Activity.Current?.SetTag("fiap.solicitacao.id", mensagem.SolicitacaoId.ToString());
        var resultado = ResultadoAcademico.Calcular(mensagem.SolicitacaoId, mensagem.Nota1, mensagem.Nota2);

        // Uma falha na gravação se propaga ao MassTransit. Uma reentrega mantém o resultado anterior.
        if (repositorio.Gravar(resultado))
        {
            logger.LogInformation("Resultado da solicitação {SolicitacaoId} gravado.", mensagem.SolicitacaoId);
        }
        else
        {
            logger.LogInformation("Resultado da solicitação {SolicitacaoId} já existia.", mensagem.SolicitacaoId);
        }
        // A conclusão com sucesso permite ao MassTransit confirmar a entrega ao broker.
        return Task.CompletedTask;
    }
}
