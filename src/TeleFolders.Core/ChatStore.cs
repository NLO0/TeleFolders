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
        public long SupergroupId;
        public long BasicGroupId;
        public bool IsChannel;
        public int PhotoFileId;
        public string Preview = "";
        public long LastDate;
        public long LastMessageId;
        public bool LastOutgoing;
        public long LastSenderUserId;
        public long ReadOutboxId;
        public int Unread;
        public int Mentions;
        public bool MarkedUnread;
        public bool Muted;
        public string NotifJson = "";
        public Dictionary<ChatListKey, (long Order, bool Pinned)> Positions = new();
        public Dictionary<long, (string Label, long Until)> Actions = new();
    }

    private sealed class UserInfo
    {
        public string Name = "";
        public string FirstName = "";
        public bool IsBot;
        public int PhotoFileId;
        public string Status = "";
        public long Time; // expires (online) or was_online (offline)
    }

    private const int ActionLifetimeMs = 6000;

    private readonly object _gate = new();
    private readonly Dictionary<long, ChatInfo> _chats = new();
    private readonly Dictionary<long, UserInfo> _users = new();
    private readonly Dictionary<long, int> _supergroupMembers = new();
    private readonly Dictionary<long, int> _basicGroupMembers = new();
    private readonly Dictionary<int, string> _files = new();
    private List<FolderInfo> _folders = new()
    {
        new FolderInfo(ChatListKey.Main, "Все чаты", "All"),
        new FolderInfo(ChatListKey.Archive, "Архив", "Archive"),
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
        var scheduleExpire = false;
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
                case "updateChatPhoto":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var cp))
                    {
                        cp.PhotoFileId = u.TryGet("photo", out var ph) ? ReadPhoto(ph) : 0;
                        changed = true;
                    }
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
                case "updateChatReadOutbox":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var co))
                    {
                        co.ReadOutboxId = u.Long("last_read_outbox_message_id");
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
                        c8.NotifJson = ns.GetRawText();
                        changed = true;
                    }
                    break;
                case "updateChatAction":
                    if (_chats.TryGetValue(u.Long("chat_id"), out var ca)
                        && u.TryGet("sender_id", out var asender) && asender.TdType() == "messageSenderUser"
                        && u.TryGet("action", out var action))
                    {
                        var label = ActionLabel(action.TdType());
                        var uid = asender.Long("user_id");
                        if (label is null) ca.Actions.Remove(uid);
                        else ca.Actions[uid] = (label, Environment.TickCount64 + ActionLifetimeMs);
                        changed = true;
                        scheduleExpire = label is not null;
                    }
                    break;
                case "updateUser":
                    if (u.TryGet("user", out var user)) { UpsertUser(user); changed = true; }
                    break;
                case "updateUserStatus":
                    if (_users.TryGetValue(u.Long("user_id"), out var us) && u.TryGet("status", out var st))
                    {
                        ReadStatus(us, st);
                        changed = true;
                    }
                    break;
                case "updateSupergroup":
                    if (u.TryGet("supergroup", out var sg))
                    {
                        _supergroupMembers[sg.Long("id")] = sg.Int("member_count");
                        changed = true;
                    }
                    break;
                case "updateBasicGroup":
                    if (u.TryGet("basic_group", out var bg))
                    {
                        _basicGroupMembers[bg.Long("id")] = bg.Int("member_count");
                        changed = true;
                    }
                    break;
                case "updateFile":
                    if (u.TryGet("file", out var file)) RememberFile(file);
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
        if (scheduleExpire)
        {
            // Re-evaluate lists once the "typing" status has expired.
            _ = Task.Delay(ActionLifetimeMs + 500).ContinueWith(_ => Changed?.Invoke());
        }
    }

    /// <summary>Adds a chat object received as a response (e.g. from getChat).</summary>
    public void AddChat(JsonElement chat)
    {
        lock (_gate) UpsertChat(chat);
        Changed?.Invoke();
    }

    public bool HasChat(long chatId)
    {
        lock (_gate) return _chats.ContainsKey(chatId);
    }

    public bool TryGetFile(int fileId, out string path)
    {
        lock (_gate) return _files.TryGetValue(fileId, out path!);
    }

    public void RememberFile(JsonElement file)
    {
        if (file.TryGet("local", out var local) && local.Bool("is_downloading_completed"))
        {
            var path = local.Str("path");
            if (path.Length > 0) lock (_gate) _files[file.Int("id")] = path;
        }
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

    /// <summary>Unread chats in a list under a tab filter (muted ones included, like the official client).</summary>
    public UnreadSummary Unread(ChatListKey list, ChatTab tab = ChatTab.All)
    {
        lock (_gate)
        {
            var count = 0;
            var anyUnmuted = false;
            foreach (var c in _chats.Values)
            {
                if (!c.Positions.TryGetValue(list, out var p)) continue;
                var snap = Snap(c, p.Pinned);
                if (!snap.IsUnread || !tab.Matches(snap)) continue;
                count++;
                if (!snap.Muted || snap.Mentions > 0) anyUnmuted = true;
            }
            return new UnreadSummary(count, anyUnmuted);
        }
    }

    public ChatSnapshot? GetSnapshot(long chatId)
    {
        lock (_gate) return _chats.TryGetValue(chatId, out var c) ? Snap(c, false) : null;
    }

    public long ReadOutboxId(long chatId)
    {
        lock (_gate) return _chats.TryGetValue(chatId, out var c) ? c.ReadOutboxId : 0;
    }

    public string UserName(long userId)
    {
        lock (_gate) return _users.TryGetValue(userId, out var u) ? u.Name : "";
    }

    public string ChatTitle(long chatId)
    {
        lock (_gate) return _chats.TryGetValue(chatId, out var c) ? c.Title : "";
    }

    /// <summary>Second line of the chat header: typing, online status or members count.</summary>
    public string Subtitle(long chatId)
    {
        lock (_gate)
        {
            if (!_chats.TryGetValue(chatId, out var c)) return "";
            var action = ActionText(c);
            if (action.Length > 0) return action;
            switch (KindOf(c))
            {
                case ChatKind.Bot:
                    return "бот";
                case ChatKind.Private:
                    return _users.TryGetValue(c.UserId, out var u) ? StatusText(u) : "";
                case ChatKind.Channel:
                    return _supergroupMembers.TryGetValue(c.SupergroupId, out var subs) && subs > 0
                        ? Plural(subs, "подписчик", "подписчика", "подписчиков") : "канал";
                default:
                    var members = c.SupergroupId != 0
                        ? _supergroupMembers.GetValueOrDefault(c.SupergroupId)
                        : _basicGroupMembers.GetValueOrDefault(c.BasicGroupId);
                    return members > 0 ? Plural(members, "участник", "участника", "участников") : "группа";
            }
        }
    }

    /// <summary>Notification settings of a chat as TDLib sent them (null if unknown).</summary>
    public string? NotificationSettingsJson(long chatId)
    {
        lock (_gate) return _chats.TryGetValue(chatId, out var c) && c.NotifJson.Length > 0 ? c.NotifJson : null;
    }

    public MessageItem ParseMessage(JsonElement m)
    {
        var sender = "";
        long senderId = 0;
        var senderPhoto = 0;
        if (m.TryGet("sender_id", out var s))
        {
            if (s.TdType() == "messageSenderUser")
            {
                senderId = s.Long("user_id");
                sender = UserName(senderId);
                lock (_gate) senderPhoto = _users.TryGetValue(senderId, out var su) ? su.PhotoFileId : 0;
            }
            else
            {
                senderId = s.Long("chat_id");
                sender = ChatTitle(senderId);
                lock (_gate) senderPhoto = _chats.TryGetValue(senderId, out var sc) ? sc.PhotoFileId : 0;
            }
        }

        var parsed = m.TryGet("content", out var content)
            ? ContentParser.Parse(content, UserName, sender, RememberFileIfReady)
            : ParsedContent.Empty;
        var isText = m.TryGet("content", out var ct) && ct.TdType() == "messageText";

        long replyTo = 0;
        if (m.TryGet("reply_to", out var rt))
        {
            if (rt.TdType() == "messageReplyToMessage") replyTo = rt.Long("message_id");
        }
        else
        {
            replyTo = m.Long("reply_to_message_id");
        }

        var forward = "";
        if (m.TryGet("forward_info", out var fi) && fi.TryGet("origin", out var origin))
        {
            var from = origin.TdType() switch
            {
                "messageOriginUser" => UserName(origin.Long("sender_user_id")),
                "messageOriginHiddenUser" => origin.Str("sender_name"),
                "messageOriginChat" => ChatTitle(origin.Long("sender_chat_id")),
                "messageOriginChannel" => ChatTitle(origin.Long("chat_id")),
                _ => "",
            };
            forward = from.Length > 0 ? "Переслано от " + from : "Пересланное сообщение";
        }

        var views = 0;
        List<ReactionInfo>? reactions = null;
        if (m.TryGet("interaction_info", out var ii))
        {
            views = ii.Int("view_count");
            reactions = ParseReactions(ii);
        }

        var viaBot = "";
        var viaBotId = m.Long("via_bot_user_id");
        if (viaBotId != 0) viaBot = UserName(viaBotId);

        var media = parsed.Media;
        var photo = media is { Kind: MediaKind.Photo } ? media : null;

        return new MessageItem(
            m.Long("id"), m.Long("chat_id"), m.Long("date"), m.Bool("is_outgoing"),
            sender, parsed.Text, replyTo, forward, m.Long("edit_date") > 0,
            photo?.ThumbFileId ?? 0, photo?.Width ?? 0, photo?.Height ?? 0, senderId, isText,
            parsed.Entities, media, parsed.Link, m.Long("media_album_id"), reactions, views,
            m.Str("author_signature"), parsed.IsService, senderPhoto, m.Bool("is_channel_post"),
            parsed.Preview, viaBot, m.Bool("is_pinned"));
    }

    /// <summary>Reactions of a message from interaction_info (the shape differs between TDLib versions).</summary>
    public static List<ReactionInfo>? ParseReactions(JsonElement interactionInfo)
    {
        if (!interactionInfo.TryGet("reactions", out var r)) return null;
        var arr = r;
        if (r.ValueKind == JsonValueKind.Object && r.TryGet("reactions", out var inner)) arr = inner;
        if (arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<ReactionInfo>();
        foreach (var x in arr.EnumerateArray())
        {
            var emoji = "";
            if (x.TryGet("type", out var t)) emoji = t.TdType() == "reactionTypeEmoji" ? t.Str("emoji") : "★";
            else emoji = x.Str("reaction");
            if (emoji.Length == 0) continue;
            list.Add(new ReactionInfo(emoji, x.Int("total_count"), x.Bool("is_chosen")));
        }
        return list;
    }

    private void RememberFileIfReady(JsonElement file) => RememberFile(file);

    // ---- snapshots -----------------------------------------------------------------------

    private ChatSnapshot Snap(ChatInfo c, bool pinned)
    {
        var kind = KindOf(c);
        var prefix = "";
        if (c.LastMessageId != 0)
        {
            if (c.LastOutgoing) prefix = "Вы: ";
            else if (kind == ChatKind.Group && c.LastSenderUserId != 0
                && _users.TryGetValue(c.LastSenderUserId, out var su) && su.FirstName.Length > 0)
                prefix = su.FirstName + ": ";
        }
        var online = kind == ChatKind.Private && _users.TryGetValue(c.UserId, out var u) && IsOnline(u);
        return new ChatSnapshot(
            c.Id, c.Title, kind, c.Preview, c.LastDate, c.Unread, c.Mentions,
            c.MarkedUnread, c.Muted, c.LastMessageId, pinned,
            c.PhotoFileId, prefix, c.LastOutgoing,
            c.LastOutgoing && c.LastMessageId != 0 && c.ReadOutboxId >= c.LastMessageId,
            online, ActionText(c));
    }

    private ChatKind KindOf(ChatInfo c) => c.TypeName switch
    {
        "chatTypePrivate" or "chatTypeSecret" =>
            _users.TryGetValue(c.UserId, out var u) && u.IsBot ? ChatKind.Bot : ChatKind.Private,
        "chatTypeSupergroup" => c.IsChannel ? ChatKind.Channel : ChatKind.Group,
        _ => ChatKind.Group,
    };

    private string ActionText(ChatInfo c)
    {
        if (c.Actions.Count == 0) return "";
        var now = Environment.TickCount64;
        foreach (var (uid, (label, until)) in c.Actions)
        {
            if (until < now) continue;
            if (KindOf(c) is ChatKind.Private or ChatKind.Bot) return label;
            var name = _users.TryGetValue(uid, out var u) && u.FirstName.Length > 0 ? u.FirstName : "кто-то";
            return name + " " + label;
        }
        return "";
    }

    private static string? ActionLabel(string type) => type switch
    {
        "chatActionTyping" => "печатает…",
        "chatActionRecordingVoiceNote" or "chatActionRecordingVideoNote" or "chatActionRecordingVideo" => "записывает…",
        "chatActionUploadingPhoto" => "отправляет фото…",
        "chatActionUploadingVideo" or "chatActionUploadingDocument" or "chatActionUploadingVoiceNote"
            or "chatActionUploadingVideoNote" => "отправляет файл…",
        "chatActionChoosingSticker" => "выбирает стикер…",
        _ => null,
    };

    private static bool IsOnline(UserInfo u) =>
        u.Status == "online" && u.Time > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static string StatusText(UserInfo u)
    {
        if (IsOnline(u)) return "в сети";
        switch (u.Status)
        {
            case "offline":
            case "online": // expired
                var t = DateTimeOffset.FromUnixTimeSeconds(u.Time).ToLocalTime().DateTime;
                if (t.Date == DateTime.Today) return "был(а) в " + t.ToString("HH:mm");
                if (t.Date == DateTime.Today.AddDays(-1)) return "был(а) вчера в " + t.ToString("HH:mm");
                return "был(а) " + t.ToString("dd.MM.yyyy");
            case "recently": return "был(а) недавно";
            case "week": return "был(а) на этой неделе";
            case "month": return "был(а) в этом месяце";
            default: return "был(а) давно";
        }
    }

    private static string Plural(int n, string one, string few, string many)
    {
        var m100 = n % 100;
        var m10 = n % 10;
        var word = m100 is >= 11 and <= 14 ? many : m10 == 1 ? one : m10 is >= 2 and <= 4 ? few : many;
        return n + " " + word;
    }

    // ---- parsing -------------------------------------------------------------------------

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
            ci.SupergroupId = t.Long("supergroup_id");
            ci.BasicGroupId = t.Long("basic_group_id");
            ci.IsChannel = t.Bool("is_channel");
        }
        ci.PhotoFileId = c.TryGet("photo", out var ph) ? ReadPhoto(ph) : 0;
        ci.Unread = c.Int("unread_count");
        ci.Mentions = c.Int("unread_mention_count");
        ci.MarkedUnread = c.Bool("is_marked_as_unread");
        ci.ReadOutboxId = c.Long("last_read_outbox_message_id");
        if (c.TryGet("notification_settings", out var ns))
        {
            ci.Muted = ns.Int("mute_for") > 0;
            ci.NotifJson = ns.GetRawText();
        }
        SetLastMessage(ci, c);
        SetPositions(ci, c);
    }

    private int ReadPhoto(JsonElement photo)
    {
        if (!photo.TryGet("small", out var small)) return 0;
        RememberFile(small);
        return small.Int("id");
    }

    private void SetLastMessage(ChatInfo ci, JsonElement parent)
    {
        if (parent.TryGet("last_message", out var lm))
        {
            ci.LastMessageId = lm.Long("id");
            ci.LastDate = lm.Long("date");
            ci.LastOutgoing = lm.Bool("is_outgoing");
            ci.LastSenderUserId = lm.TryGet("sender_id", out var s) && s.TdType() == "messageSenderUser"
                ? s.Long("user_id") : 0;
            // Called with _gate held (updates) or from AddChat (also under the lock): read _users directly.
            string Name(long id) => _users.TryGetValue(id, out var u) ? u.Name : "";
            ci.Preview = lm.TryGet("content", out var content)
                ? ContentParser.Preview(content, Name, Name(ci.LastSenderUserId))
                : "";
        }
        else
        {
            ci.LastMessageId = 0;
            ci.LastDate = 0;
            ci.LastOutgoing = false;
            ci.LastSenderUserId = 0;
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
        var first = u.Str("first_name");
        var name = (first + " " + u.Str("last_name")).Trim();
        if (name.Length == 0 && u.TryGet("usernames", out var un)) name = un.Str("editable_username");
        var info = new UserInfo
        {
            Name = name,
            FirstName = first.Length > 0 ? first : name,
            IsBot = u.TryGet("type", out var t) && t.TdType() == "userTypeBot",
        };
        if (u.TryGet("status", out var st)) ReadStatus(info, st);
        if (u.TryGet("profile_photo", out var pp) && pp.TryGet("small", out var small))
        {
            RememberFile(small);
            info.PhotoFileId = small.Int("id");
        }
        _users[u.Long("id")] = info;
    }

    private static void ReadStatus(UserInfo u, JsonElement st)
    {
        switch (st.TdType())
        {
            case "userStatusOnline": u.Status = "online"; u.Time = st.Long("expires"); break;
            case "userStatusOffline": u.Status = "offline"; u.Time = st.Long("was_online"); break;
            case "userStatusRecently": u.Status = "recently"; break;
            case "userStatusLastWeek": u.Status = "week"; break;
            case "userStatusLastMonth": u.Status = "month"; break;
            default: u.Status = "empty"; break;
        }
    }

    private void SetFolders(JsonElement u)
    {
        var list = new List<FolderInfo>();
        if (u.TryGet("chat_folders", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in arr.EnumerateArray())
                list.Add(new FolderInfo(ChatListKey.Folder(f.Int("id")), FolderName(f), FolderIcon(f)));
        }
        var mainAt = Math.Clamp(u.Int("main_chat_list_position"), 0, list.Count);
        list.Insert(mainAt, new FolderInfo(ChatListKey.Main, "Все чаты", "All"));
        list.Add(new FolderInfo(ChatListKey.Archive, "Архив", "Archive"));
        _folders = list;
    }

    private static string FolderIcon(JsonElement f)
    {
        if (!f.TryGet("icon", out var icon)) return "";
        return icon.ValueKind == JsonValueKind.String ? icon.GetString() ?? "" : icon.Str("name");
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
