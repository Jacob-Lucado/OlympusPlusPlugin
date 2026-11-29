using Dapper;
using Microsoft.Extensions.Logging;
using Plus.Database;
using Plus.Utilities.DependencyInjection;

namespace OlympusPlus.Database;

/// <summary>
/// Creates the plugin's tables when they are missing. Every statement can run again: a table that exists is left as it is.
/// </summary>
public sealed class OlympusSchema(IDatabase database, IEnumerable<IOlympusTable> tables, ILogger<OlympusSchema> logger)
{
    public void Prepare()
    {
        using var connection = database.Connection();

        foreach (var table in tables) {
            try {
                connection.Execute(table.CreateStatement);
            }
            catch (Exception e) {
                logger.LogError(e, "OlympusPlus could not prepare table {table}", table.Name);
            }
        }
    }
}

/// <summary>One table the plugin needs. Its statement must be safe to run on every start.</summary>
[Singleton]
public interface IOlympusTable
{
    string Name { get; }
    string CreateStatement { get; }
}
