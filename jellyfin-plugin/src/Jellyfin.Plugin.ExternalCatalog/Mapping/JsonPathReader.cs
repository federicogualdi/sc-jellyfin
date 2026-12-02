using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.ExternalCatalog.Mapping;

/// <summary>
/// Minimal, pure JSON path reader. Syntax: "a.b[0].c", optional leading "$." and
/// '|' separated fallbacks ("poster|image"). Empty path = the element itself.
/// </summary>
public static class JsonPathReader
{
    public static JsonElement? Select(JsonElement root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return root;
        }

        foreach (var alternative in path.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var result = SelectSingle(root, alternative);
            if (result is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
            {
                return result;
            }
        }

        return null;
    }

    public static string? GetString(JsonElement root, string? path)
    {
        var el = Select(root, path);
        if (el is null)
        {
            return null;
        }

        return el.Value.ValueKind switch
        {
            JsonValueKind.String => el.Value.GetString(),
            JsonValueKind.Number => el.Value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    /// <summary>Reads an int; for strings like "2021-05-01" or "2021" extracts the leading 4-digit year.</summary>
    public static int? GetYear(JsonElement root, string? path)
    {
        var text = GetString(root, path);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        var head = text.Length >= 4 ? text[..4] : text;
        return int.TryParse(head, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is > 0 and < 3000
            ? year
            : null;
    }

    /// <summary>Reads a floating point number (JSON number or numeric string), invariant culture.</summary>
    public static double? GetDouble(JsonElement root, string? path)
    {
        var text = GetString(root, path);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static long? GetLong(JsonElement root, string? path)
    {
        var text = GetString(root, path);
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static IReadOnlyList<JsonElement> GetArray(JsonElement root, string? path)
    {
        var el = Select(root, path);
        if (el is { ValueKind: JsonValueKind.Array })
        {
            return el.Value.EnumerateArray().ToList();
        }

        return Array.Empty<JsonElement>();
    }

    private static JsonElement? SelectSingle(JsonElement root, string path)
    {
        if (path.StartsWith("$.", StringComparison.Ordinal))
        {
            path = path[2..];
        }
        else if (path == "$")
        {
            return root;
        }

        var current = root;
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = segment;
            var indexes = new List<int>();
            var bracket = segment.IndexOf('[');
            if (bracket >= 0)
            {
                name = segment[..bracket];
                var rest = segment[bracket..];
                foreach (var part in rest.Split(new[] { '[', ']' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var idx))
                    {
                        return null;
                    }

                    indexes.Add(idx);
                }
            }

            if (name.Length > 0)
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out var next))
                {
                    return null;
                }

                current = next;
            }

            foreach (var idx in indexes)
            {
                if (current.ValueKind != JsonValueKind.Array || idx >= current.GetArrayLength())
                {
                    return null;
                }

                current = current[idx];
            }
        }

        return current;
    }
}
