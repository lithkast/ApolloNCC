using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.WebSockets;
using System.Numerics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApolloMusic.Twitch;

public sealed record ChatLine(string Id, string Login, string Name, Vector4 Colour, string Text, bool IsSystem, bool IsAction);

/// <summary>
/// The DJ's Twitch chat, over Twitch's chat server (IRC over a web socket). Anyone can read it without signing in;
/// sending needs the listener's own Twitch sign-in, and what they send is posted as them, exactly as if they had typed
/// it on twitch.tv.
/// </summary>
public sealed class TwitchChat : IDisposable
{
    private const int MaxLines = 300;
    private static readonly TimeSpan SendGap = TimeSpan.FromSeconds(1.6);

    private static readonly Vector4[] NameColours =
    [
        Hex("FF7F50"), Hex("1E90FF"), Hex("9ACD32"), Hex("FF69B4"), Hex("DAA520"), Hex("5F9EA0"),
        Hex("B48CFF"), Hex("2E8B57"), Hex("D2691E"), Hex("FF4500"), Hex("00FF7F"), Hex("E2B95F"),
    ];

    private readonly object gate = new();
    private readonly List<ChatLine> lines = [];
    private CancellationTokenSource? run;
    private ClientWebSocket? socket;
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private DateTimeOffset lastSent = DateTimeOffset.MinValue;
    private string myName = "";
    private Vector4? myColour;

    /// <summary>Twitch refused the saved sign-in: refresh it, or sign in again.</summary>
    public event Action? AuthFailed;

    public string? Channel { get; private set; }

    /// <summary>The Twitch name chat is signed in as; null when only reading.</summary>
    public string? Login { get; private set; }

    public bool Connected { get; private set; }

    public string Status { get; private set; } = "";

    /// <summary>Goes up whenever the lines change, so the window knows to scroll down.</summary>
    public int Version { get; private set; }

    public bool CanSend => this.Connected && this.Login != null;

    public ChatLine[] Lines()
    {
        lock (this.gate)
            return this.lines.ToArray();
    }

    /// <summary>
    /// Joins a channel's chat, signed in when given a login and token, read-only otherwise. Does nothing if already
    /// there the same way, unless <paramref name="force"/> (a new token for the same login).
    /// </summary>
    public void Join(string channel, string? login, string? accessToken, bool force = false)
    {
        if (login == null || accessToken == null)
            (login, accessToken) = (null, null);
        if (!force && this.run != null && this.Channel == channel && this.Login == login)
            return;
        var sameChannel = this.Channel == channel;
        this.Leave();
        this.Channel = channel;
        this.Login = login;
        this.myName = login ?? "";
        this.myColour = null;
        if (!sameChannel)
        {
            lock (this.gate)
            {
                this.lines.Clear();
                this.Version++;
            }
        }

        var cts = this.run = new CancellationTokenSource();
        _ = Task.Run(() => this.RunAsync(channel, login, accessToken, cts.Token));
    }

    public void Leave()
    {
        this.run?.Cancel();
        this.run = null;
        this.Channel = null;
        this.Connected = false;
        this.Status = "";
    }

