using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using UChat.Crypto.Protocol;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Integration.Tests.Infrastructure;

namespace UChat.Integration.Tests;

public sealed partial class EncryptionApiIntegrationTests
{
    private static async Task<DeviceBindingChallenge>
        GetChallengeAsync(HttpClient client, TestDevice device)
    {
        using var response = await client.PostAsync(
            $"/api/e2ee/binding/challenge/{device.DeviceId:D}",
            null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content
            .ReadFromJsonAsync<DeviceBindingChallenge>(
                cancellationToken: Ct))!;
    }

    private static Task<HttpResponseMessage> ConfirmAsync(
        HttpClient client,
        TestDevice device,
        DeviceBindingChallenge challenge)
    {
        return client.PostAsJsonAsync(
            "/api/e2ee/binding/confirm",
            new DeviceBindingRequest(
                challenge.ChallengeId,
                device.SignBinding(challenge)),
            Ct);
    }

    private static async Task BindAsync(
        HttpClient client, TestDevice device)
    {
        var challenge =
            await GetChallengeAsync(client, device);

        using var response =
            await ConfirmAsync(client, device, challenge);

        Assert.Equal(
            HttpStatusCode.NoContent,
            response.StatusCode);
    }

    private sealed class DeliveryPeers : IAsyncDisposable
    {
        public UChatWebApplicationFactory Factory { get; } =
            new();

        public HttpClient Alice { get; private set; } = null!;
        public HttpClient Bob { get; private set; } = null!;
        public HttpClient Eve { get; private set; } = null!;

        public TestDevice AliceDevice { get; private set; } = null!;
        public TestDevice BobDevice { get; private set; } = null!;
        public TestDevice EveDevice { get; private set; } = null!;

        public Guid ConversationId { get; private set; }

        public async Task InitializeAsync(
            bool bind = true)
        {
            using var client = Factory.CreateClient();

            var (aliceId, aliceToken) =
                await client.RegisterAndLoginAsync(
                    "delivery_alice", "Alice",
                    "Password123!", Ct);

            var (bobId, bobToken) =
                await client.RegisterAndLoginAsync(
                    "delivery_bob", "Bob",
                    "Password123!", Ct);

            var (eveId, eveToken) =
                await client.RegisterAndLoginAsync(
                    "delivery_eve", "Eve",
                    "Password123!", Ct);

            Alice = Factory.CreateAuthorizedClient(aliceToken);
            Bob = Factory.CreateAuthorizedClient(bobToken);
            Eve = Factory.CreateAuthorizedClient(eveToken);

            AliceDevice = new TestDevice(aliceId);
            BobDevice = new TestDevice(bobId);
            EveDevice = new TestDevice(eveId);

            await RegisterDeviceAsync(Alice, AliceDevice);
            await RegisterDeviceAsync(Bob, BobDevice);
            await RegisterDeviceAsync(Eve, EveDevice);

            await using var db = Factory.CreateDbContext();

            var conversation =
                new Conversation(ConversationType.Direct);

            ConversationId = conversation.ConversationId;

            db.Conversations.Add(conversation);

            db.Members.AddRange(
                new ConversationMember(
                    ConversationId, aliceId, MemberRole.Member),
                new ConversationMember(
                    ConversationId, bobId, MemberRole.Member));

            await db.SaveChangesAsync(Ct);

            if (bind)
            {
                await BindAsync(Alice, AliceDevice);
                await BindAsync(Bob, BobDevice);
                await BindAsync(Eve, EveDevice);
            }
        }

        public static string CreatePayload(Guid messageId)
        {
            var header = new RatchetHeader(
                Guid.NewGuid(),
                Convert.ToBase64String(
                    System.Security.Cryptography
                        .RandomNumberGenerator.GetBytes(32)),
                0,
                0);

            var envelope = new EncryptedMessageEnvelope(
                messageId,
                header,
                Convert.ToBase64String(
                    System.Security.Cryptography
                        .RandomNumberGenerator.GetBytes(128)));

            return EncryptedTransportCodec.Encode(
                new EncryptedTransportPayload(
                    null, envelope));
        }

        public SendEncryptedDeliveryRequest CreateMessage()
        {
            var messageId = Guid.NewGuid();

            return new SendEncryptedDeliveryRequest(
                messageId,
                ConversationId,
                BobDevice.DeviceId,
                CreatePayload(messageId));
        }

