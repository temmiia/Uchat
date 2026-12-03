using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UChat.Infrastructure.Data;
using UChat.Domain.Entities;

namespace UChat.Database.Tests;

public class DatabaseInitializerTests
{
    [Fact]
    public async Task InitializeAsync_Configures_Database_And_Enables_Pragmas()
    {
        // Verify database tables creation and WAL mode enablement
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"uchat_test_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={tempDbPath}";

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .Options;

            await using (var context = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(context, TestContext.Current.CancellationToken);

                // Verify tables exist
                Assert.False(await context.Users.AnyAsync(cancellationToken: TestContext.Current.CancellationToken));
                Assert.False(await context.Conversations.AnyAsync(cancellationToken: TestContext.Current.CancellationToken));
                Assert.False(await context.Members.AnyAsync(cancellationToken: TestContext.Current.CancellationToken));
                Assert.False(await context.Messages.AnyAsync(cancellationToken: TestContext.Current.CancellationToken));

                // Verify journal_mode is WAL
                await using var command = context.Database.GetDbConnection().CreateCommand();
                command.CommandText = "PRAGMA journal_mode;";
                await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
                var result = (string?)await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
                Assert.Equal("wal", result?.ToLowerInvariant());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(tempDbPath))
            {
                File.Delete(tempDbPath);
            }
            var walFile = tempDbPath + "-wal";
            if (File.Exists(walFile))
            {
                File.Delete(walFile);
            }
            var shmFile = tempDbPath + "-shm";
            if (File.Exists(shmFile))
            {
                File.Delete(shmFile);
            }
        }
    }

    [Fact]
    public async Task InitializeAsync_IsIdempotent_And_EnablesForeignKeys()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"uchat_idem_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={tempDbPath}";

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .Options;

            await using (var context = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(context, ct);
                context.Users.Add(new User("acc_persist", "persist_usr", "Persist", "hash"));
                await context.SaveChangesAsync(ct);

                // Повторна ініціалізація поверх існуючих даних
                await DatabaseInitializer.InitializeAsync(context, ct);

                Assert.Equal(1, await context.Users.CountAsync(ct));

                await using var fkCmd = context.Database.GetDbConnection().CreateCommand();
                fkCmd.CommandText = "PRAGMA foreign_keys;";
                await context.Database.OpenConnectionAsync(ct);
                var fkEnabled = Convert.ToInt64(await fkCmd.ExecuteScalarAsync(ct));
                Assert.Equal(1L, fkEnabled);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var ext in new[] { "", "-wal", "-shm" })
            {
                var f = tempDbPath + ext;
                if (File.Exists(f)) File.Delete(f);
            }
        }
    }
}
