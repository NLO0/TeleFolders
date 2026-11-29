using System.Text.Json;

namespace TeleFolders.Core;

public sealed record ParsedContent(
    string Text,
    IReadOnlyList<TextEntity> Entities,
    MediaInfo? Media,
    LinkPreview? Link,
    bool IsService,
    string Preview)
{
    public static readonly ParsedContent Empty =
        new("", Array.Empty<TextEntity>(), null, null, false, "");
}

/// <summary>Turns a TDLib MessageContent into everything the UI needs to draw a message.</summary>
public static class ContentParser
{
    private static readonly Func<long, string> NoNames = _ => "";

    public static ParsedContent Parse(
        JsonElement c,
        Func<long, string>? userName = null,
        string sender = "",
        Action<JsonElement>? onFile = null)
    {
        userName ??= NoNames;
        onFile ??= _ => { };
        var type = c.TdType();

        string text = "";
        IReadOnlyList<TextEntity> entities = Array.Empty<TextEntity>();
        MediaInfo? media = null;
        LinkPreview? link = null;

        void Caption()
        {
            if (!c.TryGet("caption", out var cap)) return;
            text = cap.Str("text");
            entities = TextEntities.Parse(cap);
        }

        switch (type)
        {
            case "messageText":
                if (c.TryGet("text", out var t))
                {
                    text = t.Str("text");
                    entities = TextEntities.Parse(t);
                }
                link = ParseLink(c, onFile);
                break;

            case "messagePhoto":
                media = c.TryGet("photo", out var photo)
                    ? ParsePhoto(photo, onFile)
                    : new MediaInfo { Kind = MediaKind.Photo };
                Caption();
                break;

            case "messageVideo":
                if (c.TryGet("video", out var video))
                    media = ParseVideoLike(video, "video", MediaKind.Video, onFile);
                Caption();
                break;

            case "messageAnimation":
                if (c.TryGet("animation", out var anim))
                    media = ParseVideoLike(anim, "animation", MediaKind.Animation, onFile);
                Caption();
                break;

            case "messageVideoNote":
                if (c.TryGet("video_note", out var note))
                {
                    var m = ParseVideoLike(note, "video", MediaKind.VideoNote, onFile);
                    var side = note.Int("length");
                    media = m with { Width = side, Height = side };
                }
                break;

            case "messageDocument":
                if (c.TryGet("document", out var doc))
                {
                    var file = ReadFile(doc, "document", onFile);
                    media = new MediaInfo
                    {
                        Kind = MediaKind.Document,
                        FileId = file.Id,
                        Size = file.Size,
                        FileName = doc.Str("file_name"),
                        MimeType = doc.Str("mime_type"),
                        ThumbFileId = ReadThumb(doc, onFile, out var tw, out var th),
                        Width = tw,
                        Height = th,
                        Mini = ReadMini(doc),
                    };
                }
                Caption();
                break;

            case "messageAudio":
                if (c.TryGet("audio", out var audio))
                {
                    var file = ReadFile(audio, "audio", onFile);
                    media = new MediaInfo
                    {
                        Kind = MediaKind.Audio,
                        FileId = file.Id,
                        Size = file.Size,
                        Duration = audio.Int("duration"),
                        FileName = audio.Str("file_name"),
                        MimeType = audio.Str("mime_type"),
                        Title = audio.Str("title"),
                        Performer = audio.Str("performer"),
                    };
                }
                Caption();
                break;

            case "messageVoiceNote":
                if (c.TryGet("voice_note", out var voice))
                {
                    var file = ReadFile(voice, "voice", onFile);
                    media = new MediaInfo
                    {
                        Kind = MediaKind.Voice,
                        FileId = file.Id,
                        Size = file.Size,
                        Duration = voice.Int("duration"),
                        MimeType = voice.Str("mime_type"),
                    };
                }
                Caption();
                break;

            case "messageSticker":
                if (c.TryGet("sticker", out var st)) media = ParseSticker(st, onFile);
                break;

            case "messageLocation":
                if (c.TryGet("location", out var loc))
                    media = new MediaInfo
                    {
                        Kind = MediaKind.Location,
                        Lat = Dbl(loc, "latitude"),
                        Lon = Dbl(loc, "longitude"),
                        Title = "Геопозиция",
                    };
                break;

            case "messageVenue":
                if (c.TryGet("venue", out var venue) && venue.TryGet("location", out var vloc))
                    media = new MediaInfo
                    {
                        Kind = MediaKind.Location,
                        Lat = Dbl(vloc, "latitude"),
                        Lon = Dbl(vloc, "longitude"),
                        Title = venue.Str("title"),
                        Subtitle = venue.Str("address"),
                    };
                break;

            case "messageContact":
                if (c.TryGet("contact", out var contact))
                    media = new MediaInfo
                    {
                        Kind = MediaKind.Contact,
                        Title = (contact.Str("first_name") + " " + contact.Str("last_name")).Trim(),
                        Subtitle = contact.Str("phone_number"),
                    };
                break;

            case "messagePoll":
                if (c.TryGet("poll", out var poll)) media = ParsePoll(poll);
                break;

            case "messageDice":
                text = c.Str("emoji") + " " + c.Int("value");
                break;
        }

        var isService = false;
        if (media is null && text.Length == 0 && type != "messageText")
        {
            var service = ServiceText(c, sender, userName);
            if (service is not null)
            {
                text = service;
                isService = true;
            }
            else if (type == "messageUnsupported")
            {
                text = "Это сообщение не поддерживается этой версией приложения.";
            }
            else if (type != "messageDice")
            {
                text = "Сообщение этого типа пока не поддерживается.";
            }
        }

        return new ParsedContent(text, entities, media, link, isService, PreviewOf(type, text, media, isService));
    }

