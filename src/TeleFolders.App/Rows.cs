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
    public static readonly Brush Placeholder = Make("#FF1B2733");
    public static readonly Brush Transparent = Make("#00000000");
    public static readonly Brush ReactionIdle = Make("#33FFFFFF");
    public static readonly Brush ReactionChosen = Make("#FF3E88F7");

    private static readonly Brush[] NameColors =
    {
        Make("#FFFF7A85"), Make("#FFFFA85C"), Make("#FFC59CFF"), Make("#FF72D56A"),
        Make("#FF4DD9E4"), Make("#FF6AB3F3"), Make("#FFFF7FBA"),
    };

    public static Brush NameFor(long id) => NameColors[(int)(Math.Abs(id % NameColors.Length))];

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

    public static string Duration(int seconds)
    {
        if (seconds < 0) seconds = 0;
        return seconds >= 3600
            ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
            : $"{seconds / 60}:{seconds % 60:00}";
    }

    public static string Size(long bytes)
    {
        if (bytes <= 0) return "";
        if (bytes < 1024) return bytes + " Б";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", Ru) + " КБ";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.#", Ru) + " МБ";
        return (bytes / 1073741824.0).ToString("0.##", Ru) + " ГБ";
    }

    public static string Compact(int n) => n >= 1_000_000 ? (n / 1_000_000.0).ToString("0.#", Ru) + "M"
        : n >= 1000 ? (n / 1000.0).ToString("0.#", Ru) + "K" : n.ToString();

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

/// <summary>Folder icon (Telegram's chatFolderIcon name) -> a glyph from Segoe UI Emoji.</summary>
public static class FolderIcons
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["All"] = "💬", ["Archive"] = "📦", ["Unread"] = "✅", ["Unmuted"] = "🔔", ["Bots"] = "🤖",
        ["Channels"] = "📢", ["Groups"] = "👥", ["Private"] = "👤", ["Custom"] = "📁", ["Setup"] = "📋",
        ["Cat"] = "🐱", ["Crown"] = "👑", ["Favorite"] = "⭐", ["Flower"] = "🌸", ["Game"] = "🎮",
        ["Home"] = "🏠", ["Love"] = "❤", ["Mask"] = "🎭", ["Party"] = "🎉", ["Sport"] = "🏀",
        ["Study"] = "🎓", ["Trade"] = "📈", ["Travel"] = "✈", ["Work"] = "💼", ["Airplane"] = "✈",
        ["Book"] = "📕", ["Light"] = "💡", ["Like"] = "👍", ["Money"] = "💰", ["Note"] = "🎵",
        ["Palette"] = "🎨",
    };

    public static string Glyph(string icon, string name)
    {
        if (icon.Length > 0 && Map.TryGetValue(icon, out var g)) return g;
        var n = name.ToLowerInvariant();
        if (n.Contains("лич") || n.Contains("personal")) return Map["Private"];
        if (n.Contains("груп")) return Map["Groups"];
        if (n.Contains("канал")) return Map["Channels"];
        if (n.Contains("бот")) return Map["Bots"];
        if (n.Contains("работ") || n.Contains("work")) return Map["Work"];
        return Map["Custom"];
    }
}

public sealed class FolderRow : ObservableObject
{
    private string _name;
    private string _icon;
    private string _badge = "";
    private Brush _badgeBrush = Palette.Badge;
    private bool _showName = true;

    public FolderRow(ChatListKey key, string name, string icon)
    {
        Key = key;
        _name = name;
        _icon = icon;
    }

    public ChatListKey Key { get; }
    public string Name { get => _name; set { if (Set(ref _name, value)) Raise(nameof(Glyph)); } }
    public string Icon { set { if (Set(ref _icon, value)) Raise(nameof(Glyph)); } }
    public string Glyph => FolderIcons.Glyph(_icon, _name);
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
    public ChatSnapshot Snapshot => _s;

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

/// <summary>Text with formatting entities, drawn by <see cref="RichTextBlock"/>.</summary>
public sealed record RichContent(string Text, IReadOnlyList<TextEntity> Entities);

public sealed class ReactionChip
{
    public ReactionChip(ReactionInfo info)
    {
        Info = info;
        Emoji = info.Emoji;
        CountText = info.Count.ToString();
        Background = info.Chosen ? Palette.ReactionChosen : Palette.ReactionIdle;
    }

