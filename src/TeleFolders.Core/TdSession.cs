using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeleFolders.Core;

public enum AuthState { Starting, WaitPhone, WaitCode, WaitPassword, Ready, Unsupported, Error, Closed }

/// <summary>TDLib client + authorization flow + chat store.</summary>
public sealed class TdSession : IDisposable
{
    private readonly ApiCredentials _api;
    private readonly string _dataDir;
    private readonly HashSet<ChatListKey> _loadStarted = new();

    public TdClient Client { get; }
    public ChatStore Store { get; } = new();
    public AuthState State { get; private set; } = AuthState.Starting;

    /// <summary>Raised on the receiver thread: new state and an optional hint/error text.</summary>
    public event Action<AuthState, string?>? AuthChanged;
    /// <summary>Raised on the receiver thread for every non-authorization update (after the store).</summary>
    public event Action<JsonElement>? Updated;

    public TdSession(ApiCredentials api, string dataDir)
    {
        _api = api;
        _dataDir = dataDir;
        Client = new TdClient();
        Client.Update += OnUpdate;
        Store.FoldersChanged += folders =>
        {
            if (State == AuthState.Ready)
                foreach (var f in folders) StartLoad(f.Key);
        };
    }

    public void Start() => Client.Start();

    private void SetState(AuthState state, string? hint = null)
    {
        State = state;
        AuthChanged?.Invoke(state, hint);
    }

    private void OnUpdate(JsonElement u)
    {
        if (u.TdType() == "updateAuthorizationState")
        {
            if (u.TryGet("authorization_state", out var s)) _ = HandleAuthAsync(s);
            return;
        }
        Store.Apply(u);
        Updated?.Invoke(u);
    }

    private async Task HandleAuthAsync(JsonElement s)
    {
        try
        {
            switch (s.TdType())
            {
                case "authorizationStateWaitTdlibParameters":
                    await Client.RequestAsync(new JsonObject
                    {
                        ["@type"] = "setTdlibParameters",
                        ["use_test_dc"] = false,
                        ["database_directory"] = Path.Combine(_dataDir, "db"),
                        ["files_directory"] = Path.Combine(_dataDir, "files"),
                        ["database_encryption_key"] = "",
                        ["use_file_database"] = true,
                        ["use_chat_info_database"] = true,
                        ["use_message_database"] = true,
                        ["use_secret_chats"] = false,
                        ["api_id"] = _api.ApiId,
                        ["api_hash"] = _api.ApiHash,
                        ["system_language_code"] = "ru",
                        ["device_model"] = "Desktop",
                        ["system_version"] = Environment.OSVersion.VersionString,
                        ["application_version"] = "0.1",
                    });
                    break;
                case "authorizationStateWaitPhoneNumber":
                    SetState(AuthState.WaitPhone);
                    break;
                case "authorizationStateWaitCode":
                    SetState(AuthState.WaitCode);
                    break;
                case "authorizationStateWaitPassword":
                    SetState(AuthState.WaitPassword, s.Str("password_hint"));
                    break;
                case "authorizationStateReady":
                    SetState(AuthState.Ready);
                    foreach (var f in Store.Folders()) StartLoad(f.Key);
                    break;
                case "authorizationStateClosed":
                    SetState(AuthState.Closed);
                    break;
                case "authorizationStateLoggingOut":
                case "authorizationStateClosing":
                    break;
                default:
                    SetState(AuthState.Unsupported,
                        "Этот шаг входа не поддерживается (" + s.TdType() + "). " +
                        "Для новых аккаунтов сначала войдите в официальном клиенте.");
                    break;
            }
        }
        catch (Exception ex)
        {
            SetState(AuthState.Error, ex.Message);
        }
    }

