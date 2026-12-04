using System.Threading;
using System.Threading.Tasks;

namespace UChat.App.ViewModels;

public partial class MainViewModel
{
    private readonly SemaphoreSlim _encryptionWake = new(0, 1);

    private void WakeEncryption()
    {
        if (_encryptionLifetime.IsCancellationRequested)
            return;

        try
        {
            _encryptionWake.Release();
        }
        catch (SemaphoreFullException)
        {
            // A wake-up is already pending.
        }
    }

    private async Task WaitForEncryptionAsync(
        CancellationToken ct)
    {
        await _encryptionWake.WaitAsync(
            System.TimeSpan.FromSeconds(3), ct);
    }

    private void SubscribeEncryptionNotifications()
    {
        _signalR.EncryptedDeliveryAvailable += WakeEncryption;
        _signalR.Reconnected += WakeEncryption;
    }

    private void UnsubscribeEncryptionNotifications()
    {
        _signalR.EncryptedDeliveryAvailable -= WakeEncryption;
        _signalR.Reconnected -= WakeEncryption;
    }
}
