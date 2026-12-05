using Microsoft.AspNetCore.SignalR;
using UChat.Server.Hubs;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UChat.Crypto.Protocol;
using UChat.Domain.Entities;
using UChat.Domain.Enums;
using UChat.Infrastructure.Data;
using UChat.Server.Services;

namespace UChat.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/e2ee/deliveries")]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public sealed class EncryptedDeliveryController(
    AppDbContext db,
    IWebHostEnvironment environment,
    IHubContext<ChatHub> hub,
    ILogger<EncryptedDeliveryController> logger,
    UserBlockService? blockService = null,
    MessageStatusService? statusService = null,
    ChatEventPublisher? events = null)
    : ControllerBase
{
    private readonly UserBlockService _blockService = blockService ?? new UserBlockService(db);
    private readonly MessageStatusService _statusService = statusService ?? new MessageStatusService(db, events ?? new ChatEventPublisher(hub));
    private readonly ChatEventPublisher _events = events ?? new ChatEventPublisher(hub);
    private const int MaxPayloadLength = 131072;
    private const int MaxPendingMessages = 5000;

    private string AccountId =>
        User.FindFirstValue(
            JwtRegisteredClaimNames.Sub) ?? "";

    private Guid SessionId =>
        Guid.TryParse(
            User.FindFirstValue("sid"), out var id)
            ? id
            : Guid.Empty;

    private bool IsEnabled =>
        environment.IsDevelopment() ||
        environment.IsEnvironment("Testing") ||
        HttpContext.RequestServices
            .GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()
            .GetValue<bool>("E2ee:Enabled");

    private async Task<Guid?> GetBoundDeviceAsync(
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        return await (
            from binding in db.EncryptionSessionBindings
            join session in db.AccountSessions
                on binding.SessionId equals session.SessionId
            join device in db.EncryptionDevices
                on binding.DeviceId equals device.DeviceId
            where binding.SessionId == SessionId &&
                  session.AccountId == AccountId &&
                  session.RevokedAtUtc == null &&
                  session.ExpiresAtUtc > now &&
                  device.AccountId == AccountId &&
                  device.RevokedAtUtc == null &&
                  device.ProtocolVersion == 1
            select (Guid?)device.DeviceId
        ).SingleOrDefaultAsync(ct);
    }

    [HttpPost]
    [RequestSizeLimit(1048576)]
    public async Task<IActionResult> Send(
        SendEncryptedDeliveryRequest request,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        if (request.MessageId == Guid.Empty ||
            request.ConversationId == Guid.Empty ||
            request.RecipientDeviceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Payload) ||
            request.Payload.Length > MaxPayloadLength)
            return BadRequest();

        try
        {
            var transport =
                EncryptedTransportCodec.Decode(request.Payload);

            if (transport.GetEnvelope().MessageId !=
                request.MessageId)
                return BadRequest("Envelope message ID mismatch.");
        }
        catch (Exception ex) when (
            ex is CryptographicException ||
            ex is FormatException ||
            ex is ArgumentException ||
            ex is System.Text.Json.JsonException)
        {
            return BadRequest("Invalid encrypted envelope.");
        }

        // Payload is a Base64-encoded serialized E2EE envelope.
        try
        {
            var bytes = Convert.FromBase64String(
                request.Payload);

            if (bytes.Length == 0 ||
                Convert.ToBase64String(bytes) != request.Payload)
                return BadRequest();
        }
        catch (FormatException)
        {
            return BadRequest();
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var senderDeviceId =
            await GetBoundDeviceAsync(ct);

        if (senderDeviceId is null)
            return Forbid();

        if (senderDeviceId == request.RecipientDeviceId)
            return BadRequest();

        var recipient = await db.EncryptionDevices
            .AsNoTracking()
            .SingleOrDefaultAsync(x =>
                x.DeviceId == request.RecipientDeviceId &&
                x.RevokedAtUtc == null &&
                x.ProtocolVersion == 1, ct);

        if (recipient is null)
            return NotFound();

        var conversation = await db.Conversations
            .AsNoTracking()
            .Where(c =>
                c.ConversationId == request.ConversationId &&
                (c.Type == ConversationType.Direct ||
                 c.Type == ConversationType.Group) &&
                c.Members.Any(m => m.AccountId == AccountId) &&
                c.Members.Any(m => m.AccountId == recipient.AccountId))
            .Select(c => new { c.ConversationId, c.Type })
            .SingleOrDefaultAsync(ct);

        if (conversation is null)
            return NotFound();

        if (conversation.Type == ConversationType.Direct &&
            await _blockService.IsBlockedBetweenAsync(AccountId, recipient.AccountId, ct))
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    code = UserBlockService.BlockedErrorCode,
                    error = UserBlockService.BlockedErrorMessage
                });
        }

        var hash = Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(request.Payload)));

        var existing = await db.EncryptedDeliveries
            .AsNoTracking()
            .SingleOrDefaultAsync(x =>
                x.SenderDeviceId == senderDeviceId.Value &&
                x.RecipientDeviceId ==
                    request.RecipientDeviceId &&
                x.MessageId == request.MessageId, ct);

        if (existing is not null)
        {
            if (existing.ConversationId !=
                    request.ConversationId ||
                existing.PayloadHash != hash)
                return Conflict();

            return Ok(Receipt(existing));
        }

        var pending = await db.EncryptedDeliveries
            .CountAsync(x =>
                x.RecipientDeviceId ==
                    request.RecipientDeviceId &&
                x.AcknowledgedAtUtc == null, ct);

        if (pending >= MaxPendingMessages)
            return StatusCode(429);

        var delivery = new EncryptedDelivery
        {
            MessageId = request.MessageId,
            ClientMessageId = request.ClientMessageId is { } cid && cid != Guid.Empty
                ? cid
                : null,
            ConversationId = request.ConversationId,
            SenderDeviceId = senderDeviceId.Value,
            RecipientDeviceId = request.RecipientDeviceId,
            Payload = request.Payload,
            PayloadHash = hash,
            CreatedAtUtc = DateTime.UtcNow
        };

        db.EncryptedDeliveries.Add(delivery);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        try
        {
            await hub.Clients
                .User(recipient.AccountId)
                .SendAsync(
                    "EncryptedDeliveryAvailable",
                    CancellationToken.None);

            var recipientMember = await db.Members
                .AsNoTracking()
                .FirstOrDefaultAsync(m =>
                    m.ConversationId == request.ConversationId &&
                    m.AccountId == recipient.AccountId,
                    CancellationToken.None);

            if (recipientMember is not null)
            {
                var unread = await _statusService.GetUnreadCountAsync(
                    request.ConversationId,
                    recipient.AccountId,
                    recipientMember.LastReadAtUtc,
                    CancellationToken.None);

                await _events.PublishUnreadCountChangedAsync(
                    request.ConversationId,
                    unread,
                    recipient.AccountId,
                    CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Encrypted delivery notification failed.");
        }

        return StatusCode(201, Receipt(delivery));
    }

    [HttpGet("pending")]
    public async Task<IActionResult> Pending(
        CancellationToken ct,
        long afterId = 0,
        int limit = 20)
    {
        if (!IsEnabled)
            return NotFound();

        if (afterId < 0 || limit is < 1 or > 50)
            return BadRequest();

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var deviceId = await GetBoundDeviceAsync(ct);

        if (deviceId is null)
            return Forbid();

        var messages = await db.EncryptedDeliveries
            .AsNoTracking()
            .Where(x =>
                x.RecipientDeviceId == deviceId.Value &&
                x.AcknowledgedAtUtc == null &&
                x.Id > afterId &&
                db.Members.Any(m =>
                    m.ConversationId == x.ConversationId &&
                    m.AccountId == AccountId) &&
                db.EncryptionDevices.Any(sender =>
                    sender.DeviceId == x.SenderDeviceId &&
                    db.Members.Any(m =>
                        m.ConversationId == x.ConversationId &&
                        m.AccountId == sender.AccountId)))
            .OrderBy(x => x.Id)
            .Take(limit)
            .Select(x => new EncryptedDeliveryResponse(
                x.Id,
                x.MessageId,
                x.ConversationId,
                x.SenderDeviceId,
                x.RecipientDeviceId,
                x.Payload,
                x.CreatedAtUtc))
            .ToArrayAsync(ct);

        await transaction.CommitAsync(ct);

        return Ok(messages);
    }

    [HttpPost("{id:long}/ack")]
    public async Task<IActionResult> Acknowledge(
        long id,
        CancellationToken ct)
    {
        if (!IsEnabled)
            return NotFound();

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var deviceId = await GetBoundDeviceAsync(ct);

        if (deviceId is null)
            return Forbid();

        var delivery = await db.EncryptedDeliveries
            .SingleOrDefaultAsync(x =>
                x.Id == id &&
                x.RecipientDeviceId == deviceId.Value &&
                db.Members.Any(m =>
                    m.ConversationId == x.ConversationId &&
                    m.AccountId == AccountId), ct);

        if (delivery is null)
            return NotFound();

        if (delivery.AcknowledgedAtUtc is null)
        {
            delivery.AcknowledgedAtUtc = DateTime.UtcNow;

            // Keep the receipt and hash for idempotent retries.
            delivery.Payload = "";

            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        try
        {
            var senderAccountId = await db.EncryptionDevices
                .AsNoTracking()
                .Where(d => d.DeviceId == delivery.SenderDeviceId)
                .Select(d => d.AccountId)
                .FirstOrDefaultAsync(CancellationToken.None);

            if (!string.IsNullOrWhiteSpace(senderAccountId))
            {
                await _statusService.MarkEncryptedDeliveryAcknowledgedAsync(
                    delivery,
                    AccountId,
                    senderAccountId,
                    CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Encrypted delivery status notification failed.");
        }

        return NoContent();
    }

    private static EncryptedDeliveryReceipt Receipt(
        EncryptedDelivery delivery) =>
        new(
            delivery.Id,
            delivery.MessageId,
            delivery.CreatedAtUtc,
            delivery.AcknowledgedAtUtc);
}




