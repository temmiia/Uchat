using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UChat.App.Services;

namespace UChat.App.ViewModels;

public partial class MainViewModel
{
    private readonly CancellationTokenSource _encryptionLifetime = new();

    private EncryptedChatService? _encryptedChat;
    private Task? _encryptionWorker;

    [ObservableProperty]
    private bool isEncryptionReady;

    [ObservableProperty]
    private string encryptionStatus = "Encryption not initialized";

    private void StartEncryption()
    {
        if (_encryptionWorker is not null)
            return;

        if (!OperatingSystem.IsWindows())
        {
            EncryptionStatus = "Encryption unavailable on this platform";
            return;
        }

        if (AuthSession.SessionId is null)
            return;

        SubscribeEncryptionNotifications();

        _encryptionWorker = RunEncryptionAsync(
            _encryptionLifetime.Token);
    }

    private async Task RunEncryptionAsync(
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var accountId = AuthSession.AccountId;
        var sessionId = AuthSession.SessionId;
        var server = NetworkConfig.BaseUrl;

        bool IsCurrent() =>
            !ct.IsCancellationRequested &&
            AuthSession.AccountId == accountId &&
            AuthSession.SessionId == sessionId &&
            NetworkConfig.BaseUrl == server;

        try
        {
            while (IsCurrent())
            {
                try
                {
                    if (_encryptedChat is null)
                    {
                        EncryptionStatus = "Initializing encryption...";

                        var service = new EncryptedChatService();

                        _localEncryptionDevice = await service.InitializeAsync(ct);

                        if (!IsCurrent())
                            break;

                        _encryptedChat = service;
                        IsEncryptionReady = true;
                        EncryptionStatus =
                        _encryptedChat.DeferredDeliveryCount > 0
                            ? $"Retrying deliveries ({_encryptedChat.PendingDeliveryCount} pending)"
                            : _encryptedChat.PendingDeliveryCount > 0
                                ? $"Sending ({_encryptedChat.PendingDeliveryCount} pending)"
                                : "Encryption ready";
                    }

                    await _encryptedChat.FlushAsync(ct);

                    if (!IsCurrent())
                        break;

                    IsEncryptionReady = true;
                    EncryptionStatus =
                        _encryptedChat.DeferredDeliveryCount > 0
                            ? $"Retrying deliveries ({_encryptedChat.PendingDeliveryCount} pending)"
                            : _encryptedChat.PendingDeliveryCount > 0
                                ? $"Sending ({_encryptedChat.PendingDeliveryCount} pending)"
                                : "Encryption ready";

                    await ReceiveEncryptedMessagesAsync(
                        _encryptedChat, ct);

                    if (SelectedConversation is { } chat)
                        RestoreEncryptedHistory(chat.ConversationId);

                    await WaitForEncryptionAsync(ct);
                }
                catch (OperationCanceledException)
                    when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception)
                {
                    if (!IsCurrent())
                        break;

                    _encryptedChat = null;
                    _localEncryptionDevice = null;
                    IsEncryptionReady = false;
                    EncryptionStatus = "Encryption unavailable - retrying";

                    await Task.Delay(
                        TimeSpan.FromSeconds(15), ct);
                }
            }
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            _encryptedChat = null;
            _localEncryptionDevice = null;
            IsEncryptionReady = false;
            EncryptionStatus = "Encryption disconnected";
        }
    }

    private async Task StopEncryptionAsync()
    {
        UnsubscribeEncryptionNotifications();

        _encryptionLifetime.Cancel();

        if (_encryptionWorker is not null)
            await _encryptionWorker;
    }
}