    /// <summary>Sends a message as the signed-in listener. Returns why not, or null once sent.</summary>
    public async Task<string?> SendAsync(string text)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0)
            return null;
        if (text.Length > 500)
            return "That's longer than Twitch allows (500 characters).";
        if (!this.CanSend || this.socket is not { } ws || this.Channel is not { } channel)
            return "Sign in to Twitch under Settings to chat.";

        await this.sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var wait = this.lastSent + SendGap - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait).ConfigureAwait(false);
            await SendRawAsync(ws, $"PRIVMSG #{channel} :{text}", CancellationToken.None).ConfigureAwait(false);
            this.lastSent = DateTimeOffset.UtcNow;
        }
        catch (Exception)
        {
            return "Couldn't send that. Chat is reconnecting.";
        }
        finally
        {
            this.sendLock.Release();
        }

        // Twitch doesn't send your own messages back, so they are added here.
        var action = text.StartsWith("/me ", StringComparison.Ordinal);
        this.Add(new ChatLine(
            "",
            this.Login!,
            this.myName.Length > 0 ? this.myName : this.Login!,
            this.myColour ?? ColourFor(this.Login!),
            action ? text[4..] : text,
            false,
            action));
        return null;
    }

    public void Dispose()
    {
        this.Leave();
        this.sendLock.Dispose();
    }

    private async Task RunAsync(string channel, string? login, string? token, CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket();
            try
            {
                this.Status = "Connecting to chat...";
                await ws.ConnectAsync(new Uri("wss://irc-ws.chat.twitch.tv:443"), ct).ConfigureAwait(false);
                this.socket = ws;
                await SendRawAsync(ws, "CAP REQ :twitch.tv/tags twitch.tv/commands", ct).ConfigureAwait(false);
                if (login != null && token != null)
                {
                    await SendRawAsync(ws, $"PASS oauth:{token}", ct).ConfigureAwait(false);
                    await SendRawAsync(ws, $"NICK {login}", ct).ConfigureAwait(false);
                }
                else
                {
                    // Twitch's way of reading chat without an account
                    await SendRawAsync(ws, $"NICK justinfan{Random.Shared.Next(10000, 99999)}", ct).ConfigureAwait(false);
                }

                await SendRawAsync(ws, $"JOIN #{channel}", ct).ConfigureAwait(false);
                delay = TimeSpan.FromSeconds(2);
                await this.ReadAsync(ws, channel, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (AuthRefused)
            {
                this.Connected = false;
                this.socket = null;
                this.Status = "Twitch refused the sign-in.";
                this.AuthFailed?.Invoke();
                return;
            }
            catch (Exception e)
            {
                Plugin.Log.Debug(e, "Twitch chat connection dropped");
            }
            finally
            {
                this.socket = null;
                this.Connected = false;
            }

            if (ct.IsCancellationRequested)
                break;
            this.Status = "Chat disconnected. Reconnecting...";
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
        }
    }

    private static void CloseQuietly(ClientWebSocket ws)
    {
        try
        {
            ws.Abort();
        }
        catch (Exception)
        {
            // already gone
        }
    }

    private async Task ReadAsync(ClientWebSocket ws, string channel, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        var pending = new StringBuilder();
        using var closeOnCancel = ct.Register(() => CloseQuietly(ws));
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
            pending.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (!result.EndOfMessage)
                continue;

            var text = pending.ToString();
            pending.Clear();
            foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                if (!await this.HandleAsync(ws, channel, IrcMessage.Parse(line), ct).ConfigureAwait(false))
                    return;
            }
        }
    }

    /// <returns>False to reconnect.</returns>
    private async Task<bool> HandleAsync(ClientWebSocket ws, string channel, IrcMessage m, CancellationToken ct)
    {
        switch (m.Command)
        {
            case "PING":
                await SendRawAsync(ws, $"PONG :{m.Trailing}", ct).ConfigureAwait(false);
                break;
            case "RECONNECT":
                return false;
            // only our own JOIN comes back (the membership capability, which lists everyone else's, isn't asked for)
            case "JOIN":
                this.Connected = true;
                this.Status = "";
                this.Add(System($"Joined {channel}'s chat."));
                break;
            case "USERSTATE":
            case "GLOBALUSERSTATE":
                if (m.Tag("display-name") is { Length: > 0 } me)
                    this.myName = me;
                if (ParseColour(m.Tag("color")) is { } mine)
                    this.myColour = mine;
                break;
            case "PRIVMSG":
            {
                var body = m.Trailing;
                var action = body.StartsWith("\u0001ACTION ", StringComparison.Ordinal) && body.EndsWith('\u0001');
                if (action)
                    body = body[8..^1];
                var name = m.Tag("display-name") is { Length: > 0 } d ? d : m.Nick;
                this.Add(new ChatLine(m.Tag("id") ?? "", m.Nick, name, ParseColour(m.Tag("color")) ?? ColourFor(m.Nick), body, false, action));
                break;
            }

            case "USERNOTICE":
                if (m.Tag("system-msg") is { Length: > 0 } system)
                    this.Add(System(system));
                if (m.Trailing.Length > 0)
                {
                    var name = m.Tag("display-name") is { Length: > 0 } d ? d : m.Tag("login") ?? "";
                    this.Add(new ChatLine(m.Tag("id") ?? "", m.Tag("login") ?? "", name, ParseColour(m.Tag("color")) ?? ColourFor(name), m.Trailing, false, false));
                }

                break;
            case "NOTICE":
                if (m.Trailing.Contains("Login authentication failed", StringComparison.OrdinalIgnoreCase) ||
                    m.Trailing.Contains("Improperly formatted auth", StringComparison.OrdinalIgnoreCase))
                {
                    throw new AuthRefused();
                }

                this.Add(System(m.Trailing));
                break;
            case "CLEARCHAT":
                lock (this.gate)
                {
                    if (m.Trailing.Length > 0)
                        this.lines.RemoveAll(l => l.Login == m.Trailing);
                    else
                        this.lines.Clear();
                    this.Version++;
                }

                break;
            case "CLEARMSG":
                if (m.Tag("target-msg-id") is { Length: > 0 } target)
                {
                    lock (this.gate)
                    {
                        this.lines.RemoveAll(l => l.Id == target);
                        this.Version++;
                    }
                }

                break;
        }

        return true;
    }

    private void Add(ChatLine line)
    {
        lock (this.gate)
        {
            this.lines.Add(line);
            if (this.lines.Count > MaxLines)
                this.lines.RemoveRange(0, this.lines.Count - MaxLines);
            this.Version++;
        }
    }

    private static ChatLine System(string text) => new("", "", "", default, text, true, false);

    private static Task SendRawAsync(ClientWebSocket ws, string line, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(line + "\r\n"), WebSocketMessageType.Text, true, ct);

    /// <summary>Twitch's chosen name colour, lightened if it would be hard to read on the window's black.</summary>
    private static Vector4? ParseColour(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)
            ? Readable(Hex(hex[1..]))
            : null;

    private static Vector4 ColourFor(string name)
    {
        var hash = 0;
        foreach (var c in name)
            hash = (hash * 31) + c;
        return NameColours[(int)((uint)hash % NameColours.Length)];
    }

    private static Vector4 Readable(Vector4 c)
    {
        var light = (0.2126f * c.X) + (0.7152f * c.Y) + (0.0722f * c.Z);
        return light >= 0.35f ? c : Vector4.Lerp(c, Vector4.One, 0.45f) with { W = 1 };
    }

    private static Vector4 Hex(string rgb)
    {
        var v = uint.Parse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Vector4(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f, 1f);
    }

    private sealed class AuthRefused : Exception;
}

