using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>
/// In-memory chat database built from TDLib updates. Thread-safe: Apply() is called from the
/// TDLib receiver thread, queries from the UI thread.
/// </summary>
public sealed class ChatStore
{
    private sealed class ChatInfo
    {
        public long Id;
        public string Title = "";
        public string TypeName = "";
        public long UserId;
        public bool IsChannel;
        public string Preview = "";
        public long LastDate;
        public long LastMessageId;
        public int Unread;
        public int Mentions;
        public bool MarkedUnread;
        public bool Muted;
        public Dictionary<ChatListKey, (long Order, bool Pinned)> Positions = new();
    }

    private sealed record UserInfo(string Name, bool IsBot);

    private readonly object _gate = new();
    private readonly Dictionary<long, ChatInfo> _chats = new();
    private readonly Dictionary<long, UserInfo> _users = new();
    private List<FolderInfo> _folders = new()
    {
        new FolderInfo(ChatListKey.Main, "Все чаты"),
        new FolderInfo(ChatListKey.Archive, "Архив"),
    };

    /// <summary>Raised (on the receiver thread) after any change that may affect lists.</summary>
    public event Action? Changed;
    /// <summary>Raised (on the receiver thread) when the set of folders changes.</summary>
    public event Action<IReadOnlyList<FolderInfo>>? FoldersChanged;

    public IReadOnlyList<FolderInfo> Folders()
    {
        lock (_gate) return _folders.ToList();
    }

