using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

/// <summary>Full-window viewer for photos, videos and GIFs of the open chat.</summary>
public partial class MainWindow
{
    private List<MediaTile> _viewerItems = new();
    private MediaTile? _viewerTile;
    private string? _viewerPath;
    private int _viewerToken;
    private bool _viewerPlaying;
    private bool _updatingSeek;
    private bool _dragging;
    private Point _dragStart;
    private double _moveStartX, _moveStartY;
    private DispatcherTimer? _viewerTimer;

    private bool ViewerOpen => ViewerPanel.Visibility == Visibility.Visible;

    private async Task OpenViewerAsync(MediaTile tile)
    {
        _viewerItems = _messages.SelectMany(r => r.Tiles).Where(t => t.IsViewable).ToList();
        var index = _viewerItems.IndexOf(tile);
        if (index < 0)
        {
            _viewerItems = new List<MediaTile> { tile };
            index = 0;
        }
        ViewerPanel.Visibility = Visibility.Visible;
        ViewerPanel.Focus();
        await ShowViewerItemAsync(index);
    }

    private async Task ShowViewerItemAsync(int index)
    {
        if (index < 0 || index >= _viewerItems.Count) return;
        var token = ++_viewerToken;
        var tile = _viewerItems[index];
        _viewerTile = tile;
        _viewerPath = null;
        StopVideo();

        ViewerTitle.Text = tile.Message.Sender.Length > 0 ? tile.Message.Sender : _header.Title;
        ViewerSubtitle.Text = DateTimeOffset.FromUnixTimeSeconds(tile.Message.Date).ToLocalTime()
            .ToString("d MMMM yyyy, HH:mm", new System.Globalization.CultureInfo("ru-RU"))
            + (_viewerItems.Count > 1 ? $"   ·   {index + 1} из {_viewerItems.Count}" : "");
        var caption = tile.Message.Text;
        ViewerCaption.Text = caption;
        ViewerCaption.Visibility = caption.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ViewerPrev.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        ViewerNext.Visibility = index < _viewerItems.Count - 1 ? Visibility.Visible : Visibility.Collapsed;

        ResetZoom();
        ViewerVideo.Visibility = Visibility.Collapsed;
        ViewerControls.Visibility = Visibility.Collapsed;
        ViewerImage.Visibility = Visibility.Visible;
        ViewerImage.Source = tile.ThumbImage ?? Media.FromBytes(tile.Info.Mini);
        SetViewerStatus("Загрузка…");

        if (tile.Kind == MediaKind.Photo)
        {
            Media.Load(tile.Info.FileId != 0 ? tile.Info.FileId : tile.Info.ThumbFileId, 0, img =>
            {
                if (token != _viewerToken) return;
                ViewerImage.Source = img;
                SetViewerStatus(null);
            }, () =>
            {
                if (token == _viewerToken) SetViewerStatus("Не удалось загрузить фото");
            });
            if (Media.IsReady(tile.Info.FileId)) _viewerPath = await Media.GetPathAsync(tile.Info.FileId);
            return;
        }

        // Video, GIF, round video: download the file, then play it.
        var path = await tile.EnsureFileAsync();
        if (token != _viewerToken) return;
        if (path is null)
        {
            SetViewerStatus("Не удалось загрузить видео");
            return;
        }
        _viewerPath = path;
        SetViewerStatus(null);
        ViewerImage.Visibility = Visibility.Collapsed;
        ViewerVideo.Visibility = Visibility.Visible;
        ViewerVideo.IsMuted = tile.Kind == MediaKind.Animation;
        ViewerVideo.Volume = ViewerVolume.Value;
        ViewerControls.Visibility = tile.Kind == MediaKind.Animation ? Visibility.Collapsed : Visibility.Visible;
        ViewerVideo.Source = new Uri(path);
        ViewerVideo.Play();
        _viewerPlaying = true;
        UpdatePlayGlyph();
        StartViewerTimer();
        if (tile.Kind == MediaKind.VideoNote && _session is not null)
            _ = _session.OpenMessageContentAsync(tile.Message.ChatId, tile.MessageId);
    }

    private void SetViewerStatus(string? text)
    {
        ViewerStatus.Text = text ?? "";
        ViewerStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnViewerProgress(int fileId, long done, long total, bool completed)
    {
        if (!ViewerOpen || _viewerTile is null || fileId != _viewerTile.Info.FileId || completed) return;
        if (ViewerStatus.Visibility != Visibility.Visible) return;
        SetViewerStatus(total > 0 ? $"Загрузка {done * 100 / total}%  ({Fmt.Size(done)} из {Fmt.Size(total)})" : "Загрузка…");
    }

    private void CloseViewer()
    {
        _viewerToken++;
        StopVideo();
        ViewerImage.Source = null;
        ViewerPanel.Visibility = Visibility.Collapsed;
        _viewerTile = null;
        MessageList.Focus();
    }

    private void StopVideo()
    {
        _viewerTimer?.Stop();
        _viewerPlaying = false;
        try
        {
            ViewerVideo.Stop();
            ViewerVideo.Source = null;
        }
        catch { }
    }

    private bool HandleViewerKey(Key key)
    {
        switch (key)
        {
            case Key.Escape: CloseViewer(); return true;
            case Key.Left: _ = ShowViewerItemAsync(_viewerItems.IndexOf(_viewerTile!) - 1); return true;
            case Key.Right: _ = ShowViewerItemAsync(_viewerItems.IndexOf(_viewerTile!) + 1); return true;
            case Key.Space:
                if (ViewerVideo.Visibility == Visibility.Visible) { TogglePlay(); return true; }
                return false;
        }
        return false;
    }

    // ---- buttons ---------------------------------------------------------------------------

    private void ViewerClose_Click(object sender, RoutedEventArgs e) => CloseViewer();

    private void ViewerPrev_Click(object sender, RoutedEventArgs e) =>
        _ = ShowViewerItemAsync(_viewerItems.IndexOf(_viewerTile!) - 1);

    private void ViewerNext_Click(object sender, RoutedEventArgs e) =>
        _ = ShowViewerItemAsync(_viewerItems.IndexOf(_viewerTile!) + 1);

    private async void ViewerExternal_Click(object sender, RoutedEventArgs e)
    {
        if (_viewerTile is null) return;
        var path = _viewerPath ?? await _viewerTile.EnsureFileAsync();
        if (path is not null) Media.OpenExternal(path);
    }

    private async void ViewerSave_Click(object sender, RoutedEventArgs e)
    {
        if (_viewerTile is null) return;
        await SaveTileAsync(_viewerTile);
    }

    private void ViewerPanel_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // A click on the dark background (not on the picture or a button) closes the viewer.
        if (ReferenceEquals(e.OriginalSource, ViewerPanel) || ReferenceEquals(e.OriginalSource, ViewerStage))
            CloseViewer();
    }

