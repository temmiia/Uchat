using Microsoft.EntityFrameworkCore;

namespace UChat.Infrastructure.Data;

public static class EncryptedDeliverySchema
{
    public static async Task InitializeAsync(
        AppDbContext db,
        CancellationToken ct)
    {
        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS EncryptionSessionBindings (
                SessionId TEXT NOT NULL PRIMARY KEY,
                DeviceId TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                FOREIGN KEY (SessionId)
                    REFERENCES AccountSessions(SessionId)
                    ON DELETE CASCADE,
                FOREIGN KEY (DeviceId)
                    REFERENCES EncryptionDevices(DeviceId)
                    ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS
                IX_EncryptionSessionBindings_DeviceId
            ON EncryptionSessionBindings(DeviceId);

            CREATE TABLE IF NOT EXISTS EncryptionBindingChallenges (
                ChallengeId TEXT NOT NULL PRIMARY KEY,
                SessionId TEXT NOT NULL,
                DeviceId TEXT NOT NULL,
                Nonce TEXT NOT NULL,
                ExpiresAtUtc TEXT NOT NULL,
                FOREIGN KEY (SessionId)
                    REFERENCES AccountSessions(SessionId)
                    ON DELETE CASCADE,
                FOREIGN KEY (DeviceId)
                    REFERENCES EncryptionDevices(DeviceId)
                    ON DELETE CASCADE
            );

            CREATE UNIQUE INDEX IF NOT EXISTS
                IX_EncryptionBindingChallenges_SessionId
            ON EncryptionBindingChallenges(SessionId);

            CREATE INDEX IF NOT EXISTS
                IX_EncryptionBindingChallenges_DeviceId
            ON EncryptionBindingChallenges(DeviceId);

            CREATE TABLE IF NOT EXISTS EncryptedDeliveries (
                Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                MessageId TEXT NOT NULL,
                ClientMessageId TEXT NULL,
                ConversationId TEXT NOT NULL,
                SenderDeviceId TEXT NOT NULL,
                RecipientDeviceId TEXT NOT NULL,
                Payload TEXT NOT NULL,
                PayloadHash TEXT NOT NULL,
                CreatedAtUtc TEXT NOT NULL,
                AcknowledgedAtUtc TEXT NULL,
                FOREIGN KEY (ConversationId)
                    REFERENCES Conversations(ConversationId)
                    ON DELETE CASCADE,
                FOREIGN KEY (SenderDeviceId)
                    REFERENCES EncryptionDevices(DeviceId)
                    ON DELETE CASCADE,
                FOREIGN KEY (RecipientDeviceId)
                    REFERENCES EncryptionDevices(DeviceId)
                    ON DELETE CASCADE
            );

            CREATE UNIQUE INDEX IF NOT EXISTS
                IX_EncryptedDeliveries_SenderDeviceId_RecipientDeviceId_MessageId
            ON EncryptedDeliveries(
                SenderDeviceId,
                RecipientDeviceId,
                MessageId
            );

            CREATE INDEX IF NOT EXISTS
                IX_EncryptedDeliveries_RecipientDeviceId_AcknowledgedAtUtc_Id
            ON EncryptedDeliveries(
                RecipientDeviceId,
                AcknowledgedAtUtc,
                Id
            );

            CREATE INDEX IF NOT EXISTS
                IX_EncryptedDeliveries_ConversationId
            ON EncryptedDeliveries(ConversationId);
            """, ct);

        await transaction.CommitAsync(ct);
    }
}
