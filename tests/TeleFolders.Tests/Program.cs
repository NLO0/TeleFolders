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
store.Apply(J("""{"@type":"updateChatFolders","chat_folders":[{"@type":"chatFolderInfo","id":5,"name":{"@type":"chatFolderName","text":{"@type":"formattedText","text":"Работа"},"animate_custom_emoji":false}}],"main_chat_list_position":0}"""));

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
Check(store.UnreadChats(main) == 3, "unread chats in main (muted excluded? chat14 has 0 unread)");
Check(store.UnreadChats(work, ChatTab.Personal) == 1, "folder badge respects tab");

// updates
store.Apply(J("""{"@type":"updateChatReadInbox","chat_id":"10","last_read_inbox_message_id":"100","unread_count":0}"""));
Check(store.Query(work, ChatTab.New).Select(c => c.Id).SequenceEqual(new long[] { 13 }), "read chat leaves New tab");
store.Apply(J("""{"@type":"updateChatPosition","chat_id":"13","position":{"@type":"chatPosition","list":{"@type":"chatListFolder","chat_folder_id":5},"order":"0","is_pinned":false}}"""));
Check(store.Query(work, ChatTab.All).All(c => c.Id != 13), "position order 0 removes chat from folder");
Check(store.Query(main, ChatTab.All).Any(c => c.Id == 13), "chat still in main list");
store.Apply(J("""{"@type":"updateChatLastMessage","chat_id":"12","last_message":{"id":"150","date":1700000500,"content":{"@type":"messagePhoto","caption":{"text":"look"}}},"positions":[{"@type":"chatPosition","list":{"@type":"chatListMain"},"order":"1000","is_pinned":false}]}"""));
var first = store.Query(main, ChatTab.All)[0];
Check(first.Id == 12 && first.Preview == "[Фото] look" && first.LastMessageId == 150, "last message moves chat up and builds preview");
store.Apply(J("""{"@type":"updateChatIsMarkedAsUnread","chat_id":"11","is_marked_as_unread":true}"""));
Check(store.Query(work, ChatTab.New).Any(c => c.Id == 11), "marked-as-unread counts as New");

// message parsing
var msg = store.ParseMessage(J("""{"id":"5","chat_id":"12","date":1700000000,"is_outgoing":false,"sender_id":{"@type":"messageSenderUser","user_id":"1"},"content":{"@type":"messageSticker","sticker":{"emoji":"😀"}}}"""));
Check(msg.Sender == "Ivan P" && msg.Text == "[Стикер] 😀" && !msg.IsOutgoing, "message parsing");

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