    // ---- zoom and pan (pictures) -----------------------------------------------------------

    private void ResetZoom()
    {
        ViewerScale.ScaleX = ViewerScale.ScaleY = 1;
        ViewerMove.X = ViewerMove.Y = 0;
    }

    private void ViewerStage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ViewerImage.Visibility != Visibility.Visible) return;
        var k = e.Delta > 0 ? 1.15 : 1 / 1.15;
        var scale = Math.Clamp(ViewerScale.ScaleX * k, 1, 10);
        ViewerScale.ScaleX = ViewerScale.ScaleY = scale;
        if (scale <= 1.001) ViewerMove.X = ViewerMove.Y = 0;
        e.Handled = true;
    }

    private void ViewerStage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && ViewerImage.Visibility == Visibility.Visible)
        {
            ResetZoom();
            return;
        }
        if (ViewerScale.ScaleX <= 1.001 || ViewerImage.Visibility != Visibility.Visible) return;
        _dragging = true;
        _dragStart = e.GetPosition(ViewerStage);
        _moveStartX = ViewerMove.X;
        _moveStartY = ViewerMove.Y;
        ViewerStage.CaptureMouse();
    }

    private void ViewerStage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(ViewerStage);
        ViewerMove.X = _moveStartX + (p.X - _dragStart.X);
        ViewerMove.Y = _moveStartY + (p.Y - _dragStart.Y);
    }

    private void ViewerStage_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ViewerStage.ReleaseMouseCapture();
        e.Handled = true;
    }

    // ---- video controls --------------------------------------------------------------------

    private void StartViewerTimer()
    {
        _viewerTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _viewerTimer.Tick -= ViewerTimer_Tick;
        _viewerTimer.Tick += ViewerTimer_Tick;
        _viewerTimer.Start();
    }

    private void ViewerTimer_Tick(object? sender, EventArgs e)
    {
        if (ViewerVideo.Source is null || !ViewerVideo.NaturalDuration.HasTimeSpan) return;
        var total = ViewerVideo.NaturalDuration.TimeSpan;
        var pos = ViewerVideo.Position;
        _updatingSeek = true;
        ViewerSeek.Maximum = Math.Max(1, total.TotalSeconds);
        ViewerSeek.Value = pos.TotalSeconds;
        _updatingSeek = false;
        ViewerTime.Text = Fmt.Duration((int)pos.TotalSeconds) + " / " + Fmt.Duration((int)total.TotalSeconds);
    }

    private void ViewerSeek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSeek || ViewerVideo.Source is null) return;
        ViewerVideo.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    private void ViewerVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ViewerVideo is not null && _viewerTile?.Kind != MediaKind.Animation) ViewerVideo.Volume = e.NewValue;
    }

    private void ViewerPlay_Click(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (ViewerVideo.Source is null) return;
        if (_viewerPlaying) ViewerVideo.Pause(); else ViewerVideo.Play();
        _viewerPlaying = !_viewerPlaying;
        UpdatePlayGlyph();
    }

    private void UpdatePlayGlyph() => ViewerPlay.Content = _viewerPlaying ? "\uE769" : "\uE768";

    private void ViewerVideo_MediaOpened(object sender, RoutedEventArgs e) => ViewerTimer_Tick(null, EventArgs.Empty);

    private void ViewerVideo_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (_viewerTile?.Kind == MediaKind.Animation)
        {
            // GIFs loop.
            ViewerVideo.Position = TimeSpan.Zero;
            ViewerVideo.Play();
            return;
        }
        ViewerVideo.Position = TimeSpan.Zero;
        ViewerVideo.Pause();
        _viewerPlaying = false;
        UpdatePlayGlyph();
    }

    private void ViewerVideo_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        _viewerPlaying = false;
        UpdatePlayGlyph();
        ViewerVideo.Visibility = Visibility.Collapsed;
        ViewerImage.Visibility = Visibility.Visible;
        ViewerControls.Visibility = Visibility.Collapsed;
        SetViewerStatus("Встроенный плеер не поддерживает этот формат. Нажмите ↗ вверху, чтобы открыть во внешнем плеере.");
    }
}
