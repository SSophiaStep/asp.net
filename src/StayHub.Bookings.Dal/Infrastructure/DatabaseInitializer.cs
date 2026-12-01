using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace StayHub.Bookings.Dal.Infrastructure;

/// <summary>
/// Розгортає БД з Лаб. 01 скриптами db/*.sql (вбудовані в збірку як ресурси):
/// 00_create_database → schema → procedures → seed. Усі скрипти ідемпотентні,
/// тому повторний запуск безпечний. Використовується, коли Aspire піднімає
/// SQL Server у контейнері з порожньою базою (Database:InitializeOnStartup = true).
/// </summary>
public static partial class DatabaseInitializer
{
    private static readonly string[] Scripts =
        ["00_create_database.sql", "schema.sql", "procedures.sql", "seed.sql"];

    [GeneratedRegex(@"^\s*GO\s*;?\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();

    public static async Task InitializeAsync(string connectionString, ILogger logger, CancellationToken ct = default)
    {
        // 00_create_database виконується в контексті master (бази ще може не бути)
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString;

        await WaitForServerAsync(master, logger, ct);

        foreach (var script in Scripts)
        {
            var target = script.StartsWith("00_", StringComparison.Ordinal) ? master : connectionString;
            await RunScriptAsync(target, script, ct);
            logger.LogInformation("Database script {Script} applied", script);
        }
    }

    private static async Task RunScriptAsync(string connectionString, string name, CancellationToken ct)
    {
        var text = ReadResource(name);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);

        foreach (var batch in GoSeparator().Split(text))
        {
            if (string.IsNullOrWhiteSpace(batch)) continue;
            await using var command = new SqlCommand(batch, connection) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task WaitForServerAsync(string masterConnectionString, ILogger logger, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new SqlConnection(masterConnectionString);
                await connection.OpenAsync(ct);
                return;
            }
            catch (SqlException ex) when (attempt < 30)
            {
                logger.LogWarning("SQL Server is not ready yet (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    private static string ReadResource(string name)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resource = $"StayHub.Bookings.Dal.Scripts.{name}";
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded script '{resource}' not found");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
