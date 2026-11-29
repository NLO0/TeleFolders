using System.Text.Json;
using System.Text.Json.Nodes;
using TeleFolders.Core;

var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
    if (!ok) failures++;
}

JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

var store = new ChatStore();
var foldersRaised = 0;
store.FoldersChanged += _ => foldersRaised++;

// users: 1 = person, 2 = bot
store.Apply(J("""{"@type":"updateUser","user":{"id":1,"first_name":"Ivan","last_name":"P","type":{"@type":"userTypeRegular"}}}"""));
store.Apply(J("""{"@type":"updateUser","user":{"id":2,"first_name":"Helper","last_name":"","type":{"@type":"userTypeBot"}}}"""));

// folder 5 "Работа"
store.Apply(J("""{"@type":"updateChatFolders","chat_folders":[{"@type":"chatFolderInfo","id":5,"name":{"@type":"chatFolderName","text":{"@type":"formattedText","text":"Работа"},"animate_custom_emoji":false},"icon":{"@type":"chatFolderIcon","name":"Work"}}],"main_chat_list_position":0}"""));

string Chat(long id, string title, string type, int unread, string order, bool inFolder, long msgId = 100, int mute = 0)
{
    var positions = "{\"@type\":\"chatPosition\",\"list\":{\"@type\":\"chatListMain\"},\"order\":\"" + order + "\",\"is_pinned\":false}";
    if (inFolder)
        positions += ",{\"@type\":\"chatPosition\",\"list\":{\"@type\":\"chatListFolder\",\"chat_folder_id\":5},\"order\":\"" + order + "\",\"is_pinned\":false}";
    return "{\"@type\":\"updateNewChat\",\"chat\":{\"id\":\"" + id + "\",\"title\":\"" + title + "\",\"type\":" + type +
        ",\"unread_count\":" + unread + ",\"unread_mention_count\":0,\"is_marked_as_unread\":false," +
        "\"notification_settings\":{\"mute_for\":" + mute + "},\"last_message\":{\"id\":\"" + msgId + "\",\"date\":1700000000,\"content\":{\"@type\":\"messageText\",\"text\":{\"text\":\"hi\"}}}," +
        "\"positions\":[" + positions + "]}}";
}

store.Apply(J(Chat(10, "Ivan", """{"@type":"chatTypePrivate","user_id":1}""", 3, "900", true)));
store.Apply(J(Chat(11, "Helper", """{"@type":"chatTypePrivate","user_id":2}""", 0, "800", true)));
store.Apply(J(Chat(12, "Family", """{"@type":"chatTypeBasicGroup","basic_group_id":7}""", 1, "700", false)));
store.Apply(J(Chat(13, "News", """{"@type":"chatTypeSupergroup","supergroup_id":9,"is_channel":true}""", 5, "600", true)));
store.Apply(J(Chat(14, "Dev chat", """{"@type":"chatTypeSupergroup","supergroup_id":10,"is_channel":false}""", 0, "500", true, mute: 3600)));

var main = ChatListKey.Main;
var work = ChatListKey.Folder(5);

Check(foldersRaised == 1, "folders event raised");
var folders = store.Folders();
Check(folders.Count == 3 && folders[0].Key == main && folders[1].Name == "Работа" && folders[2].Key == ChatListKey.Archive,
    "folders: main, Работа, archive");

Check(store.Query(main, ChatTab.All).Select(c => c.Id).SequenceEqual(new long[] { 10, 11, 12, 13, 14 }), "main/all ordered by order desc");
Check(store.Query(work, ChatTab.All).Count == 4, "folder has 4 chats");
Check(store.Query(work, ChatTab.Personal).Select(c => c.Id).SequenceEqual(new long[] { 10 }), "folder ∩ Personal");
Check(store.Query(work, ChatTab.Bots).Select(c => c.Id).SequenceEqual(new long[] { 11 }), "folder ∩ Bots");
Check(store.Query(work, ChatTab.Channels).Select(c => c.Id).SequenceEqual(new long[] { 13 }), "folder ∩ Channels");
Check(store.Query(work, ChatTab.Groups).Select(c => c.Id).SequenceEqual(new long[] { 14 }), "folder ∩ Groups (supergroup, not channel)");
Check(store.Query(main, ChatTab.Groups).Select(c => c.Id).OrderBy(x => x).SequenceEqual(new long[] { 12, 14 }), "main ∩ Groups");
Check(store.Query(work, ChatTab.New).Select(c => c.Id).SequenceEqual(new long[] { 10, 13 }), "folder ∩ New (unread)");
Check(store.Unread(main).Chats == 3 && store.Unread(main).AnyUnmuted, "unread chats in main");
Check(store.Unread(work, ChatTab.Personal).Chats == 1, "folder badge respects tab");

