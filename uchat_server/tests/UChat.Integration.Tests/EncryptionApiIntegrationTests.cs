using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using UChat.Crypto.Identity;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;
using UChat.Integration.Tests.Infrastructure;
using static UChat.Server.Controllers.ConversationsController;

namespace UChat.Integration.Tests;

public sealed partial class EncryptionApiIntegrationTests
{
    private static CancellationToken Ct =>
        TestContext.Current.CancellationToken;

    private sealed class TestDevice : IDisposable
    {
        private readonly Ed25519IdentityKeyGenerator _generator = new();

        private readonly byte[] _identity;

        public string AccountId { get; }

        public Guid DeviceId { get; } = Guid.NewGuid();

        public RegisterEncryptionDeviceRequest Registration { get; }

        public TestDevice(string accountId)
        {
            AccountId = accountId;

            _identity = _generator.GenerateIdentity();

            var identityPublic =
                _generator.ExportPublicKey(_identity);

            var agreementPrivate =
                X25519KeyAgreement.GeneratePrivateKey();

            try
            {
                var agreementPublic =
                    X25519KeyAgreement.GetPublicKey(
                        agreementPrivate);

                var payload =
                    KeySignaturePayload.ForDeviceAgreement(
                        AccountId,
                        DeviceId,
                        identityPublic,
                        agreementPublic);

                Registration =
                    new RegisterEncryptionDeviceRequest(
                        DeviceId,
                        "Integration test device",
                        Convert.ToBase64String(identityPublic),
                        Convert.ToBase64String(agreementPublic),
                        Convert.ToBase64String(
                            _generator.Sign(_identity, payload)));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    agreementPrivate);
            }
        }

        public string SignBinding(DeviceBindingChallenge challenge)
        {
            return Convert.ToBase64String(
                _generator.Sign(
                    _identity,
                    DeviceBindingPayload.Create(challenge)));
        }

