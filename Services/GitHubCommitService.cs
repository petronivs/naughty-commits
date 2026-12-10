using System.Globalization;
using System.Net;
using System.Text.Json;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;

namespace NaughtyCommits.Services;

public sealed class GitHubCommitService(HttpClient http) : IGitHubCommitService
{
    private const string Api = "https://api.github.com";

    public async Task<RandomUserResult> GetRandomUserAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Sample established account IDs without needing another request for GitHub's latest ID.
        // Gaps/deleted accounts and the fixed range mean this is deliberately not uniform.
        var since = Random.Shared.Next(100_000_000);
        try
        {
            using var response = await GetAsync($"{Api}/users?since={since}&per_page=20", cancellationToken);
            if (RateLimit(response) is { } rate) return new(null, rate);
            if (!response.IsSuccessStatusCode)
                return new(null, new(AuditErrorKind.Unexpected, "GitHub's guest list would not open. Try another draw, or use the offline demo."));
            using var json = await ReadAsync(response, cancellationToken);
            if (json.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
            var logins = json.RootElement.EnumerateArray().Take(20)
                .Where(user => user.ValueKind == JsonValueKind.Object &&
                    user.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                    type.GetString() == "User")
                .Select(user => user.TryGetProperty("login", out var login) && login.ValueKind == JsonValueKind.String
                    ? login.GetString() : null)
                .Where(login => login is not null && AuditService.IsValid(login)).ToArray();
            return logins.Length == 0
                ? new(null, new(AuditErrorKind.Unexpected, "No public souls appeared in this draw. Try again, enter a username, or summon the offline demo."))
                : new(logins[Random.Shared.Next(logins.Length)]);
        }
        catch (HttpRequestException)
        {
            return new(null, new(AuditErrorKind.Offline, "The mountain road to GitHub is closed. Check your connection, or summon the offline demo."));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(null, new(AuditErrorKind.Offline, "GitHub's guest list timed out. Try again, or summon the offline demo."));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new(null, new(AuditErrorKind.Unexpected, "GitHub sent an unreadable guest list. No username was invented; please retry."));
        }
    }

