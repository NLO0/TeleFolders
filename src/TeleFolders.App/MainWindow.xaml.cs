using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly ObservableCollection<FolderRow> _folders = new();
    private readonly ObservableCollection<TabRow> _tabs = new();
    private readonly ObservableCollection<ChatRow> _chats = new();
    private readonly ObservableCollection<MessageRow> _messages = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private TdSession? _session;
    private AuthState _auth = AuthState.Starting;
    private ChatListKey _list = ChatListKey.Main;
    private ChatTab _tab = ChatTab.All;
    private long _openChatId;
    private bool _suppress;

    public MainWindow()
    {
        InitializeComponent();

        var number = 1;
        foreach (ChatTab t in Enum.GetValues(typeof(ChatTab)))
            _tabs.Add(new TabRow(t, number++));

        FolderList.ItemsSource = _folders;
        TabList.ItemsSource = _tabs;
        ChatList.ItemsSource = _chats;
        MessageList.ItemsSource = _messages;

        NamesToggle.IsChecked = _settings.ShowFolderNames;
        _tab = (ChatTab)Math.Clamp(_settings.SelectedTab, 0, _tabs.Count - 1);
        TabList.SelectedIndex = (int)_tab;

        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            RefreshAll();
        };
        Loaded += OnLoaded;
        Closing += (_, _) =>
        {
            _settings.Save();
            _session?.Dispose();
        };
    }

    // ---- startup / login -----------------------------------------------------------------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var api = ApiCredentials.Load();
        if (api is null)
        {
            LoginPrompt.Text = "Не найден файл api.json рядом с TeleFolders.exe.\n" +
                "Положите туда {\"api_id\": 123456, \"api_hash\": \"...\"} со своими значениями с my.telegram.org " +
                "и запустите программу заново.";
            return;
        }

        _session = new TdSession(api, AppSettings.DataDir);
        _session.AuthChanged += (state, hint) => Dispatcher.InvokeAsync(() => OnAuth(state, hint));
        _session.Store.Changed += Schedule;
        _session.Store.FoldersChanged += _ => Schedule();
        _session.Updated += u => Dispatcher.InvokeAsync(() => OnUpdate(u));
        _session.Start();
    }

    private void OnAuth(AuthState state, string? hint)
    {
        _auth = state;
        LoginStatus.Text = "";
        switch (state)
        {
            case AuthState.WaitPhone:
                ShowLogin("Введите номер телефона в международном формате (например, +79001234567).", false);
                break;
            case AuthState.WaitCode:
                ShowLogin("Введите код, пришедший в Telegram.", false);
                break;
            case AuthState.WaitPassword:
                ShowLogin("Введите пароль двухэтапной аутентификации"
                    + (string.IsNullOrEmpty(hint) ? "." : $" (подсказка: {hint})."), true);
                break;
            case AuthState.Ready:
                LoginPanel.Visibility = Visibility.Collapsed;
                RefreshAll();
                break;
            case AuthState.Error:
                LoginStatus.Text = "Ошибка: " + hint;
                break;
            case AuthState.Unsupported:
                LoginPrompt.Text = hint ?? "Этот шаг входа не поддерживается.";
                LoginInput.Visibility = PasswordInput.Visibility = LoginButton.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void ShowLogin(string prompt, bool password)
    {
        LoginPanel.Visibility = Visibility.Visible;
        LoginPrompt.Text = prompt;
        LoginInput.Visibility = password ? Visibility.Collapsed : Visibility.Visible;
        PasswordInput.Visibility = password ? Visibility.Visible : Visibility.Collapsed;
        LoginButton.Visibility = Visibility.Visible;
        LoginInput.Clear();
        PasswordInput.Clear();
        if (password) PasswordInput.Focus(); else LoginInput.Focus();
    }

    private void LoginInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) LoginButton_Click(sender, e);
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        LoginButton.IsEnabled = false;
        LoginStatus.Text = "";
        try
        {
            switch (_auth)
            {
                case AuthState.WaitPhone: await _session.SubmitPhoneAsync(LoginInput.Text.Trim()); break;
                case AuthState.WaitCode: await _session.SubmitCodeAsync(LoginInput.Text.Trim()); break;
                case AuthState.WaitPassword: await _session.SubmitPasswordAsync(PasswordInput.Password); break;
            }
        }
        catch (Exception ex)
        {
            LoginStatus.Text = ex.Message;
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }

    // ---- list refresh --------------------------------------------------------------------

    private void Schedule() => Dispatcher.InvokeAsync(() =>
    {
        if (!_timer.IsEnabled) _timer.Start();
    });

    private void RefreshAll()
    {
        if (_session is null || _auth != AuthState.Ready) return;
        var store = _session.Store;
        _suppress = true;
        try
        {
            SyncFolders(store);

            foreach (var t in _tabs) t.SetBadge(store.UnreadChats(_list, t.Tab));

            SyncChats(store.Query(_list, _tab));
            var open = _chats.FirstOrDefault(c => c.Id == _openChatId);
            if (!ReferenceEquals(ChatList.SelectedItem, open)) ChatList.SelectedItem = open;
        }
        finally
        {
            _suppress = false;
        }
    }

    private void SyncFolders(ChatStore store)
    {
        var hidden = new HashSet<string>(_settings.HiddenFolders);
        var wanted = store.Folders()
            .Where(f => f.Key.Kind == ChatListKind.Main || !hidden.Contains(f.Key.StorageKey))
            .ToList();

        var same = wanted.Count == _folders.Count
            && wanted.Select(f => f.Key).SequenceEqual(_folders.Select(r => r.Key));
        if (!same)
        {
            _folders.Clear();
            foreach (var f in wanted)
                _folders.Add(new FolderRow(f.Key, f.Name) { ShowName = _settings.ShowFolderNames });
        }

        for (var i = 0; i < _folders.Count; i++)
        {
            _folders[i].Name = wanted[i].Name;
            _folders[i].SetBadge(store.UnreadChats(_folders[i].Key, _tab));
        }

        if (!_folders.Any(r => r.Key == _list)) _list = ChatListKey.Main;
        var current = _folders.FirstOrDefault(r => r.Key == _list);
        if (!ReferenceEquals(FolderList.SelectedItem, current)) FolderList.SelectedItem = current;
    }

    private void SyncChats(IReadOnlyList<ChatSnapshot> src)
    {
        var ids = new HashSet<long>(src.Select(s => s.Id));
        for (var i = _chats.Count - 1; i >= 0; i--)
            if (!ids.Contains(_chats[i].Id)) _chats.RemoveAt(i);

        for (var i = 0; i < src.Count; i++)
        {
            var s = src[i];
            if (i < _chats.Count && _chats[i].Id == s.Id)
            {
                _chats[i].Update(s);
                continue;
            }
            var at = -1;
            for (var j = i + 1; j < _chats.Count; j++)
            {
                if (_chats[j].Id == s.Id) { at = j; break; }
            }
            if (at >= 0)
            {
                _chats.Move(at, i);
                _chats[i].Update(s);
            }
            else
            {
                _chats.Insert(i, new ChatRow(s));
            }
        }
    }

    // ---- selection: folders, tabs, chats -------------------------------------------------

    private void FolderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (FolderList.SelectedItem is FolderRow row && row.Key != _list)
        {
            _list = row.Key;
            RefreshAll();
        }
    }

    private void TabList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (TabList.SelectedItem is TabRow row && row.Tab != _tab)
        {
            _tab = row.Tab;
            _settings.SelectedTab = (int)_tab;
            RefreshAll();
        }
    }

    private async void ChatList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        if (ChatList.SelectedItem is ChatRow row) await OpenChatAsync(row);
    }

    private void SelectTab(int index)
    {
        if (index >= 0 && index < _tabs.Count) TabList.SelectedIndex = index;
    }

    // ---- hotkeys and mouse -------------------------------------------------------------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Alt)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key >= Key.D1 && key <= Key.D6)
            {
                SelectTab(key - Key.D1);
                e.Handled = true;
            }
            else if (key >= Key.NumPad1 && key <= Key.NumPad6)
            {
                SelectTab(key - Key.NumPad1);
                e.Handled = true;
            }
            else if (key == Key.R && _session is not null && _auth == AuthState.Ready)
            {
                // Alt+R: everything currently shown (active folder ∩ active tab).
                ReadChats(_session.Store.Query(_list, _tab));
                e.Handled = true;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    private static T? RowAt<T>(ItemsControl list, object source) where T : class
    {
        if (source is not DependencyObject d) return null;
        var container = ItemsControl.ContainerFromElement(list, d) as FrameworkElement;
        return container?.DataContext as T;
    }

    // Middle click on a folder: mark as read what the folder badge counts (folder ∩ current tab).
    private void FolderList_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _session is null) return;
        if (RowAt<FolderRow>(FolderList, e.OriginalSource) is { } row)
        {
            ReadChats(_session.Store.Query(row.Key, _tab));
            e.Handled = true;
        }
    }

    // Middle click on a tab: mark as read that type inside the current folder.
    private void TabList_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _session is null) return;
        if (RowAt<TabRow>(TabList, e.OriginalSource) is { } row)
        {
            ReadChats(_session.Store.Query(_list, row.Tab));
            e.Handled = true;
        }
    }

    private void FolderList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_session is null) return;
        if (RowAt<FolderRow>(FolderList, e.OriginalSource) is not { } row) return;

        var menu = new ContextMenu();
        menu.Items.Add(Item("Прочитать всё", () => ReadChats(_session.Store.Query(row.Key, _tab))));
        if (row.Key.Kind != ChatListKind.Main)
        {
            menu.Items.Add(Item("Скрыть из панели", () => SetFolderHidden(row.Key, true)));
        }
        else
        {
            var hidden = new HashSet<string>(_settings.HiddenFolders);
            foreach (var f in _session.Store.Folders())
            {
                if (f.Key.Kind != ChatListKind.Main && hidden.Contains(f.Key.StorageKey))
                {
                    var key = f.Key;
                    menu.Items.Add(Item("Показать папку: " + f.Name, () => SetFolderHidden(key, false)));
                }
            }
        }
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void SetFolderHidden(ChatListKey key, bool hidden)
    {
        _settings.HiddenFolders.Remove(key.StorageKey);
        if (hidden)
        {
            _settings.HiddenFolders.Add(key.StorageKey);
            if (_list == key) _list = ChatListKey.Main;
        }
        _settings.Save();
        RefreshAll();
    }

    private void NamesToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowFolderNames = NamesToggle.IsChecked == true;
        foreach (var f in _folders) f.ShowName = _settings.ShowFolderNames;
        _settings.Save();
    }

    private void ReadChats(IReadOnlyList<ChatSnapshot> chats)
    {
        if (_session is null) return;
        _ = ChatActions.MarkReadAsync(_session.Client, chats);
    }

    // ---- open chat, messages -------------------------------------------------------------

    private async Task OpenChatAsync(ChatRow row)
    {
        if (_session is null || row.Id == _openChatId) return;

        var previous = _openChatId;
        var id = row.Id;
        _openChatId = id;
        _messages.Clear();
        ChatTitle.Text = row.Title;
        StatusText.Text = "";

        try
        {
            if (previous != 0) _ = _session.CloseChatAsync(previous);
            await _session.OpenChatAsync(id);
            var history = await _session.GetHistoryAsync(id);
            if (_openChatId != id) return;

            foreach (var m in history) _messages.Add(new MessageRow(m));
            ScrollToEnd();
            await _session.ViewMessagesAsync(id, history.Where(m => !m.IsOutgoing).TakeLast(30).Select(m => m.Id));
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void ScrollToEnd()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_messages.Count > 0) MessageList.ScrollIntoView(_messages[^1]);
        }, DispatcherPriority.Background);
    }

    private void OnUpdate(JsonElement u)
    {
        if (_session is null || _openChatId == 0) return;
        switch (u.TdType())
        {
            case "updateNewMessage":
                if (u.TryGet("message", out var m) && m.Long("chat_id") == _openChatId)
                {
                    _messages.Add(new MessageRow(_session.Store.ParseMessage(m)));
                    ScrollToEnd();
                    if (!m.Bool("is_outgoing") && IsActive)
                        _ = _session.ViewMessagesAsync(_openChatId, new[] { m.Long("id") });
                }
                break;

            case "updateMessageSendSucceeded":
                if (u.TryGet("message", out var sent) && sent.Long("chat_id") == _openChatId)
                {
                    var oldId = u.Long("old_message_id");
                    var row = _messages.FirstOrDefault(r => r.Id == oldId);
                    if (row is not null) row.Update(_session.Store.ParseMessage(sent));
                }
                break;

            case "updateDeleteMessages":
                if (u.Long("chat_id") == _openChatId && u.Bool("is_permanent")
                    && u.TryGet("message_ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    var gone = new HashSet<long>();
                    foreach (var x in ids.EnumerateArray())
                    {
                        if (x.ValueKind == JsonValueKind.Number) gone.Add(x.GetInt64());
                        else if (x.ValueKind == JsonValueKind.String && long.TryParse(x.GetString(), out var n)) gone.Add(n);
                    }
                    for (var i = _messages.Count - 1; i >= 0; i--)
                        if (gone.Contains(_messages[i].Id)) _messages.RemoveAt(i);
                }
                break;
        }
    }

    private async Task SendAsync()
    {
        var text = MessageInput.Text.Trim();
        if (_session is null || _openChatId == 0 || text.Length == 0) return;
        MessageInput.Clear();
        try
        {
            await _session.SendTextAsync(_openChatId, text);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendAsync();

    private async void MessageInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            await SendAsync();
        }
    }
}
