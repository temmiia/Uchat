using System;
using System.Security.Cryptography;
using UChat.Crypto.Protocol;
using UChat.Crypto.Sessions;
using Xunit;

namespace UChat.Crypto.Tests;

public sealed class EncryptedHistoryProjectionTests
{
    private static EncryptedHistoryEntry Original()
    {
        return new EncryptedHistoryEntry(
            new EncryptedChatContent(
                Guid.NewGuid(),
                Guid.NewGuid(),
                "alice",
                Guid.NewGuid(),
                "bob",
                Guid.NewGuid(),
                "Original message"),
            DateTime.UtcNow);
    }

    private static EncryptedHistoryEntry Mutation(
        EncryptedHistoryEntry original,
        EncryptedChatOperation operation,
        long revision = 1,
        string text = "Edited message")
    {
        return new EncryptedHistoryEntry(
            original.Content with
            {
                ClientMessageId = Guid.NewGuid(),
                Version = 2,
                Operation = operation,
                TargetMessageId =
                    original.Content.ClientMessageId,
                Revision = revision,
                Text = operation ==
                    EncryptedChatOperation.Delete ? "" : text
            },
            original.CreatedAtUtc.AddSeconds(revision));
    }

    [Fact]
    public void OriginalMessageIsPreserved()
    {
        var original = Original();

        var result = EncryptedHistoryProjection.Apply(
            new[] { original });

        Assert.Equal(original, Assert.Single(result));
    }

    [Fact]
    public void AuthorCanEditMessage()
    {
        var original = Original();
        var edit = Mutation(
            original, EncryptedChatOperation.Edit);

        var result = Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { original, edit }));

        Assert.Equal("Edited message", result.Content.Text);
        Assert.Equal(1L, result.Revision);
        Assert.NotNull(result.EditedAtUtc);
        Assert.Equal(
            original.Content.ClientMessageId,
            result.Content.ClientMessageId);
    }

    [Fact]
    public void AuthorCanDeleteMessage()
    {
        var original = Original();
        var delete = Mutation(
            original, EncryptedChatOperation.Delete);

        Assert.Empty(EncryptedHistoryProjection.Apply(
            new[] { original, delete }));
    }

    [Fact]
    public void ForeignAccountCannotEditMessage()
    {
        var original = Original();
        var edit = Mutation(
            original, EncryptedChatOperation.Edit);

        edit = edit with
        {
            Content = edit.Content with
            {
                SenderAccountId = "attacker"
            }
        };

        Assert.Equal(original, Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { original, edit })));
    }

    [Fact]
    public void ForeignAccountCannotDeleteMessage()
    {
        var original = Original();
        var delete = Mutation(
            original, EncryptedChatOperation.Delete);

        delete = delete with
        {
            Content = delete.Content with
            {
                SenderAccountId = "attacker"
            }
        };

        Assert.Equal(original, Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { original, delete })));
    }

    [Fact]
    public void ForeignDeviceCannotEditMessage()
    {
        var original = Original();
        var edit = Mutation(
            original, EncryptedChatOperation.Edit);

        edit = edit with
        {
            Content = edit.Content with
            {
                SenderDeviceId = Guid.NewGuid()
            }
        };

        Assert.Equal(original, Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { original, edit })));
    }

    [Fact]
    public void ForeignConversationCannotDeleteMessage()
    {
        var original = Original();
        var delete = Mutation(
            original, EncryptedChatOperation.Delete);

        delete = delete with
        {
            Content = delete.Content with
            {
                ConversationId = Guid.NewGuid()
            }
        };

        Assert.Equal(original, Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { original, delete })));
    }

    [Fact]
    public void LatestRevisionWinsRegardlessOfOrder()
    {
        var original = Original();

        var first = Mutation(
            original, EncryptedChatOperation.Edit,
            1, "First edit");

        var second = Mutation(
            original, EncryptedChatOperation.Edit,
            2, "Second edit");

        var result = Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { second, original, first }));

        Assert.Equal("Second edit", result.Content.Text);
        Assert.Equal(2L, result.Revision);
    }

    [Fact]
    public void DeletedMessageCannotBeRestoredByEdit()
    {
        var original = Original();

        var delete = Mutation(
            original, EncryptedChatOperation.Delete, 1);

        var edit = Mutation(
            original, EncryptedChatOperation.Edit, 2);

        Assert.Empty(EncryptedHistoryProjection.Apply(
            new[] { edit, original, delete }));
    }

    [Fact]
    public void DuplicateEditIsIdempotent()
    {
        var original = Original();
        var edit = Mutation(
            original, EncryptedChatOperation.Edit);

        var result = Assert.Single(
            EncryptedHistoryProjection.Apply(
                new[] { original, edit, edit }));

        Assert.Equal("Edited message", result.Content.Text);
        Assert.Equal(1L, result.Revision);
    }

    [Fact]
    public void EditSurvivesCodecRoundTrip()
    {
        var edit = Mutation(
            Original(), EncryptedChatOperation.Edit);

        var bytes = EncryptedChatContentCodec.Encode(
            edit.Content);

        var decoded = EncryptedChatContentCodec.Decode(bytes);

        Assert.Equal(edit.Content, decoded);
    }

    [Fact]
    public void MutationWithoutTargetIsRejected()
    {
        var edit = Mutation(
            Original(), EncryptedChatOperation.Edit);

        var invalid = edit.Content with
        {
            TargetMessageId = null
        };

        Assert.Throws<CryptographicException>(() =>
            EncryptedChatContentCodec.Encode(invalid));
    }
}
