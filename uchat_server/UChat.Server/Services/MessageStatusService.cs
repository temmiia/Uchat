using Microsoft.EntityFrameworkCore;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;

namespace UChat.Server.Services;

public sealed record PinnedMessageResponse(
    Guid PinId,
    Guid ConversationId,
    Guid MessageId,
    string PinnedByAccountId,
    string? PinnedByUsername,
    string? PinnedByDisplayName,
    DateTime PinnedAtUtc,
    string? Content = null,
    string? SenderAccountId = null,
    string? SenderDisplayName = null,
    DateTime? MessageCreatedAtUtc = null);

public sealed record MessageStatusSummaryResponse(
    Guid MessageId,
    string Status,
    DateTime? DeliveredAtUtc,
    DateTime? ReadAtUtc);

public sealed record ConversationUnreadResponse(
    Guid ConversationId,
    int UnreadCount,
    DateTime? LastReadAtUtc,
    Guid? LastReadMessageId);

public sealed record UnreadSummaryResponse(
    int TotalUnreadCount,
    IReadOnlyList<ConversationUnreadResponse> Conversations);

public sealed record MarkReadResult(
    Guid ConversationId,
    string ReaderAccountId,
    Guid? LastReadMessageId,
    DateTime LastReadAtUtc,
    IReadOnlyList<Guid> MarkedMessageIds);

public sealed record MarkDeliveredResult(
    Guid ConversationId,
    string RecipientAccountId,
    DateTime DeliveredAtUtc,
    IReadOnlyList<Guid> MarkedMessageIds);

public sealed class MessageStatusService
{
    private readonly AppDbContext _db;
    private readonly ChatEventPublisher _events;

    public MessageStatusService(AppDbContext db, ChatEventPublisher events)
    {
        _db = db;
        _events = events;
    }

    public async Task<MarkDeliveredResult> MarkMessagesDeliveredAsync(
        Guid conversationId,
        string recipientAccountId,
        IReadOnlyCollection<Guid>? messageIds = null,
        DateTime? upToUtc = null,
        CancellationToken ct = default)
    {
        var member = await _db.Members
            .FirstOrDefaultAsync(m =>
                m.ConversationId == conversationId &&
                m.AccountId == recipientAccountId, ct)
            ?? throw new UnauthorizedAccessException("Access denied to this conversation.");

        var now = DateTime.UtcNow;
        var cutoff = upToUtc ?? now;

        if (!member.LastDeliveredAtUtc.HasValue || cutoff > member.LastDeliveredAtUtc.Value)
        {
            member.LastDeliveredAtUtc = cutoff;
        }

        var messagesQuery = _db.Messages
            .Where(m =>
                m.ConversationId == conversationId &&
                !m.IsDeleted &&
                m.SenderAccountId != recipientAccountId);

        if (messageIds is { Count: > 0 })
        {
            var idSet = messageIds.Where(id => id != Guid.Empty).ToArray();
            messagesQuery = messagesQuery.Where(m => idSet.Contains(m.MessageId));
        }
        else
        {
            messagesQuery = messagesQuery.Where(m => m.CreatedAtUtc <= cutoff && m.DeliveredAtUtc == null);
        }

        var plaintextMessages = await messagesQuery.ToListAsync(ct);

        var targetIds = plaintextMessages
            .Select(m => m.MessageId)
            .ToHashSet();

        if (messageIds is { Count: > 0 })
        {
            var requestedIds = messageIds.Where(id => id != Guid.Empty).ToArray();
            var encryptedIds = await _db.EncryptedDeliveries
                .AsNoTracking()
                .Where(d =>
                    d.ConversationId == conversationId &&
                    (requestedIds.Contains(d.MessageId) ||
                     (d.ClientMessageId != null && requestedIds.Contains(d.ClientMessageId.Value))))
                .Select(d => d.ClientMessageId ?? d.MessageId)
                .Distinct()
                .ToListAsync(ct);

            foreach (var eid in encryptedIds)
            {
                targetIds.Add(eid);
            }
        }

        var existingReceipts = await _db.MessageReceipts
            .Where(r =>
                r.ConversationId == conversationId &&
                r.AccountId == recipientAccountId &&
                targetIds.Contains(r.MessageId))
            .ToDictionaryAsync(r => r.MessageId, ct);

        var newlyDelivered = new List<(Guid MessageId, string? SenderAccountId)>();

        foreach (var msg in plaintextMessages)
        {
            if (!msg.DeliveredAtUtc.HasValue)
            {
                msg.DeliveredAtUtc = now;
                newlyDelivered.Add((msg.MessageId, msg.SenderAccountId));
            }
        }

        foreach (var msgId in targetIds)
        {
            if (existingReceipts.TryGetValue(msgId, out var receipt))
            {
                if (!receipt.DeliveredAtUtc.HasValue)
                {
                    receipt.DeliveredAtUtc = now;
                    if (!newlyDelivered.Any(x => x.MessageId == msgId))
                    {
                        newlyDelivered.Add((msgId, null));
                    }
                }
            }
            else
            {
                _db.MessageReceipts.Add(new MessageReceipt(
                    conversationId,
                    msgId,
                    recipientAccountId,
                    deliveredAtUtc: now));

                if (!newlyDelivered.Any(x => x.MessageId == msgId))
                {
                    newlyDelivered.Add((msgId, null));
                }
            }
        }

        await _db.SaveChangesAsync(ct);

        var memberIds = await GetConversationMemberIdsAsync(conversationId, ct);
        foreach (var (msgId, _) in newlyDelivered)
        {
            await _events.PublishMessageStatusChangedAsync(
                conversationId,
                msgId,
                MessageDeliveryStatus.Delivered.ToString(),
                now,
                recipientAccountId,
                memberIds.Where(id => id != recipientAccountId).ToList(),
                ct);
        }

        return new MarkDeliveredResult(
            conversationId,
            recipientAccountId,
            now,
            newlyDelivered.Select(x => x.MessageId).Distinct().ToList());
    }