    public async Task<CommitFetchResult> GetCommitsAsync(string username, CancellationToken cancellationToken = default)
    {
        username = AuditService.Normalize(username);
        if (!AuditService.IsValid(username))
            return Failure(AuditErrorKind.InvalidUsername, "The ledger requires a valid GitHub username.");
        var escaped = Uri.EscapeDataString(username);
        try
        {
            using var response = await GetAsync($"{Api}/search/commits?q=author:{escaped}&sort=author-date&order=desc&per_page=50", cancellationToken);
            if (RateLimit(response) is { } rate) return new([], CommitSource.Search, rate);
            if (response.IsSuccessStatusCode)
            {
                using var json = await ReadAsync(response, cancellationToken);
                var commits = ParseCommits(json.RootElement.GetProperty("items"), null);
                if (commits.Count > 0) return new(commits, CommitSource.Search);
                return await EmptyOrUnknownAsync(escaped, CommitSource.Search, cancellationToken);
            }
            if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                var identity = await CheckUserAsync(escaped, cancellationToken);
                if (identity is not null) return new([], CommitSource.Search, identity);
            }
        }
        catch (HttpRequestException) { }
        catch (JsonException) { }
        catch (KeyNotFoundException) { }
        catch (InvalidOperationException) { }
        catch (FormatException) { }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A client timeout may still permit the smaller repository fallback.
        }
        return await RepositoryFallbackAsync(escaped, cancellationToken);
    }

    private async Task<CommitFetchResult> RepositoryFallbackAsync(string username, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await GetAsync($"{Api}/users/{username}/repos?sort=pushed&direction=desc&per_page=3&type=owner", cancellationToken);
            if (RateLimit(response) is { } rate) return new([], CommitSource.RepositoryFallback, rate);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return Failure(AuditErrorKind.UnknownUser, "No such GitHub soul appears in the ledger.", CommitSource.RepositoryFallback);
            if (!response.IsSuccessStatusCode)
                return Failure(AuditErrorKind.Unexpected, "GitHub barred both ledger doors. Please try again shortly.", CommitSource.RepositoryFallback);
            using var repos = await ReadAsync(response, cancellationToken);
            if (repos.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
            var commits = new List<CommitRecord>();
            foreach (var repo in repos.RootElement.EnumerateArray().Take(3))
            {
                var name = RequiredString(repo, "full_name");
                var path = string.Join("/", name.Split('/').Select(Uri.EscapeDataString));
                using var commitResponse = await GetAsync($"{Api}/repos/{path}/commits?author={username}&per_page=50", cancellationToken);
                if (RateLimit(commitResponse) is { } commitRate)
                    return new([], CommitSource.RepositoryFallback, commitRate);
                if (commitResponse.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound) continue;
                if (!commitResponse.IsSuccessStatusCode)
                    return Failure(AuditErrorKind.Unexpected, "A repository ledger would not open. Try the audit again shortly.", CommitSource.RepositoryFallback);
                using var commitJson = await ReadAsync(commitResponse, cancellationToken);
                commits.AddRange(ParseCommits(commitJson.RootElement, name));
            }
            var latest = commits.DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(c => c.AuthoredAt).ThenBy(c => c.Id, StringComparer.Ordinal).Take(50).ToArray();
            return latest.Length == 0
                ? Failure(AuditErrorKind.NoCommits, "No public commits were found in the three recently pushed repositories. Private work stays beyond Krampus's sight.", CommitSource.RepositoryFallback)
                : new(latest, CommitSource.RepositoryFallback);
        }
        catch (HttpRequestException)
        {
            return Failure(AuditErrorKind.Offline, "The mountain road to GitHub is closed. Check your connection, or summon the offline demo.", CommitSource.RepositoryFallback);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(AuditErrorKind.Offline, "GitHub's bells timed out. Try again, or summon the offline demo.", CommitSource.RepositoryFallback);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return Failure(AuditErrorKind.Unexpected, "GitHub sent an unreadable ledger. No verdict was invented; please retry.", CommitSource.RepositoryFallback);
        }
    }

    private async Task<CommitFetchResult> EmptyOrUnknownAsync(string username, CommitSource source, CancellationToken cancellationToken)
    {
        var error = await CheckUserAsync(username, cancellationToken);
        return new([], source, error ?? new(AuditErrorKind.NoCommits,
            "This soul exists, but no public authored commits were found. Private repositories remain private."));
    }

    private async Task<AuditError?> CheckUserAsync(string username, CancellationToken cancellationToken)
    {
        using var response = await GetAsync($"{Api}/users/{username}", cancellationToken);
        if (RateLimit(response) is { } rate) return rate;
        if (response.StatusCode == HttpStatusCode.NotFound)
            return new(AuditErrorKind.UnknownUser, "No such GitHub soul appears in the ledger.");
        return response.IsSuccessStatusCode ? null
            : new(AuditErrorKind.Unexpected, "GitHub could not confirm this name. Please retry.");
    }

    private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return await http.SendAsync(request, cancellationToken);
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));

    private static List<CommitRecord> ParseCommits(JsonElement items, string? repository)
    {
        if (items.ValueKind != JsonValueKind.Array) throw new JsonException();
        var commits = new List<CommitRecord>();
        foreach (var item in items.EnumerateArray())
        {
            var repo = repository ?? RequiredString(item.GetProperty("repository"), "full_name");
            var sha = RequiredString(item, "sha");
            var commit = item.GetProperty("commit");
            var author = commit.GetProperty("author");
            var date = author.GetProperty("date").GetDateTimeOffset();
            var parents = item.GetProperty("parents").EnumerateArray().Select(p => RequiredString(p, "sha")).ToArray();
            commits.Add(new($"{repo}:{sha}", sha, RequiredString(item, "html_url"), repo,
                RequiredString(commit, "message"), date, parents));
        }
        return commits.Take(50).ToList();
    }

    private static string RequiredString(JsonElement element, string property) =>
        element.GetProperty(property).GetString() ?? throw new JsonException($"Missing {property}.");

    private static AuditError? RateLimit(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.TooManyRequests && response.StatusCode != HttpStatusCode.Forbidden)
            return null;
        DateTimeOffset? retry = response.Headers.RetryAfter?.Date;
        if (response.Headers.RetryAfter?.Delta is { } delay) retry = DateTimeOffset.UtcNow + delay;
        if (retry is null && response.Headers.TryGetValues("X-RateLimit-Reset", out var resets) &&
            long.TryParse(resets.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) &&
            seconds is >= 0 and <= 253402300799)
            retry = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return new(AuditErrorKind.RateLimited, "GitHub has rationed the ledger. Wait for the rate limit to lift; the demo remains open.", retry);
    }

    private static CommitFetchResult Failure(AuditErrorKind kind, string message, CommitSource source = CommitSource.Search) =>
        new([], source, new(kind, message));
}
