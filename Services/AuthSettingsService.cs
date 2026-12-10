using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;

namespace NaughtyCommits.Services;

public sealed class AuthSettingsService(IJSRuntime js, NavigationManager navigation, HttpClient http) : IAuthSettingsService, IAsyncDisposable
{
    private IJSObjectReference? module;
    private async Task<IJSObjectReference> ModuleAsync(CancellationToken cancellationToken) =>
        module ??= await js.InvokeAsync<IJSObjectReference>("import", cancellationToken,
            new Uri(new Uri(navigation.BaseUri), "js/auth.js").AbsoluteUri);

    public async Task<AuditSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var raw = await (await ModuleAsync(cancellationToken)).InvokeAsync<string?>("getSettings", cancellationToken);
            return string.IsNullOrEmpty(raw) ? new() : JsonSerializer.Deserialize<AuditSettings>(raw) ?? new();
        }
        catch (Exception exception) when (exception is JSException or JsonException or ArgumentException)
        {
            return new();
        }
    }

    public async Task SaveSettingsAsync(AuditSettings settings, CancellationToken cancellationToken = default)
    {
        if (!RoastService.IsFree(settings.AiModel)) throw new ArgumentException("Only free OpenRouter models are allowed.", nameof(settings));
        await (await ModuleAsync(cancellationToken)).InvokeVoidAsync("setSettings", cancellationToken, JsonSerializer.Serialize(settings));
    }

    public async Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default) =>
        await (await ModuleAsync(cancellationToken)).InvokeAsync<string?>("getKey", cancellationToken);

    public async Task SetApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default)
    {
        var value = apiKey?.Trim();
        if (value is { Length: > 4096 } || value?.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) == true)
            throw new ArgumentException("Enter a valid OpenRouter key without whitespace.", nameof(apiKey));
        await (await ModuleAsync(cancellationToken)).InvokeVoidAsync("setKey", cancellationToken,
            string.IsNullOrWhiteSpace(value) ? null : value);
        var settings = await GetSettingsAsync(cancellationToken);
        await SaveSettingsAsync(settings with { UseAiRoast = !string.IsNullOrWhiteSpace(value) }, cancellationToken);
    }

    public async Task<AuthResult> StartSignInAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await (await ModuleAsync(cancellationToken)).InvokeVoidAsync("startSignIn", cancellationToken, navigation.BaseUri);
            return new(true);
        }
        catch (JSException)
        {
            return new(false, "OpenRouter sign-in could not start. Allow session storage and use HTTPS, or paste a key instead.");
        }
    }

    public async Task<AuthResult> CompleteSignInAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var callback = await (await ModuleAsync(cancellationToken)).InvokeAsync<AuthCallback>("consumeCallback", cancellationToken, navigation.BaseUri);
            if (callback.Error is not null) return new(false, callback.Error);
            if (callback.Code is null) return new(true);
            if (string.IsNullOrWhiteSpace(callback.Code) || callback.Code.Length > 4096 ||
                callback.Verifier is null || !System.Text.RegularExpressions.Regex.IsMatch(callback.Verifier, @"^[A-Za-z0-9._~-]{43,128}$"))
                return new(false, "This sign-in callback is incomplete. Please reconnect; AI has not been enabled.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var response = await http.PostAsJsonAsync("https://openrouter.ai/api/v1/auth/keys",
                new { code = callback.Code, code_verifier = callback.Verifier, code_challenge_method = "S256" }, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return new(false, "OpenRouter declined the sign-in exchange. Start again, or paste a key instead.");
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (!document.RootElement.TryGetProperty("key", out var keyElement) || keyElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(keyElement.GetString()))
                return new(false, "OpenRouter returned no usable key. Please reconnect.");
            await SetApiKeyAsync(keyElement.GetString(), cancellationToken);
            return new(true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(false, "OpenRouter sign-in timed out. Please reconnect or paste a key.");
        }
        catch (Exception exception) when (exception is JSException or HttpRequestException or JsonException or ArgumentException)
        {
            return new(false, "OpenRouter sign-in could not finish. Check your connection and session storage, then reconnect or paste a key.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (module is not null)
        {
            try { await module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }

    public sealed record AuthCallback(string? Code, string? Verifier, string? Error);
}
