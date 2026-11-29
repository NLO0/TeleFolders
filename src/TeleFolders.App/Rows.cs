using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Refreshes every binding of this object.</summary>
    protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

public static class Palette
{
    public static readonly Brush Incoming = Make("#FF182533");
    public static readonly Brush Outgoing = Make("#FF2B5278");
    public static readonly Brush Highlight = Make("#FF3A6A99");
    public static readonly Brush Badge = Make("#FF3E88F7");
    public static readonly Brush BadgeMuted = Make("#FF5B6B7A");
    public static readonly Brush Accent = Make("#FF6AB3F3");
    public static readonly Brush Dim = Make("#FF7F91A4");

    private static readonly Brush[] AvatarColors =
    {
        Make("#FFE17076"), Make("#FFFAA774"), Make("#FFA695E7"), Make("#FF7BC862"),
        Make("#FF6EC9CB"), Make("#FF65AADD"), Make("#FFEE7AAE"),
    };

    public static Brush ForId(long id) => AvatarColors[(int)(Math.Abs(id % AvatarColors.Length))];

    private static Brush Make(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

internal static class Fmt
{
    private static readonly CultureInfo Ru = new("ru-RU");

    public static string Initial(string title)
    {
        title = title.Trim();
        return title.Length == 0 ? "?" : char.ToUpperInvariant(title[0]).ToString();
    }

    public static string ListTime(long unix)
    {
        if (unix <= 0) return "";
        var t = DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().DateTime;
        if (t.Date == DateTime.Today) return t.ToString("HH:mm");
        if (t.Date > DateTime.Today.AddDays(-7)) return t.ToString("ddd", Ru);
        return t.ToString("dd.MM.yy");
    }

    public static DateTime Day(long unix) => DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().Date;

    public static string DayText(DateTime d)
    {
        if (d == DateTime.Today) return "Сегодня";
        if (d == DateTime.Today.AddDays(-1)) return "Вчера";
        return d.Year == DateTime.Today.Year ? d.ToString("d MMMM", Ru) : d.ToString("d MMMM yyyy", Ru);
    }

    public static string BadgeText(int count) => count > 99 ? "99+" : count > 0 ? count.ToString() : "";

    public static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Round avatar: photo when available, otherwise a coloured circle with the initial.</summary>
public abstract class AvatarBase : ObservableObject
{
    private int _photoFile;
    private Brush? _avatar;
    private Brush _fallback = Palette.ForId(0);
    private string _initial = "?";

    public Brush Fallback { get => _fallback; private set => Set(ref _fallback, value); }
    public string Initial { get => _initial; private set => Set(ref _initial, value); }
    public Brush? AvatarBrush { get => _avatar; private set { if (Set(ref _avatar, value)) { Raise(nameof(AvatarVisibility)); Raise(nameof(InitialVisibility)); } } }
    public Visibility AvatarVisibility => Fmt.Vis(_avatar is not null);
    public Visibility InitialVisibility => Fmt.Vis(_avatar is null);

    protected void SetAvatar(long id, string title, int photoFileId)
    {
        Fallback = Palette.ForId(id);
        Initial = Fmt.Initial(title);
        if (photoFileId == _photoFile) return;
        _photoFile = photoFileId;
        AvatarBrush = null;
        if (photoFileId != 0)
            Media.LoadAvatar(photoFileId, brush => { if (_photoFile == photoFileId) AvatarBrush = brush; });
    }
}

public sealed class HeaderInfo : AvatarBase
{
    private string _title = "Выберите чат", _subtitle = "";
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }
    public Visibility AvatarPanelVisibility => Fmt.Vis(_title != "Выберите чат");

    public void Update(long id, string title, int photoFileId, string subtitle)
    {
        Title = title;
        Subtitle = subtitle;
        SetAvatar(id, title, photoFileId);
        Raise(nameof(AvatarPanelVisibility));
    }
}

public sealed class FolderRow : ObservableObject
{
    private string _name;
    private string _badge = "";
    private Brush _badgeBrush = Palette.Badge;
    private bool _showName = true;

    public FolderRow(ChatListKey key, string name)
    {
        Key = key;
        _name = name;
    }

    public ChatListKey Key { get; }
    public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Glyph)); } }
    public string Glyph => Fmt.Initial(_name);
    public string Badge { get => _badge; private set { if (Set(ref _badge, value)) Raise(nameof(BadgeVisibility)); } }
    public Brush BadgeBrush { get => _badgeBrush; private set => Set(ref _badgeBrush, value); }
    public Visibility BadgeVisibility => Fmt.Vis(_badge.Length > 0);
    public bool ShowName { get => _showName; set { if (Set(ref _showName, value)) Raise(nameof(NameVisibility)); } }
    public Visibility NameVisibility => Fmt.Vis(_showName);

    public void SetBadge(UnreadSummary unread)
    {
        Badge = Fmt.BadgeText(unread.Chats);
        BadgeBrush = unread.AnyUnmuted ? Palette.Badge : Palette.BadgeMuted;
    }
}

