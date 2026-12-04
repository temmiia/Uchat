using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;
using UChat.Crypto.Storage;

namespace UChat.App.Services;

[SupportedOSPlatform("windows")]
public sealed class EncryptedDeliveryPump
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly EncryptionApiClient _api = new();
    private readonly EncryptedOutbox _outbox;

    private readonly string _accountId;
    private readonly string _server;
    private readonly Guid _sessionId;

    public EncryptedDeliveryPump()
    {
        _accountId = AuthSession.AccountId
            ?? throw new InvalidOperationException(
                "Not authenticated.");

        _sessionId = AuthSession.SessionId
            ?? throw new InvalidOperationException(
                "Missing authentication session.");

        _server = NetworkConfig.BaseUrl;

        _outbox = new EncryptedOutbox(
            new TransactionalCryptoStore(
                _accountId, _server));
    }

    private void EnsureSession()
    {
        if (AuthSession.AccountId != _accountId ||
            AuthSession.SessionId != _sessionId ||
            NetworkConfig.BaseUrl != _server)
        {
            throw new InvalidOperationException(
                "Authentication session changed.");
        }
    }

    public async Task<int> FlushAsync(
        CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);

        try
        {
            EnsureSession();

            var pending = _outbox.GetPending();

            // Send initial handshakes before ordinary messages.
            Array.Sort(pending, (a, b) =>
                b.IsInitial.CompareTo(a.IsInitial));

            var sent = 0;

            foreach (var delivery in pending)
            {
                ct.ThrowIfCancellationRequested();

                EnsureSession();

                var receipt = await _api.SendDeliveryAsync(
                    new SendEncryptedDeliveryRequest(
                        delivery.MessageId,
                        delivery.ConversationId,
                        delivery.RecipientDeviceId,
                        delivery.Payload),
                    ct);

                EnsureSession();

                if (receipt.Id <= 0 ||
                    receipt.MessageId != delivery.MessageId)
                {
                    throw new InvalidOperationException(
                        "Invalid delivery receipt.");
                }

                _outbox.Acknowledge(delivery);

                sent++;
            }

            return sent;
        }
        finally
        {
            Gate.Release();
        }
    }
}