// updates
store.Apply(J("""{"@type":"updateChatReadInbox","chat_id":"10","last_read_inbox_message_id":"100","unread_count":0}"""));
Check(store.Query(work, ChatTab.New).Select(c => c.Id).SequenceEqual(new long[] { 13 }), "read chat leaves New tab");
store.Apply(J("""{"@type":"updateChatPosition","chat_id":"13","position":{"@type":"chatPosition","list":{"@type":"chatListFolder","chat_folder_id":5},"order":"0","is_pinned":false}}"""));
Check(store.Query(work, ChatTab.All).All(c => c.Id != 13), "position order 0 removes chat from folder");
Check(store.Query(main, ChatTab.All).Any(c => c.Id == 13), "chat still in main list");
store.Apply(J("""{"@type":"updateChatLastMessage","chat_id":"12","last_message":{"id":"150","date":1700000500,"content":{"@type":"messagePhoto","caption":{"text":"look"}}},"positions":[{"@type":"chatPosition","list":{"@type":"chatListMain"},"order":"1000","is_pinned":false}]}"""));
var first = store.Query(main, ChatTab.All)[0];
Check(first.Id == 12 && first.Preview == "Фото, look" && first.LastMessageId == 150, "last message moves chat up and builds preview");
store.Apply(J("""{"@type":"updateChatIsMarkedAsUnread","chat_id":"11","is_marked_as_unread":true}"""));
Check(store.Query(work, ChatTab.New).Any(c => c.Id == 11), "marked-as-unread counts as New");

// message parsing
var msg = store.ParseMessage(J("""{"id":"5","chat_id":"12","date":1700000000,"is_outgoing":false,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageSticker","sticker":{"emoji":"😀"}}}"""));
Check(msg.Sender == "Ivan P" && msg.Preview == "Стикер 😀" && msg.Media?.Kind == MediaKind.Sticker && !msg.IsOutgoing, "message parsing");


// ---- avatars, indicators, status, typing ------------------------------------------------
store.Apply(J("""{"@type":"updateUser","user":{"id":3,"first_name":"Anna","last_name":"","type":{"@type":"userTypeRegular"},"status":{"@type":"userStatusOnline","expires":4102444800}}}"""));
store.Apply(J("""{"@type":"updateNewChat","chat":{"id":"20","title":"Anna","type":{"@type":"chatTypePrivate","user_id":3},"photo":{"small":{"id":77,"local":{"is_downloading_completed":true,"path":"C:\\a.jpg"}}},"unread_count":0,"last_read_outbox_message_id":"10","notification_settings":{"mute_for":0},"last_message":{"id":"10","date":1700000000,"is_outgoing":true,"sender_id":{"@type":"messageSenderUser","user_id":99},"content":{"@type":"messageText","text":{"text":"hello"}}},"positions":[{"list":{"@type":"chatListMain"},"order":"2000","is_pinned":true}]}}"""));
var anna = store.GetSnapshot(20)!;
Check(anna.PhotoFileId == 77 && store.TryGetFile(77, out var annaPath) && annaPath == "C:\\a.jpg", "chat photo file id and path");
Check(anna.Prefix == "Вы: " && anna.LastOutgoing && anna.LastRead && anna.Online, "outgoing prefix, read tick and online dot");
store.Apply(J("""{"@type":"updateChatReadOutbox","chat_id":"20","last_read_outbox_message_id":"5"}"""));
Check(!store.GetSnapshot(20)!.LastRead, "outbox read marker moves back -> not read");
Check(store.Subtitle(20) == "в сети", "subtitle: online");
store.Apply(J("""{"@type":"updateUserStatus","user_id":"3","status":{"@type":"userStatusRecently"}}"""));
Check(store.Subtitle(20) == "был(а) недавно" && !store.GetSnapshot(20)!.Online, "subtitle: recently");
store.Apply(J("""{"@type":"updateChatAction","chat_id":"20","sender_id":{"@type":"messageSenderUser","user_id":"3"},"action":{"@type":"chatActionTyping"}}"""));
Check(store.Subtitle(20) == "печатает…" && store.GetSnapshot(20)!.Action == "печатает…", "typing shows in subtitle and snapshot");
store.Apply(J("""{"@type":"updateChatAction","chat_id":"20","sender_id":{"@type":"messageSenderUser","user_id":"3"},"action":{"@type":"chatActionCancel"}}"""));
Check(store.GetSnapshot(20)!.Action == "", "typing cancelled");
Check(store.Subtitle(11) == "бот", "bot subtitle");
store.Apply(J("""{"@type":"updateSupergroup","supergroup":{"id":10,"member_count":1234}}"""));
Check(store.Subtitle(14) == "1234 участника" || store.Subtitle(14) == "1234 участников" , "group members count");
store.Apply(J("""{"@type":"updateChatPhoto","chat_id":"20","photo":null}"""));
Check(store.GetSnapshot(20)!.PhotoFileId == 0, "photo removed");

