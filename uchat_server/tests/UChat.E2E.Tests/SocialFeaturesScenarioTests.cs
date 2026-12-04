using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using UChat.Application.Messages;
using UChat.Application.Users;
using UChat.Server.Controllers;
using UChat.Server.Services;

namespace UChat.E2E.Tests;

public sealed class SocialFeaturesScenarioTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task FullEndToEndScenario_CoversAllSevenBackendFeatures()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServerFixture();
        await server.StartAsync();
        output.WriteLine($"[SETUP] Live UChat.Server started at {server.BaseAddress}");

        await using var alice = new TestChatClient(server.BaseAddress, "alice_e2e", "Alice");
        await using var bob = new TestChatClient(server.BaseAddress, "bob_e2e", "Bob");

        await alice.RegisterAsync();
        await alice.LoginAsync();
        await alice.ConnectAsync();

        await bob.RegisterAsync();
        await bob.LoginAsync();
        await bob.ConnectAsync();

        var aliceProfile = await alice.Http.GetFromJsonAsync<UserProfileResponse>("api/users/me", JsonOptions, ct);
        var bobProfile = await bob.Http.GetFromJsonAsync<UserProfileResponse>("api/users/me", JsonOptions, ct);
        Assert.NotNull(aliceProfile);
        Assert.NotNull(bobProfile);

        var aliceTypingEvents = new ConcurrentQueue<TypingPayload>();
        var aliceStatusEvents = new ConcurrentQueue<MessageStatusPayload>();
        var aliceReadEvents = new ConcurrentQueue<MessagesReadPayload>();
        var alicePinEvents = new ConcurrentQueue<PinnedMessageResponse>();
        var aliceUnpinEvents = new ConcurrentQueue<UnpinPayload>();
        var bobUnreadEvents = new ConcurrentQueue<UnreadPayload>();
        var presenceUpdatedEvents = new ConcurrentQueue<UserPresenceResponse>();

        alice.Hub.On<TypingPayload>("UserTyping", e => aliceTypingEvents.Enqueue(e));
        alice.Hub.On<MessageStatusPayload>("MessageStatusChanged", e => aliceStatusEvents.Enqueue(e));
        alice.Hub.On<MessagesReadPayload>("MessagesRead", e => aliceReadEvents.Enqueue(e));
        alice.Hub.On<PinnedMessageResponse>("MessagePinned", e => alicePinEvents.Enqueue(e));
        alice.Hub.On<UnpinPayload>("MessageUnpinned", e => aliceUnpinEvents.Enqueue(e));
        alice.Hub.On<UserPresenceResponse>("UserPresenceUpdated", e => presenceUpdatedEvents.Enqueue(e));
        bob.Hub.On<UnreadPayload>("UnreadCountChanged", e => bobUnreadEvents.Enqueue(e));

        // 1. Direct chat creation
        var convId = await alice.CreateDirectAsync("bob_e2e");
        await alice.JoinAsync(convId);
        await bob.JoinAsync(convId);

        // 2. Typing indicator ("Пользователь печатает...")
        await bob.Hub.InvokeAsync("StartTyping", convId, ct);
        var typingStart = await WaitForAsync(() =>
            aliceTypingEvents.FirstOrDefault(e => e.ConversationId == convId && e.IsTyping), ct);
        Assert.Equal("bob_e2e", typingStart.Username);
        Assert.True(typingStart.IsTyping);
        output.WriteLine($"[1/7 Typing] StartTyping -> Alice received UserTyping(username={typingStart.Username}, isTyping={typingStart.IsTyping})");

        await bob.Hub.InvokeAsync("StopTyping", convId, ct);
        var typingStop = await WaitForAsync(() =>
            aliceTypingEvents.FirstOrDefault(e => e.ConversationId == convId && !e.IsTyping), ct);
        Assert.False(typingStop.IsTyping);
        output.WriteLine($"[1/7 Typing] StopTyping  -> Alice received UserTyping(isTyping={typingStop.IsTyping})");

        // 3. Send message -> Unread counter -> Reply -> Status progression (Sent -> Delivered -> Read)
        var msg1 = await alice.SendRestAsync(convId, "Привет, Боб! Как дела?");
        Assert.Equal("Sent", msg1.Status);

        var msg2 = await alice.SendRestAsync(convId, "Ответь на это сообщение");
        Assert.Equal("Sent", msg2.Status);
        output.WriteLine($"[2/7 Unread & 4/7 Status] Alice sent 2 messages -> initial status='{msg2.Status}'");

        // Bob has 2 unread messages (via REST unread endpoint AND conversation list)
        var bobUnread = await bob.Http.GetFromJsonAsync<UnreadSummaryResponse>("api/conversations/unread", JsonOptions, ct);
        Assert.NotNull(bobUnread);
        Assert.Equal(2, bobUnread.TotalUnreadCount);
        Assert.Equal(2, Assert.Single(bobUnread.Conversations, c => c.ConversationId == convId).UnreadCount);
        output.WriteLine($"[2/7 Unread] Bob GET /api/conversations/unread -> TotalUnreadCount={bobUnread.TotalUnreadCount}");

        // Wait for UnreadCountChanged pushed to Bob
        await WaitForAsync(() => bobUnreadEvents.FirstOrDefault(u => u.UnreadCount == 2), ct);

        // Bob fetches history -> automatically transitions Sent -> Delivered and notifies Alice
        var bobHistory = await bob.GetHistoryAsync(convId);
        Assert.Equal(2, bobHistory.Length);
        var deliveredEvt = await WaitForAsync(() =>
            aliceStatusEvents.FirstOrDefault(s => s.MessageId == msg2.MessageId && s.Status == "Delivered"), ct);
        output.WriteLine($"[4/7 Status] Bob loaded history -> Alice received SignalR MessageStatusChanged(status='{deliveredEvt.Status}')");

        // Bob replies to msg2 via REST ReplyToMessageId
        using var replyResp = await bob.Http.PostAsJsonAsync(
            $"api/conversations/{convId}/messages",
            new SendMessageRequest("Вот мой ответ через Reply!", Guid.NewGuid().ToString("N"), DateTime.UtcNow, msg2.MessageId),
            ct);
        Assert.Equal(HttpStatusCode.Created, replyResp.StatusCode);
        var replyMsg = await replyResp.Content.ReadFromJsonAsync<MessageResponse>(JsonOptions, ct);
        Assert.NotNull(replyMsg);
        Assert.Equal(msg2.MessageId, replyMsg.ReplyToMessageId);
        Assert.NotNull(replyMsg.ReplyTo);
        Assert.Equal("Ответь на это сообщение", replyMsg.ReplyTo.Content);
        output.WriteLine($"[3/7 Reply] Bob replied via REST -> ReplyTo='{replyMsg.ReplyTo.Content}'");

        // Alice replies via SignalR SendReplyMessage
        await alice.Hub.InvokeAsync(
            "SendReplyMessage",
            convId,
            "Ответ через SignalR!",
            replyMsg.MessageId,
            Guid.NewGuid().ToString("N"),
            DateTime.UtcNow,
            ct);

        var historyAfterReplies = await bob.GetHistoryAsync(convId);
        Assert.Equal(4, historyAfterReplies.Length);
        var signalRReply = historyAfterReplies.Last();
        Assert.Equal(replyMsg.MessageId, signalRReply.ReplyToMessageId);
        Assert.Equal("Вот мой ответ через Reply!", signalRReply.ReplyTo?.Content);
        output.WriteLine($"[3/7 Reply] Alice replied via SignalR -> ReplyTo='{signalRReply.ReplyTo?.Content}'");

        // 4. Pinning & Unpinning messages
        using var pinResp = await alice.Http.PostAsync($"api/conversations/{convId}/pins/{msg2.MessageId}", null, ct);
        Assert.Equal(HttpStatusCode.OK, pinResp.StatusCode);
        var pinned = await pinResp.Content.ReadFromJsonAsync<PinnedMessageResponse>(JsonOptions, ct);
        Assert.NotNull(pinned);
        Assert.Equal(msg2.MessageId, pinned.MessageId);
        Assert.Equal("Ответь на это сообщение", pinned.Content);

        await WaitForAsync(() => alicePinEvents.FirstOrDefault(p => p.MessageId == msg2.MessageId), ct);

        var pinsList = await bob.Http.GetFromJsonAsync<PinnedMessageResponse[]>($"api/conversations/{convId}/pins", JsonOptions, ct);
        Assert.NotNull(pinsList);
        Assert.Single(pinsList);
        output.WriteLine($"[5/7 Pin] Pinned messageId={pinned.MessageId}, content='{pinned.Content}', totalPins={pinsList.Length}");

        // 5. Mark Read -> Unread resets to 0 & statuses become Read
        await bob.Hub.InvokeAsync("MarkConversationAsRead", convId, signalRReply.MessageId, ct);
        await WaitForAsync(() =>
            aliceReadEvents.FirstOrDefault(r => r.ConversationId == convId && r.ReaderAccountId == bobProfile.AccountId), ct);
        var readEvt = await WaitForAsync(() =>
            aliceStatusEvents.FirstOrDefault(s => s.MessageId == msg2.MessageId && s.Status == "Read"), ct);

        var bobUnreadAfterRead = await bob.Http.GetFromJsonAsync<UnreadSummaryResponse>("api/conversations/unread", JsonOptions, ct);
        Assert.NotNull(bobUnreadAfterRead);
        Assert.Equal(0, bobUnreadAfterRead.TotalUnreadCount);

        var statuses = await alice.Http.GetFromJsonAsync<MessageStatusSummaryResponse[]>(
            $"api/conversations/{convId}/messages/statuses",
            JsonOptions,
            ct);
        Assert.NotNull(statuses);
        Assert.Contains(statuses, s => s.MessageId == msg2.MessageId && s.Status == "Read");
        output.WriteLine($"[2/7 Unread & 4/7 Status] Bob MarkConversationAsRead -> status='{readEvt.Status}', Bob unread={bobUnreadAfterRead.TotalUnreadCount}");

        // Unpin via SignalR
        await bob.Hub.InvokeAsync("UnpinMessage", convId, msg2.MessageId, ct);
        await WaitForAsync(() => aliceUnpinEvents.FirstOrDefault(u => u.MessageId == msg2.MessageId), ct);
        output.WriteLine($"[5/7 Pin] Bob unpinned messageId={msg2.MessageId} via SignalR");

        // 6. Last Seen display: Bob disconnects -> Alice observes IsOnline=false + LastSeenAtUtc
        await bob.Hub.DisposeAsync();
        var offlineUpdate = await WaitForAsync(() =>
            presenceUpdatedEvents.FirstOrDefault(p => p.Username == "bob_e2e" && !p.IsOnline), ct);
        Assert.NotNull(offlineUpdate.LastSeenAtUtc);

        var bobProfileForAlice = await alice.Http.GetFromJsonAsync<UserProfileResponse>("api/users/bob_e2e", JsonOptions, ct);
        Assert.NotNull(bobProfileForAlice);
        Assert.False(bobProfileForAlice.IsOnline);
        Assert.NotNull(bobProfileForAlice.LastSeenAtUtc);

        var convForAlice = await alice.Http.GetFromJsonAsync<ConversationsController.ConversationResponse>(
            $"api/conversations/{convId}",
            JsonOptions,
            ct);
        Assert.NotNull(convForAlice);
        Assert.False(convForAlice.IsTargetOnline);
        Assert.NotNull(convForAlice.TargetLastSeenAtUtc);
        output.WriteLine($"[6/7 Last Seen] Bob disconnected -> IsOnline={bobProfileForAlice.IsOnline}, LastSeenAtUtc={bobProfileForAlice.LastSeenAtUtc:O}");

        // 7. User Blocking: Alice blocks Bob -> blocked user cannot send messages or create new Direct chat
        using var blockResp = await alice.Http.PostAsync("api/users/bob_e2e/block", null, ct);
        Assert.Equal(HttpStatusCode.OK, blockResp.StatusCode);

        var blockedList = await alice.Http.GetFromJsonAsync<BlockedUserResponse[]>("api/users/blocks", JsonOptions, ct);
        Assert.NotNull(blockedList);
        Assert.Single(blockedList, b => b.Username == "bob_e2e");

        // Bob tries to send message via REST -> 403 Forbidden (USER_BLOCKED)
        using var blockedSendResp = await bob.Http.PostAsJsonAsync(
            $"api/conversations/{convId}/messages",
            new SendMessageRequest("Attempt while blocked", Guid.NewGuid().ToString("N"), DateTime.UtcNow),
            ct);
        Assert.Equal(HttpStatusCode.Forbidden, blockedSendResp.StatusCode);
        output.WriteLine($"[7/7 Blocking] Alice blocked Bob -> Bob send returned HTTP {(int)blockedSendResp.StatusCode} ({blockedSendResp.StatusCode})");

        // Alice unblocks Bob -> messaging works again
        using var unblockResp = await alice.Http.DeleteAsync("api/users/bob_e2e/block", ct);
        Assert.Equal(HttpStatusCode.NoContent, unblockResp.StatusCode);

        var afterUnblockMsg = await bob.SendRestAsync(convId, "После разблокировки работает!");
        Assert.Equal("После разблокировки работает!", afterUnblockMsg.Content);
        output.WriteLine($"[7/7 Blocking] Alice unblocked Bob -> Bob sent message '{afterUnblockMsg.Content}' successfully");
    }

    private static async Task<T> WaitForAsync<T>(Func<T?> probe, CancellationToken ct) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var found = probe();
            if (found is not null)
            {
                return found;
            }

            await Task.Delay(30, ct);
        }

        throw new TimeoutException($"Timed out waiting for {typeof(T).Name}.");
    }

    private sealed record TypingPayload(Guid ConversationId, string AccountId, string Username, string? DisplayName, bool IsTyping, DateTime TimestampUtc);
    private sealed record MessageStatusPayload(Guid ConversationId, Guid MessageId, string Status, DateTime TimestampUtc, string ActorAccountId);
    private sealed record MessagesReadPayload(Guid ConversationId, string ReaderAccountId, Guid? LastReadMessageId, DateTime ReadAtUtc, Guid[] MessageIds);
    private sealed record UnpinPayload(Guid ConversationId, Guid MessageId, string ActorAccountId);
    private sealed record UnreadPayload(Guid ConversationId, int UnreadCount);
}
