using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;

namespace UChat.App.Services;

public sealed partial class EncryptionApiClient
{
    public async Task BindDeviceAsync(
        LocalEncryptionDevice device,
        CancellationToken ct = default)
    {
        var accountId = AuthSession.AccountId;
        var sessionId = AuthSession.SessionId;
        var server = NetworkConfig.BaseUrl;

        void EnsureSession()
        {
            ct.ThrowIfCancellationRequested();

            if (AuthSession.AccountId != accountId ||
                AuthSession.SessionId != sessionId ||
                NetworkConfig.BaseUrl != server)
            {
                throw new InvalidOperationException(
                    "Authentication session changed.");
            }
        }

        EnsureSession();

        if (sessionId is null ||
            sessionId == Guid.Empty ||
            device.Address.AccountId != accountId)
        {
            throw new InvalidOperationException(
                "Invalid authentication session.");
        }

        var challenge =
            await ReadAsync<DeviceBindingChallenge>(
                HttpMethod.Post,
                $"binding/challenge/{device.Address.DeviceId:D}",
                null, ct);

        EnsureSession();

        if (challenge.AccountId != accountId ||
            challenge.SessionId != sessionId ||
            challenge.DeviceId != device.Address.DeviceId ||
            challenge.ChallengeId == Guid.Empty ||
            challenge.ExpiresAtUtc <= DateTime.UtcNow)
        {
            throw new CryptographicException(
                "Invalid device binding challenge.");
        }

        var nonce = Convert.FromBase64String(
            challenge.Nonce);

        if (nonce.Length != 32 ||
            Convert.ToBase64String(nonce) != challenge.Nonce)
        {
            throw new CryptographicException(
                "Invalid challenge nonce.");
        }

        var signature = device.Sign(
            DeviceBindingPayload.Create(challenge));

        try
        {
            EnsureSession();

            await SendAsync(
                HttpMethod.Post,
                "binding/confirm",
                new DeviceBindingRequest(
                    challenge.ChallengeId,
                    Convert.ToBase64String(signature)),
                ct);

            EnsureSession();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(signature);
        }
    }

    public Task<EncryptedDeliveryReceipt> SendDeliveryAsync(
        SendEncryptedDeliveryRequest request,
        CancellationToken ct = default) =>
        ReadAsync<EncryptedDeliveryReceipt>(
            HttpMethod.Post,
            "deliveries",
            request, ct);

    public Task<EncryptedDeliveryResponse[]> GetPendingAsync(
        long afterId = 0,
        int limit = 20,
        CancellationToken ct = default) =>
        ReadAsync<EncryptedDeliveryResponse[]>(
            HttpMethod.Get,
            $"deliveries/pending?afterId={afterId}&limit={limit}",
            null, ct);

    public Task AcknowledgeAsync(
        long deliveryId,
        CancellationToken ct = default) =>
        SendAsync(
            HttpMethod.Post,
            $"deliveries/{deliveryId}/ack",
            null, ct);
}
