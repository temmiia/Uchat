using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using UChat.Application.Messages;
using UChat.Application.Users;
using UChat.Integration.Tests.Infrastructure;
using static UChat.Server.Controllers.ConversationsController;

namespace UChat.Integration.Tests;

public sealed class MessageDeliveryIntegrationTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Send_DeliversOnceToOnlineMembersWithoutRecipientJoining(
        bool newConversation, bool sendThroughHttp)
    {
        var ct = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(5);
        await using var factory = new UChatWebApplicationFactory();
        using var client = factory.CreateClient();
        var (aliceId, aliceToken) = await client.RegisterAndLoginAsync("delivery_alice", "Alice", "Password123!", ct);
        var (_, bobToken) = await client.RegisterAndLoginAsync("delivery_bob", "Bob", "Password123!", ct);
        var (_, outsiderToken) = await client.RegisterAndLoginAsync("delivery_outsider", "Outsider", "Password123!", ct);
        using var alice = factory.CreateAuthorizedClient(aliceToken);
        using var bob = factory.CreateAuthorizedClient(bobToken);
        using var outsider = factory.CreateAuthorizedClient(outsiderToken);

        const string searchUrl = "/api/users/search?query=%40LiVeRy_Bo";
        using var anonymousSearch = await client.GetAsync(searchUrl, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousSearch.StatusCode);
        var matches = await alice.GetFromJsonAsync<UserSearchResult[]>(searchUrl, ct);
        var target = Assert.Single(matches!);
        Assert.Equal("delivery_bob", target.UserName);

        async Task<Guid> CreateConversationAsync()
        {
            using var response = await alice.PostAsJsonAsync(
                "/api/conversations/direct", new CreateDirectRequest(target.UserName), ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ConversationResponse>(ct))!.ConversationId;
        }

        var conversationId = Guid.Empty;
        if (!newConversation)
        {
            conversationId = await CreateConversationAsync();
            using var seed = await alice.PostAsJsonAsync(
                $"/api/conversations/{conversationId}/messages", new SendMessageRequest("Earlier message"), ct);
            Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        }

        await using var aliceHub = await factory.CreateHubConnectionAsync(aliceToken);
        await using var bobHub = await factory.CreateHubConnectionAsync(bobToken);
        await using var outsiderHub = await factory.CreateHubConnectionAsync(outsiderToken);
        var aliceEvents = Channel.CreateUnbounded<MessageResponse>();
        var bobEvents = Channel.CreateUnbounded<MessageResponse>();
        var outsiderEvents = Channel.CreateUnbounded<MessageResponse>();
        var aliceCreations = Channel.CreateUnbounded<Guid>();
        var bobCreations = Channel.CreateUnbounded<Guid>();
        using var aliceMessages = aliceHub.On<MessageResponse>("MessageCreated", message => { aliceEvents.Writer.TryWrite(message); });
        using var bobMessages = bobHub.On<MessageResponse>("MessageCreated", message => { bobEvents.Writer.TryWrite(message); });
        using var outsiderMessages = outsiderHub.On<MessageResponse>("MessageCreated", message => { outsiderEvents.Writer.TryWrite(message); });
        using var aliceCreated = aliceHub.On<Guid>("ConversationCreated", id => { aliceCreations.Writer.TryWrite(id); });
        using var bobCreated = bobHub.On<Guid>("ConversationCreated", id => { bobCreations.Writer.TryWrite(id); });

        if (newConversation)
        {
            conversationId = await CreateConversationAsync();
            Assert.Equal(conversationId, await aliceCreations.Reader.ReadAsync(ct).AsTask().WaitAsync(timeout, ct));
            Assert.Equal(conversationId, await bobCreations.Reader.ReadAsync(ct).AsTask().WaitAsync(timeout, ct));
            var conversations = await bob.GetFromJsonAsync<ConversationResponse[]>("/api/conversations", ct);
            Assert.Equal(conversationId, Assert.Single(conversations!).ConversationId);
        }

        await aliceHub.InvokeAsync("JoinConversation", conversationId, ct);
        await Assert.ThrowsAsync<HubException>(
            () => outsiderHub.InvokeAsync("JoinConversation", conversationId, ct));

        var messageUrl = $"/api/conversations/{conversationId}/messages";
        using var deniedHistory = await outsider.GetAsync(messageUrl, ct);
        Assert.Equal(HttpStatusCode.Forbidden, deniedHistory.StatusCode);

        var request = new SendMessageRequest("Live message", "delivery-test", DateTime.UtcNow);
        async Task<MessageResponse?> SendAsync(HttpStatusCode expectedHttpStatus)
        {
            if (!sendThroughHttp)
            {
                await aliceHub.InvokeAsync("SendMessage", conversationId, request.Content,
                    request.ClientMessageId, request.CreatedAtUtc, ct);
                return null;
            }

            using var response = await alice.PostAsJsonAsync(messageUrl, request, ct);
            Assert.Equal(expectedHttpStatus, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<MessageResponse>(ct);
        }

        var sent = await SendAsync(HttpStatusCode.Created);
        var received = await bobEvents.Reader.ReadAsync(ct).AsTask().WaitAsync(timeout, ct);
        Assert.Equal(received, await aliceEvents.Reader.ReadAsync(ct).AsTask().WaitAsync(timeout, ct));
        Assert.Equal(conversationId, received.ConversationId);
        Assert.Equal(aliceId, received.SenderAccountId);
        Assert.Equal("Alice", received.SenderDisplayName);
        Assert.Equal(request.Content, received.Content);
        Assert.Equal(request.ClientMessageId, received.ClientMessageId);
        Assert.NotNull(received.ServerReceivedAtUtc);
        if (sendThroughHttp)
        {
            Assert.NotNull(sent);
            Assert.Equal(sent, received with { SenderDisplayName = sent.SenderDisplayName });
        }

        await SendAsync(HttpStatusCode.OK);
        var history = await bob.GetFromJsonAsync<MessageResponse[]>(messageUrl, ct);
        Assert.Equal(newConversation ? 1 : 2, history!.Length);
        Assert.Equal(received, Assert.Single(history, message => message.ClientMessageId == request.ClientMessageId));

        // Give the independent Long Polling connections time to observe unwanted events.
        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        Assert.False(aliceEvents.Reader.TryRead(out _), "Sender received a duplicate MessageCreated.");
        Assert.False(bobEvents.Reader.TryRead(out _), "Recipient received a duplicate MessageCreated.");
        Assert.False(outsiderEvents.Reader.TryRead(out _), "Non-member received a private message.");
        Assert.False(aliceCreations.Reader.TryRead(out _), "Sending a message emitted ConversationCreated.");
        Assert.False(bobCreations.Reader.TryRead(out _), "Sending a message emitted ConversationCreated.");
    }
}
