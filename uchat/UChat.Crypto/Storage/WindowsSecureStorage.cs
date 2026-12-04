using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Storage;

[SupportedOSPlatform("windows")]
public sealed class WindowsSecureStorage : ISecureStorage
{
    private readonly string _rootDirectory;
    private readonly byte[] _scope;

    public WindowsSecureStorage(
        string accountId,
        string serverId,
        string? rootDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Windows DPAPI is required.");
        }

        _scope = SHA256.HashData(
            Encoding.UTF8.GetBytes(
                $"UChat.Crypto.Storage.v1:{serverId.Length}:{serverId}:{accountId}"));

        _rootDirectory = Path.Combine(
            rootDirectory ?? Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "UChat",
                "Crypto",
                "v1"),
            Convert.ToHexString(_scope));

        Directory.CreateDirectory(_rootDirectory);
    }

    public async Task SaveAsync(
        string key,
        byte[] value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);

        cancellationToken.ThrowIfCancellationRequested();

        var path = GetPath(key);
        var entropy = GetEntropy(key);

        var encrypted = ProtectedData.Protect(
            value,
            entropy,
            DataProtectionScope.CurrentUser);

        var temporaryPath =
            $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous |
                FileOptions.WriteThrough))
            {
                await stream.WriteAsync(
                    encrypted,
                    cancellationToken);

                await stream.FlushAsync(cancellationToken);

                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();

            File.Move(
                temporaryPath,
                path,
                overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);

            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async Task<byte[]?> LoadAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(key);

        cancellationToken.ThrowIfCancellationRequested();

        byte[] encrypted;

        try
        {
            encrypted = await File.ReadAllBytesAsync(
                path,
                cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            return ProtectedData.Unprotect(
                encrypted,
                GetEntropy(key),
                DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encrypted);
        }
    }

    public Task<bool> ExistsAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(
            File.Exists(GetPath(key)));
    }

    public Task DeleteAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        File.Delete(GetPath(key));

        return Task.CompletedTask;
    }

    private string GetPath(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(key));

        return Path.Combine(
            _rootDirectory,
            $"{Convert.ToHexString(hash)}.bin");
    }

    private byte[] GetEntropy(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var keyBytes = Encoding.UTF8.GetBytes(key);

        var combined = new byte[
            _scope.Length + keyBytes.Length];

        _scope.CopyTo(combined, 0);

        keyBytes.CopyTo(combined, _scope.Length);

        return SHA256.HashData(combined);
    }
}