    public ReactionInfo Info { get; }
    public string Emoji { get; }
    public string CountText { get; }
    public Brush Background { get; }
}

/// <summary>One attachment of a message: image-like tile, sticker, file, audio or card.</summary>
public sealed class MediaTile : ObservableObject
{
    private Brush _thumbBrush = Palette.Placeholder;
    private ImageSource? _thumbImage;
    private ImageSource? _sticker;
    private bool _failed;
    private bool _busy;
    private double _progress;
    private string _progressText = "";
    private bool _playing;
    private double _audioProgress;

    public MediaTile(MessageItem message)
    {
        Message = message;
        Info = message.Media ?? new MediaInfo();
        TileWidth = 280;
        TileHeight = 200;
        TileRadius = new CornerRadius(8);
        Layout(1);
        LoadPreview();
    }

    public MessageItem Message { get; }
    public MediaInfo Info { get; }
    public MediaKind Kind => Info.Kind;
    public long MessageId => Message.Id;
    public double TileWidth { get; private set; }
    public double TileHeight { get; private set; }
    public CornerRadius TileRadius { get; private set; }

    public bool IsViewable => Kind is MediaKind.Photo or MediaKind.Video or MediaKind.Animation or MediaKind.VideoNote;
    public Visibility VisualVisibility => Fmt.Vis(IsViewable);
    public Visibility StickerVisibility => Fmt.Vis(Kind == MediaKind.Sticker);
    public Visibility FileVisibility => Fmt.Vis(Kind == MediaKind.Document);
    public Visibility AudioVisibility => Fmt.Vis(Kind is MediaKind.Audio or MediaKind.Voice);
    public Visibility CardVisibility => Fmt.Vis(Kind is MediaKind.Location or MediaKind.Contact or MediaKind.Poll);

    // ---- layout -----------------------------------------------------------------------------

    /// <summary>Sizes the tile: a single picture is shown big, album pictures as squares.</summary>
    public void Layout(int count)
    {
        double w, h;
        if (Kind == MediaKind.VideoNote) { w = h = 200; }
        else if (Kind == MediaKind.Sticker)
        {
            (w, h) = Fit(Info.Width, Info.Height, 190, 190, 60, 180, 180);
        }
        else if (IsViewable && count > 1)
        {
            w = h = count == 3 ? 126 : 190;
        }
        else if (IsViewable)
        {
            (w, h) = Fit(Info.Width, Info.Height, 360, 440, 120, 320, 220);
        }
        else { w = 290; h = 0; }
        TileWidth = w;
        TileHeight = h;
        TileRadius = Kind == MediaKind.VideoNote ? new CornerRadius(w / 2) : new CornerRadius(8);
        Raise(nameof(TileWidth));
        Raise(nameof(TileHeight));
        Raise(nameof(TileRadius));
    }

    private static (double W, double H) Fit(int w, int h, double maxW, double maxH, double minSide, double defW, double defH)
    {
        if (w <= 0 || h <= 0) return (defW, defH);
        var k = Math.Min(maxW / w, maxH / h);
        if (k > 1) k = Math.Min(k, 2.0);           // small pictures are enlarged a bit, as in the official client
        var rw = Math.Max(minSide, w * k);
        var rh = Math.Max(minSide, h * k);
        return (Math.Min(rw, maxW), Math.Min(rh, maxH));
    }

    // ---- preview ----------------------------------------------------------------------------

    public Brush ThumbBrush { get => _thumbBrush; private set => Set(ref _thumbBrush, value); }
    public ImageSource? ThumbImage => _thumbImage;
    public ImageSource? StickerImage { get => _sticker; private set { if (Set(ref _sticker, value)) Raise(nameof(StickerEmojiVisibility)); } }
    public string Emoji => Info.Emoji;
    public Visibility StickerEmojiVisibility => Fmt.Vis(_sticker is null);