    /// <summary>One-line description for the chat list, notifications and quoted replies.</summary>
    public static string Preview(JsonElement c, Func<long, string>? userName = null, string sender = "") =>
        Parse(c, userName, sender).Preview;

    private static string PreviewOf(string type, string text, MediaInfo? media, bool isService)
    {
        if (isService) return text;
        string Label(string label) => text.Length == 0 ? label : label + ", " + text;
        if (media is null) return text.Length > 0 ? text : "Сообщение";
        return media.Kind switch
        {
            MediaKind.Photo => Label("Фото"),
            MediaKind.Video => Label("Видео"),
            MediaKind.Animation => Label("GIF"),
            MediaKind.VideoNote => "Видеосообщение",
            MediaKind.Voice => Label("Голосовое сообщение"),
            MediaKind.Document => media.FileName.Length > 0 ? media.FileName : Label("Файл"),
            MediaKind.Audio => AudioName(media) is { Length: > 0 } a ? a : Label("Аудио"),
            MediaKind.Sticker => ("Стикер " + media.Emoji).Trim(),
            MediaKind.Location => "Геопозиция",
            MediaKind.Contact => "Контакт",
            MediaKind.Poll => "📊 " + media.Title,
            _ => text,
        };
    }

    public static string AudioName(MediaInfo m)
    {
        if (m.Performer.Length > 0 && m.Title.Length > 0) return m.Performer + " — " + m.Title;
        if (m.Title.Length > 0) return m.Title;
        return m.FileName;
    }

    // ---- media -----------------------------------------------------------------------------

    private readonly record struct FileRef(int Id, long Size);

    private static FileRef ReadFile(JsonElement owner, string name, Action<JsonElement> onFile) =>
        owner.TryGet(name, out var f) ? ReadFileObject(f, onFile) : new FileRef(0, 0);

    private static FileRef ReadFileObject(JsonElement f, Action<JsonElement> onFile)
    {
        onFile(f);
        var size = f.Long("size");
        if (size == 0) size = f.Long("expected_size");
        return new FileRef(f.Int("id"), size);
    }

    private static int ReadThumb(JsonElement owner, Action<JsonElement> onFile, out int width, out int height)
    {
        width = height = 0;
        if (!owner.TryGet("thumbnail", out var th) || !th.TryGet("file", out var f)) return 0;
        width = th.Int("width");
        height = th.Int("height");
        return ReadFileObject(f, onFile).Id;
    }

