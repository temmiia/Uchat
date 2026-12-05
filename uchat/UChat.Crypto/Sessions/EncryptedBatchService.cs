using System.Runtime.Versioning;
using System.Security.Cryptography;
using UChat.Crypto.Identity;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

public sealed record EncryptedBatchTarget(
    DeviceAddress Address,
    string TrustedIdentity,
    Guid? SessionId,
    PreKeyBundleResponse? Bundle);

[SupportedOSPlatform("windows")]
public sealed class EncryptedBatchService(
    TransactionalCryptoStore store)
{
    public Guid Queue(
        LocalEncryptionDevice sender,
        EncryptionDeviceResponse senderDevice,
        EncryptedChatContent content,
        IReadOnlyList<EncryptedBatchTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        if (targets.Count == 0 || targets.Count > (content.Version == 4 ? 199 : 19))
            throw new ArgumentException(
                "Invalid device count.");

        if (targets.Select(x => x.Address.DeviceId)
            .Distinct().Count() != targets.Count)
        {
            throw new CryptographicException(
                "Duplicate recipient device.");
        }

        if (content.SenderAccountId != sender.Address.AccountId ||
            content.SenderDeviceId != sender.Address.DeviceId)
        {
            throw new CryptographicException(
                "Invalid batch sender.");
        }

        foreach (var target in targets)
        {
            if ((content.Version != 4 && target.Address.AccountId !=
                    content.RecipientAccountId &&
                 target.Address.AccountId !=
                    content.SenderAccountId) ||
                target.Address.DeviceId == sender.Address.DeviceId ||
                target.SessionId.HasValue ==
                    (target.Bundle is not null))
            {
                throw new CryptographicException(
                    "Invalid batch target.");
            }
        }

        return store.Execute(tx =>
        {
            foreach (var target in targets)
            {
                var addressedContent = content with
                {
                    RecipientDeviceId = target.Address.DeviceId,
                    Version = content.Version == 4 ? 4 : content.Version == 3 ||
                        target.Address.AccountId ==
                            content.SenderAccountId
                            ? 3 : content.Version,
                    DeliveryAccountId = content.Version is 3 or 4 ||
                        target.Address.AccountId ==
                            content.SenderAccountId
                            ? target.Address.AccountId : null
                };

                var plaintext =
                    EncryptedChatContentCodec.Encode(
                        addressedContent);

                try
                {
                    if (target.SessionId is Guid sessionId)
                    {
                        var binding =
                            ChatSessionRegistry.Read(
                                tx, sessionId);

                        if (binding is null ||
                            binding.ConversationId !=
                                content.ConversationId ||
                            binding.LocalDeviceId !=
                                sender.Address.DeviceId ||
                            binding.PeerDeviceId !=
                                target.Address.DeviceId ||
                            binding.PeerAccountId !=
                                target.Address.AccountId)
                        {
                            throw new CryptographicException(
                                "Invalid batch session binding.");
                        }

                        TransactionalRatchetService
                            .EncryptInTransaction(
                                tx,
                                sessionId,
                                plaintext,
                                content.ConversationId,
                                target.Address.DeviceId,
                                content.ClientMessageId);
                    }
                    else
                    {
                        TransactionalSessionEstablishment
                            .InitiateInTransaction(
                                tx,
                                sender,
                                senderDevice,
                                target.Address,
                                target.Bundle!,
                                target.TrustedIdentity,
                                plaintext,
                                content.ConversationId,
                                content.ClientMessageId);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(
                        plaintext);
                }
            }

            return content.ClientMessageId;
        });
    }
}