/// <summary>One line from Twitch's chat server: "@tags :nick!user@host COMMAND #channel :text".</summary>
public sealed record IrcMessage(Dictionary<string, string> Tags, string Nick, string Command, string[] Params, string Trailing)
{
    public string? Tag(string key) => this.Tags.GetValueOrDefault(key);

    public static IrcMessage Parse(string line)
    {
        var tags = new Dictionary<string, string>();
        var rest = line.AsSpan();
        if (rest.StartsWith("@"))
        {
            var end = rest.IndexOf(' ');
            if (end < 0)
                end = rest.Length;
            foreach (var pair in rest[1..end].ToString().Split(';'))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0)
                    tags[pair[..eq]] = Unescape(pair[(eq + 1)..]);
            }

            rest = end < rest.Length ? rest[(end + 1)..] : [];
        }

        var nick = "";
        if (rest.StartsWith(":"))
        {
            var end = rest.IndexOf(' ');
            if (end < 0)
                end = rest.Length;
            var prefix = rest[1..end].ToString();
            var bang = prefix.IndexOf('!');
            nick = bang >= 0 ? prefix[..bang] : prefix;
            rest = end < rest.Length ? rest[(end + 1)..] : [];
        }

        var trailing = "";
        var colon = rest.IndexOf(" :");
        if (rest.StartsWith(":"))
        {
            trailing = rest[1..].ToString();
            rest = [];
        }
        else if (colon >= 0)
        {
            trailing = rest[(colon + 2)..].ToString();
            rest = rest[..colon];
        }

        var parts = rest.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = parts.Length > 0 ? parts[0] : "";
        return new IrcMessage(tags, nick, command, parts.Length > 1 ? parts[1..] : [], trailing);
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\'))
            return value;
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                if (value[i] != '\\')
                    sb.Append(value[i]);
                continue;
            }

            sb.Append(value[++i] switch
            {
                's' => ' ',
                ':' => ';',
                'r' => '\r',
                'n' => '\n',
                var c => c,
            });
        }

        return sb.ToString();
    }
}