    public bool Failed
    {
        get => _failed;
        private set { if (Set(ref _failed, value)) { Raise(nameof(StatusText)); Raise(nameof(StatusVisibility)); Raise(nameof(FileSub)); } }
    }

    public string StatusText => _failed ? "Не удалось загрузить" : "";
    public Visibility StatusVisibility => Fmt.Vis(_failed && IsViewable);
    public string Badge => Kind switch
    {
        MediaKind.Animation => "GIF",
        MediaKind.Video or MediaKind.VideoNote => Fmt.Duration(Info.Duration),
        _ => "",
    };
    public Visibility BadgeVisibility => Fmt.Vis(Badge.Length > 0);
    public Visibility PlayVisibility => Fmt.Vis(Kind is MediaKind.Video or MediaKind.Animation or MediaKind.VideoNote);

    private void LoadPreview()
    {
        if (Kind == MediaKind.Sticker)
        {
            Media.Load(Info.ThumbFileId, 256, img => StickerImage = img);
            return;
        }
        if (!IsViewable && Kind != MediaKind.Document) return;

        if (IsViewable && Media.FromBytes(Info.Mini) is { } mini)
            ThumbBrush = Media.BrushOf(mini);

        if (Info.ThumbFileId == 0)
        {
            if (Kind == MediaKind.Photo && Info.Mini is null) Failed = true;
            return;
        }
        if (Kind == MediaKind.Document) return; // document thumbnails are not shown
        Media.Load(Info.ThumbFileId, 680, img =>
        {
            _thumbImage = img;
            ThumbBrush = Media.BrushOf(img);
            Failed = false;
        }, () => Failed = true);
    }

    /// <summary>Retries a failed preview (click on a broken picture).</summary>
    public void Retry()
    {
        if (!_failed) return;
        Failed = false;
        LoadPreview();
    }

    // ---- files ------------------------------------------------------------------------------

    public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) { Raise(nameof(BusyVisibility)); Raise(nameof(FileSub)); Raise(nameof(FileGlyph)); } } }
    public Visibility BusyVisibility => Fmt.Vis(_busy);
    public double DownloadProgress { get => _progress; private set => Set(ref _progress, value); }

    public string FileTitle => Info.FileName.Length > 0 ? Info.FileName : "Файл";
    public string FileSub => _busy ? _progressText : _failed ? "Не удалось загрузить" : Fmt.Size(Info.Size);
    public string FileGlyph => _busy ? "\uE711" : Media.IsReady(Info.FileId) ? "\uE8A5" : "\uE896";

    /// <summary>Downloads the main file (with progress) and returns its path, or null if that failed.</summary>
    public async Task<string?> EnsureFileAsync()
    {
        if (Info.FileId == 0) return null;
        if (Media.IsReady(Info.FileId)) return await Media.GetPathAsync(Info.FileId);

        Busy = true;
        Failed = false;
        DownloadProgress = 0;
        _progressText = "Загрузка…";
        void OnProgress(int id, long done, long total, bool completed)
        {
            if (id != Info.FileId) return;
            if (total > 0) DownloadProgress = Math.Clamp((double)done / total, 0, 1);
            _progressText = total > 0 ? $"{Fmt.Size(done)} из {Fmt.Size(total)}" : "Загрузка…";
            Raise(nameof(FileSub));
        }
        Media.FileProgress += OnProgress;
        try
        {
            var path = await Media.GetPathAsync(Info.FileId);
            Failed = path is null && Kind == MediaKind.Document;
            return path;
        }
        finally
        {
            Media.FileProgress -= OnProgress;
            Busy = false;
            Raise(nameof(FileGlyph));
        }
    }

    // ---- audio ------------------------------------------------------------------------------

    public string AudioTitle => Kind == MediaKind.Voice ? "Голосовое сообщение"
        : ContentParser.AudioName(Info) is { Length: > 0 } n ? n : "Аудио";
    public string AudioSub => Fmt.Duration(Info.Duration) + (Info.Size > 0 ? " · " + Fmt.Size(Info.Size) : "");
    public string PlayGlyph => _playing ? "\uE769" : "\uE768";
    public double AudioProgress { get => _audioProgress; private set => Set(ref _audioProgress, value); }
    public bool IsPlaying => _playing;

    public void SetPlaying(bool playing)
    {
        if (_playing == playing) return;
        _playing = playing;
        Raise(nameof(PlayGlyph));
    }

    public void SetAudioProgress(double value) => AudioProgress = Math.Clamp(value, 0, 1);

    // ---- cards ------------------------------------------------------------------------------

    public string CardGlyph => Kind switch { MediaKind.Location => "📍", MediaKind.Contact => "👤", _ => "📊" };
    public string CardTitle => CardGlyph + " " + (Info.Title.Length > 0 ? Info.Title : Kind.ToString());
    public string CardSubtitle => Kind == MediaKind.Location && Info.Subtitle.Length == 0
        ? Info.Lat.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture) + ", "
          + Info.Lon.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture)
        : Info.Subtitle;
    public Visibility CardSubtitleVisibility => Fmt.Vis(CardSubtitle.Length > 0);
}

