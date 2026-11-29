using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeleFolders.Core;

public enum ChatListKind { Main, Archive, Folder }

/// <summary>Identifies a TDLib chat list: main, archive or a chat folder.</summary>
public readonly record struct ChatListKey(ChatListKind Kind, int FolderId = 0)
{
    public static readonly ChatListKey Main = new(ChatListKind.Main);
    public static readonly ChatListKey Archive = new(ChatListKind.Archive);
    public static ChatListKey Folder(int id) => new(ChatListKind.Folder, id);

    public string StorageKey => Kind switch
    {
        ChatListKind.Archive => "archive",
        ChatListKind.Folder => "folder:" + FolderId,
        _ => "main",
    };

    public JsonObject ToTd() => Kind switch
    {
        ChatListKind.Archive => new JsonObject { ["@type"] = "chatListArchive" },
        ChatListKind.Folder => new JsonObject { ["@type"] = "chatListFolder", ["chat_folder_id"] = FolderId },
        _ => new JsonObject { ["@type"] = "chatListMain" },
    };

    public static ChatListKey Parse(JsonElement list) => list.TdType() switch
    {
        "chatListArchive" => Archive,
        "chatListFolder" => Folder(list.Int("chat_folder_id")),
        _ => Main,
    };
}

public enum ChatKind { Private, Bot, Group, Channel }

/// <summary>Type tabs shown above the chat list. Order = Alt+1..Alt+6.</summary>
public enum ChatTab { All, New, Personal, Groups, Channels, Bots }

/// <summary>A folder in the left panel. Icon is the TDLib chatFolderIcon name ("Work", "Bots", ...), may be empty.</summary>
public sealed record FolderInfo(ChatListKey Key, string Name, string Icon = "");

public sealed record ChatSnapshot(
    long Id,
    string Title,
    ChatKind Kind,
    string Preview,
    long LastDate,
    int Unread,
    int Mentions,
    bool MarkedUnread,
    bool Muted,
    long LastMessageId,
    bool Pinned,
    int PhotoFileId = 0,
    string Prefix = "",
    bool LastOutgoing = false,
    bool LastRead = false,
    bool Online = false,
    string Action = "")
{
    public bool IsUnread => Unread > 0 || Mentions > 0 || MarkedUnread;
    public int Badge => Unread > 0 ? Unread : Mentions;
}

public enum MediaKind { None, Photo, Video, Animation, VideoNote, Document, Audio, Voice, Sticker, Location, Contact, Poll }

/// <summary>
/// A formatting entity of a message text. Type: bold, italic, underline, strike, spoiler, code, pre, quote,
/// url, email, phone, mention, hashtag, command, textlink (Value = url), mentionname (Value = user id).
/// Offsets are UTF-16 code units, as in TDLib.
/// </summary>
public sealed record TextEntity(int Offset, int Length, string Type, string Value = "");

/// <summary>Attachment of a message (photo, video, file, voice, sticker, location, ...).</summary>
public sealed record MediaInfo
{
    public MediaKind Kind { get; init; }
    /// <summary>Main file: the biggest photo size, the video, the document, the voice note, the sticker.</summary>
    public int FileId { get; init; }
    /// <summary>Preview picture (the size shown in the chat for photos, the thumbnail for videos and files).</summary>
    public int ThumbFileId { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Duration { get; init; }
    public long Size { get; init; }
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "";
    public string Title { get; init; } = "";
    public string Performer { get; init; } = "";
    public string Emoji { get; init; } = "";
    /// <summary>Tiny JPEG (a few hundred bytes) used as a blurred placeholder.</summary>
    public byte[]? Mini { get; init; }
    /// <summary>Animated (.tgs) or video (.webm) sticker: only the static thumbnail can be shown.</summary>
    public bool Animated { get; init; }
    public double Lat { get; init; }
    public double Lon { get; init; }
    /// <summary>Second line for cards: address, phone number, poll options, ...</summary>
    public string Subtitle { get; init; } = "";
}

public sealed record LinkPreview(
    string Url, string Site, string Title, string Description,
    int PhotoFileId = 0, int PhotoWidth = 0, int PhotoHeight = 0);

public sealed record ReactionInfo(string Emoji, int Count, bool Chosen);

public sealed record MessageItem(
    long Id,
    long ChatId,
    long Date,
    bool IsOutgoing,
    string Sender,
    string Text,
    long ReplyToId = 0,
    string Forward = "",
    bool Edited = false,
    int PhotoFileId = 0,
    int PhotoWidth = 0,
    int PhotoHeight = 0,
    long SenderId = 0,
    bool IsText = true,
    IReadOnlyList<TextEntity>? Entities = null,
    MediaInfo? Media = null,
    LinkPreview? Link = null,
    long AlbumId = 0,
    IReadOnlyList<ReactionInfo>? Reactions = null,
    int Views = 0,
    string Signature = "",
    bool IsService = false,
    int SenderPhotoFileId = 0,
    bool IsChannelPost = false,
    string Preview = "",
    string ViaBot = "",
    bool Pinned = false)
{
    public IReadOnlyList<TextEntity> EntityList => Entities ?? Array.Empty<TextEntity>();
    public IReadOnlyList<ReactionInfo> ReactionList => Reactions ?? Array.Empty<ReactionInfo>();
}

public sealed record UnreadSummary(int Chats, bool AnyUnmuted);

public sealed record SearchMessageHit(ChatSnapshot Chat, MessageItem Message);

public sealed record SearchResults(List<ChatSnapshot> Chats, List<SearchMessageHit> Messages);

public sealed record NotificationItem(long ChatId, string Title, string Body);

public static class ChatTabs
{
    public static bool Matches(this ChatTab tab, ChatSnapshot c) => tab switch
    {
        ChatTab.All => true,
        ChatTab.New => c.IsUnread,
        ChatTab.Personal => c.Kind == ChatKind.Private,
        ChatTab.Groups => c.Kind == ChatKind.Group,
        ChatTab.Channels => c.Kind == ChatKind.Channel,
        ChatTab.Bots => c.Kind == ChatKind.Bot,
        _ => true,
    };

    public static string Title(this ChatTab tab) => tab switch
    {
        ChatTab.All => "Все чаты",
        ChatTab.New => "Новые",
        ChatTab.Personal => "Личные",
        ChatTab.Groups => "Группы",
        ChatTab.Channels => "Каналы",
        ChatTab.Bots => "Боты",
        _ => tab.ToString(),
    };
}