    private static byte[]? ReadMini(JsonElement owner)
    {
        if (!owner.TryGet("minithumbnail", out var mini)) return null;
        var data = mini.Str("data");
        if (data.Length == 0) return null;
        try { return Convert.FromBase64String(data); }
        catch (FormatException) { return null; }
    }

    public static MediaInfo ParsePhoto(JsonElement photo, Action<JsonElement>? onFile = null)
    {
        onFile ??= _ => { };
        (int Id, int W, int H) shown = (0, 0, 0);
        (int Id, int W, long Size) full = (0, 0, 0);
        if (photo.TryGet("sizes", out var sizes) && sizes.ValueKind == JsonValueKind.Array)
        {
            foreach (var sz in sizes.EnumerateArray())
            {
                if (!sz.TryGet("photo", out var f)) continue;
                var file = ReadFileObject(f, onFile);
                var w = sz.Int("width");
                // Shown in the chat: the largest size not wider than 1000px, otherwise the smallest available.
                if (shown.Id == 0
                    || (w <= 1000 && (shown.W > 1000 || w > shown.W))
                    || (w > 1000 && shown.W > 1000 && w < shown.W))
                    shown = (file.Id, w, sz.Int("height"));
                if (w >= full.W) full = (file.Id, w, file.Size);
            }
        }
        return new MediaInfo
        {
            Kind = MediaKind.Photo,
            FileId = full.Id,
            ThumbFileId = shown.Id,
            Width = shown.W,
            Height = shown.H,
            Size = full.Size,
            Mini = ReadMini(photo),
        };
    }

    private static MediaInfo ParseVideoLike(JsonElement v, string fileField, MediaKind kind, Action<JsonElement> onFile)
    {
        var file = ReadFile(v, fileField, onFile);
        var thumb = ReadThumb(v, onFile, out var tw, out var th);
        var w = v.Int("width");
        var h = v.Int("height");
        return new MediaInfo
        {
            Kind = kind,
            FileId = file.Id,
            Size = file.Size,
            ThumbFileId = thumb,
            Width = w > 0 ? w : tw,
            Height = h > 0 ? h : th,
            Duration = v.Int("duration"),
            FileName = v.Str("file_name"),
            MimeType = v.Str("mime_type"),
            Mini = ReadMini(v),
        };
    }

    private static MediaInfo ParseSticker(JsonElement st, Action<JsonElement> onFile)
    {
        var format = st.TryGet("format", out var fm) ? fm.TdType() : "";
        var animated = format is "stickerFormatTgs" or "stickerFormatWebm" || st.Bool("is_animated");
        var file = ReadFile(st, "sticker", onFile);
        var thumb = ReadThumb(st, onFile, out _, out _);
        return new MediaInfo
        {
            Kind = MediaKind.Sticker,
            FileId = file.Id,
            // Animated stickers cannot be drawn: use the static preview instead.
            ThumbFileId = animated ? thumb : file.Id,
            Size = file.Size,
            Width = st.Int("width"),
            Height = st.Int("height"),
            Emoji = st.Str("emoji"),
            Animated = animated,
        };
    }

    private static string Plain(JsonElement v) =>
        v.ValueKind == JsonValueKind.String ? v.GetString() ?? ""
        : v.ValueKind == JsonValueKind.Object ? v.Str("text") : "";