    public void Apply(JsonElement u)
    {
        var changed = false;
        var foldersChanged = false;
        lock (_gate)
        {
            switch (u.TdType())
            {
                case "updateNewChat":
                    if (u.TryGet("chat", out var chat)) { UpsertChat(chat); changed = true; }
                    break;
                case "updateChatTitle":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c1)) { c1.Title = u.Str("title"); changed = true; }
                    break;
                case "updateChatLastMessage":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c2))
                    {
                        SetLastMessage(c2, u);
                        SetPositions(c2, u);
                        changed = true;
                    }
                    break;
                case "updateChatPosition":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c3) && u.TryGet("position", out var pos))
                    {
                        SetPosition(c3, pos);
                        changed = true;
                    }
                    break;
                case "updateChatRemovedFromList":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c4) && u.TryGet("chat_list", out var rl))
                    {
                        c4.Positions.Remove(ChatListKey.Parse(rl));
                        changed = true;
                    }
                    break;
                case "updateChatReadInbox":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c5))
                    {
                        c5.Unread = u.Int("unread_count");
                        changed = true;
                    }
                    break;
                case "updateChatUnreadMentionCount":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c6))
                    {
                        c6.Mentions = u.Int("unread_mention_count");
                        changed = true;
                    }
                    break;
                case "updateChatIsMarkedAsUnread":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c7))
                    {
                        c7.MarkedUnread = u.Bool("is_marked_as_unread");
                        changed = true;
                    }
                    break;
                case "updateChatNotificationSettings":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var c8) && u.TryGet("notification_settings", out var ns))
                    {
                        c8.Muted = ns.Int("mute_for") > 0;
                        changed = true;
                    }
                    break;
                case "updateUser":
                    if (u.TryGet("user", out var user)) { UpsertUser(user); changed = true; }
                    break;
                case "updateChatFolders":
                    SetFolders(u);
                    foldersChanged = true;
                    changed = true;
                    break;
            }
        }
        if (foldersChanged) FoldersChanged?.Invoke(Folders());
        if (changed) Changed?.Invoke();
    }

    // ---- queries -------------------------------------------------------------------------

    /// <summary>Chats of <paramref name="list"/> that match <paramref name="tab"/>, in display order.</summary>
    public List<ChatSnapshot> Query(ChatListKey list, ChatTab tab)
    {
        lock (_gate)
        {
            var rows = new List<(long Order, ChatSnapshot Chat)>();
            foreach (var c in _chats.Values)
            {
                if (!c.Positions.TryGetValue(list, out var p)) continue;
                var snap = Snap(c, p.Pinned);
                if (tab.Matches(snap)) rows.Add((p.Order, snap));
            }
            rows.Sort((a, b) => b.Order.CompareTo(a.Order));
            return rows.Select(r => r.Chat).ToList();
        }
    }

    /// <summary>Number of unread (non-muted, or with mentions) chats in a list under a tab filter.</summary>
    public int UnreadChats(ChatListKey list, ChatTab tab = ChatTab.All)
    {
        lock (_gate)
        {
            var count = 0;
            foreach (var c in _chats.Values)
            {
                if (!c.Positions.TryGetValue(list, out var p)) continue;
                var snap = Snap(c, p.Pinned);
                if (snap.IsUnread && (!snap.Muted || snap.Mentions > 0) && tab.Matches(snap)) count++;
            }
            return count;
        }
    }

    public string UserName(long userId)
    {
        lock (_gate) return _users.TryGetValue(userId, out var u) ? u.Name : "";
    }

    public string ChatTitle(long chatId)
    {
        lock (_gate) return _chats.TryGetValue(chatId, out var c) ? c.Title : "";
    }

    public MessageItem ParseMessage(JsonElement m)
    {
        var sender = "";
        if (m.TryGet("sender_id", out var s))
        {
            sender = s.TdType() == "messageSenderUser"
                ? UserName(s.Long("user_id"))
                : ChatTitle(s.Long("chat_id"));
        }
        var text = m.TryGet("content", out var content) ? MessageText.Describe(content) : "";
        return new MessageItem(m.Long("id"), m.Long("chat_id"), m.Long("date"), m.Bool("is_outgoing"), sender, text);
    }

    // ---- parsing -------------------------------------------------------------------------

    private ChatSnapshot Snap(ChatInfo c, bool pinned) => new(
        c.Id, c.Title, KindOf(c), c.Preview, c.LastDate, c.Unread, c.Mentions,
        c.MarkedUnread, c.Muted, c.LastMessageId, pinned);

    private ChatKind KindOf(ChatInfo c) => c.TypeName switch
    {
        "chatTypePrivate" or "chatTypeSecret" =>
            _users.TryGetValue(c.UserId, out var u) && u.IsBot ? ChatKind.Bot : ChatKind.Private,
        "chatTypeSupergroup" => c.IsChannel ? ChatKind.Channel : ChatKind.Group,
        _ => ChatKind.Group,
    };

    private void UpsertChat(JsonElement c)
    {
        var id = c.Long("id");
        if (!_chats.TryGetValue(id, out var ci))
            _chats[id] = ci = new ChatInfo { Id = id };
        ci.Title = c.Str("title");
        if (c.TryGet("type", out var t))
        {
            ci.TypeName = t.TdType();
            ci.UserId = t.Long("user_id");
            ci.IsChannel = t.Bool("is_channel");
        }
        ci.Unread = c.Int("unread_count");
        ci.Mentions = c.Int("unread_mention_count");
        ci.MarkedUnread = c.Bool("is_marked_as_unread");
        if (c.TryGet("notification_settings", out var ns)) ci.Muted = ns.Int("mute_for") > 0;
        SetLastMessage(ci, c);
        SetPositions(ci, c);
    }

    private static void SetLastMessage(ChatInfo ci, JsonElement parent)
    {
        if (parent.TryGet("last_message", out var lm))
        {
            ci.LastMessageId = lm.Long("id");
            ci.LastDate = lm.Long("date");
            ci.Preview = lm.TryGet("content", out var content) ? MessageText.Describe(content) : "";
        }
        else
        {
            ci.LastMessageId = 0;
            ci.LastDate = 0;
            ci.Preview = "";
        }
    }

    private static void SetPositions(ChatInfo ci, JsonElement parent)
    {
        if (!parent.TryGet("positions", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        ci.Positions.Clear();
        foreach (var p in arr.EnumerateArray()) SetPosition(ci, p);
    }

    private static void SetPosition(ChatInfo ci, JsonElement p)
    {
        if (!p.TryGet("list", out var list)) return;
        var key = ChatListKey.Parse(list);
        var order = p.Long("order");
        if (order == 0) ci.Positions.Remove(key);
        else ci.Positions[key] = (order, p.Bool("is_pinned"));
    }

    private void UpsertUser(JsonElement u)
    {
        var name = (u.Str("first_name") + " " + u.Str("last_name")).Trim();
        if (name.Length == 0 && u.TryGet("usernames", out var un)) name = un.Str("editable_username");
        var isBot = u.TryGet("type", out var t) && t.TdType() == "userTypeBot";
        _users[u.Long("id")] = new UserInfo(name, isBot);
    }

    private void SetFolders(JsonElement u)
    {
        var list = new List<FolderInfo>();
        if (u.TryGet("chat_folders", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in arr.EnumerateArray())
                list.Add(new FolderInfo(ChatListKey.Folder(f.Int("id")), FolderName(f)));
        }
        var mainAt = Math.Clamp(u.Int("main_chat_list_position"), 0, list.Count);
        list.Insert(mainAt, new FolderInfo(ChatListKey.Main, "Все чаты"));
        list.Add(new FolderInfo(ChatListKey.Archive, "Архив"));
        _folders = list;
    }

    private static string FolderName(JsonElement f)
    {
        if (f.TryGet("name", out var n))
        {
            if (n.ValueKind == JsonValueKind.String) return n.GetString() ?? "";
            if (n.TryGet("text", out var tx))
                return tx.ValueKind == JsonValueKind.String ? tx.GetString() ?? "" : tx.Str("text");
        }
        return f.Str("title");
    }
}
