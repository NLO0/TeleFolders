using System.Text.Json;

namespace TeleFolders.Core;

/// <summary>Small helpers for reading TDLib JSON (int64 values arrive as strings).</summary>
public static class JsonExt
{
    public static bool TryGet(this JsonElement e, string name, out JsonElement value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out value))
            return false;
        return value.ValueKind != JsonValueKind.Null && value.ValueKind != JsonValueKind.Undefined;
    }

    public static string TdType(this JsonElement e) =>
        e.TryGet("@type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";

    public static string Str(this JsonElement e, string name, string def = "") =>
        e.TryGet(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : def;

    public static long Long(this JsonElement e, string name, long def = 0)
    {
        if (!e.TryGet(name, out var v)) return def;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetInt64(out var n) ? n : (long)v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var s))
            return s;
        return def;
    }

    /// <summary>Reads a JSON value that is either a number or a numeric string.</summary>
    public static long AsLong(this JsonElement v) =>
        v.ValueKind == JsonValueKind.Number ? (v.TryGetInt64(out var n) ? n : (long)v.GetDouble())
        : v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var s) ? s
        : 0;

    public static int Int(this JsonElement e, string name, int def = 0) =>
        (int)Math.Clamp(e.Long(name, def), int.MinValue, int.MaxValue);

    public static bool Bool(this JsonElement e, string name, bool def = false) =>
        e.TryGet(name, out var v) ? v.ValueKind == JsonValueKind.True : def;
}
