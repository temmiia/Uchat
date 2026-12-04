using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using UChat.Crypto.Abstractions;

namespace UChat.Crypto.Identity;

public sealed class Ed25519IdentityKeyGenerator
    : IIdentityKeyGenerator
{
    public const int PrivateKeySize = 32;
    public const int PublicKeySize = 32;
    public const int SignatureSize = 64;

    public string AlgorithmId => "Ed25519-v1";

    public byte[] GenerateIdentity()
    {
        return RandomNumberGenerator.GetBytes(
            PrivateKeySize);
    }

    public void ValidateIdentity(
        ReadOnlySpan<byte> identity)
    {
        if (identity.Length != PrivateKeySize)
        {
            throw new CryptographicException(
                "Invalid Ed25519 private key length.");
        }
    }

    public byte[] ExportPublicKey(
        ReadOnlySpan<byte> identity)
    {
        ValidateIdentity(identity);

        var seed = identity.ToArray();

        try
        {
            var privateKey =
                new Ed25519PrivateKeyParameters(seed, 0);

            return privateKey
                .GeneratePublicKey()
                .GetEncoded();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    public byte[] Sign(
        ReadOnlySpan<byte> identity,
        ReadOnlySpan<byte> message)
    {
        ValidateIdentity(identity);

        var seed = identity.ToArray();
        var data = message.ToArray();

        try
        {
            var privateKey =
                new Ed25519PrivateKeyParameters(seed, 0);

            var signer = new Ed25519Signer();

            signer.Init(true, privateKey);

            signer.BlockUpdate(data, 0, data.Length);

            return signer.GenerateSignature();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public bool Verify(
        ReadOnlySpan<byte> publicKey,
        ReadOnlySpan<byte> message,
        ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != PublicKeySize ||
            signature.Length != SignatureSize)
        {
            return false;
        }

        try
        {
            var key = new Ed25519PublicKeyParameters(
                publicKey.ToArray(), 0);

            var verifier = new Ed25519Signer();

            verifier.Init(false, key);

            var data = message.ToArray();

            verifier.BlockUpdate(data, 0, data.Length);

            return verifier.VerifySignature(
                signature.ToArray());
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