    public async Task MarkEncryptedDeliveryAcknowledgedAsync(
        EncryptedDelivery delivery,
        string recipientAccountId,
        string senderAccountId,
        CancellationToken ct = default)
    {
        var ackTime = delivery.AcknowledgedAtUtc ?? DateTime.UtcNow;

        var existing = await _db.MessageReceipts
            .FirstOrDefaultAsync(r =>
                r.ConversationId == delivery.ConversationId &&
                r.MessageId == (delivery.ClientMessageId ?? delivery.MessageId) &&
                r.AccountId == recipientAccountId, ct);

        var shouldNotify = false;
        if (existing is null)
        {
            _db.MessageReceipts.Add(new MessageReceipt(
                delivery.ConversationId,
                delivery.ClientMessageId ?? delivery.MessageId,
                recipientAccountId,
                deliveredAtUtc: ackTime));
            shouldNotify = true;
        }
        else if (!existing.DeliveredAtUtc.HasValue)
        {
            existing.DeliveredAtUtc = ackTime;
            shouldNotify = true;
        }

        var member = await _db.Members
            .FirstOrDefaultAsync(m =>
                m.ConversationId == delivery.ConversationId &&
                m.AccountId == recipientAccountId, ct);

        if (member is not null &&
            (!member.LastDeliveredAtUtc.HasValue || ackTime > member.LastDeliveredAtUtc.Value))
        {
            member.LastDeliveredAtUtc = ackTime;
        }

        await _db.SaveChangesAsync(ct);

        if (shouldNotify)
        {
            await _events.PublishMessageStatusChangedAsync(
                delivery.ConversationId,
                delivery.ClientMessageId ?? delivery.MessageId,
                MessageDeliveryStatus.Delivered.ToString(),
                ackTime,
                recipientAccountId,
                new[] { senderAccountId },
                ct);
        }
    }

