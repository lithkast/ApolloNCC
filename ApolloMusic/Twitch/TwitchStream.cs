using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ApolloMusic.Twitch;

/// <summary>One quality Twitch offers for a live stream: "1080p60", "720p60", "480p", "audio_only" and so on.</summary>
public sealed record StreamVariant(string Name, string Url, int Height, long Bandwidth)
{
    public bool AudioOnly => this.Name == "audio_only";
}

public enum StreamLookup
{
    Live,
    Offline,
    NoSuchChannel,
    Refused,
}

public sealed record StreamInfo(StreamLookup Result, IReadOnlyList<StreamVariant> Variants, string Message = "");

/// <summary>
/// Finds the addresses of a live Twitch stream, the way Twitch's own web player and external players such as
/// Streamlink and VLC do: ask Twitch for a playback token, then ask its video servers for the stream's playlist with
/// it. Twitch's adverts stay in the stream, and the plugin plays them like any other player would.
/// </summary>
public static partial class TwitchStream
{
    // The client id Twitch's own website uses for its public, signed-out player requests.
    private const string WebClientId = "kimne78kx3ncx6brgo4mv6wki5h1ko";

    private const string TokenQuery =
        "query PlaybackAccessToken($login: String!, $playerType: String!) { " +
        "streamPlaybackAccessToken(channelName: $login, params: {platform: \"web\", playerBackend: \"mediaplayer\", playerType: $playerType}) " +
        "{ value signature authorization { isForbidden forbiddenReasonCode } } }";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>
    /// Pulls a channel name out of whatever was typed or pasted: "https://www.twitch.tv/name", "twitch.tv/name",
    /// "name". Null when it can't be a Twitch name (4 to 25 letters, digits or underscores).
    /// </summary>
    public static string? ChannelFromLink(string text)
    {
        var t = text.Trim();
        var m = LinkPattern().Match(t);
        if (m.Success)
            t = m.Groups[1].Value;
        t = t.TrimStart('@').ToLowerInvariant();
        return NamePattern().IsMatch(t) ? t : null;
    }

    public static async Task<StreamInfo> LookUpAsync(string channel, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["operationName"] = "PlaybackAccessToken",
            ["query"] = TokenQuery,
            ["variables"] = new JsonObject { ["login"] = channel, ["playerType"] = "embed" },
        };
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://gql.twitch.tv/gql")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        tokenRequest.Headers.Add("Client-ID", WebClientId);

        string value, signature;
        using (var response = await Http.SendAsync(tokenRequest, ct).ConfigureAwait(false))
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new StreamInfo(StreamLookup.Refused, [], $"Twitch answered {(int)response.StatusCode}.");

            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("streamPlaybackAccessToken", out var token) ||
                token.ValueKind != JsonValueKind.Object)
            {
                return new StreamInfo(StreamLookup.NoSuchChannel, [], $"There is no Twitch channel called {channel}.");
            }

            if (token.TryGetProperty("authorization", out var auth) && auth.ValueKind == JsonValueKind.Object &&
                auth.TryGetProperty("isForbidden", out var forbidden) && forbidden.ValueKind == JsonValueKind.True)
            {
                var reason = auth.TryGetProperty("forbiddenReasonCode", out var r) ? r.GetString() : null;
                return new StreamInfo(StreamLookup.Refused, [], $"Twitch won't play this stream here ({reason ?? "no reason given"}).");
            }

            value = token.GetProperty("value").GetString() ?? "";
            signature = token.GetProperty("signature").GetString() ?? "";
        }

        var url = $"https://usher.ttvnw.net/api/channel/hls/{channel}.m3u8" +
                  $"?client_id={WebClientId}&token={Uri.EscapeDataString(value)}&sig={signature}" +
                  "&allow_source=true&allow_audio_only=true&fast_bread=true&player_backend=mediaplayer" +
                  "&playlist_include_framerate=true&supported_codecs=avc1" +
                  $"&p={Random.Shared.Next(1_000_000, 9_999_999)}";
        using var playlist = await Http.GetAsync(url, ct).ConfigureAwait(false);
        if (playlist.StatusCode is HttpStatusCode.NotFound)
            return new StreamInfo(StreamLookup.Offline, [], $"{channel} isn't live right now.");
        if (!playlist.IsSuccessStatusCode)
            return new StreamInfo(StreamLookup.Refused, [], $"Twitch's video server answered {(int)playlist.StatusCode}.");

        var variants = ParseMaster(await playlist.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return variants.Count == 0
            ? new StreamInfo(StreamLookup.Offline, [], $"{channel} isn't live right now.")
            : new StreamInfo(StreamLookup.Live, variants);
    }

    /// <summary>Reads an HLS master playlist: each #EXT-X-STREAM-INF line, and the address on the line after it.</summary>
    public static List<StreamVariant> ParseMaster(string m3u8)
    {
        var names = new Dictionary<string, string>();
        var found = new List<StreamVariant>();
        string? pending = null;
        foreach (var raw in m3u8.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                var a = Attributes(line);
                if (a.TryGetValue("GROUP-ID", out var g) && a.TryGetValue("NAME", out var n))
                    names[g] = n;
            }
            else if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))
            {
                pending = line;
            }
            else if (pending != null && line.Length > 0 && !line.StartsWith('#'))
            {
                var a = Attributes(pending);
                pending = null;
                var group = a.GetValueOrDefault("VIDEO") ?? "";
                var name = names.GetValueOrDefault(group) ?? (group.Length > 0 ? group : "unknown");
                if (group == "audio_only")
                    name = "audio_only";
                var height = 0;
                if (a.TryGetValue("RESOLUTION", out var res) && res.Split('x') is [_, var h])
                    int.TryParse(h, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                long.TryParse(a.GetValueOrDefault("BANDWIDTH"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bandwidth);
                found.Add(new StreamVariant(name, line, height, bandwidth));
            }
        }

        return found;
    }

    private static Dictionary<string, string> Attributes(string line)
    {
        var map = new Dictionary<string, string>();
        foreach (Match m in AttributePattern().Matches(line[(line.IndexOf(':') + 1)..]))
            map[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        return map;
    }

    [GeneratedRegex(@"^(?:https?://)?(?:www\.|m\.|go\.)?twitch\.tv/(?:popout/)?([A-Za-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LinkPattern();

    [GeneratedRegex("^[a-z0-9_]{3,25}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("([A-Z0-9-]+)=(?:\"([^\"]*)\"|([^,]*))")]
    private static partial Regex AttributePattern();
}
