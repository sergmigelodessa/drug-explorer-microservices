using Microsoft.Data.SqlClient;

namespace DrugExplorer.Indexing.Worker;

public interface IIndexingLock
{
    Task<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken);
}

public sealed class SqlIndexingLock(IConfiguration configuration, ILogger<SqlIndexingLock> logger) : IIndexingLock
{
    public async Task<IAsyncDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(configuration.GetConnectionString("Indexing"));
        try
        {
            await connection.OpenAsync(cancellationToken);
            while (true)
            {
                await using var command = new SqlCommand("""
                    DECLARE @result int;
                    EXEC @result = sp_getapplock @Resource = N'DrugExplorer.Indexing',
                        @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 10000;
                    SELECT @result;
                    """, connection) { CommandTimeout = 15 };
                var result = (int)(await command.ExecuteScalarAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Failed to acquire indexing lock."));
                if (result >= 0) return new Lease(connection, logger);
                if (result != -1) throw new InvalidOperationException($"Failed to acquire indexing lock: {result}.");
            }
        }
        catch
        {
            SqlConnection.ClearPool(connection);
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed class Lease(SqlConnection connection, ILogger logger) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = new SqlCommand("""
                    DECLARE @result int;
                    EXEC @result = sp_releaseapplock @Resource = N'DrugExplorer.Indexing', @LockOwner = 'Session';
                    SELECT @result;
                    """, connection) { CommandTimeout = 15 };
                var result = (int)(await command.ExecuteScalarAsync(CancellationToken.None)
                    ?? throw new InvalidOperationException("Failed to release indexing lock."));
                if (result < 0) throw new InvalidOperationException($"Failed to release indexing lock: {result}.");
            }
            catch (Exception ex)
            {
                SqlConnection.ClearPool(connection);
                logger.LogError(ex, "Failed to release the indexing database lock; connection discarded.");
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}