    public async Task<MarkReadResult> MarkConversationAsReadAsync(
        Guid conversationId,
        string readerAccountId,
        Guid? upToMessageId = null,
        DateTime? upToUtc = null,
        CancellationToken ct = default)
    {
        var member = await _db.Members
            .FirstOrDefaultAsync(m =>
                m.ConversationId == conversationId &&
                m.AccountId == readerAccountId, ct)
            ?? throw new UnauthorizedAccessException("Access denied to this conversation.");

        var now = DateTime.UtcNow;
        DateTime cutoffUtc;
        Guid? resolvedLastReadMessageId = upToMessageId;

        if (upToMessageId.HasValue)
        {
            if (upToMessageId.Value == Guid.Empty)
            {
                throw new ArgumentException("Invalid message ID.", nameof(upToMessageId));
            }

            var msgTime = await _db.Messages
                .AsNoTracking()
                .Where(m =>
                    m.ConversationId == conversationId &&
                    m.MessageId == upToMessageId.Value &&
                    !m.IsDeleted)
                .Select(m => (DateTime?)m.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);

            if (!msgTime.HasValue)
            {
                msgTime = await _db.EncryptedDeliveries
                    .AsNoTracking()
                    .Where(d =>
                        d.ConversationId == conversationId &&
                        (d.MessageId == upToMessageId.Value ||
                         d.ClientMessageId == upToMessageId.Value))
                    .OrderBy(d => d.CreatedAtUtc)
                    .Select(d => (DateTime?)d.CreatedAtUtc)
                    .FirstOrDefaultAsync(ct);
            }

            if (!msgTime.HasValue)
            {
                throw new KeyNotFoundException("Target message was not found in this conversation.");
            }

            cutoffUtc = msgTime.Value;
        }
        else
        {
            cutoffUtc = upToUtc ?? now;

            var latestPlaintext = await _db.Messages
                .AsNoTracking()
                .Where(m =>
                    m.ConversationId == conversationId &&
                    !m.IsDeleted &&
                    m.CreatedAtUtc <= cutoffUtc)
                .OrderByDescending(m => m.CreatedAtUtc)
                .Select(m => new { m.MessageId, m.CreatedAtUtc })
                .FirstOrDefaultAsync(ct);

            var latestEncrypted = await _db.EncryptedDeliveries
                .AsNoTracking()
                .Where(d =>
                    d.ConversationId == conversationId &&
                    d.CreatedAtUtc <= cutoffUtc)
                .OrderByDescending(d => d.CreatedAtUtc)
                .Select(d => new { MessageId = d.ClientMessageId ?? d.MessageId, d.CreatedAtUtc })
                .FirstOrDefaultAsync(ct);

            if (latestPlaintext is not null && latestEncrypted is not null)
            {
                resolvedLastReadMessageId = latestPlaintext.CreatedAtUtc >= latestEncrypted.CreatedAtUtc
                    ? latestPlaintext.MessageId
                    : latestEncrypted.MessageId;
            }
            else
            {
                resolvedLastReadMessageId = latestPlaintext?.MessageId ?? latestEncrypted?.MessageId;
            }
        }

        if (!member.LastReadAtUtc.HasValue || cutoffUtc > member.LastReadAtUtc.Value)
        {
            member.LastReadAtUtc = cutoffUtc;
            if (resolvedLastReadMessageId.HasValue)
            {
                member.LastReadMessageId = resolvedLastReadMessageId;
            }
        }

        if (!member.LastDeliveredAtUtc.HasValue || cutoffUtc > member.LastDeliveredAtUtc.Value)
        {
            member.LastDeliveredAtUtc = cutoffUtc;
        }

        var plaintextToMark = await _db.Messages
            .Where(m =>
                m.ConversationId == conversationId &&
                !m.IsDeleted &&
                m.SenderAccountId != readerAccountId &&
                m.CreatedAtUtc <= cutoffUtc)
            .ToListAsync(ct);

        var encryptedIdsToMark = await (
            from d in _db.EncryptedDeliveries.AsNoTracking()
            join senderDev in _db.EncryptionDevices.AsNoTracking()
                on d.SenderDeviceId equals senderDev.DeviceId
            join recipDev in _db.EncryptionDevices.AsNoTracking()
                on d.RecipientDeviceId equals recipDev.DeviceId
            where d.ConversationId == conversationId &&
                  d.CreatedAtUtc <= cutoffUtc &&
                  recipDev.AccountId == readerAccountId &&
                  senderDev.AccountId != readerAccountId
            select d.ClientMessageId ?? d.MessageId
        ).Distinct().ToListAsync(ct);

        var allMessageIds = plaintextToMark
            .Select(m => m.MessageId)
            .Concat(encryptedIdsToMark)
            .Distinct()
            .ToHashSet();

        if (upToMessageId.HasValue && !allMessageIds.Contains(upToMessageId.Value))
        {
            allMessageIds.Add(upToMessageId.Value);
        }

        var existingReceipts = await _db.MessageReceipts
            .Where(r =>
                r.ConversationId == conversationId &&
                r.AccountId == readerAccountId &&
                allMessageIds.Contains(r.MessageId))
            .ToDictionaryAsync(r => r.MessageId, ct);

        var newlyReadMessageIds = new HashSet<Guid>();

        foreach (var msg in plaintextToMark)
        {
            if (!msg.DeliveredAtUtc.HasValue)
            {
                msg.DeliveredAtUtc = now;
            }

            if (!msg.ReadAtUtc.HasValue)
            {
                msg.ReadAtUtc = now;
                newlyReadMessageIds.Add(msg.MessageId);
            }
        }

        foreach (var msgId in allMessageIds)
        {
            if (existingReceipts.TryGetValue(msgId, out var receipt))
            {
                if (!receipt.DeliveredAtUtc.HasValue)
                {
                    receipt.DeliveredAtUtc = now;
                }

                if (!receipt.ReadAtUtc.HasValue)
                {
                    receipt.ReadAtUtc = now;
                    newlyReadMessageIds.Add(msgId);
                }
            }
            else
            {
                _db.MessageReceipts.Add(new MessageReceipt(
                    conversationId,
                    msgId,
                    readerAccountId,
                    deliveredAtUtc: now,
                    readAtUtc: now));
                newlyReadMessageIds.Add(msgId);
            }
        }

        await _db.SaveChangesAsync(ct);

        var memberIds = await GetConversationMemberIdsAsync(conversationId, ct);
        var otherMemberIds = memberIds.Where(id => id != readerAccountId).ToList();
        var markedList = newlyReadMessageIds.ToList();

        if (otherMemberIds.Count > 0)
        {
            await _events.PublishMessagesReadAsync(
                conversationId,
                readerAccountId,
                resolvedLastReadMessageId,
                cutoffUtc,
                markedList,
                otherMemberIds,
                ct);

            foreach (var msgId in markedList)
            {
                await _events.PublishMessageStatusChangedAsync(
                    conversationId,
                    msgId,
                    MessageDeliveryStatus.Read.ToString(),
                    now,
                    readerAccountId,
                    otherMemberIds,
                    ct);
            }
        }

        var remainingUnread = await GetUnreadCountAsync(conversationId, readerAccountId, member.LastReadAtUtc, ct);
        await _events.PublishUnreadCountChangedAsync(
            conversationId,
            remainingUnread,
            readerAccountId,
            ct);

        return new MarkReadResult(
            conversationId,
            readerAccountId,
            resolvedLastReadMessageId,
            member.LastReadAtUtc ?? cutoffUtc,
            markedList);
    }

