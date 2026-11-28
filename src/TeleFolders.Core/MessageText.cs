using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>Turns a TDLib MessageContent into a one-line text.</summary>
public static class MessageText
{
    public static string Describe(JsonElement c)
    {
        string WithCaption(string label)
        {
            var caption = c.TryGet("caption", out var cap) ? cap.Str("text") : "";
            return caption.Length == 0 ? label : label + " " + caption;
        }

        var type = c.TdType();
        switch (type)
        {
            case "messageText": return c.TryGet("text", out var t) ? t.Str("text") : "";
            case "messagePhoto": return WithCaption("[Фото]");
            case "messageVideo": return WithCaption("[Видео]");
            case "messageAnimation": return WithCaption("[GIF]");
            case "messageDocument": return WithCaption("[Файл]");
            case "messageAudio": return WithCaption("[Аудио]");
            case "messageVoiceNote": return WithCaption("[Голосовое]");
            case "messageVideoNote": return "[Видеосообщение]";
            case "messageSticker":
                return c.TryGet("sticker", out var st) ? ("[Стикер] " + st.Str("emoji")).Trim() : "[Стикер]";
            case "messagePoll": return "[Опрос]";
            case "messageContact": return "[Контакт]";
            case "messageLocation":
            case "messageVenue": return "[Геопозиция]";
            case "messageCall": return "[Звонок]";
            case "messagePinMessage": return "[Закреплено сообщение]";
            default:
                return type.StartsWith("messageChat") || type.StartsWith("messageBasicGroup")
                    || type.StartsWith("messageSupergroup")
                    ? "[Служебное сообщение]"
                    : "[Сообщение]";
        }
    }
}
