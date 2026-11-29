using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

public partial class MainWindow
{
    private long _openChatId;
    private int _openToken;
    private bool _hasMoreOlder = true;
    private bool _loadingOlder;
    private bool _atLatest = true;
    private ChatKind _openKind = ChatKind.Private;
    private DateTime? _lastDay;
    private long _readOutbox;
    private MessageRow? _replyTo;
    private MessageRow? _editing;
    private CancellationTokenSource? _searchCts;

    // ---- opening a chat ------------------------------------------------------------------

    private async Task OpenChatAsync(long chatId, long aroundMessageId = 0, bool force = false)
    {
        if (_session is null) return;
        var sameChat = chatId == _openChatId;
        if (sameChat && aroundMessageId == 0 && !force) return;

        var token = ++_openToken;
        try
        {
            if (!sameChat)
            {
                if (_openChatId != 0) _ = _session.CloseChatAsync(_openChatId);
                _audio.Stop();
                _openChatId = chatId;
                _openKind = _session.Store.GetSnapshot(chatId)?.Kind ?? ChatKind.Private;
                EndComposerMode();
                _messages.Clear();
                _lastDay = null;
                _hasMoreOlder = true;
                StatusText.Text = "";
                UpdateHeader();
                await _session.OpenChatAsync(chatId);
            }

            var history = aroundMessageId != 0
                ? await _session.GetHistoryAsync(chatId, aroundMessageId, -20, 40)
                : await _session.GetHistoryAsync(chatId);
            if (token != _openToken) return;

            _messages.Clear();
            _lastDay = null;
            _hasMoreOlder = true;
            _atLatest = aroundMessageId == 0;
            AppendRows(history);
            _readOutbox = _session.Store.ReadOutboxId(chatId);
            UpdateTicks();

            if (aroundMessageId != 0)
                JumpTo(aroundMessageId);
            else
                ScrollToEnd();
            UpdateToBottomButton();

            if (aroundMessageId == 0)
                await _session.ViewMessagesAsync(chatId, history.Where(m => !m.IsOutgoing).TakeLast(30).Select(m => m.Id));
        }
        catch (Exception ex)
        {
            if (token == _openToken) StatusText.Text = ex.Message;
        }
    }

    private void CloseChat()
    {
        if (_openChatId != 0) _ = _session?.CloseChatAsync(_openChatId);
        _audio.Stop();
        _openChatId = 0;
        _openToken++;
        _messages.Clear();
        _lastDay = null;
        EndComposerMode();
        _header.Update(0, "Выберите чат", 0, "");
        ToBottomButton.Visibility = Visibility.Collapsed;
        _suppress = true;
        ChatList.SelectedItem = null;
        _suppress = false;
    }

    private void UpdateHeader()
    {
        if (_session is null || _openChatId == 0) return;
        var snap = _session.Store.GetSnapshot(_openChatId);
        _header.Update(_openChatId, snap?.Title ?? "", snap?.PhotoFileId ?? 0, _session.Store.Subtitle(_openChatId));
    }

    // ---- message rows --------------------------------------------------------------------

    private MessageRow NewRow(MessageItem m) => new(m, _openKind);

    private MessageRow? LastMessageRow() =>
        _messages.Count > 0 && !_messages[^1].IsSeparator ? _messages[^1] : null;

    private void AppendRows(IEnumerable<MessageItem> items)
    {
        foreach (var m in items)
        {
            // Pictures of one album arrive as separate messages: collect them in one bubble.
            if (m.AlbumId != 0 && LastMessageRow() is { } prev && prev.AlbumId == m.AlbumId && m.Media is not null)
            {
                prev.AddAlbumItem(m);
                continue;
            }
            var day = Fmt.Day(m.Date);
            if (_lastDay != day)
            {
                _messages.Add(MessageRow.Separator(m.Date));
                _lastDay = day;
            }
            var row = NewRow(m);
            _messages.Add(row);
            Hydrate(row);
        }
        Regroup();
    }

