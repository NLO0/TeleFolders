using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

/// <summary>Loads TDLib files (avatars, photos, thumbnails) as frozen images, with caching. UI thread only.</summary>
public static class Media
{
    public static TdSession? Session { get; set; }

    private static readonly Dictionary<(int, int), ImageSource> Cache = new();
    private static readonly Dictionary<(int, int), List<(Action<ImageSource> Ok, Action? Fail)>> Waiting = new();

    /// <summary>fileId, downloaded bytes, total bytes, completed. Raised on the UI thread.</summary>
    public static event Action<int, long, long, bool>? FileProgress;

    public static void NotifyFile(JsonElement file)
    {
        var id = file.Int("id");
        if (id == 0 || !file.TryGet("local", out var local)) return;
        var total = file.Long("size");
        if (total == 0) total = file.Long("expected_size");
        FileProgress?.Invoke(id, local.Long("downloaded_size"), total, local.Bool("is_downloading_completed"));
    }

    public static void Load(int fileId, int decodeWidth, Action<ImageSource> apply, Action? failed = null)
    {
        if (fileId == 0)
        {
            failed?.Invoke();
            return;
        }
        var key = (fileId, decodeWidth);
        if (Cache.TryGetValue(key, out var cached)) { apply(cached); return; }
        if (Waiting.TryGetValue(key, out var list)) { list.Add((apply, failed)); return; }
        Waiting[key] = new List<(Action<ImageSource>, Action?)> { (apply, failed) };
        _ = LoadAsync(key);
    }

    public static void LoadAvatar(int fileId, Action<Brush> apply) =>
        Load(fileId, 128, img =>
        {
            var brush = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            apply(brush);
        });

    public static Brush BrushOf(ImageSource image)
    {
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        return brush;
    }

    private static async Task LoadAsync((int Id, int Width) key)
    {
        string? path = null;
        try { if (Session is not null) path = await Session.GetFileAsync(key.Id); }
        catch { }

        ImageSource? image = null;
        if (path is not null && File.Exists(path))
        {
            try { image = Decode(path, key.Width); }
            catch { }
        }

        var callbacks = Waiting[key];
        Waiting.Remove(key);
        if (image is null)
        {
            foreach (var cb in callbacks) cb.Fail?.Invoke();
            return;
        }
        Cache[key] = image;
        foreach (var cb in callbacks) cb.Ok(image);
    }

    private static BitmapImage Decode(string path, int width)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.UriSource = new Uri(path);
        if (width > 0) bmp.DecodePixelWidth = width;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Decodes the tiny blurred JPEG that comes with photos and videos.</summary>
    public static ImageSource? FromBytes(byte[]? data)
    {
        if (data is null || data.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(data);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ---- files -----------------------------------------------------------------------------

    public static bool IsReady(int fileId) =>
        fileId != 0 && Session is not null && Session.Store.TryGetFile(fileId, out var path) && File.Exists(path);

    /// <summary>Local path of a file, downloading it first when needed (null on failure).</summary>
    public static Task<string?> GetPathAsync(int fileId) =>
        Session is null ? Task.FromResult<string?>(null) : Session.GetFileAsync(fileId);

    public static void OpenExternal(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }
}
