using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;
using UChat.Crypto.Storage;

namespace UChat.App.Services;

[SupportedOSPlatform("windows")]
public sealed class EncryptedChatService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly EncryptionApiClient _api = new();

    private readonly TransactionalCryptoStore _store;
    private readonly TransactionalSecureStorage _storage;

    private readonly TrustedIdentityStore _trust;
    private readonly ChatSessionRegistry _sessions;

    private readonly TransactionalRatchetService _ratchet;
    private readonly TransactionalSessionEstablishment _setup;

    private readonly EncryptedDeliveryPump _pump;

    public int DeferredDeliveryCount =>
        _pump.DeferredDeliveryCount;

    public int PendingDeliveryCount =>
        _pump.PendingDeliveryCount;

    private readonly string _accountId;
    private readonly string _server;
    private readonly Guid _authSessionId;

    public EncryptedChatService()
    {
        _accountId = AuthSession.AccountId
            ?? throw new InvalidOperationException(
                "Not authenticated.");

        _authSessionId = AuthSession.SessionId
            ?? throw new InvalidOperationException(
                "Missing authentication session.");

        _server = NetworkConfig.BaseUrl;

        _store = new TransactionalCryptoStore(
            _accountId, _server);

        _storage = new TransactionalSecureStorage(_store);

        _trust = new TrustedIdentityStore(_storage);
        _sessions = new ChatSessionRegistry(_store);

        _ratchet = new TransactionalRatchetService(_store);
        _setup = new TransactionalSessionEstablishment(_store);

        _pump = new EncryptedDeliveryPump();
    }

    public EncryptedHistoryEntry[] LoadHistory(
        Guid conversationId)
    {
        EnsureSession();

        return new EncryptedMessageHistory(_store)
            .Load(conversationId);
    }

    private void EnsureSession()
    {
        if (AuthSession.AccountId != _accountId ||
            AuthSession.SessionId != _authSessionId ||
            NetworkConfig.BaseUrl != _server)
        {
            throw new InvalidOperationException(
                "Authentication session changed.");
        }
    }

    private Task<LocalEncryptionDevice> GetDeviceAsync(
        CancellationToken ct)
    {
        EnsureSession();

        return new LocalEncryptionDeviceStore(
            _storage, _accountId)
            .GetOrCreateAsync(ct);
    }

    public async Task<EncryptionDeviceResponse> InitializeAsync(
        CancellationToken ct = default)
    {
        EnsureSession();

        var device =
            await new EncryptionBootstrapService()
                .InitializeAsync(ct);

        EnsureSession();

        using var local = await GetDeviceAsync(ct);

        if (local.Address.DeviceId != device.DeviceId)
            throw new CryptographicException(
                "Bootstrap and local encryption device mismatch.");

        Console.WriteLine(
            $"Encryption device initialized: {device.DeviceId}");

        return device;
    }

    public async Task<EncryptionDeviceResponse[]> GetDevicesAsync(
        string accountId,
        CancellationToken ct = default)
    {
        EnsureSession();

        var devices =
            await _api.GetDevicesAsync(accountId, ct);

        EnsureSession();

        return devices;
    }

    public Task<IdentityTrustStatus> CheckTrustAsync(
        EncryptionDeviceResponse device,
        CancellationToken ct = default)
    {
        EnsureSession();

        return _trust.CheckAsync(
            new DeviceAddress(
                device.AccountId, device.DeviceId),
            device.IdentityPublicKey,
            ct);
    }

    // Call only after explicit user verification.
    public Task TrustDeviceAsync(
        EncryptionDeviceResponse device,
        CancellationToken ct = default)
    {
        EnsureSession();

        return _trust.TrustAsync(
            new DeviceAddress(
                device.AccountId, device.DeviceId),
            device.IdentityPublicKey,
            ct);
    }

    public Task<Guid> QueueMessageAsync(
        Guid conversationId,
        string recipientAccountId,
        Guid recipientDeviceId,
        string text,
        CancellationToken ct = default,
        EncryptedChatOperation operation =
            EncryptedChatOperation.Message,
        Guid? targetMessageId = null)
    {
        return QueueMessagesAsync(
            conversationId,
            recipientAccountId,
            new[] { recipientDeviceId },
            text,
            ct,
            operation,
            targetMessageId);
    }

    public async Task<Guid> QueueMessagesAsync(
        Guid conversationId,
        string recipientAccountId,
        IReadOnlyList<Guid> recipientDeviceIds,
        string text,
        CancellationToken ct = default,
        EncryptedChatOperation operation =
            EncryptedChatOperation.Message,
        Guid? targetMessageId = null)
    {
        await Gate.WaitAsync(ct);

        try
        {
            EnsureSession();

            using var device = await GetDeviceAsync(ct);

            if (recipientDeviceIds.Count == 0 ||
                recipientDeviceIds.Count > 10)
            {
                throw new InvalidOperationException(
                    "Invalid recipient device count.");
            }

            var revision = 0L;

            if (operation != EncryptedChatOperation.Message)
            {
                var original = System.Linq.Enumerable.FirstOrDefault(
                    LoadHistory(conversationId),
                    x => x.Content.ClientMessageId ==
                        targetMessageId);

                if (original is null ||
                    original.Content.SenderAccountId != _accountId ||
                    original.Content.SenderDeviceId !=
                        device.Address.DeviceId ||
                    original.Content.RecipientAccountId !=
                        recipientAccountId)
                {
                    throw new InvalidOperationException(
                        "Message cannot be modified.");
                }

                revision = checked(original.Revision + 1);
            }

            var targets = new List<EncryptedBatchTarget>();

            var uniqueDevices = new HashSet<Guid>();

            var addresses = new List<DeviceAddress>();

            foreach (var id in recipientDeviceIds)
            {
                addresses.Add(new DeviceAddress(
                    recipientAccountId, id));
            }

            var ownDevices = await GetDevicesAsync(
                _accountId, ct);

            foreach (var own in ownDevices)
            {
                if (own.AccountId != _accountId)
                    throw new CryptographicException(
                        "Own device account mismatch.");

                if (own.DeviceId == device.Address.DeviceId)
                    continue;

                var state = await CheckTrustAsync(own, ct);

                if (state == IdentityTrustStatus.Changed)
                    throw new CryptographicException(
                        "Own device identity changed.");

                if (state != IdentityTrustStatus.Trusted)
                    continue;

                addresses.Add(new DeviceAddress(
                    _accountId, own.DeviceId));
            }

            foreach (var targetAddress in addresses)
            {
                ct.ThrowIfCancellationRequested();
                EnsureSession();

                var recipientDeviceId = targetAddress.DeviceId;

                if (recipientDeviceId == Guid.Empty ||
                    recipientDeviceId == device.Address.DeviceId ||
                    !uniqueDevices.Add(recipientDeviceId))
                {
                    throw new InvalidOperationException(
                        "Invalid recipient device.");
                }

                var address = targetAddress;

                var trustedIdentity =
                    await _trust.RequireTrustedAsync(
                        address, ct);

                var binding = _sessions.Find(
                    conversationId,
                    device.Address.DeviceId,
                    recipientDeviceId);

                PreKeyBundleResponse? bundle = null;

                if (binding is null)
                {
                    bundle = await _api.ClaimBundleAsync(
                        address.AccountId,
                        recipientDeviceId,
                        ct);
                }
                else if (binding.PeerAccountId != address.AccountId)
                {
                    throw new CryptographicException(
                        "Session recipient mismatch.");
                }

                targets.Add(new EncryptedBatchTarget(
                    address,
                    trustedIdentity,
                    binding?.SessionId,
                    bundle));
            }

            var name = Environment.MachineName;

            if (name.Length > 128)
                name = name[..128];

            var sender = await _api.RegisterDeviceAsync(
                device.CreateRegistration(name), ct);

            EnsureSession();
            ct.ThrowIfCancellationRequested();

            var content = new EncryptedChatContent(
                conversationId,
                Guid.NewGuid(),
                _accountId,
                device.Address.DeviceId,
                recipientAccountId,
                recipientDeviceIds[0],
                text,
                Version: operation ==
                    EncryptedChatOperation.Message ? 1 : 2,
                Operation: operation,
                TargetMessageId: targetMessageId,
                Revision: revision);

            return new EncryptedBatchService(_store)
                .Queue(device, sender, content, targets);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<Guid> QueueGroupMessageAsync(
        Guid conversationId,
        string text,
        CancellationToken ct = default,
        EncryptedChatOperation operation =
            EncryptedChatOperation.Message,
        Guid? targetMessageId = null)
    {
        await Gate.WaitAsync(ct);

        try
        {
            EnsureSession();

            using var device = await GetDeviceAsync(ct);

            var conversations = new ConversationsApiClient();

            var members =
                await conversations.GetEncryptionMembersAsync(
                    conversationId, ct);

            EnsureSession();

            var accounts = new HashSet<string>();

            foreach (var member in members)
            {
                if (string.IsNullOrWhiteSpace(member.AccountId) ||
                    !accounts.Add(member.AccountId))
                {
                    throw new CryptographicException(
                        "Invalid group membership.");
                }
            }

            if (!accounts.Contains(_accountId) ||
                accounts.Count < 2 ||
                accounts.Count > 20)
            {
                throw new InvalidOperationException(
                    "Invalid group size or membership.");
            }

            var groupAddress = conversationId.ToString("D");
            var revision = 0L;

            if (operation != EncryptedChatOperation.Message)
            {
                var original = System.Linq.Enumerable.FirstOrDefault(
                    LoadHistory(conversationId),
                    x => x.Content.ClientMessageId ==
                        targetMessageId);

                if (original is null ||
                    original.Content.Version != 4 ||
                    original.Content.SenderAccountId != _accountId ||
                    original.Content.SenderDeviceId !=
                        device.Address.DeviceId)
                {
                    throw new InvalidOperationException(
                        "Group message cannot be modified.");
                }

                revision = checked(original.Revision + 1);
            }

            var addresses = new List<DeviceAddress>();
            var uniqueDevices = new HashSet<Guid>();

            foreach (var account in accounts)
            {
                var devices = await GetDevicesAsync(account, ct);

                if (account != _accountId && devices.Length == 0)
                    throw new InvalidOperationException(
                        "A group member has no encryption devices.");

                foreach (var candidate in devices)
                {
                    ct.ThrowIfCancellationRequested();

                    if (candidate.AccountId != account)
                        throw new CryptographicException(
                            "Group device account mismatch.");

                    if (candidate.DeviceId == device.Address.DeviceId)
                    {
                        if (account != _accountId)
                            throw new CryptographicException(
                                "Invalid local device address.");

                        continue;
                    }

                    var trust = await CheckTrustAsync(candidate, ct);

                    if (account == _accountId &&
                        trust == IdentityTrustStatus.Unknown)
                        continue;

                    if (trust != IdentityTrustStatus.Trusted)
                        throw new InvalidOperationException(
                            $"Verify group device: {candidate.DeviceName}");

                    if (candidate.DeviceId == Guid.Empty ||
                        !uniqueDevices.Add(candidate.DeviceId))
                        throw new CryptographicException(
                            "Duplicate or invalid group device.");

                    addresses.Add(new DeviceAddress(
                        account, candidate.DeviceId));
                }
            }

            if (addresses.Count == 0 || addresses.Count > 199)
                throw new InvalidOperationException(
                    "Invalid group device count.");

            var targets = new List<EncryptedBatchTarget>();

            foreach (var address in addresses)
            {
                ct.ThrowIfCancellationRequested();
                EnsureSession();

                var trustedIdentity =
                    await _trust.RequireTrustedAsync(address, ct);

                var binding = _sessions.Find(
                    conversationId,
                    device.Address.DeviceId,
                    address.DeviceId);

                PreKeyBundleResponse? bundle = null;

                if (binding is null)
                {
                    bundle = await _api.ClaimBundleAsync(
                        address.AccountId,
                        address.DeviceId,
                        ct);
                }
                else if (binding.PeerAccountId != address.AccountId)
                {
                    throw new CryptographicException(
                        "Group session recipient mismatch.");
                }

                targets.Add(new EncryptedBatchTarget(
                    address,
                    trustedIdentity,
                    binding?.SessionId,
                    bundle));
            }

            var name = Environment.MachineName;

            if (name.Length > 128)
                name = name[..128];

            var sender = await _api.RegisterDeviceAsync(
                device.CreateRegistration(name), ct);

            var latest =
                await conversations.GetEncryptionMembersAsync(
                    conversationId, ct);

            if (!accounts.SetEquals(
                System.Linq.Enumerable.Select(
                    latest, x => x.AccountId)))
            {
                throw new InvalidOperationException(
                    "Group membership changed. Retry sending.");
            }

            EnsureSession();
            ct.ThrowIfCancellationRequested();

            var content = new EncryptedChatContent(
                conversationId,
                Guid.NewGuid(),
                _accountId,
                device.Address.DeviceId,
                groupAddress,
                addresses[0].DeviceId,
                text,
                Version: 4,
                Operation: operation,
                TargetMessageId: targetMessageId,
                Revision: revision,
                DeliveryAccountId: addresses[0].AccountId);

            return new EncryptedBatchService(_store).Queue(
                device, sender, content, targets);
        }
        finally
        {
            Gate.Release();
        }
    }

    public Task<int> FlushAsync(
        CancellationToken ct = default)
    {
        EnsureSession();

        return _pump.FlushAsync(ct);
    }

    public async Task<EncryptedChatContent> ReceiveAsync(
        EncryptedDeliveryResponse delivery,
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        byte[]? plaintext = null;

        try
        {
            EnsureSession();

            using var device = await GetDeviceAsync(ct);

            if (delivery.RecipientDeviceId !=
                device.Address.DeviceId)
            {
                throw new CryptographicException(
                    "Wrong recipient device.");
            }

            var payload =
                EncryptedTransportCodec.Decode(
                    delivery.Payload);

            var envelope = payload.GetEnvelope();

            if (envelope.MessageId != delivery.MessageId)
                throw new CryptographicException(
                    "Message ID mismatch.");

            var sessionId = envelope.Header.SessionId;

            var binding = _sessions.Get(sessionId);

            DeviceAddress sender;

            if (payload.Initial is not null)
            {
                var handshake = payload.Initial.Handshake;

                sender = new DeviceAddress(
                    handshake.Sender.AccountId,
                    handshake.Sender.DeviceId);

                if (handshake.SessionId != sessionId)
                    throw new CryptographicException(
                        "Session ID mismatch.");
            }
            else
            {
                if (binding is null)
                    throw new CryptographicException(
                        "Unknown encryption session.");

                sender = new DeviceAddress(
                    binding.PeerAccountId,
                    binding.PeerDeviceId);
            }

            if (sender.DeviceId != delivery.SenderDeviceId)
                throw new CryptographicException(
                    "Sender device mismatch.");

            if (binding is not null &&
                (binding.ConversationId != delivery.ConversationId ||
                 binding.PeerDeviceId != sender.DeviceId ||
                 binding.PeerAccountId != sender.AccountId ||
                 binding.LocalDeviceId != device.Address.DeviceId))
            {
                throw new CryptographicException(
                    "Session binding mismatch.");
            }

            var trustedIdentity =
                await _trust.RequireTrustedAsync(sender, ct);

            EnsureSession();

            var members = await new ConversationsApiClient()
                .GetEncryptionMembersAsync(
                    delivery.ConversationId, ct);

            EnsureSession();

            var memberAccounts = new HashSet<string>(
                System.Linq.Enumerable.Select(
                    members, x => x.AccountId));

            if (!memberAccounts.Contains(_accountId) ||
                !memberAccounts.Contains(sender.AccountId))
            {
                throw new CryptographicException(
                    "Sender or recipient is not a conversation member.");
            }

            EncryptedChatContent? content = null;

            void Validate(byte[] data)
            {
                var decoded =
                    EncryptedChatContentCodec.Decode(data);

                if (decoded.ConversationId !=
                        delivery.ConversationId ||
                    decoded.SenderAccountId !=
                        sender.AccountId ||
                    decoded.SenderDeviceId !=
                        sender.DeviceId ||
                    (decoded.DeliveryAccountId ??
                         decoded.RecipientAccountId) !=
                        _accountId ||
                    decoded.RecipientDeviceId !=
                        device.Address.DeviceId)
                {
                    throw new CryptographicException(
                        "Authenticated message address mismatch.");
                }

                if (decoded.SenderAccountId ==
                    decoded.RecipientAccountId)
                {
                    throw new CryptographicException(
                        "Invalid direct message accounts.");
                }

                if (decoded.DeliveryAccountId ==
                        decoded.SenderAccountId &&
                    (decoded.Version is not (3 or 4) ||
                     sender.AccountId != _accountId))
                {
                    throw new CryptographicException(
                        "Invalid own-device synchronization.");
                }

                if (decoded.Version == 4)
                {
                    if (decoded.RecipientAccountId !=
                        delivery.ConversationId.ToString("D"))
                    {
                        throw new CryptographicException(
                            "Group address mismatch.");
                    }
                }
                else
                {
                    if (memberAccounts.Count != 2 ||
                        !memberAccounts.Contains(
                            decoded.RecipientAccountId))
                    {
                        throw new CryptographicException(
                            "Direct recipient mismatch.");
                    }
                }

                content = decoded;
            }

            plaintext = _ratchet.GetReceivedMessage(
                sessionId, delivery.MessageId);

            if (plaintext is not null)
            {
                Validate(plaintext);
            }
            else if (payload.Initial is not null)
            {
                plaintext = _setup.Accept(
                    device,
                    sender,
                    trustedIdentity,
                    payload.Initial,
                    DateTime.UtcNow,
                    delivery.ConversationId,
                    Validate);
            }
            else
            {
                plaintext = _ratchet.Decrypt(
                    sessionId,
                    envelope,
                    Validate);
            }

            return content
                ?? throw new CryptographicException(
                    "Missing decrypted content.");
        }
        finally
        {
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);

            Gate.Release();
        }
    }

    public Task<EncryptedDeliveryResponse[]> GetPendingAsync(
        long afterId = 0,
        CancellationToken ct = default)
    {
        EnsureSession();

        return _api.GetPendingAsync(
            afterId, 20, ct);
    }

    public Task AcknowledgeAsync(
        long deliveryId,
        CancellationToken ct = default)
    {
        EnsureSession();

        return _api.AcknowledgeAsync(deliveryId, ct);
    }
}









