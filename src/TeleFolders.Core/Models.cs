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

public sealed record FolderInfo(ChatListKey Key, string Name);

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
    bool IsText = true);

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