public sealed class TabRow : ObservableObject
{
    private string _suffix = "";
    private Brush _suffixBrush = Palette.Accent;

    public TabRow(ChatTab tab, int number)
    {
        Tab = tab;
        ToolTip = $"{tab.Title()} (Alt+{number})";
    }

    public ChatTab Tab { get; }
    public string Title => Tab.Title();
    public string ToolTip { get; }
    public string Suffix { get => _suffix; private set => Set(ref _suffix, value); }
    public Brush SuffixBrush { get => _suffixBrush; private set => Set(ref _suffixBrush, value); }

    public void SetBadge(UnreadSummary unread)
    {
        Suffix = unread.Chats > 0 ? " " + Fmt.BadgeText(unread.Chats) : "";
        SuffixBrush = unread.AnyUnmuted ? Palette.Accent : Palette.Dim;
    }
}

public sealed class ChatRow : AvatarBase
{
    private ChatSnapshot _s;

    public ChatRow(ChatSnapshot s)
    {
        _s = s;
        Id = s.Id;
        SetAvatar(s.Id, s.Title, s.PhotoFileId);
    }

    public long Id { get; }

    public void Update(ChatSnapshot s)
    {
        if (s == _s) return;
        _s = s;
        SetAvatar(s.Id, s.Title, s.PhotoFileId);
        RaiseAll();
    }

    public string Title => _s.Title;
    public string Prefix => _s.Prefix;
    public string Preview => _s.Preview.Replace('\n', ' ');
    public string Time => Fmt.ListTime(_s.LastDate);
    public string Badge
    {
        get
        {
            var n = Fmt.BadgeText(_s.Badge);
            return n.Length > 0 ? n : _s.MarkedUnread ? "•" : "";
        }
    }
    public Brush BadgeBrush => _s.Muted ? Palette.BadgeMuted : Palette.Badge;
    public Visibility BadgeVisibility => Fmt.Vis(Badge.Length > 0);
    public Visibility MentionVisibility => Fmt.Vis(_s.Mentions > 0 && _s.Unread > 0);
    public Visibility PinVisibility => Fmt.Vis(_s.Pinned && Badge.Length == 0);
    public Visibility MuteVisibility => Fmt.Vis(_s.Muted);
    public Visibility OnlineVisibility => Fmt.Vis(_s.Online);
    public string Tick => _s.LastOutgoing && _s.LastMessageId != 0 && !_s.IsUnread ? (_s.LastRead ? "✓✓" : "✓") : "";
    public Brush TickBrush => _s.LastRead ? Palette.Accent : Palette.Dim;
    public string ActionText => _s.Action;
    public Visibility ActionVisibility => Fmt.Vis(_s.Action.Length > 0);
    public Visibility PreviewVisibility => Fmt.Vis(_s.Action.Length == 0);
}

public sealed class SearchRow : AvatarBase
{
    public SearchRow(ChatSnapshot chat, string subtitle, long messageId, long date)
    {
        ChatId = chat.Id;
        MessageId = messageId;
        Title = chat.Title;
        Subtitle = subtitle;
        Time = messageId != 0 ? Fmt.ListTime(date) : "";
        SetAvatar(chat.Id, chat.Title, chat.PhotoFileId);
    }

    private SearchRow(string header) => HeaderText = header;

    public static SearchRow Header(string text) => new(text);