// group prefix with sender first name
store.Apply(J("""{"@type":"updateChatLastMessage","chat_id":"14","last_message":{"id":"300","date":1700000900,"is_outgoing":false,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageText","text":{"text":"yo"}}},"positions":[{"list":{"@type":"chatListMain"},"order":"500","is_pinned":false}]}"""));
Check(store.GetSnapshot(14)!.Prefix == "Ivan: ", "group last message prefix");

// unread summary: muted-only unread
store.Apply(J("""{"@type":"updateChatReadInbox","chat_id":"12","last_read_inbox_message_id":"1","unread_count":0}"""));
store.Apply(J("""{"@type":"updateChatReadInbox","chat_id":"10","last_read_inbox_message_id":"1","unread_count":0}"""));
store.Apply(J("""{"@type":"updateChatIsMarkedAsUnread","chat_id":"11","is_marked_as_unread":false}"""));
store.Apply(J("""{"@type":"updateChatReadInbox","chat_id":"13","last_read_inbox_message_id":"1","unread_count":0}"""));
store.Apply(J("""{"@type":"updateChatReadInbox","chat_id":"14","last_read_inbox_message_id":"1","unread_count":4}"""));
var mutedOnly = store.Unread(main);
Check(mutedOnly.Chats >= 1 && !mutedOnly.AnyUnmuted, "muted-only unread counted but flagged as muted");

// ---- message parsing: reply, forward, photo, edit -------------------------------------------
var rich = store.ParseMessage(J("""{"id":"8","chat_id":"20","date":1700000000,"is_outgoing":true,"edit_date":1700000100,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"reply_to":{"@type":"messageReplyToMessage","chat_id":"20","message_id":"5"},"forward_info":{"origin":{"@type":"messageOriginHiddenUser","sender_name":"Bob"}},"content":{"@type":"messagePhoto","caption":{"text":"pic"},"photo":{"sizes":[{"width":90,"height":60,"photo":{"id":1}},{"width":800,"height":533,"photo":{"id":2}},{"width":2000,"height":1333,"photo":{"id":3}}]}}}"""));
Check(rich.ReplyToId == 5 && rich.Forward == "Переслано от Bob" && rich.Edited && !rich.IsText, "reply/forward/edited/not text");
Check(rich.PhotoFileId == 2 && rich.PhotoWidth == 800 && rich.Text == "pic", "photo size pick (<=1000px) and caption body");


// ---- folder icons ----------------------------------------------------------------------------
Check(folders[1].Icon == "Work" && folders[0].Icon == "All" && folders[2].Icon == "Archive", "folder icon names");

// ---- rich text: entities from TDLib ------------------------------------------------------------
var richText = J("""{"text":"Hello bold link @user","entities":[{"offset":6,"length":4,"type":{"@type":"textEntityTypeBold"}},{"offset":11,"length":4,"type":{"@type":"textEntityTypeTextUrl","url":"https://a.b"}},{"offset":16,"length":5,"type":{"@type":"textEntityTypeMention"}},{"offset":0,"length":1,"type":{"@type":"textEntityTypeBankCardNumber"}}]}""");
var ents = TextEntities.Parse(richText);
Check(ents.Count == 3 && ents[0] == new TextEntity(6, 4, "bold") && ents[1].Type == "textlink" && ents[1].Value == "https://a.b" && ents[2].Type == "mention",
    "entities parsed (unknown skipped)");

