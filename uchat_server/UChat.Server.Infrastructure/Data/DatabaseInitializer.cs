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
            await EnsureFeatureColumnsAndTablesExistAsync(context, cancellationToken);
            await EnsureEncryptionTablesExistAsync(
                context, cancellationToken);
            await EnsureAccountSessionsExistAsync(context, cancellationToken);

            await EncryptedDeliverySchema.InitializeAsync(
                context, cancellationToken);
            await EnsureDeliveryClientMessageIdAsync(
                context, cancellationToken);
            await EnsureAccountSecurityExistsAsync(
    context, cancellationToken);
        }
    }

    private static async Task EnsureDeliveryClientMessageIdAsync(
        AppDbContext context,
        CancellationToken ct)
    {
        var columns = await GetExistingColumnsAsync(
            context, "PRAGMA table_info(EncryptedDeliveries);", ct);

        if (!columns.Contains("ClientMessageId"))
        {
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE EncryptedDeliveries ADD COLUMN ClientMessageId TEXT NULL;", ct);
        }

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE INDEX IF NOT EXISTS
                IX_EncryptedDeliveries_ConversationId_ClientMessageId
            ON EncryptedDeliveries(ConversationId, ClientMessageId);
            """, ct);
    }

    private static async Task EnsureColumnsExistAsync(AppDbContext context, CancellationToken cancellationToken)
    {
        var existingColumns = await GetExistingColumnsAsync(context, "PRAGMA table_info(Users);", cancellationToken);

        var columnsToAdd = new[]
        {
            "StatusMessage",
            "Theme",
            "MascotColor",
            "MascotHat",
            "AccentColor",
            "CustomPreferences",
            "LastSeenAtUtc"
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
                    "LastSeenAtUtc" => "ALTER TABLE Users ADD COLUMN LastSeenAtUtc TEXT;",
                    _ => null
                };

                if (sql is not null)
                {
                    await context.Database.ExecuteSqlRawAsync(sql, cancellationToken);
                }
            }
        }
    }

    private static async Task EnsureFeatureColumnsAndTablesExistAsync(
        AppDbContext context,
        CancellationToken ct)
    {
        var memberColumns = await GetExistingColumnsAsync(context, "PRAGMA table_info(Members);", ct);
        if (!memberColumns.Contains("LastDeliveredAtUtc"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Members ADD COLUMN LastDeliveredAtUtc TEXT;", ct);
        }

        if (!memberColumns.Contains("LastReadAtUtc"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Members ADD COLUMN LastReadAtUtc TEXT;", ct);
        }

        if (!memberColumns.Contains("LastReadMessageId"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Members ADD COLUMN LastReadMessageId TEXT;", ct);
        }

        var messageColumns = await GetExistingColumnsAsync(context, "PRAGMA table_info(Messages);", ct);
        if (!messageColumns.Contains("ReplyToMessageId"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Messages ADD COLUMN ReplyToMessageId TEXT;", ct);
        }

        if (!messageColumns.Contains("DeliveredAtUtc"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Messages ADD COLUMN DeliveredAtUtc TEXT;", ct);
        }

        if (!messageColumns.Contains("ReadAtUtc"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Messages ADD COLUMN ReadAtUtc TEXT;", ct);
        }

        await using var transaction = await context.Database.BeginTransactionAsync(ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS UserBlocks (
                BlockId TEXT NOT NULL PRIMARY KEY,
                BlockerAccountId TEXT NOT NULL,
                BlockedAccountId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (BlockerAccountId)
                    REFERENCES Users(AccountId)
                    ON DELETE CASCADE,
                FOREIGN KEY (BlockedAccountId)
                    REFERENCES Users(AccountId)
                    ON DELETE CASCADE
            );

            CREATE UNIQUE INDEX IF NOT EXISTS
                IX_UserBlocks_BlockerAccountId_BlockedAccountId
            ON UserBlocks(BlockerAccountId, BlockedAccountId);

            CREATE INDEX IF NOT EXISTS
                IX_UserBlocks_BlockedAccountId
            ON UserBlocks(BlockedAccountId);

            CREATE TABLE IF NOT EXISTS PinnedMessages (
                PinId TEXT NOT NULL PRIMARY KEY,
                ConversationId TEXT NOT NULL,
                MessageId TEXT NOT NULL,
                PinnedByAccountId TEXT NOT NULL,
                PinnedAtUtc TEXT NOT NULL,
                FOREIGN KEY (ConversationId)
                    REFERENCES Conversations(ConversationId)
                    ON DELETE CASCADE,
                FOREIGN KEY (PinnedByAccountId)
                    REFERENCES Users(AccountId)
                    ON DELETE CASCADE
            );

            CREATE UNIQUE INDEX IF NOT EXISTS
                IX_PinnedMessages_ConversationId_MessageId
            ON PinnedMessages(ConversationId, MessageId);

            CREATE INDEX IF NOT EXISTS
                IX_PinnedMessages_ConversationId_PinnedAtUtc
            ON PinnedMessages(ConversationId, PinnedAtUtc);

            CREATE TABLE IF NOT EXISTS MessageReceipts (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                ConversationId TEXT NOT NULL,
                MessageId TEXT NOT NULL,
                AccountId TEXT NOT NULL,
                DeliveredAtUtc TEXT NULL,
                ReadAtUtc TEXT NULL,
                FOREIGN KEY (ConversationId)
                    REFERENCES Conversations(ConversationId)
                    ON DELETE CASCADE,
                FOREIGN KEY (AccountId)
                    REFERENCES Users(AccountId)
                    ON DELETE CASCADE
            );

            CREATE UNIQUE INDEX IF NOT EXISTS
                IX_MessageReceipts_ConversationId_MessageId_AccountId
            ON MessageReceipts(ConversationId, MessageId, AccountId);

            CREATE INDEX IF NOT EXISTS
                IX_MessageReceipts_ConversationId_AccountId
            ON MessageReceipts(ConversationId, AccountId);
            """, ct);

        await transaction.CommitAsync(ct);
    }

    private static async Task<HashSet<string>> GetExistingColumnsAsync(
        AppDbContext context,
        string pragmaSql,
        CancellationToken ct)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connection = context.Database.GetDbConnection();
        var wasOpen = connection.State == System.Data.ConnectionState.Open;
        if (!wasOpen)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = pragmaSql;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                existing.Add(reader.GetString(1));
            }
        }
        finally
        {
            if (!wasOpen)
            {
                await connection.CloseAsync();
            }
        }

        return existing;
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

    private static async Task EnsureEncryptionTablesExistAsync(
        AppDbContext context,
        CancellationToken ct)
    {
        await using var transaction =
            await context.Database.BeginTransactionAsync(ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS EncryptionDevices (
                DeviceId TEXT NOT NULL PRIMARY KEY,
                AccountId TEXT NOT NULL,
                DeviceName TEXT NOT NULL,
                IdentityPublicKey TEXT NOT NULL,
                AgreementPublicKey TEXT NOT NULL,
                AgreementSignature TEXT NOT NULL,
                ProtocolVersion INTEGER NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                RevokedAtUtc TEXT NULL,
                FOREIGN KEY (AccountId)
                    REFERENCES Users(AccountId)
                    ON DELETE CASCADE
            );
            """, ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE INDEX IF NOT EXISTS
                IX_EncryptionDevices_AccountId_RevokedAtUtc
            ON EncryptionDevices(AccountId, RevokedAtUtc);
            """, ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS EncryptionPreKeys (
                DeviceId TEXT NOT NULL,
                KeyId TEXT NOT NULL,
                PublicKey TEXT NOT NULL,
                Signature TEXT NOT NULL,
                IsOneTime INTEGER NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                ExpiresAtUtc TEXT NOT NULL,
                ConsumedAtUtc TEXT NULL,
                PRIMARY KEY (DeviceId, KeyId),
                FOREIGN KEY (DeviceId)
                    REFERENCES EncryptionDevices(DeviceId)
                    ON DELETE CASCADE
            );
            """, ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE INDEX IF NOT EXISTS
                IX_EncryptionPreKeys_DeviceId_IsOneTime_ConsumedAtUtc_ExpiresAtUtc
            ON EncryptionPreKeys(
                DeviceId,
                IsOneTime,
                ConsumedAtUtc,
                ExpiresAtUtc
            );
            """, ct);

        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE UNIQUE INDEX IF NOT EXISTS
                IX_EncryptionPreKeys_DeviceId_PublicKey
            ON EncryptionPreKeys(DeviceId, PublicKey);
            """, ct);

        await transaction.CommitAsync(ct);
    }
}



