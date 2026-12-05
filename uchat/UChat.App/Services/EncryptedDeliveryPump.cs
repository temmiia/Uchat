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

    private readonly EncryptedDeliveryRetry _retry = new();

    public int DeferredDeliveryCount { get; private set; }

    public int PendingDeliveryCount { get; private set; }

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

            PendingDeliveryCount = pending.Length;
            DeferredDeliveryCount = 0;

            var sent = 0;

            var blockedSessions =
                new System.Collections.Generic.HashSet<Guid>();

            var deliveries = pending;

            foreach (var delivery in deliveries)
            {
                if (!_retry.CanAttempt(
                        delivery.SessionId,
                        DateTimeOffset.UtcNow))
                {
                    DeferredDeliveryCount++;
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                EnsureSession();

                if (blockedSessions.Contains(delivery.SessionId))
                    continue;

                try
                {
                    var receipt = await _api.SendDeliveryAsync(
                        new SendEncryptedDeliveryRequest(
                            delivery.MessageId,
                            delivery.ConversationId,
                            delivery.RecipientDeviceId,
                            delivery.Payload,
                            delivery.ClientMessageId),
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
                    PendingDeliveryCount--;
                    _retry.RegisterSuccess(delivery.SessionId);
                }
                catch (OperationCanceledException)
                    when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    EnsureSession();

                    blockedSessions.Add(delivery.SessionId);

                    DeferredDeliveryCount++;

                    _retry.RegisterFailure(
                        delivery.SessionId,
                        DateTimeOffset.UtcNow);

                    Console.WriteLine(
                        $"Delivery deferred: " +
                        $"{delivery.RecipientDeviceId} | " +
                        $"{ex.Message}");
                }
            }

            return sent;
        }
        finally
        {
            Gate.Release();
        }
    }
}