    public async Task<int> GetUnreadCountAsync(
        Guid conversationId,
        string accountId,
        DateTime? lastReadAtUtc,
        CancellationToken ct = default)
    {
        var hasCutoff = lastReadAtUtc.HasValue;
        var cutoff = lastReadAtUtc ?? DateTime.MinValue;

        var readIds = await _db.MessageReceipts
            .AsNoTracking()
            .Where(r =>
                r.ConversationId == conversationId &&
                r.AccountId == accountId &&
                r.ReadAtUtc != null)
            .Select(r => r.MessageId)
            .ToListAsync(ct);

        var readSet = readIds.ToHashSet();

        var unreadPlaintextIds = await _db.Messages
            .AsNoTracking()
            .Where(m =>
                m.ConversationId == conversationId &&
                !m.IsDeleted &&
                m.SenderAccountId != accountId &&
                (hasCutoff ? m.CreatedAtUtc >= cutoff : m.CreatedAtUtc > cutoff))
            .Select(m => m.MessageId)
            .ToListAsync(ct);

        var unreadEncryptedIds = await (
            from d in _db.EncryptedDeliveries.AsNoTracking()
            join senderDev in _db.EncryptionDevices.AsNoTracking()
                on d.SenderDeviceId equals senderDev.DeviceId
            join recipDev in _db.EncryptionDevices.AsNoTracking()
                on d.RecipientDeviceId equals recipDev.DeviceId
            where d.ConversationId == conversationId &&
                  (hasCutoff ? d.CreatedAtUtc >= cutoff : d.CreatedAtUtc > cutoff) &&
                  recipDev.AccountId == accountId &&
                  senderDev.AccountId != accountId
            select d.ClientMessageId ?? d.MessageId
        ).Distinct().ToListAsync(ct);

        var unreadTotal = new HashSet<Guid>();
        foreach (var id in unreadPlaintextIds)
        {
            if (!readSet.Contains(id))
            {
                unreadTotal.Add(id);
            }
        }

        foreach (var id in unreadEncryptedIds)
        {
            if (!readSet.Contains(id))
            {
                unreadTotal.Add(id);
            }
        }

        return unreadTotal.Count;
    }