    private int PrependRows(List<MessageItem> older)
    {
        var rows = new List<MessageRow>();
        DateTime? prev = null;
        foreach (var m in older)
        {
            if (m.AlbumId != 0 && m.Media is not null && rows.Count > 0 && !rows[^1].IsSeparator && rows[^1].AlbumId == m.AlbumId)
            {
                rows[^1].AddAlbumItem(m);
                prev = Fmt.Day(m.Date);
                continue;
            }
            var day = Fmt.Day(m.Date);
            if (prev != day) rows.Add(MessageRow.Separator(m.Date));
            rows.Add(NewRow(m));
            prev = day;
        }

        var top = _messages.FirstOrDefault(r => !r.IsSeparator);
        var merged = false;
        if (rows.Count > 0 && !rows[^1].IsSeparator && rows[^1].AlbumId != 0 && top is not null && top.AlbumId == rows[^1].AlbumId)
        {
            foreach (var item in rows[^1].Items) top.AddAlbumItem(item);
            rows.RemoveAt(rows.Count - 1);
            // The day separator in front of the merged row is already on top of the list.
            if (rows.Count > 0 && rows[^1].IsSeparator) rows.RemoveAt(rows.Count - 1);
            merged = true;
        }
        // The separator of the day that is already on top would be duplicated.
        if (!merged && _messages.Count > 0 && _messages[0].IsSeparator && prev == _messages[0].Day)
            _messages.RemoveAt(0);

        for (var i = 0; i < rows.Count; i++) _messages.Insert(i, rows[i]);
        foreach (var r in rows) if (!r.IsSeparator) Hydrate(r);
        Regroup();
        return rows.Count;
    }

    /// <summary>Consecutive messages of one sender are drawn as a group: one name, one avatar, tight spacing.</summary>
    private void Regroup()
    {
        for (var i = 0; i < _messages.Count; i++)
        {
            var row = _messages[i];
            if (row.IsSeparator) continue;
            var prev = i > 0 ? _messages[i - 1] : null;
            var next = i + 1 < _messages.Count ? _messages[i + 1] : null;
            row.SetGroup(!SameGroup(prev, row), !SameGroup(row, next));
        }
    }

    private static bool SameGroup(MessageRow? a, MessageRow? b) =>
        a is { IsSeparator: false, IsService: false } && b is { IsSeparator: false, IsService: false }
        && a.SenderId == b.SenderId && a.IsOutgoing == b.IsOutgoing && Math.Abs(b.Date - a.Date) < 300;

    private void CleanSeparators()
    {
        for (var i = _messages.Count - 1; i >= 0; i--)
        {
            if (!_messages[i].IsSeparator) continue;
            var lonely = i == _messages.Count - 1 || _messages[i + 1].IsSeparator;
            if (lonely) _messages.RemoveAt(i);
        }
        _lastDay = _messages.LastOrDefault(r => !r.IsSeparator)?.Day;
    }

    private void Hydrate(MessageRow row)
    {
        if (row.ReplyToId != 0) _ = LoadReplyAsync(row);
        row.SetRead(row.IsOutgoing && row.MaxId <= _readOutbox);
    }

    private async Task LoadReplyAsync(MessageRow row)
    {
        if (_session is null) return;
        var id = row.ReplyToId;
        var local = _messages.FirstOrDefault(r => r.Contains(id))?.Items.FirstOrDefault(i => i.Id == id);
        var original = local;
        if (original is null)
        {
            try { original = await _session.GetMessageAsync(_openChatId, id); }
            catch { }
        }
        if (original is null)
        {
            row.SetReply("", "Сообщение недоступно");
            return;
        }
        row.SetReply(original.IsOutgoing ? "Вы" : original.Sender, FirstLine(original.Preview));
    }

    private static string FirstLine(string text)
    {
        var i = text.IndexOf('\n');
        return i >= 0 ? text[..i] : text;
    }

    private void UpdateTicks()
    {
        foreach (var r in _messages)
            if (!r.IsSeparator && r.IsOutgoing) r.SetRead(r.MaxId <= _readOutbox);
    }

    // ---- scrolling -----------------------------------------------------------------------

    private ScrollViewer? MessageScroll() => FindChild<ScrollViewer>(MessageList);

    private static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private bool AtBottom()
    {
        var sv = MessageScroll();
        return sv is null || sv.VerticalOffset >= sv.ScrollableHeight - 1;
    }