    private static MediaInfo ParsePoll(JsonElement poll)
    {
        var lines = new List<string>();
        if (poll.TryGet("options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var o in options.EnumerateArray())
            {
                var label = o.TryGet("text", out var ot) ? Plain(ot) : "";
                var pct = o.Int("vote_percentage");
                var mark = o.Bool("is_chosen") ? "◉ " : "○ ";
                lines.Add(mark + label + (poll.Int("total_voter_count") > 0 ? $"  {pct}%" : ""));
            }
        }
        return new MediaInfo
        {
            Kind = MediaKind.Poll,
            Title = poll.TryGet("question", out var q) ? Plain(q) : "Опрос",
            Subtitle = string.Join("\n", lines),
        };
    }

    private static double Dbl(JsonElement e, string name) =>
        e.TryGet(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    // ---- link preview ----------------------------------------------------------------------

    private static LinkPreview? ParseLink(JsonElement messageText, Action<JsonElement> onFile)
    {
        // TDLib >= 1.8.31 calls it link_preview, older versions web_page.
        JsonElement p;
        if (messageText.TryGet("link_preview", out var lp)) p = lp;
        else if (messageText.TryGet("web_page", out var wp)) p = wp;
        else return null;

        var url = p.Str("url");
        if (url.Length == 0) return null;
        var title = p.Str("title");
        var desc = p.TryGet("description", out var d) ? Plain(d) : "";
        var site = p.Str("site_name");
        if (title.Length == 0 && desc.Length == 0 && site.Length == 0) return null;

        JsonElement? photo = null;
        if (p.TryGet("photo", out var direct)) photo = direct;
        else if (p.TryGet("type", out var kind) && kind.TryGet("photo", out var typed)) photo = typed;

        int fileId = 0, w = 0, h = 0;
        if (photo is { } ph && ph.TryGet("sizes", out _))
        {
            var info = ParsePhoto(ph, onFile);
            fileId = info.ThumbFileId;
            w = info.Width;
            h = info.Height;
        }
        return new LinkPreview(url, site, title, desc, fileId, w, h);
    }

    // ---- service messages ------------------------------------------------------------------

    public static string? ServiceText(JsonElement c, string sender, Func<long, string> name)
    {
        var who = sender.Length > 0 ? sender : "Кто-то";
        switch (c.TdType())
        {
            case "messageChatAddMembers":
            {
                var names = new List<string>();
                if (c.TryGet("member_user_ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                    foreach (var id in ids.EnumerateArray())
                        if (name(id.AsLong()) is { Length: > 0 } n) names.Add(n);
                if (names.Count == 1 && names[0] == sender) return who + " присоединился(-ась)";
                return names.Count == 0 ? who + " добавил(а) участников" : who + " добавил(а) " + string.Join(", ", names);
            }
            case "messageChatJoinByLink":
            case "messageChatJoinByRequest":
                return who + " присоединился(-ась)";
            case "messageChatDeleteMember":
            {
                var user = name(c.Long("user_id"));
                return user.Length == 0 || user == sender ? who + " покинул(а) группу" : who + " удалил(а) " + user;
            }
            case "messageChatChangeTitle": return who + " изменил(а) название на «" + c.Str("title") + "»";
            case "messageChatChangePhoto": return who + " обновил(а) фото";
            case "messageChatDeletePhoto": return who + " удалил(а) фото";
            case "messagePinMessage": return who + " закрепил(а) сообщение";
            case "messageBasicGroupChatCreate":
            case "messageSupergroupChatCreate": return who + " создал(а) «" + c.Str("title") + "»";
            case "messageChatUpgradeTo":
            case "messageChatUpgradeFrom": return "Группа преобразована в супергруппу";
            case "messageScreenshotTaken": return who + " сделал(а) скриншот";
            case "messageContactRegistered": return who + " теперь в Telegram";
            case "messageChatSetMessageAutoDeleteTime": return who + " изменил(а) автоудаление сообщений";
            case "messageVideoChatStarted": return "Начат видеочат";
            case "messageVideoChatEnded": return "Видеочат завершён";
            case "messageForumTopicCreated": return "Создана тема «" + c.Str("name") + "»";
            case "messageCall":
            {
                var reason = c.TryGet("discard_reason", out var r) ? r.TdType() : "";
                var duration = c.Int("duration");
                var label = reason switch
                {
                    "callDiscardReasonMissed" => "Пропущенный звонок",
                    "callDiscardReasonDeclined" => "Отклонённый звонок",
                    _ => c.Bool("is_video") ? "Видеозвонок" : "Звонок",
                };
                return duration > 0 ? $"{label} · {duration / 60}:{duration % 60:00}" : label;
            }
        }
        var t = c.TdType();
        return t.StartsWith("messageChat") || t.StartsWith("messageBasicGroup") || t.StartsWith("messageSupergroup")
            || t.StartsWith("messageVideoChat") || t.StartsWith("messageForumTopic") || t.StartsWith("messageGift")
            ? "Служебное сообщение" : null;
    }
}