    public async Task<Dictionary<Guid, int>> GetUnreadCountsAsync(
        string accountId,
        IReadOnlyCollection<ConversationMember> memberships,
        CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, int>();
        foreach (var membership in memberships)
        {
            result[membership.ConversationId] = await GetUnreadCountAsync(
                membership.ConversationId,
                accountId,
                membership.LastReadAtUtc,
                ct);
        }

        return result;
    }

    public async Task<UnreadSummaryResponse> GetUnreadSummaryAsync(
        string accountId,
        CancellationToken ct = default)
    {
        var memberships = await _db.Members
            .AsNoTracking()
            .Where(m => m.AccountId == accountId)
            .ToListAsync(ct);

        var list = new List<ConversationUnreadResponse>(memberships.Count);
        var total = 0;

        foreach (var membership in memberships)
        {
            var count = await GetUnreadCountAsync(
                membership.ConversationId,
                accountId,
                membership.LastReadAtUtc,
                ct);

            total += count;
            list.Add(new ConversationUnreadResponse(
                membership.ConversationId,
                count,
                membership.LastReadAtUtc,
                membership.LastReadMessageId));
        }

        return new UnreadSummaryResponse(total, list);
    }

    public async Task<IReadOnlyList<MessageStatusSummaryResponse>> GetMessageStatusesAsync(
        Guid conversationId,
        string requesterAccountId,
        IReadOnlyCollection<Guid>? messageIds = null,
        CancellationToken ct = default)
    {
        var isMember = await _db.Members
            .AsNoTracking()
            .AnyAsync(m =>
                m.ConversationId == conversationId &&
                m.AccountId == requesterAccountId, ct);

        if (!isMember)
        {
            throw new UnauthorizedAccessException("Access denied to this conversation.");
        }

        var idFilter = messageIds?
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToHashSet();

        var plaintextQuery = _db.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && !m.IsDeleted);

        if (idFilter is { Count: > 0 })
        {
            plaintextQuery = plaintextQuery.Where(m => idFilter.Contains(m.MessageId));
        }

        var plaintext = await plaintextQuery
            .Select(m => new
            {
                m.MessageId,
                m.DeliveredAtUtc,
                m.ReadAtUtc
            })
            .ToListAsync(ct);

        var receiptsQuery = _db.MessageReceipts
            .AsNoTracking()
            .Where(r => r.ConversationId == conversationId);

        if (idFilter is { Count: > 0 })
        {
            receiptsQuery = receiptsQuery.Where(r => idFilter.Contains(r.MessageId));
        }

        var receipts = await receiptsQuery
            .GroupBy(r => r.MessageId)
            .Select(g => new
            {
                MessageId = g.Key,
                DeliveredAtUtc = g.Min(r => r.DeliveredAtUtc),
                ReadAtUtc = g.Min(r => r.ReadAtUtc)
            })
            .ToDictionaryAsync(x => x.MessageId, ct);

        var encryptedQuery = _db.EncryptedDeliveries
            .AsNoTracking()
            .Where(d => d.ConversationId == conversationId);

        if (idFilter is { Count: > 0 })
        {
            encryptedQuery = encryptedQuery.Where(d =>
                idFilter.Contains(d.MessageId) ||
                (d.ClientMessageId != null && idFilter.Contains(d.ClientMessageId.Value)));
        }