public sealed class MessageRow : AvatarBase
{
    private readonly List<MessageItem> _items = new();
    private readonly ChatKind _chatKind;
    private string _replyText = "", _replyName = "";
    private ImageSource? _linkPhoto;
    private bool _read, _highlight, _pinned;
    private bool _first = true, _last = true;
    private RichContent _rich = new("", Array.Empty<TextEntity>());

    private MessageRow(ChatKind kind) => _chatKind = kind;

    public MessageRow(MessageItem m, ChatKind kind) : this(kind)
    {
        _items.Add(m);
        Day = Fmt.Day(m.Date);
        _pinned = m.Pinned;
        Tiles = new System.Collections.ObjectModel.ObservableCollection<MediaTile>();
        if (m.Media is not null) Tiles.Add(new MediaTile(m));
        Reactions = new System.Collections.ObjectModel.ObservableCollection<ReactionChip>();
        Rebuild();
        SetAvatar(m.SenderId, m.Sender, m.SenderPhotoFileId);
        LoadLinkPhoto();
        Relayout();
    }

    public static MessageRow Separator(long date)
    {
        var day = Fmt.Day(date);
        return new MessageRow(ChatKind.Private) { IsSeparator = true, Day = day, SeparatorText = Fmt.DayText(day) };
    }

    public IReadOnlyList<MessageItem> Items => _items;
    public MessageItem? Item => _items.Count > 0 ? _items[0] : null;
    public bool IsSeparator { get; private init; }
    public DateTime Day { get; private init; }
    public string SeparatorText { get; private init; } = "";
    public long Id => Item?.Id ?? 0;
    public long MaxId => _items.Count > 0 ? _items.Max(i => i.Id) : 0;
    public long AlbumId => Item?.AlbumId ?? 0;
    public long SenderId => Item?.SenderId ?? 0;
    public long Date => Item?.Date ?? 0;
    public long ReplyToId => Item?.ReplyToId ?? 0;
    public bool IsOutgoing => Item?.IsOutgoing ?? false;
    public bool IsService => Item?.IsService ?? false;
    public string Sender => Item?.Sender ?? "";
    public string Text => _rich.Text;
    public RichContent RichText => _rich;
    public bool Pinned => _pinned;
    public System.Collections.ObjectModel.ObservableCollection<MediaTile> Tiles { get; } = new();
    public System.Collections.ObjectModel.ObservableCollection<ReactionChip> Reactions { get; } = new();

    public bool Contains(long id) => _items.Any(i => i.Id == id);

    // ---- visibility / layout ----------------------------------------------------------------

    public Visibility SeparatorVisibility => Fmt.Vis(IsSeparator);
    public Visibility ServiceVisibility => Fmt.Vis(!IsSeparator && IsService);
    public Visibility MessageVisibility => Fmt.Vis(!IsSeparator && !IsService);
    public string ServiceText => IsService ? _rich.Text : "";

