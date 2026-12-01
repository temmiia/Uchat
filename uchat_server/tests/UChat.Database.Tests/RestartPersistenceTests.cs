using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UChat.Application.Auth;
using UChat.Application.Messages;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Infrastructure.Repositories;

namespace UChat.Database.Tests;

public class RestartPersistenceTests
{
    [Fact]
    public async Task FullState_Messages_Deduplication_And_Catchup_Survive_Server_Restart()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"uchat_restart_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={tempDbPath}";

        Guid conversationId;
        Guid editedMessageId;
        Guid deletedMessageId;
        DateTime msg1Timestamp;

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .Options;

            // 1. Pre-restart session
            await using (var initialContext = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(initialContext, ct);

                var regService = new RegisterUserService(
                    new EfUserRepository(initialContext),
                    new PasswordHasher<User>());

                var alice = await regService.RegisterAsync(new RegisterRequest("alice", "Alice", "StrongPass123!"), ct);
                var bob = await regService.RegisterAsync(new RegisterRequest("bob", "Bob", "StrongPass456!"), ct);

                var group = new Conversation(ConversationType.Group, "Core Team");
                conversationId = group.ConversationId;
                initialContext.Conversations.Add(group);
                initialContext.Members.AddRange(
                    new ConversationMember(conversationId, alice.AccountId, MemberRole.Owner),
                    new ConversationMember(conversationId, bob.AccountId, MemberRole.Member));
                await initialContext.SaveChangesAsync(ct);

                var messageService = new MessageService(new EfMessageRepository(initialContext));

                var (msg1, _) = await messageService.SaveMessageAsync(
                    conversationId, alice.AccountId, "Msg 1 before restart", clientMessageId: "c-msg-1", cancellationToken: ct);
                msg1Timestamp = msg1.CreatedAtUtc;

                await Task.Delay(15, ct);

                var (msg2, _) = await messageService.SaveMessageAsync(
                    conversationId, bob.AccountId, "Original draft", clientMessageId: "c-msg-2", cancellationToken: ct);

                var (msg3, _) = await messageService.SaveMessageAsync(
                    conversationId, alice.AccountId, "Deleted before restart", clientMessageId: "c-msg-3", cancellationToken: ct);

                await messageService.EditMessageAsync(
                    conversationId, msg2.MessageId, bob.AccountId, "Edited before restart", cancellationToken: ct);

                await messageService.DeleteMessageAsync(
                    conversationId, msg3.MessageId, alice.AccountId, cancellationToken: ct);

                editedMessageId = msg2.MessageId;
                deletedMessageId = msg3.MessageId;
            }

            // Complete closure of all connections (simulating a process restart)
            SqliteConnection.ClearAllPools();

            // 2. Session AFTER restart
            await using (var restartedContext = new AppDbContext(options))
            {
                await DatabaseInitializer.InitializeAsync(restartedContext, ct);

                // We verify that the user accounts and password hashes have not been corrupted.
                var restoredAlice = await restartedContext.Users.AsNoTracking().SingleAsync(u => u.UserName == "alice", ct);
                var restoredBob = await restartedContext.Users.AsNoTracking().SingleAsync(u => u.UserName == "bob", ct);
                var hasher = new PasswordHasher<User>();
                Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(restoredAlice, restoredAlice.PasswordHash, "StrongPass123!"));

                // Checking chat members
                var restoredConversation = await restartedContext.Conversations
                    .AsNoTracking()
                    .Include(c => c.Members)
                    .SingleAsync(c => c.ConversationId == conversationId, ct);

                Assert.Equal("Core Team", restoredConversation.Title);
                Assert.Equal(2, restoredConversation.Members.Count);

                var restartedMessageService = new MessageService(new EfMessageRepository(restartedContext));

                // Checking the history (deleted items are absent, edited items retain changes)
                var history = await restartedMessageService.GetMessagesAsync(conversationId, limit: 50, cancellationToken: ct);
                Assert.Equal(2, history.Count);
                Assert.Equal("Msg 1 before restart", history[0].Content);
                Assert.Equal(editedMessageId, history[1].MessageId);
                Assert.Equal("Edited before restart", history[1].Content);
                Assert.NotNull(history[1].EditedAtUtc);
                Assert.DoesNotContain(history, m => m.MessageId == deletedMessageId);

                // Verifying the idempotency of ClientMessageId AFTER a server restart
                var (retryMsg, isDuplicate) = await restartedMessageService.SaveMessageAsync(
                    conversationId, restoredAlice.AccountId, "Msg 1 before restart", clientMessageId: "c-msg-1", cancellationToken: ct);
                Assert.True(isDuplicate);
                Assert.Equal(history[0].MessageId, retryMsg.MessageId);

                // Verifying reconnect/reloading after a restart
                var catchup = await restartedMessageService.GetMessagesAsync(
                    conversationId, limit: 50, afterUtc: msg1Timestamp, cancellationToken: ct);
                Assert.Single(catchup);
                Assert.Equal(editedMessageId, catchup[0].MessageId);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = tempDbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}