        public Task<HttpResponseMessage> SendAsync(
            SendEncryptedDeliveryRequest request) =>
            Alice.PostAsJsonAsync(
                "/api/e2ee/deliveries", request, Ct);

        public async Task<EncryptedDeliveryReceipt>
            SendMessageAsync(
                SendEncryptedDeliveryRequest request)
        {
            using var response = await SendAsync(request);

            Assert.Equal(
                HttpStatusCode.Created,
                response.StatusCode);

            return (await response.Content
                .ReadFromJsonAsync<EncryptedDeliveryReceipt>(
                    cancellationToken: Ct))!;
        }

        public async Task<EncryptedDeliveryResponse[]>
            PendingAsync(HttpClient client)
        {
            return (await client.GetFromJsonAsync<
                EncryptedDeliveryResponse[]>(
                    "/api/e2ee/deliveries/pending", Ct))!;
        }

        public async ValueTask DisposeAsync()
        {
            AliceDevice?.Dispose();
            BobDevice?.Dispose();
            EveDevice?.Dispose();

            Alice?.Dispose();
            Bob?.Dispose();
            Eve?.Dispose();

            await Factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task Binding_ValidSignature_IsAccepted()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync(false);

        await BindAsync(peers.Alice, peers.AliceDevice);

        await using var db = peers.Factory.CreateDbContext();

        var binding =
            await db.EncryptionSessionBindings.SingleAsync(Ct);

        Assert.Equal(
            peers.AliceDevice.DeviceId,
            binding.DeviceId);
    }

    [Fact]
    public async Task Binding_WrongPrivateKey_IsRejected()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync(false);

        var challenge = await GetChallengeAsync(
            peers.Alice, peers.AliceDevice);

        using var response = await ConfirmAsync(
            peers.Alice, peers.BobDevice, challenge);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);

        await using var db = peers.Factory.CreateDbContext();

