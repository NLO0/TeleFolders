using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>Extracts user-visible notifications from TDLib updateNotificationGroup updates.</summary>
public static class NotificationParser
{
    public static List<NotificationItem> Parse(JsonElement u, ChatStore store)
    {
        var result = new List<NotificationItem>();
        if (u.TdType() != "updateNotificationGroup") return result;
        if (!u.TryGet("added_notifications", out var added) || added.ValueKind != JsonValueKind.Array) return result;

        var chatId = u.Long("chat_id");
        var snap = store.GetSnapshot(chatId);
        var title = snap?.Title is { Length: > 0 } t ? t : "Telegram";
        var withSender = snap is { Kind: ChatKind.Group };

        foreach (var n in added.EnumerateArray())
        {
            if (n.Bool("is_silent") || !n.TryGet("type", out var type)) continue;
            string sender, body;
            switch (type.TdType())
            {
                case "notificationTypeNewMessage":
                    if (!type.TryGet("message", out var m) || m.Bool("is_outgoing")) continue;
                    sender = store.ParseMessage(m).Sender;
                    body = m.TryGet("content", out var content) ? MessageText.Describe(content) : "";
                    break;
                case "notificationTypeNewPushMessage":
                    if (type.Bool("is_outgoing")) continue;
                    sender = type.Str("sender_name");
                    body = type.TryGet("content", out var push) ? MessageText.Push(push) : "";
                    break;
                default:
                    continue;
            }
            if (body.Length == 0) body = "Новое сообщение";
            result.Add(new NotificationItem(chatId, title, withSender && sender.Length > 0 ? sender + ": " + body : body));
        }
        return result;
    }
}