        var encrypted = await encryptedQuery
            .GroupBy(d => d.ClientMessageId ?? d.MessageId)
            .Select(g => new
            {
                MessageId = g.Key,
                AcknowledgedAtUtc = g.Min(d => d.AcknowledgedAtUtc)
            })
            .ToListAsync(ct);

        var allIds = plaintext.Select(x => x.MessageId)
            .Concat(encrypted.Select(x => x.MessageId))
            .Concat(receipts.Keys)
            .Distinct()
            .ToList();

        var plaintextMap = plaintext.ToDictionary(x => x.MessageId);
        var encryptedMap = encrypted.ToDictionary(x => x.MessageId);

        var summaries = new List<MessageStatusSummaryResponse>(allIds.Count);
        foreach (var msgId in allIds)
        {
            DateTime? delivered = null;
            DateTime? read = null;

            if (plaintextMap.TryGetValue(msgId, out var p))
            {
                delivered = p.DeliveredAtUtc;
                read = p.ReadAtUtc;
            }

            if (receipts.TryGetValue(msgId, out var r))
            {
                delivered ??= r.DeliveredAtUtc;
                read ??= r.ReadAtUtc;
            }

            if (encryptedMap.TryGetValue(msgId, out var e) && e.AcknowledgedAtUtc.HasValue)
            {
                delivered ??= e.AcknowledgedAtUtc;
            }

            var status = read.HasValue
                ? MessageDeliveryStatus.Read.ToString()
                : delivered.HasValue
                    ? MessageDeliveryStatus.Delivered.ToString()
                    : MessageDeliveryStatus.Sent.ToString();

            summaries.Add(new MessageStatusSummaryResponse(msgId, status, delivered, read));
        }