        Assert.False(
            await db.EncryptionSessionBindings.AnyAsync(Ct));
    }

    [Fact]
    public async Task Binding_ChallengeCannotBeReplayed()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync(false);

        var challenge = await GetChallengeAsync(
            peers.Alice, peers.AliceDevice);

        using var first = await ConfirmAsync(
            peers.Alice, peers.AliceDevice, challenge);

        using var replay = await ConfirmAsync(
            peers.Alice, peers.AliceDevice, challenge);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
    }

    [Fact]
    public async Task Binding_OtherAccountDevice_IsRejected()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync(false);

        using var response = await peers.Eve.PostAsync(
            $"/api/e2ee/binding/challenge/{peers.BobDevice.DeviceId:D}",
            null, Ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);
    }

    [Fact]
    public async Task Delivery_UnboundSession_CannotSend()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync(false);

        using var response =
            await peers.SendAsync(peers.CreateMessage());

        Assert.Equal(
            HttpStatusCode.Forbidden,
            response.StatusCode);
    }

    [Fact]
    public async Task Delivery_PayloadIsPersistedAndReceived()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage();

        var receipt = await peers.SendMessageAsync(request);

        var received = Assert.Single(
            await peers.PendingAsync(peers.Bob));

        Assert.Equal(receipt.Id, received.Id);
        Assert.Equal(request.MessageId, received.MessageId);
        Assert.Equal(request.Payload, received.Payload);
        Assert.Equal(request.ConversationId, received.ConversationId);

        Assert.Equal(
            peers.AliceDevice.DeviceId,
            received.SenderDeviceId);

        Assert.Equal(
            peers.BobDevice.DeviceId,
            received.RecipientDeviceId);
    }

    [Fact]
    public async Task Delivery_RetryDoesNotDuplicateMessage()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage();

        var first = await peers.SendMessageAsync(request);

        using var response = await peers.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var second = await response.Content
            .ReadFromJsonAsync<EncryptedDeliveryReceipt>(
                cancellationToken: Ct);

        Assert.NotNull(second);
        Assert.Equal(first.Id, second.Id);

        Assert.Single(
            await peers.PendingAsync(peers.Bob));
    }

    [Fact]
    public async Task Delivery_SameIdDifferentPayload_IsRejected()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage();

        await peers.SendMessageAsync(request);

        using var response = await peers.SendAsync(
            request with
            {
                Payload = DeliveryPeers.CreatePayload(
                    request.MessageId)
            });

        Assert.Equal(
            HttpStatusCode.Conflict,
            response.StatusCode);
    }

    [Fact]
    public async Task Delivery_OutsiderCannotReceiveOrSend()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage();

        await peers.SendMessageAsync(request);

        Assert.Empty(
            await peers.PendingAsync(peers.Eve));

        using var response = await peers.Eve.PostAsJsonAsync(
            "/api/e2ee/deliveries",
            peers.CreateMessage(),
            Ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);
    }

    [Fact]
    public async Task Delivery_OutsiderCannotAcknowledge()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var receipt = await peers.SendMessageAsync(
            peers.CreateMessage());

        using var response = await peers.Eve.PostAsync(
            $"/api/e2ee/deliveries/{receipt.Id}/ack",
            null, Ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);

        Assert.Single(
            await peers.PendingAsync(peers.Bob));
    }

    [Fact]
    public async Task Delivery_AcknowledgementIsIdempotent()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage();

        var receipt = await peers.SendMessageAsync(request);

        for (var i = 0; i < 2; i++)
        {
            using var response = await peers.Bob.PostAsync(
                $"/api/e2ee/deliveries/{receipt.Id}/ack",
                null, Ct);

            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);
        }

        Assert.Empty(
            await peers.PendingAsync(peers.Bob));

        await using var db = peers.Factory.CreateDbContext();

        var stored = await db.EncryptedDeliveries
            .SingleAsync(Ct);

        Assert.Empty(stored.Payload);
        Assert.NotNull(stored.AcknowledgedAtUtc);

        using var retry = await peers.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);

        Assert.Empty(
            await peers.PendingAsync(peers.Bob));
    }

    [Fact]
    public async Task Delivery_RevokedDeviceCannotReceive()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        await peers.SendMessageAsync(peers.CreateMessage());

        using var revoked = await peers.Bob.DeleteAsync(
            $"/api/e2ee/devices/{peers.BobDevice.DeviceId:D}",
            Ct);

        Assert.Equal(
            HttpStatusCode.NoContent,
            revoked.StatusCode);

        using var response = await peers.Bob.GetAsync(
            "/api/e2ee/deliveries/pending", Ct);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            response.StatusCode);

        using var send = await peers.SendAsync(
            peers.CreateMessage());

        Assert.Equal(
            HttpStatusCode.NotFound,
            send.StatusCode);
    }

    [Fact]
    public async Task Delivery_InvalidTransport_IsRejected()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage() with
        {
            Payload = Convert.ToBase64String(
                Encoding.UTF8.GetBytes("Invalid transport"))
        };

        using var response = await peers.SendAsync(request);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);

        Assert.Empty(
            await peers.PendingAsync(peers.Bob));
    }

    [Fact]
    public async Task Delivery_EnvelopeIdMismatch_IsRejected()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        var request = peers.CreateMessage() with
        {
            MessageId = Guid.NewGuid()
        };

        using var response = await peers.SendAsync(request);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);

        Assert.Empty(
            await peers.PendingAsync(peers.Bob));
    }

    [Fact]
    public async Task Delivery_RemovedRecipient_CannotReceive()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        await peers.SendMessageAsync(
            peers.CreateMessage());

        await using var db = peers.Factory.CreateDbContext();

        var member = await db.Members.SingleAsync(
            x => x.ConversationId == peers.ConversationId &&
                 x.AccountId == peers.BobDevice.AccountId,
            Ct);

        db.Members.Remove(member);
        await db.SaveChangesAsync(Ct);

        Assert.Empty(
            await peers.PendingAsync(peers.Bob));

        using var response = await peers.SendAsync(
            peers.CreateMessage());

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);
    }

    [Fact]
    public async Task Delivery_RemovedSender_PendingIsHidden()
    {
        await using var peers = new DeliveryPeers();

        await peers.InitializeAsync();

        await peers.SendMessageAsync(
            peers.CreateMessage());

        await using var db = peers.Factory.CreateDbContext();

        var member = await db.Members.SingleAsync(
            x => x.ConversationId == peers.ConversationId &&
                 x.AccountId == peers.AliceDevice.AccountId,
            Ct);

        db.Members.Remove(member);
        await db.SaveChangesAsync(Ct);

        Assert.Empty(
            await peers.PendingAsync(peers.Bob));

        using var response = await peers.SendAsync(
            peers.CreateMessage());

        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);
    }
}


