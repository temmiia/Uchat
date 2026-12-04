namespace UChat.Crypto.Abstractions;

public interface IIdentityKeyGenerator
{
    string AlgorithmId { get; }

    byte[] GenerateIdentity();

    byte[] ExportPublicKey(
        ReadOnlySpan<byte> identity);

    void ValidateIdentity(
        ReadOnlySpan<byte> identity);
}
