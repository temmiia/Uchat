using Microsoft.EntityFrameworkCore;

namespace UChat.Infrastructure.Data;

// Automated database schema initialization and SQLite optimization
public static class DatabaseInitializer
{
    public static async Task InitializeAsync(AppDbContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Ensure database file and schema exist
        await context.Database.EnsureCreatedAsync(cancellationToken);

        // Optimize SQLite pragmas for high concurrency and referential integrity
        if (context.Database.IsSqlite())
        {
            await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", cancellationToken);
            await context.Database.ExecuteSqlRawAsync("PRAGMA synchronous = NORMAL;", cancellationToken);
            await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;", cancellationToken);

            await EnsureColumnsExistAsync(context, cancellationToken);
        }
    }

    private static async Task EnsureColumnsExistAsync(AppDbContext context, CancellationToken cancellationToken)
    {
        var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connection = context.Database.GetDbConnection();
        var wasOpen = connection.State == System.Data.ConnectionState.Open;
        if (!wasOpen)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(Users);";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var colName = reader.GetString(1);
                existingColumns.Add(colName);
            }
        }
        finally
        {
            if (!wasOpen)
            {
                await connection.CloseAsync();
            }
        }

        var columnsToAdd = new[]
        {
            "StatusMessage",
            "Theme",
            "MascotColor",
            "MascotHat",
            "AccentColor",
            "CustomPreferences"
        };

        foreach (var colName in columnsToAdd)
        {
            if (!existingColumns.Contains(colName))
            {
                var sql = colName switch
                {
                    "StatusMessage" => "ALTER TABLE Users ADD COLUMN StatusMessage TEXT;",
                    "Theme" => "ALTER TABLE Users ADD COLUMN Theme TEXT;",
                    "MascotColor" => "ALTER TABLE Users ADD COLUMN MascotColor TEXT;",
                    "MascotHat" => "ALTER TABLE Users ADD COLUMN MascotHat TEXT;",
                    "AccentColor" => "ALTER TABLE Users ADD COLUMN AccentColor TEXT;",
                    "CustomPreferences" => "ALTER TABLE Users ADD COLUMN CustomPreferences TEXT;",
                    _ => null
                };

                if (sql is not null)
                {
                    await context.Database.ExecuteSqlRawAsync(sql, cancellationToken);
                }
            }
        }
    }
}
