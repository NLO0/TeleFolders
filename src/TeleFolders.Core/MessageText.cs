using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>Turns a TDLib MessageContent into a one-line text.</summary>
public static class MessageText
{
    /// <summary>Text shown inside a bubble: the text or caption of the message.</summary>
    public static string Body(JsonElement c) => ContentParser.Parse(c).Text;

    /// <summary>Text of a notification PushMessageContent.</summary>
    public static string Push(JsonElement c)
    {
        var caption = c.Str("caption");
        string With(string label) => caption.Length == 0 ? label : label + ", " + caption;
        return c.TdType() switch
        {
            "pushMessageContentText" => c.Str("text"),
            "pushMessageContentPhoto" => With("Фото"),
            "pushMessageContentVideo" => With("Видео"),
            "pushMessageContentAnimation" => With("GIF"),
            "pushMessageContentDocument" => "Файл",
            "pushMessageContentAudio" => "Аудио",
            "pushMessageContentVoiceNote" => "Голосовое сообщение",
            "pushMessageContentVideoNote" => "Видеосообщение",
            "pushMessageContentSticker" => ("Стикер " + c.Str("emoji")).Trim(),
            "pushMessageContentPoll" => "Опрос",
            "pushMessageContentContact" => "Контакт",
            "pushMessageContentLocation" => "Геопозиция",
            _ => "Новое сообщение",
        };
    }

    /// <summary>One-line description: the text, or "Фото, подпись", "Видео", "Стикер 😀", file name, ...</summary>
    public static string Describe(JsonElement c, Func<long, string>? userName = null, string sender = "") =>
        ContentParser.Preview(c, userName, sender);
}