    public long ChatId { get; }
    public long MessageId { get; }
    public string Title { get; } = "";
    public string Subtitle { get; } = "";
    public string Time { get; } = "";
    public string HeaderText { get; } = "";
    public bool IsHeader => HeaderText.Length > 0;
    public Visibility HeaderVisibility => Fmt.Vis(IsHeader);
    public Visibility ItemVisibility => Fmt.Vis(!IsHeader);
}

public sealed class MessageRow : ObservableObject
{
    private string _replyText = "";
    private ImageSource? _photo;
    private bool _read;
    private bool _highlight;

    private MessageRow() { }

    public MessageRow(MessageItem m)
    {
        Item = m;
        Text = m.Text;
        Edited = m.Edited;
        Day = Fmt.Day(m.Date);
    }

    public static MessageRow Separator(long date)
    {
        var day = Fmt.Day(date);
        return new MessageRow { IsSeparator = true, Day = day, Text = Fmt.DayText(day) };
    }

    public MessageItem? Item { get; private set; }
    public bool IsSeparator { get; private init; }
    public DateTime Day { get; private init; }
    public long Id => Item?.Id ?? 0;
    public long ReplyToId => Item?.ReplyToId ?? 0;
    public bool IsOutgoing => Item?.IsOutgoing ?? false;
    public string Sender => Item?.Sender ?? "";
    public string Text { get; private set; } = "";
    public bool Edited { get; private set; }

    public Visibility SeparatorVisibility => Fmt.Vis(IsSeparator);
    public Visibility BubbleVisibility => Fmt.Vis(!IsSeparator);
    public Visibility TextVisibility => Fmt.Vis(!IsSeparator && Text.Length > 0);
    public string SeparatorText => IsSeparator ? Text : "";
    public string Time => Item is null ? "" : DateTimeOffset.FromUnixTimeSeconds(Item.Date).ToLocalTime().ToString("HH:mm");
    public Visibility EditedVisibility => Fmt.Vis(Edited);
    public string Forward => Item?.Forward ?? "";
    public Visibility ForwardVisibility => Fmt.Vis(Forward.Length > 0);
    public Visibility SenderVisibility => Fmt.Vis(!IsOutgoing && Sender.Length > 0 && !IsSeparator);
    public HorizontalAlignment Align => IsOutgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Brush BubbleBrush => _highlight ? Palette.Highlight : IsOutgoing ? Palette.Outgoing : Palette.Incoming;
    public string Tick => IsOutgoing ? (_read ? "✓✓" : "✓") : "";
    public Brush TickBrush => _read ? Palette.Accent : Palette.Dim;

    public string ReplyText { get => _replyText; set { if (Set(ref _replyText, value)) Raise(nameof(ReplyVisibility)); } }
    public Visibility ReplyVisibility => Fmt.Vis(ReplyToId != 0);

    public int PhotoFileId => Item?.PhotoFileId ?? 0;
    public Visibility PhotoVisibility => Fmt.Vis(PhotoFileId != 0);
    public ImageSource? Photo { get => _photo; private set => Set(ref _photo, value); }

    public double PhotoW => Scaled().W;
    public double PhotoH => Scaled().H;

    private (double W, double H) Scaled()
    {
        var w = Item?.PhotoWidth ?? 0;
        var h = Item?.PhotoHeight ?? 0;
        if (w <= 0 || h <= 0) return (260, 200);
        var k = Math.Min(1.0, 340.0 / Math.Max(w, h));
        return (Math.Max(120, w * k), Math.Max(80, h * k));
    }

    public void SetPhoto(ImageSource image) => Photo = image;

    public void SetRead(bool read)
    {
        if (_read == read) return;
        _read = read;
        Raise(nameof(Tick));
        Raise(nameof(TickBrush));
    }

    public void SetHighlight(bool on)
    {
        _highlight = on;
        Raise(nameof(BubbleBrush));
    }

    public void SetText(string text)
    {
        Text = text;
        Edited = true;
        Raise(nameof(Text));
        Raise(nameof(TextVisibility));
        Raise(nameof(Edited));
        Raise(nameof(EditedVisibility));
    }

    public void MarkEdited()
    {
        Edited = true;
        Raise(nameof(EditedVisibility));
    }

    /// <summary>Replaces the temporary message with the final one after sending succeeded.</summary>
    public void Replace(MessageItem m)
    {
        Item = m;
        Raise(nameof(Time));
    }
}
