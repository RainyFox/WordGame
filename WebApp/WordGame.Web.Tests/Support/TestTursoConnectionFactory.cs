using System.Data.Common;
using Turso;
using WordGame.Web.Data;

namespace WordGame.Web.Tests.Support;

internal sealed class TestTursoConnectionFactory(string databasePath) : IReadOnlyWordGameConnectionFactory
{
    public async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var settings = new DbConnectionStringBuilder { ["Data Source"] = databasePath };
        var connection = new TursoConnection(settings.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
