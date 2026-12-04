using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UChat.Crypto.Storage;

namespace UChat.Crypto.Sessions;

public sealed record ChatSessionBinding(
    Guid ConversationId,
    Guid SessionId,
    string PeerAccountId,
    Guid PeerDeviceId,
    Guid LocalDeviceId);

[SupportedOSPlatform("windows")]
public sealed class ChatSessionRegistry(
    TransactionalCryptoStore store)
{
    private static string Key(Guid sessionId) =>
        $"chat-session.v1.{sessionId:N}";

    public ChatSessionBinding? Get(Guid sessionId)
    {
        return store.Execute(tx =>
            Read(tx, sessionId));
    }

    public ChatSessionBinding? Find(
        Guid conversationId,
        Guid localDeviceId,
        Guid peerDeviceId)
    {
        return store.Execute(tx =>
        {
            foreach (var key in tx.ListKeys("chat-session.v1."))
            {
                var data = tx.Load(key);

                if (data is null)
                    continue;

                try
                {
                    var binding =
                        JsonSerializer.Deserialize<ChatSessionBinding>(
                            data);

                    if (binding is not null &&
                        binding.ConversationId == conversationId &&
                        binding.LocalDeviceId == localDeviceId &&
                        binding.PeerDeviceId == peerDeviceId)
                    {
                        return binding;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(data);
                }
            }

            return null;
        });
    }

    internal static ChatSessionBinding? Read(
        TransactionalCryptoStore.CryptoTransaction tx,
        Guid sessionId)
    {
        var data = tx.Load(Key(sessionId));

        if (data is null)
            return null;

        try
        {
            return JsonSerializer.Deserialize<ChatSessionBinding>(
                data)
                ?? throw new CryptographicException(
                    "Invalid session binding.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    internal static void Insert(
        TransactionalCryptoStore.CryptoTransaction tx,
        ChatSessionBinding binding)
    {
        if (binding.SessionId == Guid.Empty ||
            binding.ConversationId == Guid.Empty ||
            binding.LocalDeviceId == Guid.Empty ||
            binding.PeerDeviceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(binding.PeerAccountId))
        {
            throw new CryptographicException(
                "Invalid session binding.");
        }

        tx.Insert(
            Key(binding.SessionId),
            JsonSerializer.SerializeToUtf8Bytes(binding));
    }
}
