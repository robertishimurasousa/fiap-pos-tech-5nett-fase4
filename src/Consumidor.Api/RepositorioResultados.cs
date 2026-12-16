using System.Diagnostics;
using Observabilidade;
using Microsoft.Data.Sqlite;

namespace Consumidor.Api;

// O repositório guarda a configuração do banco. Cada operação abre e libera sua própria conexão.
internal sealed class RepositorioResultados(IConfiguration configuracao)
{
    // No contêiner, Resultados:Banco aponta para o volume que preserva os resultados.
    private readonly string _conexao = new SqliteConnectionStringBuilder
    {
        DataSource = configuracao["Resultados:Banco"] ?? Path.Combine(AppContext.BaseDirectory, "resultados.sqlite3")
    }.ToString();

    // Prepara a tabela no startup sem substituir os registros existentes.
    internal void Preparar()
    {
        using var conexao = new SqliteConnection(_conexao);
        conexao.Open();
        using var comando = conexao.CreateCommand();
        // O modo WAL permite leituras durante a escrita. A média em texto preserva a precisão decimal.
        comando.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS resultados (
                solicitacao_id TEXT NOT NULL PRIMARY KEY,
                media TEXT NOT NULL,
                situacao TEXT NOT NULL
            );
            """;
        comando.ExecuteNonQuery();
    }

    // Retorna se esta entrega gravou um novo resultado ou encontrou um ID já processado.
    internal bool Gravar(ResultadoAcademico resultado)
    {
        using var atividade = Rastreamento.Atividades.StartActivity("INSERT resultados", ActivityKind.Client);
        atividade?.SetTag("db.system.name", "sqlite");
        atividade?.SetTag("db.operation.name", "INSERT");
        using var conexao = new SqliteConnection(_conexao);
        conexao.Open();
        using var comando = conexao.CreateCommand();
        // O SQLite resolve reentregas pelo UUID em uma única operação, preservando o primeiro resultado.
        comando.CommandText = """
            INSERT INTO resultados (solicitacao_id, media, situacao)
            VALUES ($id, $media, $situacao)
            ON CONFLICT (solicitacao_id) DO NOTHING;
            """;
        // Os parâmetros vinculam os valores ao comando SQL sem interpolação.
        comando.Parameters.AddWithValue("$id", resultado.SolicitacaoId);
        comando.Parameters.AddWithValue("$media", resultado.Media);
        comando.Parameters.AddWithValue("$situacao", resultado.Situacao);
        return comando.ExecuteNonQuery() == 1;
    }

    // O endpoint transforma uma consulta sem registro em HTTP 404.
    internal ResultadoAcademico? Consultar(Guid solicitacaoId)
    {
        using var conexao = new SqliteConnection(_conexao);
        conexao.Open();
        using var comando = conexao.CreateCommand();
        comando.CommandText = "SELECT media, situacao FROM resultados WHERE solicitacao_id = $id;";
        comando.Parameters.AddWithValue("$id", solicitacaoId);
        // Recupera a média como decimal para manter a precisão na resposta da API.
        using var leitor = comando.ExecuteReader();
        return leitor.Read() ? new ResultadoAcademico(solicitacaoId, leitor.GetDecimal(0), leitor.GetString(1)) : null;
    }
}
