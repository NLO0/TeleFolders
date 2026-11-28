using System.ComponentModel;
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
}

public static class Palette
{
    public static readonly Brush Incoming = Make("#FF182533");
    public static readonly Brush Outgoing = Make("#FF2B5278");
    public static readonly Brush Badge = Make("#FF3E88F7");
    public static readonly Brush BadgeMuted = Make("#FF5B6B7A");

    private static Brush Make(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

internal static class Fmt
{
    public static string Initial(string title)
    {
        title = title.Trim();
        return title.Length == 0 ? "?" : char.ToUpperInvariant(title[0]).ToString();
    }

    public static string ListTime(long unix)
    {
        if (unix <= 0) return "";
        var t = DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().DateTime;
        return t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("dd.MM");
    }

    public static string BadgeText(int count) => count > 99 ? "99+" : count > 0 ? count.ToString() : "";
}

public sealed class FolderRow : ObservableObject
{
    private string _name;
    private string _badge = "";
    private bool _showName = true;

    public FolderRow(ChatListKey key, string name)
    {
        Key = key;
        _name = name;
    }

    public ChatListKey Key { get; }

    public string Name
    {
        get => _name;
        set { if (Set(ref _name, value)) Raise(nameof(Glyph)); }
    }

    public string Glyph => Fmt.Initial(_name);
    public string Badge { get => _badge; private set => Set(ref _badge, value); }
    public Visibility BadgeVisibility => _badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool ShowName
    {
        get => _showName;
        set { if (Set(ref _showName, value)) Raise(nameof(NameVisibility)); }
    }

    public Visibility NameVisibility => _showName ? Visibility.Visible : Visibility.Collapsed;

    public void SetBadge(int unreadChats)
    {
        Badge = Fmt.BadgeText(unreadChats);
        Raise(nameof(BadgeVisibility));
    }
}

public sealed class TabRow : ObservableObject
{
    private string _suffix = "";

    public TabRow(ChatTab tab, int number)
    {
        Tab = tab;
        ToolTip = $"{tab.Title()} (Alt+{number})";
    }

    public ChatTab Tab { get; }
    public string Title => Tab.Title();
    public string ToolTip { get; }
    public string Suffix { get => _suffix; private set => Set(ref _suffix, value); }

    public void SetBadge(int unreadChats) => Suffix = unreadChats > 0 ? " " + Fmt.BadgeText(unreadChats) : "";
}

public sealed class ChatRow : ObservableObject
{
    private string _title = "", _initial = "", _preview = "", _time = "", _badge = "";
    private Brush _badgeBrush = Palette.Badge;

    public ChatRow(ChatSnapshot s)
    {
        Id = s.Id;
        Update(s);
    }

    public long Id { get; }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Initial { get => _initial; private set => Set(ref _initial, value); }
    public string Preview { get => _preview; private set => Set(ref _preview, value); }
    public string Time { get => _time; private set => Set(ref _time, value); }
    public string Badge { get => _badge; private set { if (Set(ref _badge, value)) Raise(nameof(BadgeVisibility)); } }
    public Brush BadgeBrush { get => _badgeBrush; private set => Set(ref _badgeBrush, value); }
    public Visibility BadgeVisibility => _badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public void Update(ChatSnapshot s)
    {
        Title = s.Title;
        Initial = Fmt.Initial(s.Title);
        Preview = s.Preview.Replace('\n', ' ');
        Time = Fmt.ListTime(s.LastDate);
        var badge = Fmt.BadgeText(s.Badge);
        Badge = badge.Length > 0 ? badge : s.MarkedUnread ? "•" : "";
        BadgeBrush = s.Muted ? Palette.BadgeMuted : Palette.Badge;
    }
}

public sealed class MessageRow : ObservableObject
{
    private long _id;
    private string _time = "";

    public MessageRow(MessageItem m)
    {
        Text = m.Text;
        Sender = m.Sender;
        IsOutgoing = m.IsOutgoing;
        Update(m);
    }

    public long Id { get => _id; private set => Set(ref _id, value); }
    public string Text { get; }
    public string Sender { get; }
    public bool IsOutgoing { get; }
    public string Time { get => _time; private set => Set(ref _time, value); }

    public HorizontalAlignment Align => IsOutgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Brush BubbleBrush => IsOutgoing ? Palette.Outgoing : Palette.Incoming;
    public Visibility SenderVisibility =>
        !IsOutgoing && Sender.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public void Update(MessageItem m)
    {
        Id = m.Id;
        Time = DateTimeOffset.FromUnixTimeSeconds(m.Date).ToLocalTime().ToString("HH:mm");
    }
}
