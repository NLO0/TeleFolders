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

    public static Task SetPinnedAsync(ITdRequester td, ChatListKey list, long chatId, bool pinned) =>
        td.RequestAsync(new JsonObject
        {
            ["@type"] = "toggleChatIsPinned",
            ["chat_list"] = list.ToTd(),
            ["chat_id"] = chatId,
            ["is_pinned"] = pinned,
        });

    public static Task SetArchivedAsync(ITdRequester td, long chatId, bool archived) =>
        td.RequestAsync(new JsonObject
        {
            ["@type"] = "addChatToList",
            ["chat_id"] = chatId,
            ["chat_list"] = (archived ? ChatListKey.Archive : ChatListKey.Main).ToTd(),
        });

    public static Task SetMarkedUnreadAsync(ITdRequester td, long chatId, bool unread) =>
        td.RequestAsync(new JsonObject
        {
            ["@type"] = "toggleChatIsMarkedAsUnread",
            ["chat_id"] = chatId,
            ["is_marked_as_unread"] = unread,
        });

    /// <summary>Mutes or unmutes a chat, keeping its other notification settings.</summary>
    public static Task SetMutedAsync(ITdRequester td, ChatStore store, long chatId, bool muted)
    {
        var settings = store.NotificationSettingsJson(chatId) is { } raw
            && System.Text.Json.Nodes.JsonNode.Parse(raw) is JsonObject obj
            ? obj
            : new JsonObject { ["@type"] = "chatNotificationSettings" };
        settings["use_default_mute_for"] = false;
        settings["mute_for"] = muted ? int.MaxValue : 0;
        return td.RequestAsync(new JsonObject
        {
            ["@type"] = "setChatNotificationSettings",
            ["chat_id"] = chatId,
            ["notification_settings"] = settings,
        });
    }
}
