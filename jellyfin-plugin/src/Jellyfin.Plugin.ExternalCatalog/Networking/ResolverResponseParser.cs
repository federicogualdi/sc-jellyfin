using System.Text.Json;
using Jellyfin.Plugin.ExternalCatalog.Mapping;

namespace Jellyfin.Plugin.ExternalCatalog.Networking;

/// <summary>Pure parser for the optional external "resolver" endpoint response.</summary>
public static class ResolverResponseParser
{
    public static IReadOnlyList<string> Parse(string body, string? jsonPath)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return Array.Empty<string>();
        }

        var results = new List<string>();
        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var el = JsonPathReader.Select(doc.RootElement, jsonPath);
                if (el is { ValueKind: JsonValueKind.String })
                {
                    results.Add(el.Value.GetString()!);
                }
                else if (el is { ValueKind: JsonValueKind.Array })
                {
                    results.AddRange(el.Value.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!));
                }
            }
            catch (JsonException)
            {
                // fall through to empty
            }
        }
        else
        {
            results.AddRange(body.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return results
            .Where(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .Select(UrlHelper.NormalizeBase)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
