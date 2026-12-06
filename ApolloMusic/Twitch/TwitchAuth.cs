using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ApolloMusic.Twitch;

/// <summary>What Twitch shows the listener to approve the sign-in: a code to confirm on twitch.tv/activate.</summary>
public sealed record DeviceCode(string Code, string Url, string DeviceToken, TimeSpan Interval, DateTimeOffset Expires);

public sealed record TwitchTokens(string Login, string AccessToken, string RefreshToken);

/// <summary>Twitch said no in a way that signing in again is the only fix.</summary>
public sealed class TwitchSignedOutException(string message) : Exception(message);

/// <summary>
/// Signing in to Twitch to chat, with Twitch's "device code" sign-in: the plugin shows a short code, the listener
/// confirms it on twitch.tv in their browser, and Twitch hands the plugin a token that can read and send chat as
/// them. The plugin never sees their Twitch password.
/// </summary>
public static class TwitchAuth
{
    public const string Scopes = "chat:read chat:edit";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<DeviceCode> StartAsync(string clientId, CancellationToken ct)
    {
        using var doc = await PostAsync(
            "https://id.twitch.tv/oauth2/device",
            new() { ["client_id"] = clientId, ["scopes"] = Scopes },
            ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (!root.TryGetProperty("device_code", out var device))
            throw new InvalidOperationException($"Twitch would not start a sign-in: {Message(root)}");
        return new DeviceCode(
            root.GetProperty("user_code").GetString()!,
            root.GetProperty("verification_uri").GetString()!,
            device.GetString()!,
            TimeSpan.FromSeconds(root.TryGetProperty("interval", out var i) ? i.GetInt32() : 5),
            DateTimeOffset.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32()));
    }

    /// <summary>Waits until the listener approves (or refuses, or the code runs out).</summary>
    public static async Task<TwitchTokens> FinishAsync(string clientId, DeviceCode code, CancellationToken ct)
    {
        var interval = code.Interval;
        while (DateTimeOffset.UtcNow < code.Expires)
        {
            await Task.Delay(interval, ct).ConfigureAwait(false);
            using var doc = await PostAsync(
                "https://id.twitch.tv/oauth2/token",
                new()
                {
                    ["client_id"] = clientId,
                    ["scopes"] = Scopes,
                    ["device_code"] = code.DeviceToken,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                },
                ct).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.TryGetProperty("access_token", out var access))
            {
                var token = access.GetString()!;
                var login = await ValidateAsync(token, ct).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("Twitch gave a token that doesn't work.");
                return new TwitchTokens(login, token, root.TryGetProperty("refresh_token", out var r) ? r.GetString() ?? "" : "");
            }

            switch (Message(root))
            {
                case "authorization_pending":
                    continue;
                case "slow_down":
                    interval += TimeSpan.FromSeconds(5);
                    continue;
                case "access_denied":
                    throw new InvalidOperationException("The sign-in was refused on Twitch.");
                case "expired_token":
                    throw new InvalidOperationException("The code ran out before it was confirmed. Start again.");
                case var m:
                    throw new InvalidOperationException($"Twitch would not sign you in: {m}");
            }
        }

        throw new InvalidOperationException("The code ran out before it was confirmed. Start again.");
    }

    /// <summary>The Twitch name a token belongs to, or null if Twitch no longer accepts it.</summary>
    public static async Task<string?> ValidateAsync(string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://id.twitch.tv/oauth2/validate");
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("login", out var login) ? login.GetString() : null;
    }

    /// <summary>Swaps a refresh token for a new pair (each refresh token works once).</summary>
    public static async Task<TwitchTokens> RefreshAsync(string clientId, string refreshToken, CancellationToken ct)
    {
        using var doc = await PostAsync(
            "https://id.twitch.tv/oauth2/token",
            new() { ["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken },
            ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (!root.TryGetProperty("access_token", out var access))
            throw new TwitchSignedOutException("Your Twitch sign-in has ended. Sign in again under Settings.");
        var token = access.GetString()!;
        var login = await ValidateAsync(token, ct).ConfigureAwait(false)
                    ?? throw new TwitchSignedOutException("Your Twitch sign-in has ended. Sign in again under Settings.");
        return new TwitchTokens(login, token, root.TryGetProperty("refresh_token", out var r) ? r.GetString() ?? refreshToken : refreshToken);
    }

    private static async Task<JsonDocument> PostAsync(string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await Http.PostAsync(url, content, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(text.Length > 0 ? text : "{}");
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}");
        }
    }

    private static string Message(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
}
