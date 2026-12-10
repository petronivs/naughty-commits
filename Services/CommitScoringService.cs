using System.Text.RegularExpressions;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;

namespace NaughtyCommits.Services;

/// <summary>
/// First-line, nonmerge scoring: baseline 10; vague +25, short +20,
/// consecutive near-duplicate +20, caps +15, profanity +20, local night +10;
/// descriptive (at least 40 chars and six words) -15, conventional prefix -10.
/// Clamp each commit to 0..100, average, round midpoint away from zero.
/// Input order defines consecutive; best and worst ties retain input order.
/// Duplicate comparison lowercases, replaces non-ASCII-alphanumerics with spaces,
/// trims and caps at 500 chars; Levenshtein distance must be at most
/// max(1, floor(longer length / 5)). Exact normalized matches also qualify.
/// Vague words: fix/fixes/fixed/wip/stuff/asdf. Profanity is bounded whole words:
/// fuck/fucking/fucked/shit/shitty/damn/hell/crap/bullshit. CAPS needs four letters.
/// </summary>
public sealed class CommitScoringService : ICommitScoringService
{
    public AuditScore Score(IReadOnlyList<CommitRecord> commits)
    {
        var scored = new List<ScoredCommit>();
        string? previous = null;
        foreach (var commit in commits)
        {
            var line = commit.FirstLine.Trim();
            if (commit.IsMerge || Regex.IsMatch(line, @"^merge(?:\s|$)", RegexOptions.IgnoreCase))
                continue;
            var reasons = new List<string>();
            var points = 10;
            void Add(int amount, string reason) { points += amount; reasons.Add(reason); }
            if (Regex.IsMatch(line, @"\b(fix|fixes|fixed|wip|stuff|asdf)\b", RegexOptions.IgnoreCase))
                Add(25, "Vague ritual words");
            if (line.Length < 10) Add(20, "Fewer than ten characters");
            var normalized = Regex.Replace(line.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
            if (normalized.Length > 500) normalized = normalized[..500];
            if (previous is not null && NearDuplicate(previous, normalized))
                Add(20, "Repeats the previous nonmerge message");
            previous = normalized;
            var letters = line.Where(char.IsLetter).ToArray();
            if (letters.Length >= 4 && letters.All(char.IsUpper)) Add(15, "ALL CAPS shouting");
            if (Regex.IsMatch(line, @"\b(fuck|fucking|fucked|shit|shitty|damn|hell|crap|bullshit)\b", RegexOptions.IgnoreCase))
                Add(20, "Profanity in the ledger");
            if (commit.AuthoredAt.Hour < 5) Add(10, "Authored between midnight and 04:59 local time");
            if (line.Length >= 40 && Regex.Matches(line, @"\S+").Count >= 6)
                Add(-15, "Descriptive message");
            if (Regex.IsMatch(line, @"^(feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(\([^)]+\))?!?:\s+\S", RegexOptions.IgnoreCase))
                Add(-10, "Conventional commit prefix");
            points = Math.Clamp(points, 0, 100);
            var badReasons = reasons.Where(r => r is not "Descriptive message" and not "Conventional commit prefix").ToArray();
            var subject = string.Join(" ", Regex.Matches(line, @"[\p{L}\p{N}]+").Take(4)
                .Select(word => word.Value.Length > 24 ? word.Value[..24] : word.Value));
            if (subject.Length == 0) subject = "Unlabelled parcel";
            var remark = badReasons.FirstOrDefault() switch
            {
                "Vague ritual words" => "A mystery parcel needs a proper label.",
                "Fewer than ten characters" => "A subject this small leaves the ledger guessing.",
                "Repeats the previous nonmerge message" => "The previous entry already rang this bell.",
                "ALL CAPS shouting" => "The workshop heard you; now explain the change.",
                "Profanity in the ledger" => "Soap for the ledger; details for the next keeper.",
                "Authored between midnight and 04:59 local time" => "Midnight ink again; leave a trail for daylight.",
                _ => "A legible offering; even Krampus can follow this trail."
            };
            var comment = $"{subject}: {remark}";
            scored.Add(new(commit, points, reasons, comment));
        }
        var total = scored.Count == 0 ? 0 : (int)Math.Round(scored.Average(c => c.NaughtyPoints), MidpointRounding.AwayFromZero);
        return new(total, NaughtyRanks.FromScore(total), scored.Count,
            scored.OrderByDescending(c => c.NaughtyPoints).Take(3).ToArray())
        {
            BestCommits = scored.OrderBy(c => c.NaughtyPoints).Take(3)
                .Select(c => c with { Comment = SantaComment(c) }).ToArray()
        };
    }

    private static string SantaComment(ScoredCommit commit)
    {
        var descriptive = commit.Reasons.Contains("Descriptive message");
        var conventional = commit.Reasons.Contains("Conventional commit prefix");
        return (descriptive, conventional) switch
        {
            (true, true) => "A descriptive-length subject and conventional prefix: two small gifts for the ledger. Ho, reasonably ho.",
            (true, false) => "This subject earns the descriptive-length credit. Santa found a little extra wrapping in the ledger.",
            (false, true) => "A conventional prefix labels this parcel; Santa appreciates a little structure, even when other rules grumble.",
            _ when commit.NaughtyPoints > 10 => "Among this batch’s least naughty messages. Santa offers relative mercy, not a clean bill.",
            _ => "One of this batch’s least naughty parcels. A little seasonal mercy; no grand claims about the contents."
        };
    }

    private static bool NearDuplicate(string left, string right)
    {
        if (left == right) return true;
        if (left.Length == 0 || right.Length == 0) return false;
        var max = Math.Max(left.Length, right.Length);
        if (Math.Abs(left.Length - right.Length) > Math.Max(1, max / 5)) return false;
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var i = 1; i <= left.Length; i++)
        {
            var current = new int[right.Length + 1];
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1));
            previous = current;
        }
        return previous[right.Length] <= Math.Max(1, max / 5);
    }
}
