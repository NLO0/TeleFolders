using System.Text.Json;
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
    private DateTime? _lastDay;
    private long _readOutbox;
    private MessageRow? _replyTo;
    private MessageRow? _editing;
    private CancellationTokenSource? _searchCts;

    // ---- opening a chat ------------------------------------------------------------------

    private async Task OpenChatAsync(long chatId, long aroundMessageId = 0)
    {
        if (_session is null) return;
        var sameChat = chatId == _openChatId;
        if (sameChat && aroundMessageId == 0) return;

        var token = ++_openToken;
        try
        {
            if (!sameChat)
            {
                if (_openChatId != 0) _ = _session.CloseChatAsync(_openChatId);
                _openChatId = chatId;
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
            AppendRows(history);
            _readOutbox = _session.Store.ReadOutboxId(chatId);
            UpdateTicks();

            if (aroundMessageId != 0)
                JumpTo(aroundMessageId);
            else
                ScrollToEnd();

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
        _openChatId = 0;
        _openToken++;
        _messages.Clear();
        _lastDay = null;
        EndComposerMode();
        _header.Update(0, "Выберите чат", 0, "");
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

    private void AppendRows(IEnumerable<MessageItem> items)
    {
        foreach (var m in items)
        {
            var day = Fmt.Day(m.Date);
            if (_lastDay != day)
            {
                _messages.Add(MessageRow.Separator(m.Date));
                _lastDay = day;
            }
            var row = new MessageRow(m);
            _messages.Add(row);
            Hydrate(row);
        }
    }

    private int PrependRows(List<MessageItem> older)
    {
        var rows = new List<MessageRow>();
        DateTime? prev = null;
        foreach (var m in older)
        {
            var day = Fmt.Day(m.Date);
            if (prev != day) rows.Add(MessageRow.Separator(m.Date));
            rows.Add(new MessageRow(m));
            prev = day;
        }
        // The separator of the day that is already on top would be duplicated.
        if (_messages.Count > 0 && _messages[0].IsSeparator && prev == _messages[0].Day)
            _messages.RemoveAt(0);
        for (var i = 0; i < rows.Count; i++) _messages.Insert(i, rows[i]);
        foreach (var r in rows) if (!r.IsSeparator) Hydrate(r);
        return rows.Count;
    }

    /// <summary>Starts loading the photo and the quoted message of a row.</summary>
    private void Hydrate(MessageRow row)
    {
        if (row.PhotoFileId != 0)
            Media.Load(row.PhotoFileId, 680, img => row.SetPhoto(img));
        if (row.ReplyToId != 0) _ = LoadReplyAsync(row);
        row.SetRead(row.IsOutgoing && row.Id <= _readOutbox);
    }

    private async Task LoadReplyAsync(MessageRow row)
    {
        if (_session is null) return;
        var id = row.ReplyToId;
        var local = _messages.FirstOrDefault(r => r.Id == id);
        MessageItem? original = local?.Item;
        if (original is null)
        {
            try { original = await _session.GetMessageAsync(_openChatId, id); }
            catch { }
        }
        row.ReplyText = original is null
            ? "Сообщение недоступно"
            : (original.Sender.Length > 0 ? original.Sender + ": " : "") + FirstLine(original.Text);
    }

    private static string FirstLine(string text)
    {
        var i = text.IndexOf('\n');
        return i >= 0 ? text[..i] : text;
    }

    private void UpdateTicks()
    {
        foreach (var r in _messages)
            if (!r.IsSeparator && r.IsOutgoing) r.SetRead(r.Id <= _readOutbox);
    }

    // ---- scrolling -----------------------------------------------------------------------

    private ScrollViewer? MessageScroll()
    {
        DependencyObject? d = MessageList;
        return FindChild<ScrollViewer>(d);
    }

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

    private void ScrollToEnd()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_messages.Count > 0) MessageList.ScrollIntoView(_messages[^1]);
        }, DispatcherPriority.Background);
    }

    private void JumpTo(long messageId)
    {
        var row = _messages.FirstOrDefault(r => r.Id == messageId);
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
        if (e.VerticalChange < 0 && e.VerticalOffset <= 1 && !_loadingOlder && _hasMoreOlder && _openChatId != 0)
            _ = LoadOlderAsync();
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

        if (u.TdType() == "updateNotificationGroup")
        {
            foreach (var n in NotificationParser.Parse(u, _session.Store))
            {
                if (IsActive && n.ChatId == _openChatId) continue;
                _notifier.Show(n.ChatId, n.Title, n.Body);
            }
            return;
        }

        if (_openChatId == 0) return;
        switch (u.TdType())
        {
            case "updateNewMessage":
                if (u.TryGet("message", out var m) && m.Long("chat_id") == _openChatId)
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
                    var row = _messages.FirstOrDefault(r => r.Id == oldId);
                    row?.Replace(_session.Store.ParseMessage(sent));
                }
                break;

            case "updateMessageContent":
                if (u.Long("chat_id") == _openChatId && u.TryGet("new_content", out var content))
                {
                    var id = u.Long("message_id");
                    _messages.FirstOrDefault(r => r.Id == id)?.SetText(MessageText.Body(content));
                }
                break;

            case "updateMessageEdited":
                if (u.Long("chat_id") == _openChatId)
                {
                    var id = u.Long("message_id");
                    _messages.FirstOrDefault(r => r.Id == id)?.MarkEdited();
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
                    var gone = new HashSet<long>(ids.EnumerateArray().Select(x => x.AsLong()));
                    for (var i = _messages.Count - 1; i >= 0; i--)
                        if (gone.Contains(_messages[i].Id)) _messages.RemoveAt(i);
                }
                break;
        }
    }

    // ---- composer: send, reply, edit, attach ---------------------------------------------

    private void StartReply(MessageRow row)
    {
        EndComposerMode();
        _replyTo = row;
        ReplyBarText.Text = "Ответ" + (row.Sender.Length > 0 ? " " + row.Sender : "") + ": " + FirstLine(row.Text);
        ReplyBar.Visibility = Visibility.Visible;
        MessageInput.Focus();
    }

    private void StartEdit(MessageRow row)
    {
        EndComposerMode();
        _editing = row;
        ReplyBarText.Text = "Редактирование: " + FirstLine(row.Text);
        ReplyBar.Visibility = Visibility.Visible;
        MessageInput.Text = row.Text;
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

    private async Task SendAsync()
    {
        var text = MessageInput.Text.Trim();
        if (_session is null || _openChatId == 0 || text.Length == 0) return;
        var chatId = _openChatId;
        var editing = _editing;
        var replyTo = _replyTo?.Id ?? 0;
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

    private async void MessageInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            await SendAsync();
        }
    }

    private async void AttachButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _openChatId == 0) return;
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Прикрепить файл" };
        if (dialog.ShowDialog(this) != true) return;

        var caption = MessageInput.Text.Trim();
        var replyTo = _replyTo?.Id ?? 0;
        var chatId = _openChatId;
        MessageInput.Clear();
        EndComposerMode();
        try
        {
            foreach (var path in dialog.FileNames)
            {
                var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                var photo = ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif";
                await _session.SendFileAsync(chatId, path, photo, caption, replyTo);
                caption = "";
                replyTo = 0;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    // ---- message context menu ------------------------------------------------------------

    private void MessageList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_session is null) return;
        var row = RowAt<MessageRow>(MessageList, e.OriginalSource);
        if (row is null || row.IsSeparator) return;

        var menu = new ContextMenu();
        menu.Items.Add(Item("Ответить", () => StartReply(row)));
        if (row.Text.Length > 0)
            menu.Items.Add(Item("Копировать текст", () => Clipboard.SetText(row.Text)));
        if (row.IsOutgoing && row.Item?.IsText == true)
            menu.Items.Add(Item("Изменить", () => StartEdit(row)));
        menu.Items.Add(Item("Удалить", () => _ = DeleteAsync(row)));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private async Task DeleteAsync(MessageRow row)
    {
        if (_session is null) return;
        try { await _session.DeleteMessageAsync(_openChatId, row.Id); }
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
                var text = FirstLine(hit.Message.Text);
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