        public PublishPreKeyRequest CreatePreKey(
            bool oneTime)
        {
            var privateKey =
                X25519KeyAgreement.GeneratePrivateKey();

            try
            {
                var publicKey =
                    X25519KeyAgreement.GetPublicKey(
                        privateKey);

                var keyId = Guid.NewGuid();
                var expires = DateTime.UtcNow.AddDays(7);

                var payload =
                    KeySignaturePayload.ForPreKey(
                        AccountId,
                        DeviceId,
                        keyId,
                        publicKey,
                        oneTime,
                        expires);

                return new PublishPreKeyRequest(
                    keyId,
                    Convert.ToBase64String(publicKey),
                    Convert.ToBase64String(
                        _generator.Sign(_identity, payload)),
                    oneTime,
                    expires);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    privateKey);
            }
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_identity);
        }
    }

    private static async Task RegisterDeviceAsync(
        HttpClient client,
        TestDevice device)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/e2ee/devices",
            device.Registration,
            Ct);

        Assert.Equal(
            HttpStatusCode.Created,
            response.StatusCode);
    }

    private static async Task PublishAsync(
        HttpClient client,
        TestDevice device,
        params PublishPreKeyRequest[] keys)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/e2ee/devices/{device.DeviceId:D}/prekeys",
            new PublishPreKeysRequest(keys),
            Ct);

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);
    }

    private static async Task<PreKeyBundleResponse> ClaimAsync(
        HttpClient client,
        TestDevice device)
    {
        using var response = await client.PostAsync(
            $"/api/e2ee/bundles/{device.AccountId}/{device.DeviceId:D}",
            null,
            Ct);

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        var bundle = await response.Content
            .ReadFromJsonAsync<PreKeyBundleResponse>(
                cancellationToken: Ct);

        Assert.NotNull(bundle);

        return bundle;
    }

    [Fact]
    public async Task Anonymous_CannotRegisterDevice()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        using var device = new TestDevice("anonymous");

        using var response = await client.PostAsJsonAsync(
            "/api/e2ee/devices",
            device.Registration,
            Ct);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode);
    }

    [Fact]
    public async Task RegisterDevice_PersistsPublicKeys()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_register", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        await using var db = factory.CreateDbContext();

        var stored = await db.EncryptionDevices
            .SingleAsync(
                x => x.DeviceId == device.DeviceId, Ct);

        Assert.Equal(accountId, stored.AccountId);

        Assert.Equal(
            device.Registration.IdentityPublicKey,
            stored.IdentityPublicKey);

        Assert.Equal(
            device.Registration.AgreementPublicKey,
            stored.AgreementPublicKey);

        Assert.Null(stored.RevokedAtUtc);
    }

    [Fact]
    public async Task RegisterDevice_InvalidSignature_IsRejected()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_bad_sig", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        var signature = Convert.FromBase64String(
            device.Registration.AgreementSignature);

        signature[0] ^= 1;

        var request = device.Registration with
        {
            AgreementSignature =
                Convert.ToBase64String(signature)
        };

        using var response = await auth.PostAsJsonAsync(
            "/api/e2ee/devices", request, Ct);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);

        await using var db = factory.CreateDbContext();

        Assert.False(await db.EncryptionDevices.AnyAsync(
            x => x.DeviceId == device.DeviceId, Ct));
    }

    [Fact]
    public async Task RegisterDevice_RepeatedRequest_IsIdempotent()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_repeat", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        using var response = await auth.PostAsJsonAsync(
            "/api/e2ee/devices",
            device.Registration,
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using var db = factory.CreateDbContext();

        Assert.Equal(1, await db.EncryptionDevices.CountAsync(
            x => x.DeviceId == device.DeviceId, Ct));
    }

    [Fact]
    public async Task RegisterDevice_IdentityReplacement_IsRejected()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_replace", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        var generator = new Ed25519IdentityKeyGenerator();
        var identity = generator.GenerateIdentity();

        try
        {
            var publicKey = generator.ExportPublicKey(identity);

            var agreement = Convert.FromBase64String(
                device.Registration.AgreementPublicKey);

            var payload = KeySignaturePayload.ForDeviceAgreement(
                accountId,
                device.DeviceId,
                publicKey,
                agreement);

            var replacement = device.Registration with
            {
                IdentityPublicKey =
                    Convert.ToBase64String(publicKey),

                AgreementSignature =
                    Convert.ToBase64String(
                        generator.Sign(identity, payload))
            };

            using var response = await auth.PostAsJsonAsync(
                "/api/e2ee/devices",
                replacement,
                Ct);

            Assert.Equal(
                HttpStatusCode.Conflict,
                response.StatusCode);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(identity);
        }
    }

    [Fact]
    public async Task PublishPreKeys_InvalidSignature_IsRejected()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_pre_sig", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        var valid = device.CreatePreKey(false);

        var invalid = device.CreatePreKey(true) with
        {
            Signature = Convert.ToBase64String(new byte[64])
        };

        using var response = await auth.PostAsJsonAsync(
            $"/api/e2ee/devices/{device.DeviceId:D}/prekeys",
            new PublishPreKeysRequest([valid, invalid]),
            Ct);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            response.StatusCode);

        await using var db = factory.CreateDbContext();

        Assert.False(await db.EncryptionPreKeys.AnyAsync(
            x => x.DeviceId == device.DeviceId, Ct));
    }

    [Fact]
    public async Task PublishPreKeys_StatusReturnsCorrectCounts()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_status", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        await PublishAsync(
            auth, device,
            device.CreatePreKey(false),
            device.CreatePreKey(true),
            device.CreatePreKey(true));

        var status = await auth.GetFromJsonAsync<PreKeyStatusResponse>(
            $"/api/e2ee/devices/{device.DeviceId:D}/prekeys/status",
            Ct);

        Assert.NotNull(status);
        Assert.Equal(1, status.SignedPreKeys);
        Assert.Equal(2, status.AvailableOneTimePreKeys);
    }

    [Fact]
    public async Task ClaimBundle_OneTimeKey_IsNeverReturnedTwice()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_claim", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        var signed = device.CreatePreKey(false);
        var oneTime = device.CreatePreKey(true);

        await PublishAsync(auth, device, signed, oneTime);

        var first = await ClaimAsync(auth, device);
        var second = await ClaimAsync(auth, device);

        Assert.NotNull(first.OneTimePreKey);
        Assert.Equal(oneTime.KeyId, first.OneTimePreKey.KeyId);

        Assert.Null(second.OneTimePreKey);

        Assert.Equal(signed.KeyId, first.SignedPreKey.KeyId);
        Assert.Equal(signed.KeyId, second.SignedPreKey.KeyId);

        await using var db = factory.CreateDbContext();

        var stored = await db.EncryptionPreKeys.SingleAsync(
            x => x.DeviceId == device.DeviceId &&
                 x.KeyId == oneTime.KeyId, Ct);

        Assert.NotNull(stored.ConsumedAtUtc);
    }

    [Fact]
    public async Task ClaimBundle_ConcurrentRequests_DoNotReuseOneTimeKeys()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_parallel", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        var keys = new List<PublishPreKeyRequest>
        {
            device.CreatePreKey(false)
        };

        for (var i = 0; i < 8; i++)
            keys.Add(device.CreatePreKey(true));

        await PublishAsync(auth, device, keys.ToArray());

        var tasks = Enumerable.Range(0, 12)
            .Select(_ => ClaimAsync(auth, device));

        var bundles = await Task.WhenAll(tasks);

        var claimed = bundles
            .Where(x => x.OneTimePreKey is not null)
            .Select(x => x.OneTimePreKey!.KeyId)
            .ToArray();

        Assert.Equal(8, claimed.Length);
        Assert.Equal(8, claimed.Distinct().Count());
        Assert.Equal(4, bundles.Count(
            x => x.OneTimePreKey is null));
    }

    [Fact]
    public async Task PublishPreKeys_ConsumedKey_CannotBeRestored()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_republish", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        var signed = device.CreatePreKey(false);
        var oneTime = device.CreatePreKey(true);

        await PublishAsync(auth, device, signed, oneTime);

        var first = await ClaimAsync(auth, device);

        Assert.NotNull(first.OneTimePreKey);

        await PublishAsync(auth, device, oneTime);

        var second = await ClaimAsync(auth, device);

        Assert.Null(second.OneTimePreKey);
    }

    [Fact]
    public async Task OtherAccount_RequiresSharedConversation()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (aliceId, aliceToken) =
            await client.RegisterAndLoginAsync(
                "e2ee_alice", "Alice", "Password123!", Ct);

        var (_, bobToken) =
            await client.RegisterAndLoginAsync(
                "e2ee_bob", "Bob", "Password123!", Ct);

        using var alice = factory.CreateAuthorizedClient(aliceToken);
        using var bob = factory.CreateAuthorizedClient(bobToken);
        using var device = new TestDevice(aliceId);

        await RegisterDeviceAsync(alice, device);

        await PublishAsync(
            alice, device,
            device.CreatePreKey(false),
            device.CreatePreKey(true));

        using var denied = await bob.GetAsync(
            $"/api/e2ee/devices/{aliceId}", Ct);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            denied.StatusCode);

        using var deniedBundle = await bob.PostAsync(
            $"/api/e2ee/bundles/{aliceId}/{device.DeviceId:D}",
            null,
            Ct);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            deniedBundle.StatusCode);

        using var deniedRevoke = await bob.DeleteAsync(
            $"/api/e2ee/devices/{device.DeviceId:D}", Ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            deniedRevoke.StatusCode);

        using var conversation = await bob.PostAsJsonAsync(
            "/api/conversations/direct",
            new CreateDirectRequest("e2ee_alice"),
            Ct);

        conversation.EnsureSuccessStatusCode();

        var list = await bob.GetFromJsonAsync<
            EncryptionDeviceResponse[]>(
                $"/api/e2ee/devices/{aliceId}", Ct);

        Assert.NotNull(list);
        Assert.Single(list);

        var bundle = await ClaimAsync(bob, device);

        Assert.Equal(device.DeviceId, bundle.Device.DeviceId);
        Assert.NotNull(bundle.OneTimePreKey);
    }

    [Fact]
    public async Task RevokedDevice_CannotPublishOrReceiveNewBundles()
    {
        await using var factory =
            new UChatWebApplicationFactory();

        using var client = factory.CreateClient();

        var (accountId, token) =
            await client.RegisterAndLoginAsync(
                "e2ee_revoke", "Alice", "Password123!", Ct);

        using var auth = factory.CreateAuthorizedClient(token);
        using var device = new TestDevice(accountId);

        await RegisterDeviceAsync(auth, device);

        await PublishAsync(
            auth, device,
            device.CreatePreKey(false),
            device.CreatePreKey(true));

        using var revoked = await auth.DeleteAsync(
            $"/api/e2ee/devices/{device.DeviceId:D}", Ct);

        Assert.Equal(
            HttpStatusCode.NoContent,
            revoked.StatusCode);

        var list = await auth.GetFromJsonAsync<
            EncryptionDeviceResponse[]>(
                $"/api/e2ee/devices/{accountId}", Ct);

        Assert.NotNull(list);
        Assert.Empty(list);

        using var bundle = await auth.PostAsync(
            $"/api/e2ee/bundles/{accountId}/{device.DeviceId:D}",
            null,
            Ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            bundle.StatusCode);

        using var publish = await auth.PostAsJsonAsync(
            $"/api/e2ee/devices/{device.DeviceId:D}/prekeys",
            new PublishPreKeysRequest(
                [device.CreatePreKey(true)]),
            Ct);

        Assert.Equal(
            HttpStatusCode.NotFound,
            publish.StatusCode);

        using var register = await auth.PostAsJsonAsync(
            "/api/e2ee/devices",
            device.Registration,
            Ct);

        Assert.Equal(
            HttpStatusCode.Conflict,
            register.StatusCode);
    }
}

