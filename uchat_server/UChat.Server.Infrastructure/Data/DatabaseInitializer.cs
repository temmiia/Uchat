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
            await EnsureAccountSessionsExistAsync(context, cancellationToken);
            await EnsureAccountSecurityExistsAsync(
    context, cancellationToken);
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

    private static async Task EnsureAccountSessionsExistAsync(
    AppDbContext context,
    CancellationToken cancellationToken)
{
    await context.Database.ExecuteSqlRawAsync(
    """
    CREATE TABLE IF NOT EXISTS UsedRefreshTokens (
        TokenHash TEXT NOT NULL PRIMARY KEY,
        SessionId TEXT NOT NULL,
        UsedAtUtc TEXT NOT NULL,
        FOREIGN KEY (SessionId)
            REFERENCES AccountSessions(SessionId)
            ON DELETE CASCADE
    );
    """,
    cancellationToken);

await context.Database.ExecuteSqlRawAsync(
    """
    CREATE INDEX IF NOT EXISTS
        IX_UsedRefreshTokens_SessionId
    ON UsedRefreshTokens(SessionId);
    """,
    cancellationToken);
    await using var transaction =
        await context.Database.BeginTransactionAsync(cancellationToken);

    await context.Database.ExecuteSqlRawAsync(
        """
        CREATE TABLE IF NOT EXISTS AccountSessions (
            SessionId TEXT NOT NULL PRIMARY KEY,
            AccountId TEXT NOT NULL,
            DeviceName TEXT NOT NULL,
            IpAddress TEXT NULL,
            UserAgent TEXT NULL,
            RefreshTokenHash TEXT NOT NULL,
            CreatedAtUtc TEXT NOT NULL,
            LastActivityAtUtc TEXT NOT NULL,
            ExpiresAtUtc TEXT NOT NULL,
            RevokedAtUtc TEXT NULL,
            FOREIGN KEY (AccountId)
                REFERENCES Users(AccountId)
                ON DELETE CASCADE
        );
        """,
        cancellationToken);

    await context.Database.ExecuteSqlRawAsync(
        """
        CREATE UNIQUE INDEX IF NOT EXISTS
            IX_AccountSessions_RefreshTokenHash
        ON AccountSessions (RefreshTokenHash);
        """,
        cancellationToken);

    await context.Database.ExecuteSqlRawAsync(
        """
        CREATE INDEX IF NOT EXISTS
            IX_AccountSessions_AccountId_RevokedAtUtc
        ON AccountSessions (AccountId, RevokedAtUtc);
        """,
        cancellationToken);

    await transaction.CommitAsync(cancellationToken);
}

private static async Task EnsureAccountSecurityExistsAsync(
    AppDbContext context,
    CancellationToken ct)
{
    await using var transaction =
        await context.Database.BeginTransactionAsync(ct);

    await context.Database.ExecuteSqlRawAsync(
        """
        CREATE TABLE IF NOT EXISTS AccountSecurity (
            AccountId TEXT NOT NULL PRIMARY KEY,
            TwoFactorEnabled INTEGER NOT NULL DEFAULT 0,
            ProtectedSecret TEXT NULL,
            PendingSecret TEXT NULL,
            PendingExpiresAtUtc TEXT NULL,
            LastUsedTimeStep INTEGER NOT NULL DEFAULT -1,
            FOREIGN KEY (AccountId)
                REFERENCES Users(AccountId)
                ON DELETE CASCADE
        );
        """, ct);

    await context.Database.ExecuteSqlRawAsync(
        """
        CREATE TABLE IF NOT EXISTS RecoveryCodes (
            Id TEXT NOT NULL PRIMARY KEY,
            AccountId TEXT NOT NULL,
            CodeHash TEXT NOT NULL,
            UsedAtUtc TEXT NULL,
            FOREIGN KEY (AccountId)
                REFERENCES Users(AccountId)
                ON DELETE CASCADE
        );
        """, ct);

    await context.Database.ExecuteSqlRawAsync(
        """
        CREATE UNIQUE INDEX IF NOT EXISTS
            IX_RecoveryCodes_AccountId_CodeHash
        ON RecoveryCodes(AccountId, CodeHash);
        """, ct);

    await transaction.CommitAsync(ct);
}
}