// ---- rich text: composer markers -----------------------------------------------------------------
var (plain1, e1) = TextMarkup.Parse("**bold** and __it__ and `code` and ~~s~~ and ||sp|| and <u>u</u>");
Check(plain1 == "bold and it and code and s and sp and u", "markers: plain text");
Check(e1.Select(e => e.Type + ":" + e.Offset + ":" + e.Length).SequenceEqual(new[]
    { "bold:0:4", "italic:9:2", "code:16:4", "strike:25:1", "spoiler:31:2", "underline:38:1" }), "markers: entities and offsets");
var (plain2, e2) = TextMarkup.Parse("**a __b__ c**");
Check(plain2 == "a b c" && e2.Count == 2 && e2[0].Type == "bold" && e2[0].Length == 5 && e2[1].Type == "italic" && e2[1].Offset == 2, "markers: nesting");
var (plain3, e3) = TextMarkup.Parse("snake__case__name and 2 * 3 ** 4 and a || b and `open");
Check(e3.Count == 0 && plain3 == "snake__case__name and 2 * 3 ** 4 and a || b and `open", "markers: no false positives");
var (plain4, e4) = TextMarkup.Parse("see [site](https://example.com) and [no](link)");
Check(plain4 == "see site and [no](link)" && e4.Count == 1 && e4[0].Type == "textlink" && e4[0].Value == "https://example.com", "markers: link");
var (plain5, e5) = TextMarkup.Parse("```\nline1\nline2\n```");
Check(plain5 == "line1\nline2" && e5.Count == 1 && e5[0].Type == "pre", "markers: pre block");
var back = TextMarkup.ToMarkers("bold it", new[] { new TextEntity(0, 4, "bold"), new TextEntity(5, 2, "italic"), new TextEntity(0, 7, "underline") });
Check(back == "<u>**bold** __it__</u>", "entities -> markers");
var (plain6, e6) = TextMarkup.Parse(back);
Check(plain6 == "bold it" && e6.Count == 3, "markers round-trip");
var td = TextEntities.ToTd(plain1, e1);
Check(td["text"]!.ToString() == plain1 && td["entities"]!.AsArray().Count == 6, "formattedText for TDLib");

