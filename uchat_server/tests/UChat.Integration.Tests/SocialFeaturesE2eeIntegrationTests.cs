using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using UChat.Crypto.Identity;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;
using UChat.Integration.Tests.Infrastructure;
using UChat.Server.Controllers;
using UChat.Server.Services;

namespace UChat.Integration.Tests;

public sealed class SocialFeaturesE2eeIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task E2eeMode_SupportsBlockingUnreadDeliveredReadAndPinning()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new UChatWebApplicationFactory();
        using var anon = factory.CreateClient();

        var (aliceId, aliceToken) = await anon.RegisterAndLoginAsync("e2ee_soc_alice", "Alice", "Password123!", ct);
        var (bobId, bobToken) = await anon.RegisterAndLoginAsync("e2ee_soc_bob", "Bob", "Password123!", ct);

        using var aliceHttp = factory.CreateAuthorizedClient(aliceToken);
        using var bobHttp = factory.CreateAuthorizedClient(bobToken);

        await using var aliceHub = await factory.CreateHubConnectionAsync(aliceToken);
        var aliceStatusEvents = new ConcurrentQueue<MessageStatusPayload>();
        aliceHub.On<MessageStatusPayload>("MessageStatusChanged", e => aliceStatusEvents.Enqueue(e));

        using var convResp = await aliceHttp.PostAsJsonAsync(
            "/api/conversations/direct",
            new ConversationsController.CreateDirectRequest("e2ee_soc_bob"),
            ct);
        Assert.True(convResp.IsSuccessStatusCode);
        var conv = await convResp.Content.ReadFromJsonAsync<ConversationsController.ConversationResponse>(JsonOptions, ct);
        Assert.NotNull(conv);

        using var aliceDev = new E2eeDevice(aliceId);
        using var bobDev = new E2eeDevice(bobId);
        await RegisterAndBindAsync(aliceHttp, aliceDev, ct);
        await RegisterAndBindAsync(bobHttp, bobDev, ct);

        // 1. Alice sends E2EE delivery -> Bob gets UnreadCount = 1
        var msgId = Guid.NewGuid();
        var envelope = new EncryptedMessageEnvelope(
            msgId,
            new RatchetHeader(Guid.NewGuid(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), 0, 0),
            Convert.ToBase64String(Encoding.UTF8.GetBytes("ciphertext-secret")));
        var payload = EncryptedTransportCodec.Encode(new EncryptedTransportPayload(null, envelope));

        using var sendResp = await aliceHttp.PostAsJsonAsync(
            "/api/e2ee/deliveries",
            new SendEncryptedDeliveryRequest(msgId, conv.ConversationId, bobDev.DeviceId, payload),
            ct);
        Assert.Equal(HttpStatusCode.Created, sendResp.StatusCode);
        var receipt = await sendResp.Content.ReadFromJsonAsync<EncryptedDeliveryReceipt>(JsonOptions, ct);
        Assert.NotNull(receipt);

        var unreadBefore = await bobHttp.GetFromJsonAsync<UnreadSummaryResponse>("/api/conversations/unread", JsonOptions, ct);
        Assert.NotNull(unreadBefore);
        Assert.Equal(1, unreadBefore.TotalUnreadCount);

        // 2. Bob acknowledges delivery -> Alice receives MessageStatusChanged(Delivered)
        using var ackResp = await bobHttp.PostAsync($"/api/e2ee/deliveries/{receipt.Id}/ack", null, ct);
        Assert.Equal(HttpStatusCode.NoContent, ackResp.StatusCode);

        await WaitForAsync(() =>
            aliceStatusEvents.FirstOrDefault(s => s.MessageId == msgId && s.Status == "Delivered"), ct);

        // 3. Pin works for E2EE MessageId
        using var pinResp = await bobHttp.PostAsync($"/api/conversations/{conv.ConversationId}/pins/{msgId}", null, ct);
        Assert.Equal(HttpStatusCode.OK, pinResp.StatusCode);

        // 4. Mark Read works for E2EE MessageId -> status becomes Read & Unread drops to 0
        using var readResp = await bobHttp.PostAsJsonAsync(
            $"/api/conversations/{conv.ConversationId}/read",
            new { MessageId = msgId },
            ct);
        Assert.Equal(HttpStatusCode.OK, readResp.StatusCode);

        await WaitForAsync(() =>
            aliceStatusEvents.FirstOrDefault(s => s.MessageId == msgId && s.Status == "Read"), ct);

        var unreadAfter = await bobHttp.GetFromJsonAsync<UnreadSummaryResponse>("/api/conversations/unread", JsonOptions, ct);
        Assert.NotNull(unreadAfter);
        Assert.Equal(0, unreadAfter.TotalUnreadCount);

        // 5. Blocking prevents subsequent E2EE deliveries
        using var blockResp = await bobHttp.PostAsync("/api/users/e2ee_soc_alice/block", null, ct);
        Assert.Equal(HttpStatusCode.OK, blockResp.StatusCode);

        var blockedMsgId = Guid.NewGuid();
        var blockedEnvelope = new EncryptedMessageEnvelope(
            blockedMsgId,
            new RatchetHeader(Guid.NewGuid(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), 0, 1),
            Convert.ToBase64String(Encoding.UTF8.GetBytes("blocked-ciphertext")));
        var blockedPayload = EncryptedTransportCodec.Encode(new EncryptedTransportPayload(null, blockedEnvelope));

        using var blockedResp = await aliceHttp.PostAsJsonAsync(
            "/api/e2ee/deliveries",
            new SendEncryptedDeliveryRequest(blockedMsgId, conv.ConversationId, bobDev.DeviceId, blockedPayload),
            ct);
        Assert.Equal(HttpStatusCode.Forbidden, blockedResp.StatusCode);
    }

    private static async Task RegisterAndBindAsync(HttpClient client, E2eeDevice device, CancellationToken ct)
    {
        using var regResp = await client.PostAsJsonAsync("/api/e2ee/devices", device.Registration, ct);
        Assert.True(regResp.IsSuccessStatusCode);

        using var chalResp = await client.PostAsync($"/api/e2ee/binding/challenge/{device.DeviceId:D}", null, ct);
        Assert.Equal(HttpStatusCode.OK, chalResp.StatusCode);
        var challenge = await chalResp.Content.ReadFromJsonAsync<DeviceBindingChallenge>(JsonOptions, ct);
        Assert.NotNull(challenge);

        using var confirmResp = await client.PostAsJsonAsync(
            "/api/e2ee/binding/confirm",
            new DeviceBindingRequest(challenge.ChallengeId, device.SignBinding(challenge)),
            ct);
        Assert.Equal(HttpStatusCode.NoContent, confirmResp.StatusCode);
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

    private sealed class E2eeDevice : IDisposable
    {
        private readonly Ed25519IdentityKeyGenerator _generator = new();
        private readonly byte[] _identity;

        public Guid DeviceId { get; } = Guid.NewGuid();
        public RegisterEncryptionDeviceRequest Registration { get; }

        public E2eeDevice(string accountId)
        {
            _identity = _generator.GenerateIdentity();
            var identityPub = _generator.ExportPublicKey(_identity);
            var agreementPriv = X25519KeyAgreement.GeneratePrivateKey();
            try
            {
                var agreementPub = X25519KeyAgreement.GetPublicKey(agreementPriv);
                var payload = KeySignaturePayload.ForDeviceAgreement(accountId, DeviceId, identityPub, agreementPub);
                Registration = new RegisterEncryptionDeviceRequest(
                    DeviceId,
                    "Social E2EE test device",
                    Convert.ToBase64String(identityPub),
                    Convert.ToBase64String(agreementPub),
                    Convert.ToBase64String(_generator.Sign(_identity, payload)));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(agreementPriv);
            }
        }

        public string SignBinding(DeviceBindingChallenge challenge) =>
            Convert.ToBase64String(_generator.Sign(_identity, DeviceBindingPayload.Create(challenge)));

        public void Dispose() => CryptographicOperations.ZeroMemory(_identity);
    }

    private sealed record MessageStatusPayload(Guid ConversationId, Guid MessageId, string Status, DateTime TimestampUtc, string ActorAccountId);
}
