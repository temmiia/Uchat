using System.Security.Cryptography;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;

namespace UChat.Crypto.PreKeys;

public static class PreKeyBundleValidator
{
    public static void Validate(
        PreKeyBundleResponse bundle,
        DeviceAddress expectedAddress,
        DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        var device = bundle.Device;

        if (device.AccountId != expectedAddress.AccountId ||
            device.DeviceId != expectedAddress.DeviceId ||
            device.ProtocolVersion !=
                KeySignaturePayload.ProtocolVersion)
        {
            throw new CryptographicException(
                "Unexpected device identity.");
        }

        var generator = new Ed25519IdentityKeyGenerator();

        var identity = Decode(device.IdentityPublicKey, 32);
        var agreement = Decode(device.AgreementPublicKey, 32);

        var payload = KeySignaturePayload.ForDeviceAgreement(
            device.AccountId,
            device.DeviceId,
            identity,
            agreement);

        if (!generator.Verify(
                identity,
                payload,
                Decode(device.AgreementSignature, 64)))
        {
            throw new CryptographicException(
                "Invalid device signature.");
        }

        ValidatePreKey(
            bundle.SignedPreKey,
            expectedAddress,
            identity,
            false,
            utcNow);

        if (bundle.OneTimePreKey is not null)
        {
            ValidatePreKey(
                bundle.OneTimePreKey,
                expectedAddress,
                identity,
                true,
                utcNow);

            if (bundle.OneTimePreKey.KeyId ==
                    bundle.SignedPreKey.KeyId ||
                bundle.OneTimePreKey.PublicKey ==
                    bundle.SignedPreKey.PublicKey)
            {
                throw new CryptographicException(
                    "Duplicate PreKey material.");
            }
        }

        if (bundle.SignedPreKey.PublicKey ==
                device.AgreementPublicKey ||
            bundle.OneTimePreKey?.PublicKey ==
                device.AgreementPublicKey)
        {
            throw new CryptographicException(
                "Agreement key reused as PreKey.");
        }
    }

    private static void ValidatePreKey(
        PreKeyResponse key,
        DeviceAddress address,
        byte[] identity,
        bool expectedOneTime,
        DateTime utcNow)
    {
        if (key.KeyId == Guid.Empty ||
            key.IsOneTime != expectedOneTime ||
            key.ExpiresAtUtc.Kind != DateTimeKind.Utc ||
            key.ExpiresAtUtc <= utcNow)
        {
            throw new CryptographicException(
                "Invalid or expired PreKey.");
        }

        var publicKey = Decode(key.PublicKey, 32);

        var payload = KeySignaturePayload.ForPreKey(
            address.AccountId,
            address.DeviceId,
            key.KeyId,
            publicKey,
            key.IsOneTime,
            key.ExpiresAtUtc);

        var generator = new Ed25519IdentityKeyGenerator();

        if (!generator.Verify(
                identity,
                payload,
                Decode(key.Signature, 64)))
        {
            throw new CryptographicException(
                "Invalid PreKey signature.");
        }
    }

    private static byte[] Decode(
        string value,
        int expectedLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new CryptographicException(
                "Missing public key material.");

        if (value.Length !=
                ((expectedLength + 2) / 3) * 4)
        {
            throw new CryptographicException(
                "Invalid key material length.");
        }

        var bytes = new byte[expectedLength];

        if (!Convert.TryFromBase64String(
                value, bytes, out var written) ||
            written != expectedLength ||
            Convert.ToBase64String(bytes) != value)
        {
            throw new CryptographicException(
                "Invalid public key encoding.");
        }

        return bytes;
    }
}
