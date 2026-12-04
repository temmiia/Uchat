using System.Security.Cryptography;
using UChat.Crypto.Abstractions;
using UChat.Crypto.Primitives;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.Identity;

public sealed class LocalEncryptionDevice : IDisposable
{
    private readonly byte[] _identity;
    private readonly byte[] _agreement;
    private readonly Ed25519IdentityKeyGenerator _generator = new();

    private bool _disposed;

    public DeviceAddress Address { get; }

    internal LocalEncryptionDevice(
        DeviceAddress address,
        byte[] identity,
        byte[] agreement)
    {
        Address = address;
        _identity = identity;
        _agreement = agreement;
    }

    public RegisterEncryptionDeviceRequest CreateRegistration(
        string deviceName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var identityPublic =
            _generator.ExportPublicKey(_identity);

        var agreementPublic =
            X25519KeyAgreement.GetPublicKey(_agreement);

        var payload =
            KeySignaturePayload.ForDeviceAgreement(
                Address.AccountId,
                Address.DeviceId,
                identityPublic,
                agreementPublic);

        return new RegisterEncryptionDeviceRequest(
            Address.DeviceId,
            deviceName,
            Convert.ToBase64String(identityPublic),
            Convert.ToBase64String(agreementPublic),
            Convert.ToBase64String(
                _generator.Sign(_identity, payload)));
    }

    public byte[] Sign(ReadOnlySpan<byte> payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _generator.Sign(_identity, payload);
    }

    public byte[] DeriveSharedSecret(
        ReadOnlySpan<byte> remotePublicKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return X25519KeyAgreement.DeriveSharedSecret(
            _agreement, remotePublicKey);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        CryptographicOperations.ZeroMemory(_identity);
        CryptographicOperations.ZeroMemory(_agreement);
    }
}