// ---- media messages ----------------------------------------------------------------------------------
var video = store.ParseMessage(J("""{"id":"30","chat_id":"20","date":1700000000,"is_outgoing":false,"media_album_id":"777","content":{"@type":"messageVideo","caption":{"text":"clip","entities":[]},"video":{"duration":65,"width":1280,"height":720,"file_name":"a.mp4","mime_type":"video/mp4","minithumbnail":{"width":4,"height":3,"data":"/9g="},"thumbnail":{"format":{"@type":"thumbnailFormatJpeg"},"width":320,"height":180,"file":{"id":41,"size":900}},"video":{"id":40,"size":5000000}}}}"""));
Check(video.Media is { Kind: MediaKind.Video, FileId: 40, ThumbFileId: 41, Duration: 65, Width: 1280, Size: 5000000 } && video.Text == "clip" && video.AlbumId == 777 && video.Media.Mini is { Length: 2 }, "video message");
Check(video.Preview == "Видео, clip", "video preview");
var document = store.ParseMessage(J("""{"id":"31","chat_id":"20","date":1700000000,"content":{"@type":"messageDocument","document":{"file_name":"report.pdf","mime_type":"application/pdf","document":{"id":50,"size":123}}}}"""));
Check(document.Media is { Kind: MediaKind.Document, FileId: 50, FileName: "report.pdf" } && document.Preview == "report.pdf", "document message");
var voice = store.ParseMessage(J("""{"id":"32","chat_id":"20","date":1700000000,"content":{"@type":"messageVoiceNote","voice_note":{"duration":7,"mime_type":"audio/ogg","voice":{"id":60,"size":100}}}}"""));
Check(voice.Media is { Kind: MediaKind.Voice, FileId: 60, Duration: 7 } && voice.Preview == "Голосовое сообщение", "voice message");
var tgs = store.ParseMessage(J("""{"id":"33","chat_id":"20","date":1700000000,"content":{"@type":"messageSticker","sticker":{"emoji":"🔥","width":512,"height":512,"format":{"@type":"stickerFormatTgs"},"thumbnail":{"width":128,"height":128,"file":{"id":71}},"sticker":{"id":70}}}}"""));
Check(tgs.Media is { Kind: MediaKind.Sticker, Animated: true, ThumbFileId: 71, FileId: 70 }, "animated sticker uses thumbnail");
var webp = store.ParseMessage(J("""{"id":"34","chat_id":"20","date":1700000000,"content":{"@type":"messageSticker","sticker":{"emoji":"🔥","format":{"@type":"stickerFormatWebp"},"sticker":{"id":80}}}}"""));
Check(webp.Media is { Animated: false, ThumbFileId: 80 }, "webp sticker is shown as is");
var poll = store.ParseMessage(J("""{"id":"35","chat_id":"20","date":1700000000,"content":{"@type":"messagePoll","poll":{"question":{"text":"Q?"},"total_voter_count":2,"options":[{"text":{"text":"A"},"vote_percentage":50,"is_chosen":true},{"text":{"text":"B"},"vote_percentage":50}]}}}"""));
Check(poll.Media is { Kind: MediaKind.Poll, Title: "Q?" } && poll.Media.Subtitle.Contains("◉ A") && poll.Media.Subtitle.Contains("○ B"), "poll message");
var place = store.ParseMessage(J("""{"id":"36","chat_id":"20","date":1700000000,"content":{"@type":"messageLocation","location":{"latitude":60.17,"longitude":24.94}}}"""));
Check(place.Media is { Kind: MediaKind.Location } && Math.Abs(place.Media.Lat - 60.17) < 1e-9, "location message");

// ---- link preview, reactions, service messages ------------------------------------------------------
var link = store.ParseMessage(J("""{"id":"37","chat_id":"20","date":1700000000,"interaction_info":{"view_count":1500,"reactions":{"reactions":[{"type":{"@type":"reactionTypeEmoji","emoji":"👍"},"total_count":3,"is_chosen":true}]}},"content":{"@type":"messageText","text":{"text":"see https://x.y","entities":[{"offset":4,"length":11,"type":{"@type":"textEntityTypeUrl"}}]},"link_preview":{"url":"https://x.y","site_name":"X","title":"Title","description":{"text":"Desc"},"type":{"@type":"linkPreviewTypeArticle","photo":{"sizes":[{"width":300,"height":200,"photo":{"id":90}}]}}}}}"""));
Check(link.Link is { Title: "Title", Description: "Desc", PhotoFileId: 90 } && link.EntityList.Count == 1 && link.Views == 1500, "link preview and views");
Check(link.ReactionList.Count == 1 && link.ReactionList[0] == new ReactionInfo("👍", 3, true), "reactions");
var joined = store.ParseMessage(J("""{"id":"38","chat_id":"14","date":1700000000,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageChatAddMembers","member_user_ids":["1"]}}"""));
Check(joined.IsService && joined.Text == "Ivan P присоединился(-ась)", "service message: joined");
var renamed = store.ParseMessage(J("""{"id":"39","chat_id":"14","date":1700000000,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageChatChangeTitle","title":"New"}}"""));
Check(renamed.IsService && renamed.Text.Contains("«New»"), "service message: title");

// last message preview of a service message uses the sender name
store.Apply(J("""{"@type":"updateChatLastMessage","chat_id":"14","last_message":{"id":"400","date":1700001500,"is_outgoing":false,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageChatDeletePhoto"}},"positions":[{"list":{"@type":"chatListMain"},"order":"450","is_pinned":false}]}"""));
Check(store.GetSnapshot(14)!.Preview == "Ivan P удалил(а) фото", "chat list preview of a service message");

