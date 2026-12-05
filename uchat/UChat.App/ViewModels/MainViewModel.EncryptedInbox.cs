using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using UChat.App.Models;
using UChat.App.Services;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;

namespace UChat.App.ViewModels;

public partial class MainViewModel
{
    private async Task ReceiveEncryptedMessagesAsync(
        EncryptedChatService service,
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return;

        long cursor = 0;

        for (var page = 0; page < 10; page++)
        {
            var deliveries =
                await service.GetPendingAsync(cursor, ct);

            if (deliveries.Length == 0)
                break;

            foreach (var delivery in deliveries.OrderBy(x => x.Id))
            {
                ct.ThrowIfCancellationRequested();

                cursor = delivery.Id;

                try
                {
                    var content =
                        await service.ReceiveAsync(delivery, ct);

                    ct.ThrowIfCancellationRequested();

                    // The decrypted message is already persisted.
                    await service.AcknowledgeAsync(
                        delivery.Id, ct);

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested)
                            return;

                        if (SelectedConversation?.ConversationId ==
                            content.ConversationId)
                        {
                            RestoreEncryptedHistory(
                                content.ConversationId);
                        }
                    });
                }
                catch (OperationCanceledException)
                    when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Leave unprocessed messages on the server.
                    // Retry after verification or network recovery.
                    EncryptionStatus =
                        $"Inbox error: {ex.Message}";

                    Console.WriteLine(ex.ToString());
                }
            }

            if (deliveries.Length < 20)
                break;
        }
    }

    private void RestoreEncryptedHistory(Guid conversationId)
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (SelectedConversation?.ConversationId != conversationId ||
            _encryptedChat is null)
            return;

        var history = _encryptedChat.LoadHistory(conversationId);

        var activeIds = history
            .Select(x => x.Content.ClientMessageId)
            .ToHashSet();

        foreach (var removed in Messages
            .Where(x =>
                x.IsEncrypted &&
                x.ConversationId == conversationId &&
                !activeIds.Contains(x.MessageId))
            .ToArray())
        {
            Messages.Remove(removed);

            if (EditingMessage?.MessageId == removed.MessageId)
                CancelEdit();
        }

        foreach (var entry in history)
        {
            var content = entry.Content;

            if ((content.Version == 4) !=
                SelectedConversation.IsGroup)
                continue;

            var existing = Messages.FirstOrDefault(x =>
                x.MessageId == content.ClientMessageId &&
                x.IsEncrypted &&
                x.ConversationId == conversationId);

            if (existing is not null &&
                existing.Content == content.Text &&
                existing.EditedAtUtc == entry.EditedAtUtc)
            {
                continue;
            }

            var message = new ChatMessage
            {
                MessageId = content.ClientMessageId,
                ClientMessageId =
                    content.ClientMessageId.ToString("D"),
                ConversationId = content.ConversationId,
                SenderAccountId = content.SenderAccountId,
                Content = content.Text,
                CreatedAtUtc = entry.CreatedAtUtc,
                EditedAtUtc = entry.EditedAtUtc,
                IsEncrypted = true
            };

            if (existing is null)
            {
                AddMessage(message);
            }
            else
            {
                Messages[Messages.IndexOf(existing)] =
                    Prepare(message);
            }
        }
        var ordered = Messages
            .OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.MessageId)
            .ToArray();

        for (var i = 0; i < ordered.Length; i++)
        {
            var index = Messages.IndexOf(ordered[i]);

            if (index >= 0 && index != i)
                Messages.Move(index, i);
        }

        // New incoming messages are visible now: report them as read
        RequestMarkRead();
    }
}
