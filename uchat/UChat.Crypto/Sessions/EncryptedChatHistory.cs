using System.Runtime.Versioning;
using System.Security.Cryptography;
using UChat.Crypto.Protocol;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

[SupportedOSPlatform("windows")]
public sealed class EncryptedChatHistory(
    TransactionalCryptoStore store)
{
    public EncryptedChatContent[] Load(
        Guid conversationId)
    {
        return store.Execute(tx =>
        {
            var messages =
                new Dictionary<Guid, EncryptedChatContent>();

            foreach (var key in tx.ListKeys("inbox.v1."))
            {
                var data = tx.Load(key);

                if (data is null)
                    continue;

                try
                {
                    var message =
                        EncryptedChatContentCodec.Decode(data);

                    if (message.ConversationId == conversationId)
                    {
                        messages.TryAdd(
                            message.ClientMessageId,
                            message);
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(data);
                }
            }

            return messages.Values.ToArray();
        });
    }
}
