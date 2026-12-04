namespace UChat.Crypto.Abstractions;

public interface ISecureStorage
{
    Task SaveAsync(
        string key,
        byte[] value,
        CancellationToken cancellationToken = default);

    Task<byte[]?> LoadAsync(
        string key,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(
        string key,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string key,
        CancellationToken cancellationToken = default);
}