    public Task SubmitPhoneAsync(string phone) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "setAuthenticationPhoneNumber",
        ["phone_number"] = phone,
    });

    public Task SubmitCodeAsync(string code) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "checkAuthenticationCode",
        ["code"] = code,
    });

    public Task SubmitPasswordAsync(string password) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "checkAuthenticationPassword",
        ["password"] = password,
    });

    // ---- chat lists ----------------------------------------------------------------------

    private void StartLoad(ChatListKey key)
    {
        lock (_loadStarted)
        {
            if (!_loadStarted.Add(key)) return;
        }
        _ = Task.Run(() => LoadListAsync(key));
    }

    private async Task LoadListAsync(ChatListKey key)
    {
        // loadChats fails with 404 once the whole list has been loaded.
        for (var i = 0; i < 2000; i++)
        {
            try
            {
                await Client.RequestAsync(new JsonObject
                {
                    ["@type"] = "loadChats",
                    ["chat_list"] = key.ToTd(),
                    ["limit"] = 100,
                });
            }
            catch (Exception)
            {
                break;
            }
        }
    }

    // ---- messages ------------------------------------------------------------------------

    public Task OpenChatAsync(long chatId) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "openChat",
        ["chat_id"] = chatId,
    });

    public Task CloseChatAsync(long chatId) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "closeChat",
        ["chat_id"] = chatId,
    });

    public Task ViewMessagesAsync(long chatId, IEnumerable<long> messageIds)
    {
        var ids = new JsonArray();
        foreach (var id in messageIds) ids.Add(id);
        if (ids.Count == 0) return Task.CompletedTask;
        return Client.RequestAsync(new JsonObject
        {
            ["@type"] = "viewMessages",
            ["chat_id"] = chatId,
            ["message_ids"] = ids,
            ["source"] = new JsonObject { ["@type"] = "messageSourceChatHistory" },
            ["force_read"] = true,
        });
    }

    private static JsonObject? ReplyTo(long replyToMessageId) => replyToMessageId == 0
        ? null
        : new JsonObject { ["@type"] = "inputMessageReplyToMessage", ["message_id"] = replyToMessageId };

    /// <summary>Composer text with **bold**, __italic__, `code`, ... markers -> TDLib formattedText.</summary>
    private static JsonObject Text(string text)
    {
        var (plain, entities) = TextMarkup.Parse(text);
        return TextEntities.ToTd(plain, entities);
    }

    public Task SendTextAsync(long chatId, string text, long replyToMessageId = 0)
    {
        var req = new JsonObject
        {
            ["@type"] = "sendMessage",
            ["chat_id"] = chatId,
            ["input_message_content"] = new JsonObject
            {
                ["@type"] = "inputMessageText",
                ["text"] = Text(text),
            },
        };
        if (ReplyTo(replyToMessageId) is { } reply) req["reply_to"] = reply;
        return Client.RequestAsync(req);
    }

    public static readonly HashSet<string> PhotoExtensions = new() { ".jpg", ".jpeg", ".png", ".bmp", ".webp" };
    public static readonly HashSet<string> VideoExtensions = new() { ".mp4", ".mov", ".m4v", ".mkv", ".avi", ".webm" };
    public static readonly HashSet<string> AudioExtensions = new() { ".mp3", ".m4a", ".flac", ".ogg", ".oga", ".opus", ".wav" };

    /// <summary>Sends a local file: images as photos, videos as videos, music as audio, the rest as documents.</summary>
    public Task SendFileAsync(long chatId, string path, string caption = "", long replyToMessageId = 0,
        bool asDocument = false)
    {
        var file = new JsonObject { ["@type"] = "inputFileLocal", ["path"] = path };
        var ext = Path.GetExtension(path).ToLowerInvariant();
        JsonObject content;
        if (!asDocument && PhotoExtensions.Contains(ext))
            content = new JsonObject { ["@type"] = "inputMessagePhoto", ["photo"] = file, ["caption"] = Text(caption) };
        else if (!asDocument && VideoExtensions.Contains(ext))
            content = new JsonObject
            {
                ["@type"] = "inputMessageVideo",
                ["video"] = file,
                ["supports_streaming"] = true,
                ["caption"] = Text(caption),
            };
        else if (!asDocument && AudioExtensions.Contains(ext))
            content = new JsonObject { ["@type"] = "inputMessageAudio", ["audio"] = file, ["caption"] = Text(caption) };
        else
            content = new JsonObject { ["@type"] = "inputMessageDocument", ["document"] = file, ["caption"] = Text(caption) };

        var req = new JsonObject
        {
            ["@type"] = "sendMessage",
            ["chat_id"] = chatId,
            ["input_message_content"] = content,
        };
        if (ReplyTo(replyToMessageId) is { } reply) req["reply_to"] = reply;
        return Client.RequestAsync(req);
    }

    public Task ForwardMessagesAsync(long toChatId, long fromChatId, IEnumerable<long> messageIds)
    {
        var ids = new JsonArray();
        foreach (var id in messageIds) ids.Add(id);
        return Client.RequestAsync(new JsonObject
        {
            ["@type"] = "forwardMessages",
            ["chat_id"] = toChatId,
            ["from_chat_id"] = fromChatId,
            ["message_ids"] = ids,
            ["send_copy"] = false,
            ["remove_caption"] = false,
        });
    }

    public Task PinMessageAsync(long chatId, long messageId, bool pin) => Client.RequestAsync(pin
        ? new JsonObject
        {
            ["@type"] = "pinChatMessage",
            ["chat_id"] = chatId,
            ["message_id"] = messageId,
            ["disable_notification"] = false,
            ["only_for_self"] = false,
        }
        : new JsonObject
        {
            ["@type"] = "unpinChatMessage",
            ["chat_id"] = chatId,
            ["message_id"] = messageId,
        });

    public async Task<string> GetMessageLinkAsync(long chatId, long messageId)
    {
        var res = await Client.RequestAsync(new JsonObject
        {
            ["@type"] = "getMessageLink",
            ["chat_id"] = chatId,
            ["message_id"] = messageId,
            ["for_album"] = false,
            ["in_message_thread"] = false,
        });
        return res.Str("link");
    }

    /// <summary>Marks a voice note / video note / other content as opened (like listening in the official client).</summary>
    public Task OpenMessageContentAsync(long chatId, long messageId) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "openMessageContent",
        ["chat_id"] = chatId,
        ["message_id"] = messageId,
    });

    /// <summary>Adds or removes the user's reaction. Returns when TDLib has accepted it.</summary>
    public Task SetReactionAsync(long chatId, long messageId, string emoji, bool add)
    {
        var type = new JsonObject { ["@type"] = "reactionTypeEmoji", ["emoji"] = emoji };
        return Client.RequestAsync(add
            ? new JsonObject
            {
                ["@type"] = "addMessageReaction",
                ["chat_id"] = chatId,
                ["message_id"] = messageId,
                ["reaction_type"] = type,
                ["is_big"] = false,
                ["update_recent_reactions"] = true,
            }
            : new JsonObject
            {
                ["@type"] = "removeMessageReaction",
                ["chat_id"] = chatId,
                ["message_id"] = messageId,
                ["reaction_type"] = type,
            });
    }

    /// <summary>Finds a public chat by @username and returns its id (0 if there is none).</summary>
    public async Task<long> FindPublicChatAsync(string username)
    {
        try
        {
            var chat = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "searchPublicChat",
                ["username"] = username.TrimStart('@'),
            });
            Store.AddChat(chat);
            return chat.Long("id");
        }
        catch (TdException)
        {
            return 0;
        }
    }

    public async Task<long> OpenPrivateChatAsync(long userId)
    {
        try
        {
            var chat = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "createPrivateChat",
                ["user_id"] = userId,
                ["force"] = false,
            });
            Store.AddChat(chat);
            return chat.Long("id");
        }
        catch (TdException)
        {
            return 0;
        }
    }

    public Task EditTextAsync(long chatId, long messageId, string text) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "editMessageText",
        ["chat_id"] = chatId,
        ["message_id"] = messageId,
        ["input_message_content"] = new JsonObject
        {
            ["@type"] = "inputMessageText",
            ["text"] = Text(text),
        },
    });

    public Task DeleteMessageAsync(long chatId, long messageId) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "deleteMessages",
        ["chat_id"] = chatId,
        ["message_ids"] = new JsonArray { messageId },
        ["revoke"] = true,
    });

    public Task SetOnlineAsync(bool online) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "setOption",
        ["name"] = "online",
        ["value"] = new JsonObject { ["@type"] = "optionValueBoolean", ["value"] = online },
    });

    public async Task<MessageItem?> GetMessageAsync(long chatId, long messageId)
    {
        try
        {
            var res = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "getMessage",
                ["chat_id"] = chatId,
                ["message_id"] = messageId,
            });
            return Store.ParseMessage(res);
        }
        catch (TdException)
        {
            return null;
        }
    }

    /// <summary>
    /// A page of history, oldest first. fromMessageId = 0 means the latest messages;
    /// otherwise messages older than it (or, with a negative offset, around it).
    /// </summary>
    public async Task<List<MessageItem>> GetHistoryAsync(
        long chatId, long fromMessageId = 0, int offset = 0, int limit = 50)
    {
        var result = new List<MessageItem>();
        // The first getChatHistory call may return only a few locally cached messages.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var res = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "getChatHistory",
                ["chat_id"] = chatId,
                ["from_message_id"] = fromMessageId,
                ["offset"] = offset,
                ["limit"] = limit,
                ["only_local"] = false,
            });
            result.Clear();
            if (res.TryGet("messages", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var m in arr.EnumerateArray()) result.Add(Store.ParseMessage(m));
            if (fromMessageId != 0 || result.Count >= 20 || result.Count == 0 && attempt == 2) break;
            await Task.Delay(300);
        }
        result.Reverse();
        return result;
    }

    // ---- files ---------------------------------------------------------------------------

    private readonly Dictionary<int, Task<string?>> _downloads = new();

    /// <summary>Local path of a file, downloading it first when needed (null if unavailable).</summary>
    public Task<string?> GetFileAsync(int fileId)
    {
        if (fileId == 0) return Task.FromResult<string?>(null);
        if (Store.TryGetFile(fileId, out var cached) && File.Exists(cached))
            return Task.FromResult<string?>(cached);
        lock (_downloads)
        {
            if (_downloads.TryGetValue(fileId, out var running)) return running;
            var task = DownloadAsync(fileId);
            _downloads[fileId] = task;
            return task;
        }
    }

    private async Task<string?> DownloadAsync(int fileId)
    {
        try
        {
            await Task.Yield();
            var file = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "downloadFile",
                ["file_id"] = fileId,
                ["priority"] = 16,
                ["offset"] = 0,
                ["limit"] = 0,
                ["synchronous"] = true,
            });
            Store.RememberFile(file);
            return Store.TryGetFile(fileId, out var path) ? path : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            lock (_downloads) _downloads.Remove(fileId);
        }
    }

    // ---- search --------------------------------------------------------------------------

    public async Task<SearchResults> SearchAsync(string query, CancellationToken ct)
    {
        var ids = new List<long>();
        foreach (var type in new[] { "searchChats", "searchChatsOnServer" })
        {
            try
            {
                var res = await Client.RequestAsync(new JsonObject
                {
                    ["@type"] = type,
                    ["query"] = query,
                    ["limit"] = 30,
                }, ct);
                if (res.TryGet("chat_ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var x in arr.EnumerateArray())
                    {
                        var id = x.AsLong();
                        if (id != 0 && !ids.Contains(id)) ids.Add(id);
                    }
            }
            catch (TdException) { }
        }
        await EnsureChatsAsync(ids, ct);

        var chats = new List<ChatSnapshot>();
        foreach (var id in ids)
            if (Store.GetSnapshot(id) is { } snap) chats.Add(snap);

        var messages = new List<SearchMessageHit>();
        try
        {
            var res = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "searchMessages",
                ["chat_list"] = new JsonObject { ["@type"] = "chatListMain" },
                ["query"] = query,
                ["offset"] = "",
                ["limit"] = 30,
                ["min_date"] = 0,
                ["max_date"] = 0,
            }, ct);
            if (res.TryGet("messages", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var found = arr.EnumerateArray().ToList();
                await EnsureChatsAsync(found.Select(m => m.Long("chat_id")).Distinct().ToList(), ct);
                foreach (var m in found)
                {
                    var item = Store.ParseMessage(m);
                    if (Store.GetSnapshot(item.ChatId) is { } chat) messages.Add(new SearchMessageHit(chat, item));
                }
            }
        }
        catch (TdException) { }

        return new SearchResults(chats, messages);
    }

    private async Task EnsureChatsAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        foreach (var id in ids)
        {
            if (id == 0 || Store.HasChat(id)) continue;
            try
            {
                var chat = await Client.RequestAsync(new JsonObject { ["@type"] = "getChat", ["chat_id"] = id }, ct);
                Store.AddChat(chat);
            }
            catch (TdException) { }
        }
    }

    public void Dispose() => Client.Dispose();
}
