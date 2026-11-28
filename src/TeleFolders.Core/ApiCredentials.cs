using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>Your own api_id / api_hash from my.telegram.org.</summary>
public sealed record ApiCredentials(int ApiId, string ApiHash)
{
    /// <summary>
    /// Looks for env vars TELEFOLDERS_API_ID / TELEFOLDERS_API_HASH, then api.json next to the exe,
    /// then %APPDATA%\TeleFolders\api.json. File format: {"api_id": 123456, "api_hash": "..."}.
    /// </summary>
    public static ApiCredentials? Load()
    {
        var envId = Environment.GetEnvironmentVariable("TELEFOLDERS_API_ID");
        var envHash = Environment.GetEnvironmentVariable("TELEFOLDERS_API_HASH");
        if (int.TryParse(envId, out var id) && !string.IsNullOrWhiteSpace(envHash))
            return new ApiCredentials(id, envHash.Trim());

        foreach (var path in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "api.json"),
            Path.Combine(AppSettings.DataDir, "api.json"),
        })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                var apiId = root.Int("api_id");
                var apiHash = root.Str("api_hash");
                if (apiId > 0 && apiHash.Length > 0) return new ApiCredentials(apiId, apiHash);
            }
            catch { }
        }
        return null;
    }
}