    private void UpdateToBottomButton()
    {
        ToBottomButton.Visibility = _openChatId != 0 && (!_atLatest || !AtBottom())
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScrollToEnd()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_messages.Count > 0) MessageList.ScrollIntoView(_messages[^1]);
        }, DispatcherPriority.Background);
    }

    private void JumpTo(long messageId)
    {
        var row = _messages.FirstOrDefault(r => r.Contains(messageId));
        if (row is null) return;
        Dispatcher.InvokeAsync(() => MessageList.ScrollIntoView(row), DispatcherPriority.Background);
        row.SetHighlight(true);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            row.SetHighlight(false);
        };
        timer.Start();
    }

    private void MessageList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateToBottomButton();
        if (e.VerticalChange < 0 && e.VerticalOffset <= 1 && !_loadingOlder && _hasMoreOlder && _openChatId != 0)
            _ = LoadOlderAsync();
    }

    private async void ToBottom_Click(object sender, RoutedEventArgs e)
    {
        if (_openChatId == 0) return;
        if (_atLatest) ScrollToEnd();
        else await OpenChatAsync(_openChatId, 0, force: true);
    }

    private async Task LoadOlderAsync()
    {
        if (_session is null) return;
        var first = _messages.FirstOrDefault(r => !r.IsSeparator);
        if (first is null) return;

        _loadingOlder = true;
        var token = _openToken;
        try
        {
            var older = await _session.GetHistoryAsync(_openChatId, first.Id, 0, 40);
            if (token != _openToken) return;
            if (older.Count == 0)
            {
                _hasMoreOlder = false;
                return;
            }
            var inserted = PrependRows(older);
            // Keep the reader at the same message: it moved down by the number of inserted rows.
            MessageScroll()?.ScrollToVerticalOffset(inserted);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            _loadingOlder = false;
        }
    }

    // ---- live updates --------------------------------------------------------------------

    private void OnUpdate(JsonElement u)
    {
        if (_session is null) return;

        var type = u.TdType();
        if (type == "updateFile")
        {
            if (u.TryGet("file", out var file)) Media.NotifyFile(file);
            return;
        }

        if (type == "updateNotificationGroup")
        {
            foreach (var n in NotificationParser.Parse(u, _session.Store))
            {
                if (IsActive && n.ChatId == _openChatId) continue;
                _notifier.Show(n.ChatId, n.Title, n.Body);
            }
            return;
        }

        if (_openChatId == 0) return;
        switch (type)
        {
            case "updateNewMessage":
                if (u.TryGet("message", out var m) && m.Long("chat_id") == _openChatId && _atLatest)
                {
                    var wasAtBottom = AtBottom();
                    var item = _session.Store.ParseMessage(m);
                    AppendRows(new[] { item });
                    if (wasAtBottom || item.IsOutgoing) ScrollToEnd();
                    if (!item.IsOutgoing && IsActive)
                        _ = _session.ViewMessagesAsync(_openChatId, new[] { item.Id });
                }
                break;

            case "updateMessageSendSucceeded":
                if (u.TryGet("message", out var sent) && sent.Long("chat_id") == _openChatId)
                {
                    var oldId = u.Long("old_message_id");
                    var row = _messages.FirstOrDefault(r => r.Contains(oldId));
                    row?.Update(_session.Store.ParseMessage(sent), oldId);
                }
                break;

            case "updateMessageContent":
            case "updateMessageEdited":
                if (u.Long("chat_id") == _openChatId) _ = RefreshMessageAsync(u.Long("message_id"));
                break;

            case "updateMessageInteractionInfo":
                if (u.Long("chat_id") == _openChatId && u.TryGet("interaction_info", out var ii))
                {
                    var id = u.Long("message_id");
                    _messages.FirstOrDefault(r => r.Contains(id))?.SetInteraction(id, ii.Int("view_count"), ChatStore.ParseReactions(ii));
                }
                break;

            case "updateMessageIsPinned":
                if (u.Long("chat_id") == _openChatId)
                {
                    var id = u.Long("message_id");
                    _messages.FirstOrDefault(r => r.Contains(id))?.SetPinned(u.Bool("is_pinned"));
                }
                break;

            case "updateChatReadOutbox":
                if (u.Long("chat_id") == _openChatId)
                {
                    _readOutbox = u.Long("last_read_outbox_message_id");
                    UpdateTicks();
                }
                break;

            case "updateDeleteMessages":
                if (u.Long("chat_id") == _openChatId && u.Bool("is_permanent")
                    && u.TryGet("message_ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    foreach (var gone in ids.EnumerateArray().Select(x => x.AsLong()))
                    {
                        var row = _messages.FirstOrDefault(r => r.Contains(gone));
                        if (row is not null && !row.RemoveItem(gone)) _messages.Remove(row);
                    }
                    CleanSeparators();
                    Regroup();
                }
                break;
        }
    }

    private async Task RefreshMessageAsync(long messageId)
    {
        if (_session is null) return;
        var row = _messages.FirstOrDefault(r => r.Contains(messageId));
        if (row is null) return;
        var item = await _session.GetMessageAsync(_openChatId, messageId);
        if (item is not null) row.Update(item);
    }

    // ---- clicks inside messages ----------------------------------------------------------

    private static T? Context<T>(object sender) where T : class =>
        (sender as FrameworkElement)?.DataContext as T;

    private async void Tile_Click(object sender, MouseButtonEventArgs e)
    {
        if (Context<MediaTile>(sender) is not { } tile) return;
        e.Handled = true;
        await OpenTileAsync(tile);
    }

    private async Task OpenTileAsync(MediaTile tile)
    {
        switch (tile.Kind)
        {
            case MediaKind.Photo:
            case MediaKind.Video:
            case MediaKind.Animation:
            case MediaKind.VideoNote:
                if (tile.Failed) tile.Retry();
                await OpenViewerAsync(tile);
                break;
            case MediaKind.Document:
            {
                var path = await tile.EnsureFileAsync();
                if (path is not null) Media.OpenExternal(path);
                break;
            }
            case MediaKind.Audio:
            case MediaKind.Voice:
                await _audio.ToggleAsync(tile);
                break;
            case MediaKind.Location:
                Media.OpenUrl("https://www.google.com/maps?q="
                    + tile.Info.Lat.ToString(System.Globalization.CultureInfo.InvariantCulture) + ","
                    + tile.Info.Lon.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
        }
    }

    private void Reply_Click(object sender, MouseButtonEventArgs e)
    {
        if (Context<MessageRow>(sender) is not { } row || row.ReplyToId == 0) return;
        e.Handled = true;
        if (_messages.Any(r => r.Contains(row.ReplyToId))) JumpTo(row.ReplyToId);
        else _ = OpenChatAsync(_openChatId, row.ReplyToId);
    }

    private async void Link_Click(object sender, MouseButtonEventArgs e)
    {
        if (Context<MessageRow>(sender) is not { } row || row.LinkUrl.Length == 0) return;
        e.Handled = true;
        await OpenLinkAsync(row.LinkUrl);
    }

    private async void Reaction_Click(object sender, MouseButtonEventArgs e)
    {
        if (_session is null || Context<ReactionChip>(sender) is not { } chip) return;
        e.Handled = true;
        // The chip does not know its message: find the row that holds it.
        var row = _messages.FirstOrDefault(r => r.Reactions.Contains(chip));
        if (row is null) return;
        try { await _session.SetReactionAsync(_openChatId, row.MaxId, chip.Emoji, !chip.Info.Chosen); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private static readonly Regex TelegramLink = new(
        @"^https?://(?:www\.)?(?:t|telegram)\.me/([A-Za-z][A-Za-z0-9_]{3,31})(?:/(\d+))?/?(?:\?.*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> ReservedLinks = new(StringComparer.OrdinalIgnoreCase)
    {
        "joinchat", "addstickers", "addemoji", "share", "proxy", "socks", "setlanguage", "login", "boost", "addtheme", "invoice",
    };

    private async Task OpenLinkAsync(string url)
    {
        if (!url.Contains("://") && !url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) url = "http://" + url;
        var m = TelegramLink.Match(url);
        if (m.Success && _session is not null && !ReservedLinks.Contains(m.Groups[1].Value))
        {
            var chatId = await _session.FindPublicChatAsync(m.Groups[1].Value);
            if (chatId != 0)
            {
                long.TryParse(m.Groups[2].Value, out var messageId);
                await OpenChatAsync(chatId, messageId);
                return;
            }
        }
        Media.OpenUrl(url);
    }

    private async void OnEntityClicked(string type, string value)
    {
        if (_session is null) return;
        try
        {
            switch (type)
            {
                case "url":
                case "textlink":
                    await OpenLinkAsync(value);
                    break;
                case "email":
                    Media.OpenUrl("mailto:" + value);
                    break;
                case "phone":
                    Clipboard.SetText(value);
                    StatusText.Text = "Номер скопирован";
                    break;
                case "mention":
                {
                    var id = await _session.FindPublicChatAsync(value);
                    if (id != 0) await OpenChatAsync(id);
                    break;
                }
                case "mentionname":
                    if (long.TryParse(value, out var userId))
                    {
                        var id = await _session.OpenPrivateChatAsync(userId);
                        if (id != 0) await OpenChatAsync(id);
                    }
                    break;
                case "hashtag":
                    SearchBox.Text = value;
                    SearchBox.Focus();
                    SearchBox.CaretIndex = SearchBox.Text.Length;
                    break;
                case "command":
                    if (_openChatId != 0) await _session.SendTextAsync(_openChatId, value);
                    break;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    // ---- composer: send, reply, edit, attach ---------------------------------------------

    private void StartReply(MessageRow row)
    {
        EndComposerMode();
        _replyTo = row;
        ReplyBarText.Text = "Ответ" + (row.Sender.Length > 0 ? " " + row.Sender : "") + ": "
            + FirstLine(row.Item?.Preview ?? row.Text);
        ReplyBar.Visibility = Visibility.Visible;
        MessageInput.Focus();
    }

    private void StartEdit(MessageRow row)
    {
        EndComposerMode();
        _editing = row;
        ReplyBarText.Text = "Редактирование: " + FirstLine(row.Text);
        ReplyBar.Visibility = Visibility.Visible;
        // Formatting is shown as markers (**bold**, __italic__, ...) so it survives the edit.
        MessageInput.Text = TextMarkup.ToMarkers(row.Text, row.RichText.Entities);
        MessageInput.CaretIndex = MessageInput.Text.Length;
        MessageInput.Focus();
    }

    /// <summary>Leaves reply/edit mode. Returns true if there was one.</summary>
    private bool EndComposerMode()
    {
        var was = _replyTo is not null || _editing is not null;
        if (_editing is not null) MessageInput.Clear();
        _replyTo = null;
        _editing = null;
        ReplyBar.Visibility = Visibility.Collapsed;
        return was;
    }

    private void ReplyCancel_Click(object sender, RoutedEventArgs e) => EndComposerMode();

    private void MessageInput_TextChanged(object sender, TextChangedEventArgs e) =>
        MessagePlaceholder.Visibility = MessageInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private async Task SendAsync()
    {
        var text = MessageInput.Text.Trim();
        if (_session is null || _openChatId == 0 || text.Length == 0) return;
        var chatId = _openChatId;
        var editing = _editing;
        var replyTo = _replyTo?.MaxId ?? 0;
        MessageInput.Clear();
        EndComposerMode();
        try
        {
            if (editing is not null)
                await _session.EditTextAsync(chatId, editing.Id, text);
            else
                await _session.SendTextAsync(chatId, text, replyTo);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void SendButton_Click(object sender, RoutedEventArgs e) => await SendAsync();

    private void WrapSelection(string open, string close)
    {
        var tb = MessageInput;
        var start = tb.SelectionStart;
        var length = tb.SelectionLength;
        tb.SelectedText = open + tb.SelectedText + close;
        if (length == 0) tb.CaretIndex = start + open.Length;
        else
        {
            tb.SelectionStart = start + open.Length;
            tb.SelectionLength = length;
        }
    }

    private async void MessageInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.B: WrapSelection("**", "**"); e.Handled = true; return;
                case Key.I: WrapSelection("__", "__"); e.Handled = true; return;
                case Key.U: WrapSelection("<u>", "</u>"); e.Handled = true; return;
                case Key.K:
                {
                    e.Handled = true;
                    var url = Dialogs.Ask(this, "Ссылка", "Адрес ссылки (https://…):", "https://");
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        var label = MessageInput.SelectedText.Length > 0 ? MessageInput.SelectedText : url;
                        MessageInput.SelectedText = "[" + label + "](" + url + ")";
                    }
                    return;
                }
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            switch (e.Key)
            {
                case Key.X: WrapSelection("~~", "~~"); e.Handled = true; return;
                case Key.M: WrapSelection("`", "`"); e.Handled = true; return;
                case Key.P: WrapSelection("||", "||"); e.Handled = true; return;
                case Key.N:
                {
                    // Clear formatting: drop the markers of the selection (or of everything).
                    var all = MessageInput.SelectionLength == 0;
                    var source = all ? MessageInput.Text : MessageInput.SelectedText;
                    var plain = TextMarkup.Parse(source).Text;
                    if (all) MessageInput.Text = plain; else MessageInput.SelectedText = plain;
                    e.Handled = true;
                    return;
                }
            }
        }

        if (e.Key == Key.Up && mods == ModifierKeys.None && MessageInput.Text.Length == 0)
        {
            // Up in an empty field edits the last own text message, like in the official client.
            var last = _messages.LastOrDefault(r => !r.IsSeparator && r.IsOutgoing && r.Item?.IsText == true);
            if (last is not null) { StartEdit(last); e.Handled = true; }
            return;
        }

        if (e.Key == Key.Enter && !mods.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            await SendAsync();
        }
    }

    // Files and pictures from the clipboard are offered for sending; plain text pastes as usual.
    private void MessageInput_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetDataPresent(DataFormats.Text) || e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
        string[]? files = null;
        if (e.DataObject.GetDataPresent(DataFormats.FileDrop))
            files = e.DataObject.GetData(DataFormats.FileDrop) as string[];
        else if (e.DataObject.GetDataPresent(DataFormats.Bitmap) && Clipboard.ContainsImage())
        {
            try
            {
                var image = Clipboard.GetImage();
                if (image is not null)
                {
                    var path = Path.Combine(Path.GetTempPath(), "telefolders-paste-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                    using (var stream = File.Create(path)) encoder.Save(stream);
                    files = new[] { path };
                }
            }
            catch { }
        }
        if (files is null || files.Length == 0) return;
        e.CancelCommand();
        var answer = MessageBox.Show(this, "Отправить в чат: " + (files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + " файл(ов)") + "?",
            "Отправка", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) _ = SendFilesAsync(files);
    }

    private async Task SendFilesAsync(IEnumerable<string> paths)
    {
        if (_session is null || _openChatId == 0) return;
        var caption = MessageInput.Text.Trim();
        var replyTo = _replyTo?.MaxId ?? 0;
        var chatId = _openChatId;
        MessageInput.Clear();
        EndComposerMode();
        try
        {
            foreach (var path in paths.Where(File.Exists))
            {
                await _session.SendFileAsync(chatId, path, caption, replyTo);
                caption = "";
                replyTo = 0;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void AttachButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _openChatId == 0) return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Прикрепить файл" };
        if (dialog.ShowDialog(this) != true) return;
        await SendFilesAsync(dialog.FileNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _openChatId != 0 && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_openChatId == 0 || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        await SendFilesAsync(files);
    }

    // ---- message context menu ------------------------------------------------------------

    private void MessageList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_session is null) return;
        var row = RowAt<MessageRow>(MessageList, e.OriginalSource);
        if (row is null || row.IsSeparator) return;

        var menu = new ContextMenu();
        menu.Items.Add(Item("Ответить", () => StartReply(row)));

        var reactions = new MenuItem { Header = "Реакция" };
        foreach (var emoji in new[] { "👍", "❤\uFE0F", "🔥", "🎉", "😁", "😢", "👎" })
        {
            var em = emoji;
            reactions.Items.Add(Item(em, () => _ = ReactAsync(row, em)));
        }
        menu.Items.Add(reactions);

        if (row.Text.Length > 0)
            menu.Items.Add(Item("Копировать текст", () => Clipboard.SetText(row.Text)));
        menu.Items.Add(Item("Копировать ссылку", () => _ = CopyLinkAsync(row)));
        if (row.Tiles.FirstOrDefault(t => t.Info.FileId != 0 && t.Kind != MediaKind.Sticker) is { } saveTile)
            menu.Items.Add(Item("Сохранить как…", () => _ = SaveTileAsync(saveTile)));
        if (row.IsOutgoing && row.Item?.IsText == true)
            menu.Items.Add(Item("Изменить", () => StartEdit(row)));
        menu.Items.Add(Item(row.Pinned ? "Открепить" : "Закрепить", () => _ = PinAsync(row)));
        menu.Items.Add(Item("Переслать…", () => _ = ForwardAsync(row)));
        menu.Items.Add(Item("Удалить", () => _ = DeleteAsync(row)));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private async Task ReactAsync(MessageRow row, string emoji)
    {
        if (_session is null) return;
        var chosen = row.Reactions.Any(r => r.Emoji == emoji && r.Info.Chosen);
        try { await _session.SetReactionAsync(_openChatId, row.MaxId, emoji, !chosen); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task CopyLinkAsync(MessageRow row)
    {
        if (_session is null) return;
        try
        {
            var link = await _session.GetMessageLinkAsync(_openChatId, row.Id);
            if (link.Length > 0) Clipboard.SetText(link);
        }
        catch (Exception ex) { StatusText.Text = "Ссылка недоступна: " + ex.Message; }
    }

    private async Task PinAsync(MessageRow row)
    {
        if (_session is null) return;
        try { await _session.PinMessageAsync(_openChatId, row.Id, !row.Pinned); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task ForwardAsync(MessageRow row)
    {
        if (_session is null) return;
        var chats = _session.Store.Query(ChatListKey.Main, ChatTab.All);
        var target = Dialogs.PickChat(this, chats, "Переслать в…");
        if (target == 0) return;
        try { await _session.ForwardMessagesAsync(target, _openChatId, row.Items.Select(i => i.Id)); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task DeleteAsync(MessageRow row)
    {
        if (_session is null) return;
        try
        {
            foreach (var item in row.Items.ToList())
                await _session.DeleteMessageAsync(_openChatId, item.Id);
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private async Task SaveTileAsync(MediaTile tile)
    {
        var path = await tile.EnsureFileAsync();
        if (path is null) { StatusText.Text = "Не удалось загрузить файл"; return; }
        var name = tile.Info.FileName.Length > 0 ? tile.Info.FileName
            : tile.Kind.ToString().ToLowerInvariant() + Path.GetExtension(path);
        var dialog = new SaveFileDialog { FileName = name, Title = "Сохранить как" };
        if (dialog.ShowDialog(this) != true) return;
        try { File.Copy(path, dialog.FileName, true); }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    // ---- search --------------------------------------------------------------------------

    private bool SearchActive => SearchBox.Text.Trim().Length > 0;

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchClear.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        _searchCts?.Cancel();
        if (query.Length == 0)
        {
            _results.Clear();
            SearchList.Visibility = Visibility.Collapsed;
            TabList.Visibility = Visibility.Visible;
            ChatList.Visibility = Visibility.Visible;
            return;
        }

        SearchList.Visibility = Visibility.Visible;
        TabList.Visibility = Visibility.Collapsed;
        ChatList.Visibility = Visibility.Collapsed;
        if (_session is null) return;

        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(300, cts.Token);
            var found = await _session.SearchAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            FillResults(found);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void FillResults(SearchResults found)
    {
        _results.Clear();
        if (found.Chats.Count > 0)
        {
            _results.Add(SearchRow.Header("Чаты и контакты"));
            foreach (var c in found.Chats) _results.Add(new SearchRow(c, c.Preview, 0, c.LastDate));
        }
        if (found.Messages.Count > 0)
        {
            _results.Add(SearchRow.Header("Сообщения"));
            foreach (var hit in found.Messages)
            {
                var who = hit.Message.IsOutgoing ? "Вы" : hit.Message.Sender;
                var text = FirstLine(hit.Message.Preview);
                _results.Add(new SearchRow(hit.Chat, (who.Length > 0 ? who + ": " : "") + text,
                    hit.Message.Id, hit.Message.Date));
            }
        }
        if (_results.Count == 0) _results.Add(SearchRow.Header("Ничего не найдено"));
    }

    private async void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || SearchList.SelectedItem is not SearchRow row) return;
        _suppress = true;
        SearchList.SelectedItem = null;
        _suppress = false;
        if (row.IsHeader) return;
        await OpenChatAsync(row.ChatId, row.MessageId);
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e) => SearchBox.Clear();
}
