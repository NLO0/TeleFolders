using System.Windows.Media;
using System.Windows.Threading;

namespace TeleFolders.Wpf;

/// <summary>Plays one voice message / audio file at a time (MediaPlayer, so no window is needed).</summary>
public sealed class AudioController
{
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private MediaTile? _current;
    private string? _path;
    private int _token;

    public event Action<MediaTile>? Started;

    public AudioController()
    {
        _timer.Tick += (_, _) => Tick();
        _player.MediaEnded += (_, _) => Stop();
        _player.MediaFailed += (_, _) =>
        {
            var path = _path;
            Stop();
            // The built-in decoder may lack Opus: let the default player try.
            if (path is not null) Media.OpenExternal(path);
        };
    }

    public async Task ToggleAsync(MediaTile tile)
    {
        if (ReferenceEquals(tile, _current))
        {
            if (tile.IsPlaying)
            {
                _player.Pause();
                tile.SetPlaying(false);
                _timer.Stop();
            }
            else
            {
                _player.Play();
                tile.SetPlaying(true);
                _timer.Start();
            }
            return;
        }

        Stop();
        var token = ++_token;
        var path = await tile.EnsureFileAsync();
        if (path is null || token != _token) return;

        _current = tile;
        _path = path;
        _player.Open(new Uri(path));
        _player.Play();
        tile.SetPlaying(true);
        _timer.Start();
        Started?.Invoke(tile);
    }

    public void Stop()
    {
        _token++;
        _timer.Stop();
        _player.Stop();
        if (_current is not null)
        {
            _current.SetPlaying(false);
            _current.SetAudioProgress(0);
        }
        _current = null;
        _path = null;
    }

    private void Tick()
    {
        if (_current is null) return;
        var total = _player.NaturalDuration.HasTimeSpan
            ? _player.NaturalDuration.TimeSpan.TotalSeconds
            : _current.Info.Duration;
        if (total > 0) _current.SetAudioProgress(_player.Position.TotalSeconds / total);
    }
}