    private bool OnlyStickerOrNote => Tiles.Count == 1 && Tiles[0].Kind == MediaKind.Sticker && _rich.Text.Length == 0;
    public Brush BubbleBrush => OnlyStickerOrNote ? Palette.Transparent
        : _highlight ? Palette.Highlight : IsOutgoing ? Palette.Outgoing : Palette.Incoming;
    public Thickness BubblePadding => OnlyStickerOrNote ? new Thickness(0) : new Thickness(10, 6, 10, 6);
    public HorizontalAlignment Align => IsOutgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Thickness RowMargin => new(12, _first ? 7 : 1.5, 12, 0);

    public CornerRadius BubbleCorner => IsOutgoing
        ? new CornerRadius(12, _first ? 12 : 4, 4, 12)
        : new CornerRadius(_first ? 12 : 4, 12, 12, 4);

    public bool ShowAvatarColumn => _chatKind == ChatKind.Group && !IsOutgoing && !IsService;
    public Visibility AvatarSlotVisibility => !ShowAvatarColumn ? Visibility.Collapsed
        : _last ? Visibility.Visible : Visibility.Hidden;

    public Visibility SenderVisibility => Fmt.Vis(ShowAvatarColumn && _first && Sender.Length > 0);
    public Brush SenderBrush => Palette.NameFor(SenderId);

    public void SetGroup(bool first, bool last)
    {
        if (_first == first && _last == last) return;
        _first = first;
        _last = last;
        Raise(nameof(RowMargin));
        Raise(nameof(BubbleCorner));
        Raise(nameof(AvatarSlotVisibility));
        Raise(nameof(SenderVisibility));
    }

    // ---- content ----------------------------------------------------------------------------

    public Visibility TextVisibility => Fmt.Vis(!IsSeparator && !IsService && _rich.Text.Length > 0);
    public Visibility TilesVisibility => Fmt.Vis(Tiles.Count > 0);
    public string Forward => Item?.Forward ?? "";
    public Visibility ForwardVisibility => Fmt.Vis(Forward.Length > 0);

    public string ReplyName { get => _replyName; private set => Set(ref _replyName, value); }
    public string ReplyText { get => _replyText; private set { if (Set(ref _replyText, value)) Raise(nameof(ReplyVisibility)); } }
    public Visibility ReplyVisibility => Fmt.Vis(ReplyToId != 0);

    public void SetReply(string name, string text)
    {
        ReplyName = name;
        ReplyText = text;
    }

    // link preview
    private LinkPreview? Link => _items.Select(i => i.Link).FirstOrDefault(l => l is not null);
    public Visibility LinkVisibility => Fmt.Vis(Link is not null);
    public string LinkUrl => Link?.Url ?? "";
    public string LinkSite => Link?.Site ?? "";
    public Visibility LinkSiteVisibility => Fmt.Vis(LinkSite.Length > 0);
    public string LinkTitle => Link?.Title ?? "";
    public Visibility LinkTitleVisibility => Fmt.Vis(LinkTitle.Length > 0);
    public string LinkDescription => Link?.Description ?? "";
    public Visibility LinkDescriptionVisibility => Fmt.Vis(LinkDescription.Length > 0);
    public ImageSource? LinkPhoto { get => _linkPhoto; private set { if (Set(ref _linkPhoto, value)) Raise(nameof(LinkPhotoVisibility)); } }
    public Visibility LinkPhotoVisibility => Fmt.Vis(_linkPhoto is not null);
    public double LinkPhotoW => 340;
    public double LinkPhotoH
    {
        get
        {
            var l = Link;
            if (l is null || l.PhotoWidth <= 0 || l.PhotoHeight <= 0) return 180;
            return Math.Clamp(340.0 * l.PhotoHeight / l.PhotoWidth, 100, 260);
        }
    }

    private void LoadLinkPhoto()
    {
        if (Link is { PhotoFileId: not 0 } l) Media.Load(l.PhotoFileId, 680, img => LinkPhoto = img);
    }

