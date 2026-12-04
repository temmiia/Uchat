using UChat.Crypto.Protocol;

namespace UChat.Crypto.Sessions;

public static class EncryptedHistoryProjection
{
    public static EncryptedHistoryEntry[] Apply(
        IEnumerable<EncryptedHistoryEntry> history)
    {
        var entries = history.ToArray();

        var mutations = entries
            .Where(x =>
                x.Content.Operation !=
                    EncryptedChatOperation.Message &&
                x.Content.TargetMessageId.HasValue)
            .ToLookup(x => x.Content.TargetMessageId!.Value);

        var result = new List<EncryptedHistoryEntry>();

        foreach (var original in entries.Where(x =>
            x.Content.Operation == EncryptedChatOperation.Message))
        {
            var content = original.Content;

            var authorized = mutations[content.ClientMessageId]
                .Where(x =>
                    (x.Content.Version == 4) ==
                        (content.Version == 4) &&
                    x.Content.ConversationId ==
                        content.ConversationId &&
                    x.Content.SenderAccountId ==
                        content.SenderAccountId &&
                    x.Content.SenderDeviceId ==
                        content.SenderDeviceId &&
                    x.Content.RecipientAccountId ==
                        content.RecipientAccountId)
                .ToArray();

            if (authorized.Any(x =>
                x.Content.Operation ==
                    EncryptedChatOperation.Delete))
            {
                continue;
            }

            var latest = authorized
                .Where(x =>
                    x.Content.Operation ==
                        EncryptedChatOperation.Edit)
                .OrderByDescending(x => x.Content.Revision)
                .ThenByDescending(x => x.Content.ClientMessageId)
                .FirstOrDefault();

            if (latest is null)
            {
                result.Add(original);
                continue;
            }

            result.Add(original with
            {
                Content = content with
                {
                    Text = latest.Content.Text
                },
                EditedAtUtc = latest.CreatedAtUtc,
                Revision = latest.Content.Revision
            });
        }

        return result
            .OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Content.ClientMessageId)
            .ToArray();
    }
}

