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

    public Task SendTextAsync(long chatId, string text) => Client.RequestAsync(new JsonObject
    {
        ["@type"] = "sendMessage",
        ["chat_id"] = chatId,
        ["input_message_content"] = new JsonObject
        {
            ["@type"] = "inputMessageText",
            ["text"] = new JsonObject { ["@type"] = "formattedText", ["text"] = text },
        },
    });

    /// <summary>Latest messages of a chat, oldest first.</summary>
    public async Task<List<MessageItem>> GetHistoryAsync(long chatId, int limit = 50)
    {
        var result = new List<MessageItem>();
        // The first getChatHistory call may return only a few locally cached messages.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var res = await Client.RequestAsync(new JsonObject
            {
                ["@type"] = "getChatHistory",
                ["chat_id"] = chatId,
                ["from_message_id"] = 0,
                ["offset"] = 0,
                ["limit"] = limit,
                ["only_local"] = false,
            });
            result.Clear();
            if (res.TryGet("messages", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var m in arr.EnumerateArray()) result.Add(Store.ParseMessage(m));
            if (result.Count >= 20) break;
            await Task.Delay(300);
        }
        result.Reverse();
        return result;
    }

    public void Dispose() => Client.Dispose();
}