// ---- notifications ---------------------------------------------------------------------------
var notes = NotificationParser.Parse(J("""{"@type":"updateNotificationGroup","notification_group_id":1,"chat_id":"14","added_notifications":[{"id":1,"is_silent":false,"type":{"@type":"notificationTypeNewMessage","message":{"id":"301","chat_id":"14","date":1700001000,"is_outgoing":false,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageText","text":{"text":"ping"}}}}},{"id":2,"is_silent":true,"type":{"@type":"notificationTypeNewMessage","message":{"id":"302","chat_id":"14","date":1700001001,"is_outgoing":false,"content":{"@type":"messageText","text":{"text":"quiet"}}}}}]}"""), store);
Check(notes.Count == 1 && notes[0].Title == "Dev chat" && notes[0].Body == "Ivan P: ping", "notification: group message, silent skipped");
var push = NotificationParser.Parse(J("""{"@type":"updateNotificationGroup","chat_id":"20","added_notifications":[{"id":3,"is_silent":false,"type":{"@type":"notificationTypeNewPushMessage","message_id":"9","sender_name":"Anna","is_outgoing":false,"content":{"@type":"pushMessageContentPhoto","caption":"look"}}}]}"""), store);
Check(push.Count == 1 && push[0].Body == "Фото, look", "notification: push photo");

// mark read
var calls = new List<string>();
var fake = new FakeRequester(calls);
var snaps = new[]
{
    new ChatSnapshot(1, "a", ChatKind.Private, "", 0, 2, 0, false, false, 50, false),
    new ChatSnapshot(2, "b", ChatKind.Group, "", 0, 0, 1, false, false, 60, false),
    new ChatSnapshot(3, "c", ChatKind.Group, "", 0, 0, 0, true, false, 70, false),
    new ChatSnapshot(4, "d", ChatKind.Group, "", 0, 0, 0, false, false, 80, false),
};
await ChatActions.MarkReadAsync(fake, snaps);
Check(calls.Count(x => x == "viewMessages:1") == 1, "viewMessages for unread chat");
Check(calls.Contains("readAllChatMentions:2"), "mentions cleared");
Check(calls.Contains("toggleChatIsMarkedAsUnread:3"), "marked-as-unread cleared");
Check(!calls.Any(x => x.EndsWith(":4")), "read chat untouched");

// settings
var tmp = Path.Combine(Path.GetTempPath(), "tf-settings-" + Guid.NewGuid() + ".json");
new AppSettings { ShowFolderNames = false, HiddenFolders = { "folder:5" }, SelectedTab = 3 }.Save(tmp);
var loaded = AppSettings.Load(tmp);
Check(!loaded.ShowFolderNames && loaded.HiddenFolders.SequenceEqual(new[] { "folder:5" }) && loaded.SelectedTab == 3, "settings round-trip");
File.Delete(tmp);

// mute keeps the other notification settings
store.Apply(J("""{"@type":"updateChatNotificationSettings","chat_id":"20","notification_settings":{"@type":"chatNotificationSettings","use_default_mute_for":true,"mute_for":0,"sound_id":"5"}}"""));
var muteCalls = new List<JsonObject>();
await ChatActions.SetMutedAsync(new CapturingRequester(muteCalls), store, 20, true);
var sent = muteCalls[0]["notification_settings"]!;
Check(sent["mute_for"]!.GetValue<int>() > 0 && sent["use_default_mute_for"]!.GetValue<bool>() == false && sent["sound_id"]!.ToString() == "5", "mute keeps other settings");

Console.WriteLine(failures == 0 ? "ALL OK" : failures + " FAILED");
return failures == 0 ? 0 : 1;

sealed class FakeRequester : ITdRequester
{
    private readonly List<string> _calls;
    public FakeRequester(List<string> calls) => _calls = calls;
    public Task<JsonElement> RequestAsync(JsonObject request, CancellationToken ct = default)
    {
        lock (_calls) _calls.Add(request["@type"] + ":" + request["chat_id"]);
        return Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
    }
}

sealed class CapturingRequester : ITdRequester
{
    private readonly List<JsonObject> _calls;
    public CapturingRequester(List<JsonObject> calls) => _calls = calls;
    public Task<JsonElement> RequestAsync(JsonObject request, CancellationToken ct = default)
    {
        _calls.Add((JsonObject)JsonNode.Parse(request.ToJsonString())!);
        return Task.FromResult(JsonDocument.Parse("{}").RootElement.Clone());
    }
}