        return summaries;
    }

    public async Task<IReadOnlyList<PinnedMessageResponse>> GetPinnedMessagesAsync(
        Guid conversationId,
        string requesterAccountId,
        CancellationToken ct = default)
    {
        var isMember = await _db.Members
            .AsNoTracking()
            .AnyAsync(m =>
                m.ConversationId == conversationId &&
                m.AccountId == requesterAccountId, ct);

        if (!isMember)
        {
            throw new UnauthorizedAccessException("Access denied to this conversation.");
        }

        var pins = await _db.PinnedMessages
            .AsNoTracking()
            .Where(p => p.ConversationId == conversationId)
            .Include(p => p.PinnedBy)
            .OrderByDescending(p => p.PinnedAtUtc)
            .ToListAsync(ct);

        if (pins.Count == 0)
        {
            return Array.Empty<PinnedMessageResponse>();
        }

        var messageIds = pins.Select(p => p.MessageId).ToArray();
        var messagesById = await _db.Messages
            .AsNoTracking()
            .Where(m =>
                m.ConversationId == conversationId &&
                messageIds.Contains(m.MessageId) &&
                !m.IsDeleted)
            .Include(m => m.Sender)
            .ToDictionaryAsync(m => m.MessageId, ct);

        return pins.Select(p =>
        {
            messagesById.TryGetValue(p.MessageId, out var msg);
            return new PinnedMessageResponse(
                p.PinId,
                p.ConversationId,
                p.MessageId,
                p.PinnedByAccountId,
                p.PinnedBy?.UserName,
                p.PinnedBy?.DisplayName,
                p.PinnedAtUtc,
                msg?.Content,
                msg?.SenderAccountId,
                msg?.Sender?.DisplayName,
                msg?.CreatedAtUtc);
        }).ToList();
    }

    public async Task<PinnedMessageResponse> PinMessageAsync(
        Guid conversationId,
        Guid messageId,
        string accountId,
        CancellationToken ct = default)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid conversation ID.", nameof(conversationId));
        }

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("Invalid message ID.", nameof(messageId));
        }

        var isMember = await _db.Members
            .AsNoTracking()
            .AnyAsync(m =>
                m.ConversationId == conversationId &&
                m.AccountId == accountId, ct);

        if (!isMember)
        {
            throw new UnauthorizedAccessException("Access denied to this conversation.");
        }

        var message = await _db.Messages
            .AsNoTracking()
            .Include(m => m.Sender)
            .FirstOrDefaultAsync(m =>
                m.ConversationId == conversationId &&
                m.MessageId == messageId &&
                !m.IsDeleted, ct);

        if (message is null)
        {
            var existsInEncrypted = await _db.EncryptedDeliveries
                .AsNoTracking()
                .AnyAsync(d =>
                    d.ConversationId == conversationId &&
                    (d.MessageId == messageId ||
                     d.ClientMessageId == messageId), ct);

            if (!existsInEncrypted)
            {
                throw new KeyNotFoundException("Message was not found in this conversation.");
            }
        }

        var existingPin = await _db.PinnedMessages
            .Include(p => p.PinnedBy)
            .FirstOrDefaultAsync(p =>
                p.ConversationId == conversationId &&
                p.MessageId == messageId, ct);

        if (existingPin is not null)
        {
            return new PinnedMessageResponse(
                existingPin.PinId,
                existingPin.ConversationId,
                existingPin.MessageId,
                existingPin.PinnedByAccountId,
                existingPin.PinnedBy?.UserName,
                existingPin.PinnedBy?.DisplayName,
                existingPin.PinnedAtUtc,
                message?.Content,
                message?.SenderAccountId,
                message?.Sender?.DisplayName,
                message?.CreatedAtUtc);
        }

        var pin = new PinnedMessage(conversationId, messageId, accountId);
        _db.PinnedMessages.Add(pin);
        await _db.SaveChangesAsync(ct);

        var pinner = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.AccountId == accountId, ct);

        var response = new PinnedMessageResponse(
            pin.PinId,
            pin.ConversationId,
            pin.MessageId,
            pin.PinnedByAccountId,
            pinner?.UserName,
            pinner?.DisplayName,
            pin.PinnedAtUtc,
            message?.Content,
            message?.SenderAccountId,
            message?.Sender?.DisplayName,
            message?.CreatedAtUtc);

        var memberIds = await GetConversationMemberIdsAsync(conversationId, ct);
        await _events.PublishMessagePinnedAsync(response, memberIds, ct);

        return response;
    }

    public async Task<bool> UnpinMessageAsync(
        Guid conversationId,
        Guid messageId,
        string accountId,
        CancellationToken ct = default)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("Invalid conversation ID.", nameof(conversationId));
        }

        if (messageId == Guid.Empty)
        {
            throw new ArgumentException("Invalid message ID.", nameof(messageId));
        }

        var isMember = await _db.Members
            .AsNoTracking()
            .AnyAsync(m =>
                m.ConversationId == conversationId &&
                m.AccountId == accountId, ct);

        if (!isMember)
        {
            throw new UnauthorizedAccessException("Access denied to this conversation.");
        }

        var pin = await _db.PinnedMessages
            .FirstOrDefaultAsync(p =>
                p.ConversationId == conversationId &&
                p.MessageId == messageId, ct);

        if (pin is null)
        {
            return false;
        }

        _db.PinnedMessages.Remove(pin);
        await _db.SaveChangesAsync(ct);

        var memberIds = await GetConversationMemberIdsAsync(conversationId, ct);
        await _events.PublishMessageUnpinnedAsync(conversationId, messageId, accountId, memberIds, ct);

        return true;
    }

    public async Task RemovePinOnMessageDeleteAsync(
        Guid conversationId,
        Guid messageId,
        CancellationToken ct = default)
    {
        var pin = await _db.PinnedMessages
            .FirstOrDefaultAsync(p =>
                p.ConversationId == conversationId &&
                p.MessageId == messageId, ct);

        if (pin is null)
        {
            return;
        }

        _db.PinnedMessages.Remove(pin);
        await _db.SaveChangesAsync(ct);

        var memberIds = await GetConversationMemberIdsAsync(conversationId, ct);
        await _events.PublishMessageUnpinnedAsync(conversationId, messageId, pin.PinnedByAccountId, memberIds, ct);
    }

    private Task<List<string>> GetConversationMemberIdsAsync(
        Guid conversationId,
        CancellationToken ct) =>
        _db.Members
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .Select(m => m.AccountId)
            .ToListAsync(ct);
}