    // meta line
    public string Time => Item is null ? "" : DateTimeOffset.FromUnixTimeSeconds(Item.Date).ToLocalTime().ToString("HH:mm");
    public bool Edited => _items.Any(i => i.Edited);
    public Visibility EditedVisibility => Fmt.Vis(Edited);
    public string Tick => IsOutgoing ? (_read ? "✓✓" : "✓") : "";
    public Brush TickBrush => _read ? Palette.Accent : Palette.Dim;
    public string ViewsText => (Item?.Views ?? 0) > 0 ? "👁 " + Fmt.Compact(Item!.Views) : "";
    public Visibility ViewsVisibility => Fmt.Vis(ViewsText.Length > 0);
    public string SignatureText => Item?.Signature is { Length: > 0 } s ? s : "";
    public Visibility SignatureVisibility => Fmt.Vis(SignatureText.Length > 0);
    public Visibility ReactionsVisibility => Fmt.Vis(Reactions.Count > 0);

    // ---- mutation ---------------------------------------------------------------------------

    /// <summary>Text and caption of the row come from the first item that has one.</summary>
    private void Rebuild()
    {
        var withText = _items.FirstOrDefault(i => i.Text.Length > 0) ?? Item;
        _rich = withText is null ? new RichContent("", Array.Empty<TextEntity>()) : new RichContent(withText.Text, withText.EntityList);
        Reactions.Clear();
        foreach (var r in _items.SelectMany(i => i.ReactionList)) Reactions.Add(new ReactionChip(r));
    }

    private void Relayout()
    {
        foreach (var t in Tiles) t.Layout(Tiles.Count);
    }

    /// <summary>Adds the next picture/video of an album to this row.</summary>
    public void AddAlbumItem(MessageItem m)
    {
        if (_items.Any(i => i.Id == m.Id)) return;
        var at = _items.FindIndex(i => i.Id > m.Id);
        if (at < 0) at = _items.Count;
        _items.Insert(at, m);
        if (m.Media is not null)
        {
            var tileAt = Math.Min(at, Tiles.Count);
            Tiles.Insert(tileAt, new MediaTile(m));
        }
        Rebuild();
        Relayout();
        RaiseAll();
    }

    /// <summary>Removes a deleted message; returns false when nothing is left in the row.</summary>
    public bool RemoveItem(long id)
    {
        var idx = _items.FindIndex(i => i.Id == id);
        if (idx < 0) return true;
        _items.RemoveAt(idx);
        for (var i = Tiles.Count - 1; i >= 0; i--)
            if (Tiles[i].MessageId == id) Tiles.RemoveAt(i);
        if (_items.Count == 0) return false;
        Rebuild();
        Relayout();
        RaiseAll();
        return true;
    }

    /// <summary>Replaces the message after it was edited or after sending finished (oldId = temporary id).</summary>
    public void Update(MessageItem m, long oldId = 0)
    {
        var idx = _items.FindIndex(i => i.Id == (oldId != 0 ? oldId : m.Id));
        if (idx < 0) return;
        _items[idx] = m;
        if (idx == 0) _pinned = m.Pinned;
        // Tiles keep their loaded previews; a changed attachment (rare) is rebuilt.
        var tile = Tiles.FirstOrDefault(t => t.MessageId == (oldId != 0 ? oldId : m.Id));
        if (tile is not null && !ReferenceEquals(tile.Info, m.Media) && m.Media is not null
            && (tile.Info.FileId != m.Media.FileId || tile.Info.ThumbFileId != m.Media.ThumbFileId))
        {
            var at = Tiles.IndexOf(tile);
            Tiles[at] = new MediaTile(m);
            Relayout();
        }
        Rebuild();
        LoadLinkPhoto();
        RaiseAll();
    }

    public void SetInteraction(long id, int views, IReadOnlyList<ReactionInfo>? reactions)
    {
        var idx = _items.FindIndex(i => i.Id == id);
        if (idx < 0) return;
        _items[idx] = _items[idx] with { Views = views, Reactions = reactions };
        Rebuild();
        Raise(nameof(ViewsText));
        Raise(nameof(ViewsVisibility));
        Raise(nameof(ReactionsVisibility));
    }

    public void SetPinned(bool pinned) => _pinned = pinned;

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
}
