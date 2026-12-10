using System.Text.Json;
using System.Text.RegularExpressions;
using NaughtyCommits.Models;

namespace NaughtyCommits.Services;

public static class AiResponseParser
{
    public static RoastVerdict Parse(string content, IReadOnlyList<CommitRecord> allowedCommits,
        IReadOnlyList<CommitRecord>? allowedBestCommits = null)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 24000) throw new JsonException("Invalid verdict length.");
        var json = content.Trim();
        if (json.StartsWith("```", StringComparison.Ordinal))
        {
            var newline = json.IndexOf('\n');
            if (newline < 0 || !json.EndsWith("```", StringComparison.Ordinal)) throw new JsonException("Invalid fence.");
            var language = json[3..newline].Trim();
            if (language.Length > 0 && !language.Equals("json", StringComparison.OrdinalIgnoreCase)) throw new JsonException("Invalid fence.");
            json = json[(newline + 1)..^3].Trim();
        }
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("A verdict must be an object.");
        var roast = Text(root, "roast", 45);
        var penance = Text(root, "penance", 20);
        if (!root.TryGetProperty("worst", out var worst) || worst.ValueKind != JsonValueKind.Array)
            throw new JsonException("Worst must be an array.");
        var allowed = allowedCommits.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var comments = new List<RoastCommitComment>();
        foreach (var entry in worst.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid commit comment.");
            var id = Required(entry, "commitId");
            if (!allowed.Contains(id) || seen.Contains(id) || comments.Count >= 3) continue;
            var comment = Text(entry, "comment", 15);
            seen.Add(id);
            comments.Add(new(id, comment));
        }
        var bestComments = new List<RoastCommitComment>();
        if (root.TryGetProperty("best", out var best) && best.ValueKind == JsonValueKind.Array)
        {
            var allowedBest = (allowedBestCommits ?? []).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            var seenBest = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in best.EnumerateArray())
            {
                try
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    var id = Required(entry, "commitId");
                    if (!allowedBest.Contains(id) || seenBest.Contains(id) || bestComments.Count >= 3) continue;
                    var comment = Text(entry, "comment", 20);
                    seenBest.Add(id);
                    bestComments.Add(new(id, comment));
                }
                catch (JsonException) { /* A malformed Santa comment must not discard Krampus's verdict. */ }
            }
        }
        return new(roast, penance, false, comments, bestComments);
    }

    private static string Required(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(property.GetString()))
            throw new JsonException($"Invalid {name}.");
        return property.GetString()!;
    }

    private static string Text(JsonElement element, string name, int wordLimit)
    {
        var value = Required(element, name);
        if (value.Length > 8000) throw new JsonException("Verdict text is too long.");
        return PlainText(value, wordLimit);
    }

    internal static string PlainText(string value, int wordLimit)
    {
        var plain = Regex.Replace(value, @"<[^>]*>", " ");
        plain = Regex.Replace(plain, @"[\\`*_#\[\]{}~|]", "");
        plain = new string(plain.Where(c => !char.IsControl(c) || char.IsWhiteSpace(c)).ToArray());
        var words = plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) throw new JsonException("Empty verdict text.");
        return string.Join(" ", words.Take(wordLimit));
    }
}
