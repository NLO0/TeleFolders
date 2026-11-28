using System.Text.Json.Nodes;

namespace TeleFolders.Core;

public static class ChatActions
{
    /// <summary>Marks every unread chat of the given set as read (no confirmation).</summary>
    public static async Task MarkReadAsync(
        ITdRequester td,
        IEnumerable<ChatSnapshot> chats,
        CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(8);
        var tasks = chats.Where(c => c.IsUnread).Select(async c =>
        {
            await gate.WaitAsync(ct);
            try { await MarkChatReadAsync(td, c, ct); }
            catch (TdException) { }
            finally { gate.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);
    }

    public static async Task MarkChatReadAsync(ITdRequester td, ChatSnapshot c, CancellationToken ct = default)
    {
        if (c.Unread > 0 && c.LastMessageId != 0)
        {
            await td.RequestAsync(new JsonObject
            {
                ["@type"] = "viewMessages",
                ["chat_id"] = c.Id,
                ["message_ids"] = new JsonArray { c.LastMessageId },
                ["source"] = new JsonObject { ["@type"] = "messageSourceChatList" },
                ["force_read"] = true,
            }, ct);
        }
        if (c.Mentions > 0)
        {
            await td.RequestAsync(new JsonObject
            {
                ["@type"] = "readAllChatMentions",
                ["chat_id"] = c.Id,
            }, ct);
        }
        if (c.MarkedUnread)
        {
            await td.RequestAsync(new JsonObject
            {
                ["@type"] = "toggleChatIsMarkedAsUnread",
                ["chat_id"] = c.Id,
                ["is_marked_as_unread"] = false,
            }, ct);
        }
    }
}
