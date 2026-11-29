using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TeleFolders.Core;

namespace TeleFolders.Wpf;

/// <summary>Loads TDLib files (avatars, photos) as frozen images, with caching. UI thread only.</summary>
public static class Media
{
    public static TdSession? Session { get; set; }

    private static readonly Dictionary<(int, int), ImageSource> Cache = new();
    private static readonly Dictionary<(int, int), List<Action<ImageSource>>> Waiting = new();

    public static void Load(int fileId, int decodeWidth, Action<ImageSource> apply)
    {
        if (fileId == 0) return;
        var key = (fileId, decodeWidth);
        if (Cache.TryGetValue(key, out var cached)) { apply(cached); return; }
        if (Waiting.TryGetValue(key, out var list)) { list.Add(apply); return; }
        Waiting[key] = new List<Action<ImageSource>> { apply };
        _ = LoadAsync(key);
    }

    public static void LoadAvatar(int fileId, Action<Brush> apply) =>
        Load(fileId, 128, img =>
        {
            var brush = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            apply(brush);
        });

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
        if (image is null) return;
        Cache[key] = image;
        foreach (var cb in callbacks) cb(image);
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
}
