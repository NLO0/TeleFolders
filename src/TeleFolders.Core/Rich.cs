using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeleFolders.Core;

/// <summary>Reads and writes the entities of a TDLib formattedText.</summary>
public static class TextEntities
{
    public static List<TextEntity> Parse(JsonElement formatted)
    {
        var result = new List<TextEntity>();
        if (!formatted.TryGet("entities", out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
        foreach (var e in arr.EnumerateArray())
        {
            var length = e.Int("length");
            if (length <= 0 || !e.TryGet("type", out var t)) continue;
            var offset = e.Int("offset");
            TextEntity? entity = t.TdType() switch
            {
                "textEntityTypeBold" => new(offset, length, "bold"),
                "textEntityTypeItalic" => new(offset, length, "italic"),
                "textEntityTypeUnderline" => new(offset, length, "underline"),
                "textEntityTypeStrikethrough" => new(offset, length, "strike"),
                "textEntityTypeSpoiler" => new(offset, length, "spoiler"),
                "textEntityTypeCode" => new(offset, length, "code"),
                "textEntityTypePre" => new(offset, length, "pre"),
                "textEntityTypePreCode" => new(offset, length, "pre", t.Str("language")),
                "textEntityTypeBlockQuote" or "textEntityTypeExpandableBlockQuote" => new(offset, length, "quote"),
                "textEntityTypeUrl" => new(offset, length, "url"),
                "textEntityTypeEmailAddress" => new(offset, length, "email"),
                "textEntityTypePhoneNumber" => new(offset, length, "phone"),
                "textEntityTypeMention" => new(offset, length, "mention"),
                "textEntityTypeHashtag" or "textEntityTypeCashtag" => new(offset, length, "hashtag"),
                "textEntityTypeBotCommand" => new(offset, length, "command"),
                "textEntityTypeTextUrl" => new(offset, length, "textlink", t.Str("url")),
                "textEntityTypeMentionName" => new(offset, length, "mentionname", t.Long("user_id").ToString()),
                _ => null,
            };
            if (entity is not null) result.Add(entity);
        }
        return result;
    }

    /// <summary>Builds a TDLib formattedText object (text + entities).</summary>
    public static JsonObject ToTd(string text, IEnumerable<TextEntity> entities)
    {
        var arr = new JsonArray();
        foreach (var e in entities)
        {
            JsonObject? type = e.Type switch
            {
                "bold" => new JsonObject { ["@type"] = "textEntityTypeBold" },
                "italic" => new JsonObject { ["@type"] = "textEntityTypeItalic" },
                "underline" => new JsonObject { ["@type"] = "textEntityTypeUnderline" },
                "strike" => new JsonObject { ["@type"] = "textEntityTypeStrikethrough" },
                "spoiler" => new JsonObject { ["@type"] = "textEntityTypeSpoiler" },
                "code" => new JsonObject { ["@type"] = "textEntityTypeCode" },
                "pre" => new JsonObject { ["@type"] = "textEntityTypePre" },
                "quote" => new JsonObject { ["@type"] = "textEntityTypeBlockQuote" },
                "textlink" => new JsonObject { ["@type"] = "textEntityTypeTextUrl", ["url"] = e.Value },
                _ => null,
            };
            if (type is null) continue;
            arr.Add(new JsonObject
            {
                ["@type"] = "textEntity",
                ["offset"] = e.Offset,
                ["length"] = e.Length,
                ["type"] = type,
            });
        }
        return new JsonObject { ["@type"] = "formattedText", ["text"] = text, ["entities"] = arr };
    }
}

/// <summary>
/// Markers typed in the composer, the same ones the official client understands:
/// **bold**, __italic__, ~~strikethrough~~, ||spoiler||, `code`, ```pre```; plus &lt;u&gt;underline&lt;/u&gt;
/// and [text](https://link). The composer is a plain text box, so formatting is shown as markers.
/// </summary>
public static class TextMarkup
{
    private static readonly (string Token, string Type)[] Pairs =
    {
        ("**", "bold"), ("__", "italic"), ("~~", "strike"), ("||", "spoiler"),
    };

    private const int MaxDepth = 6;

    public static (string Text, List<TextEntity> Entities) Parse(string input)
    {
        var entities = new List<TextEntity>();
        var sb = new StringBuilder(input.Length);
        Run(input, 0, input.Length, sb, entities, 0);
        entities.Sort((a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : b.Length.CompareTo(a.Length));
        return (sb.ToString(), entities);
    }

    private static bool At(string s, int i, int to, string token) =>
        i + token.Length <= to && string.CompareOrdinal(s, i, token, 0, token.Length) == 0;

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static void Run(string s, int from, int to, StringBuilder sb, List<TextEntity> ents, int depth)
    {
        var i = from;
        while (i < to)
        {
            if (At(s, i, to, "```"))
            {
                var end = IndexOf(s, "```", i + 3, to);
                if (end > i + 3)
                {
                    var body = s.Substring(i + 3, end - i - 3);
                    if (body.StartsWith("\r\n")) body = body[2..];
                    else if (body.StartsWith('\n')) body = body[1..];
                    body = body.TrimEnd('\r', '\n');
                    if (body.Length > 0)
                    {
                        ents.Add(new TextEntity(sb.Length, body.Length, "pre"));
                        sb.Append(body);
                        i = end + 3;
                        continue;
                    }
                }
            }
            else if (s[i] == '`')
            {
                var end = IndexOf(s, "`", i + 1, to);
                if (end > i + 1 && s.IndexOf('\n', i + 1, end - i - 1) < 0)
                {
                    ents.Add(new TextEntity(sb.Length, end - i - 1, "code"));
                    sb.Append(s, i + 1, end - i - 1);
                    i = end + 1;
                    continue;
                }
            }
            else if (depth < MaxDepth && TryPair(s, i, to, sb, ents, depth, out var next))
            {
                i = next;
                continue;
            }
            else if (depth < MaxDepth && s[i] == '[' && TryLink(s, i, to, sb, ents, depth, out next))
            {
                i = next;
                continue;
            }
            else if (depth < MaxDepth && At(s, i, to, "<u>") && TryUnderline(s, i, to, sb, ents, depth, out next))
            {
                i = next;
                continue;
            }
            sb.Append(s[i]);
            i++;
        }
    }

    private static int IndexOf(string s, string token, int from, int to)
    {
        if (from >= to) return -1;
        return s.IndexOf(token, from, to - from, StringComparison.Ordinal);
    }

    private static bool TryPair(string s, int i, int to, StringBuilder sb, List<TextEntity> ents, int depth, out int next)
    {
        next = i;
        foreach (var (token, type) in Pairs)
        {
            if (!At(s, i, to, token)) continue;
            // "snake__case__name" and "a**b" must stay untouched: italic needs word boundaries.
            if (type == "italic" && i > 0 && IsWord(s[i - 1])) continue;
            var open = i + token.Length;
            if (open >= to || char.IsWhiteSpace(s[open])) continue;
            var search = open;
            while (true)
            {
                var end = IndexOf(s, token, search, to);
                if (end < 0) break;
                var okInner = end > open && !char.IsWhiteSpace(s[end - 1]);
                var okAfter = type != "italic" || end + token.Length >= to || !IsWord(s[end + token.Length]);
                if (okInner && okAfter)
                {
                    var start = sb.Length;
                    Run(s, open, end, sb, ents, depth + 1);
                    if (sb.Length > start) ents.Add(new TextEntity(start, sb.Length - start, type));
                    next = end + token.Length;
                    return true;
                }
                search = end + 1;
            }
        }
        return false;
    }

    private static bool TryLink(string s, int i, int to, StringBuilder sb, List<TextEntity> ents, int depth, out int next)
    {
        next = i;
        var close = IndexOf(s, "](", i + 1, to);
        if (close <= i + 1) return false;
        var urlEnd = IndexOf(s, ")", close + 2, to);
        if (urlEnd < 0) return false;
        var url = s.Substring(close + 2, urlEnd - close - 2).Trim();
        if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
              || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
              || url.StartsWith("tg://", StringComparison.OrdinalIgnoreCase)
              || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            || url.Contains(' ')) return false;
        var start = sb.Length;
        Run(s, i + 1, close, sb, ents, depth + 1);
        if (sb.Length == start) return false;
        ents.Add(new TextEntity(start, sb.Length - start, "textlink", url));
        next = urlEnd + 1;
        return true;
    }

    private static bool TryUnderline(string s, int i, int to, StringBuilder sb, List<TextEntity> ents, int depth, out int next)
    {
        next = i;
        var end = s.IndexOf("</u>", i + 3, Math.Max(0, to - i - 3), StringComparison.OrdinalIgnoreCase);
        if (end <= i + 3) return false;
        var start = sb.Length;
        Run(s, i + 3, end, sb, ents, depth + 1);
        if (sb.Length > start) ents.Add(new TextEntity(start, sb.Length - start, "underline"));
        next = end + 4;
        return true;
    }

    // ---- entities -> markers (used when editing a message) ---------------------------------

    private static (string Open, string Close)? MarkerFor(TextEntity e) => e.Type switch
    {
        "bold" => ("**", "**"),
        "italic" => ("__", "__"),
        "strike" => ("~~", "~~"),
        "spoiler" => ("||", "||"),
        "code" => ("`", "`"),
        "pre" => ("```\n", "\n```"),
        "underline" => ("<u>", "</u>"),
        "textlink" when e.Value.Length > 0 => ("[", "](" + e.Value + ")"),
        _ => null,
    };

    public static string ToMarkers(string text, IReadOnlyList<TextEntity> entities)
    {
        var events = new List<(int Pos, int Kind, int Key, string Str)>();
        foreach (var e in entities)
        {
            if (e.Length <= 0 || e.Offset < 0 || e.Offset + e.Length > text.Length) continue;
            if (MarkerFor(e) is not { } m) continue;
            events.Add((e.Offset, 1, -e.Length, m.Open));          // longer (outer) entities open first
            events.Add((e.Offset + e.Length, 0, -e.Offset, m.Close)); // inner (later-starting) entities close first
        }
        if (events.Count == 0) return text;

        events.Sort((a, b) =>
        {
            var c = a.Pos.CompareTo(b.Pos);
            if (c != 0) return c;
            c = a.Kind.CompareTo(b.Kind); // closers (0) before openers (1)
            return c != 0 ? c : a.Key.CompareTo(b.Key);
        });

        var sb = new StringBuilder(text.Length + events.Count * 3);
        var next = 0;
        foreach (var ev in events)
        {
            if (ev.Pos > next)
            {
                sb.Append(text, next, ev.Pos - next);
                next = ev.Pos;
            }
            sb.Append(ev.Str);
        }
        sb.Append(text, next, text.Length - next);
        return sb.ToString();
    }
}
