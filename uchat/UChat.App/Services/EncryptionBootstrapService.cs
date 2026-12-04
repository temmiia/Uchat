using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using UChat.Crypto.Identity;
using UChat.Crypto.PreKeys;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.App.Services;

[SupportedOSPlatform("windows")]
public sealed class EncryptionBootstrapService
{
    private const int TargetOneTimeKeys = 50;
    private const int RefillThreshold = 20;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly EncryptionApiClient _api = new();

    public async Task<EncryptionDeviceResponse> InitializeAsync(
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        try
        {
            var accountId = AuthSession.AccountId;
            var serverId = NetworkConfig.BaseUrl;

            if (string.IsNullOrWhiteSpace(accountId))
                throw new InvalidOperationException(
                    "Not authenticated.");

            void EnsureAccountUnchanged()
            {
                ct.ThrowIfCancellationRequested();

                if (AuthSession.AccountId != accountId ||
                    NetworkConfig.BaseUrl != serverId)
                {
                    throw new InvalidOperationException(
                        "Encryption account context changed.");
                }
            }

            var storage = new TransactionalSecureStorage(new TransactionalCryptoStore(accountId, serverId));

            var deviceStore = new LocalEncryptionDeviceStore(
                storage, accountId);

            using var device =
                await deviceStore.GetOrCreateAsync(ct);

            var deviceName = Environment.MachineName;

            if (deviceName.Length > 128)
                deviceName = deviceName[..128];

            var registration =
                device.CreateRegistration(deviceName);

            EnsureAccountUnchanged();

            var registered =
                await _api.RegisterDeviceAsync(
                    registration, ct);

            EnsureAccountUnchanged();

            if (registered.AccountId != accountId ||
                registered.DeviceId != registration.DeviceId ||
                registered.IdentityPublicKey !=
                    registration.IdentityPublicKey ||
                registered.AgreementPublicKey !=
                    registration.AgreementPublicKey ||
                registered.AgreementSignature !=
                    registration.AgreementSignature ||
                registered.ProtocolVersion !=
                    registration.ProtocolVersion)
            {
                throw new CryptographicException(
                    "Server returned unexpected device keys.");
            }

            var preKeys = new LocalPreKeyStore(
                storage, device);

            var journal = new PreKeyPublicationStore(
                storage, device);

            var pending = await journal.LoadAsync(ct);

            if (pending.Length > 0)
            {
                var now = DateTime.UtcNow;

                var valid = pending
                    .Where(x => x.ExpiresAtUtc > now)
                    .ToArray();

                if (valid.Length > 0)
                {
                    EnsureAccountUnchanged();

                    await _api.PublishPreKeysAsync(
                        device.Address.DeviceId,
                        valid, ct);
                }

                EnsureAccountUnchanged();

                await journal.ClearAsync(ct);
            }

            EnsureAccountUnchanged();

            var status = await _api.GetPreKeyStatusAsync(
                device.Address.DeviceId, ct);

            if (status.SignedPreKeys < 0 ||
                status.AvailableOneTimePreKeys < 0 ||
                status.SignedPreKeys > 200 ||
                status.AvailableOneTimePreKeys > 200)
            {
                throw new CryptographicException(
                    "Invalid server PreKey status.");
            }

            var batch = new List<PublishPreKeyRequest>();

            if (status.SignedPreKeys == 0)
            {
                batch.Add(await preKeys.CreateAsync(
                    false, ct));
            }

            if (status.AvailableOneTimePreKeys <
                RefillThreshold)
            {
                var count = TargetOneTimeKeys -
                    status.AvailableOneTimePreKeys;

                batch.AddRange(
                    await preKeys.CreateBatchAsync(
                        count, true, ct));
            }

            if (batch.Count > 0)
            {
                var keys = batch.ToArray();

                await journal.SaveAsync(keys, ct);

                EnsureAccountUnchanged();

                await _api.PublishPreKeysAsync(
                    device.Address.DeviceId,
                    keys, ct);

                EnsureAccountUnchanged();

                await journal.ClearAsync(ct);
            }

            EnsureAccountUnchanged();

            await _api.BindDeviceAsync(device, ct);

            EnsureAccountUnchanged();

            return registered;
        }
        finally
        {
            Gate.Release();
        }
    }
}


