using System.Collections.ObjectModel;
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
    private readonly ObservableCollection<SearchRow> _results = new();
    private readonly HeaderInfo _header = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Notifier _notifier = new();
    private readonly AudioController _audio = new();

    private TdSession? _session;
    private AuthState _auth = AuthState.Starting;
    private ChatListKey _list = ChatListKey.Main;
    private ChatTab _tab = ChatTab.All;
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
        SearchList.ItemsSource = _results;
        HeaderPanel.DataContext = _header;

        NamesToggle.IsChecked = _settings.ShowFolderNames;
        _tab = (ChatTab)Math.Clamp(_settings.SelectedTab, 0, _tabs.Count - 1);
        TabList.SelectedIndex = (int)_tab;

        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            RefreshAll();
        };
        MessageList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(MessageList_ScrollChanged));

        RichTextBlock.EntityClicked += OnEntityClicked;
        Media.FileProgress += OnViewerProgress;
        _audio.Started += tile =>
        {
            if (tile.Kind is MediaKind.Voice or MediaKind.VideoNote && _session is not null)
                _ = _session.OpenMessageContentAsync(tile.Message.ChatId, tile.MessageId);
        };
        MessageInput.AddHandler(DataObject.PastingEvent, new DataObjectPastingEventHandler(MessageInput_Pasting));

        Loaded += OnLoaded;
        Activated += (_, _) => SetOnline(true);
        Deactivated += (_, _) => SetOnline(false);
        _notifier.TrayClicked += ShowWindow;
        _notifier.NotificationClicked += chatId =>
        {
            ShowWindow();
            _ = OpenChatAsync(chatId);
        };
        Closing += (_, _) =>
        {
            _settings.Save();
            _audio.Stop();
            _notifier.Dispose();
            _session?.Dispose();
        };
    }

    private void ShowWindow()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void SetOnline(bool online)
    {
        if (_session is null || _auth != AuthState.Ready) return;
        _ = _session.SetOnlineAsync(online).ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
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
        Media.Session = _session;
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
                SetOnline(IsActive);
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
            foreach (var t in _tabs) t.SetBadge(store.Unread(_list, t.Tab));

            SyncChats(store.Query(_list, _tab));
            var open = _chats.FirstOrDefault(c => c.Id == _openChatId);
            if (!ReferenceEquals(ChatList.SelectedItem, open)) ChatList.SelectedItem = open;
        }
        finally
        {
            _suppress = false;
        }
        UpdateHeader();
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
                _folders.Add(new FolderRow(f.Key, f.Name, f.Icon) { ShowName = _settings.ShowFolderNames });
        }

        for (var i = 0; i < _folders.Count; i++)
        {
            _folders[i].Name = wanted[i].Name;
            _folders[i].Icon = wanted[i].Icon;
            _folders[i].SetBadge(store.Unread(_folders[i].Key, _tab));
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
        if (ChatList.SelectedItem is ChatRow row) await OpenChatAsync(row.Id);
    }

    private void SelectTab(int index)
    {
        if (index >= 0 && index < _tabs.Count) TabList.SelectedIndex = index;
    }

    private void SelectFolder(int index)
    {
        if (index >= 0 && index < _folders.Count) FolderList.SelectedIndex = index;
    }

    // ---- mouse: folders and tabs ---------------------------------------------------------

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

    private void ChatList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_session is null || RowAt<ChatRow>(ChatList, e.OriginalSource) is not { } row) return;
        var s = row.Snapshot;
        var td = _session.Client;
        var menu = new ContextMenu();
        menu.Items.Add(Item(s.Pinned ? "Открепить" : "Закрепить", () => _ = ChatActions.SetPinnedAsync(td, _list, s.Id, !s.Pinned)));
        menu.Items.Add(Item(s.Muted ? "Включить звук" : "Без звука", () => _ = ChatActions.SetMutedAsync(td, _session.Store, s.Id, !s.Muted)));
        menu.Items.Add(Item(s.IsUnread ? "Отметить прочитанным" : "Отметить непрочитанным",
            () => _ = s.IsUnread ? ChatActions.MarkChatReadAsync(td, s) : ChatActions.SetMarkedUnreadAsync(td, s.Id, true)));
        menu.Items.Add(Item(_list == ChatListKey.Archive ? "Вернуть из архива" : "В архив",
            () => _ = ChatActions.SetArchivedAsync(td, s.Id, _list != ChatListKey.Archive)));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void HeaderMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _openChatId == 0) return;
        var s = _session.Store.GetSnapshot(_openChatId);
        if (s is null) return;
        var menu = new ContextMenu();
        menu.Items.Add(Item(s.Muted ? "Включить уведомления" : "Отключить уведомления",
            () => _ = ChatActions.SetMutedAsync(_session.Client, _session.Store, s.Id, !s.Muted)));
        menu.Items.Add(Item("Закрыть чат", CloseChat));
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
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
}
