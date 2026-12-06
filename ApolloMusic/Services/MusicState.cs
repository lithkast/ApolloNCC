using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ApolloMusic.Twitch;
using ApolloNCC.Api;

namespace ApolloMusic.Services;

/// <summary>
/// Who the DJ is (one document in the Apollo web app's database, night/music, that anyone can read and only owners
/// and co-owners change), the two optional sign-ins, and keeping the player and chat on the DJ's channel.
/// </summary>
public sealed class MusicState : IDisposable
{
    /// <summary>The site's administrator (firestore.rules, isOwner).</summary>
    public const string AdminUid = "1CZiVZOMhMUIdhhJNwTelBrIeYb2";

    private const string MusicDoc = "night/music";
    private static readonly TimeSpan PollActive = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollIdle = TimeSpan.FromSeconds(90);

    private readonly Configuration config;
    private readonly FirebaseClient client;
    private readonly CancellationTokenSource life = new();
    private DateTimeOffset nextPoll = DateTimeOffset.MinValue;
    private bool polling;
    private bool loaded;
    private volatile bool twitchRefused;
    private CancellationTokenSource? twitchSignIn;

    public MusicState(Configuration config)
    {
        this.config = config;
        this.client = new FirebaseClient(config.ApolloSession);
        this.Player = new StreamPlayer(config);
        this.Chat = new TwitchChat();
        this.Chat.AuthFailed += () => this.twitchRefused = true;

        if (this.client.Session != null)
            this.Run(this.LoadAccountAsync);
        if (config.TwitchAccessToken.Length > 0)
            this.Run(this.CheckTwitchAsync, twitch: true);
    }

    public StreamPlayer Player { get; }

    public TwitchChat Chat { get; }

    // ---- the DJ ----

    /// <summary>The DJ's Twitch channel, or null when no DJ is set.</summary>
    public string? DjChannel { get; private set; }

    public string DjSetBy { get; private set; } = "";

    public DateTimeOffset? DjSetAt { get; private set; }

    /// <summary>The Twitch app the plugin signs listeners in with, for chat. Set by an owner.</summary>
    public string TwitchClientId { get; private set; } = "";

    /// <summary>Why the DJ couldn't be read, if it couldn't.</summary>
    public string? DjError { get; private set; }

    public bool DjLoaded => this.loaded;

    // ---- the Apollo sign-in ----

    public bool ApolloSignedIn => this.client.Session != null;

    public string ApolloEmail => this.client.Session?.Email ?? "";

    public string ApolloName { get; private set; } = "";

    /// <summary>Owners, co-owners and the administrator choose the DJ (not while the site is in maintenance mode).</summary>
    public bool CanChooseDj { get; private set; }

    public string? ApolloError { get; private set; }

    public string? ApolloNotice { get; private set; }

    public bool Busy { get; private set; }

    // ---- the Twitch sign-in ----

    public string? TwitchLogin => this.config.TwitchLogin.Length > 0 && this.config.TwitchAccessToken.Length > 0 ? this.config.TwitchLogin : null;

    public DeviceCode? TwitchCode { get; private set; }

    public string? TwitchError { get; private set; }

    /// <summary>Every frame.</summary>
    /// <param name="windowOpen">Whether the window is on screen, which is when the DJ is checked most often.</param>
    public void Tick(bool windowOpen)
    {
        this.Player.Tick();

        var now = DateTimeOffset.UtcNow;
        if (!this.polling && now >= this.nextPoll)
        {
            this.polling = true;
            this.nextPoll = now + (windowOpen || this.Player.IsOn || this.config.AutoPlay ? PollActive : PollIdle);
            _ = Task.Run(this.PollAsync);
        }

        if (this.twitchRefused)
        {
            this.twitchRefused = false;
            this.Run(this.RefreshTwitchAsync, twitch: true);
        }

        // Chat is joined while anyone could be reading it: the window is open, or the music is on.
        if (this.DjChannel is { } channel && (windowOpen || this.Player.IsOn) && this.config.ShowChat)
            this.Chat.Join(channel, this.TwitchLogin, this.TwitchLogin != null ? this.config.TwitchAccessToken : null);
        else if (this.Chat.Channel != null)
            this.Chat.Leave();
    }

    public void Listen()
    {
        if (this.DjChannel is { } channel)
            this.Player.Play(channel);
    }

    public void SignInApollo(string email, string password) => this.Run(async ct =>
    {
        var session = await this.client.SignInAsync(email.Trim(), password, ct).ConfigureAwait(false);
        this.config.ApolloUid = session.Uid;
        this.config.ApolloEmail = session.Email;
        this.config.ApolloRefreshToken = session.RefreshToken;
        this.config.Save();
        await this.LoadAccountAsync(ct).ConfigureAwait(false);
    });

    public void SignOutApollo()
    {
        this.client.SignOut();
        this.config.ApolloUid = this.config.ApolloEmail = this.config.ApolloRefreshToken = "";
        this.config.Save();
        this.ApolloName = "";
        this.CanChooseDj = false;
        this.ApolloError = this.ApolloNotice = null;
    }

    /// <summary>Puts a DJ on (a Twitch link or channel name), or with null takes the DJ off.</summary>
    public void SetDj(string? channel) => this.SaveMusicDoc(channel ?? "", this.TwitchClientId,
        channel != null ? $"{channel} is now the DJ for everyone with Apollo Music." : "The DJ is off.");

    public void SetTwitchClientId(string clientId) => this.SaveMusicDoc(this.DjChannel ?? "", clientId.Trim(), "Chat sign-in is set up.");

    public void StartTwitchSignIn()
    {
        var clientId = this.TwitchClientId;
        if (clientId.Length == 0)
        {
            this.TwitchError = "Chat sign-in isn't set up yet. An owner or co-owner needs to add the Twitch app under Settings.";
            return;
        }

        this.twitchSignIn?.Cancel();
        var cts = this.twitchSignIn = CancellationTokenSource.CreateLinkedTokenSource(this.life.Token);
        this.TwitchError = null;
        _ = Task.Run(async () =>
        {
            try
            {
                var code = await TwitchAuth.StartAsync(clientId, cts.Token).ConfigureAwait(false);
                this.TwitchCode = code;
                var tokens = await TwitchAuth.FinishAsync(clientId, code, cts.Token).ConfigureAwait(false);
                this.config.TwitchClientId = clientId;
                this.SaveTwitch(tokens);
            }
            catch (OperationCanceledException)
            {
                // cancelled, or the plugin is closing
            }
            catch (Exception e)
            {
                this.TwitchError = e is InvalidOperationException ? e.Message : "Couldn't reach Twitch. Check your connection.";
                Plugin.Log.Warning(e, "Twitch sign-in failed");
            }
            finally
            {
                this.TwitchCode = null;
            }
        });
    }

    public void CancelTwitchSignIn()
    {
        this.twitchSignIn?.Cancel();
        this.TwitchCode = null;
    }

    public void SignOutTwitch()
    {
        this.config.TwitchLogin = this.config.TwitchAccessToken = this.config.TwitchRefreshToken = "";
        this.config.Save();
        this.TwitchError = null;
    }

    public void Dispose()
    {
        this.life.Cancel();
        this.Chat.Dispose();
        this.Player.Dispose();
        this.client.Dispose();
    }

    private void SaveTwitch(TwitchTokens tokens)
    {
        this.config.TwitchLogin = tokens.Login;
        this.config.TwitchAccessToken = tokens.AccessToken;
        this.config.TwitchRefreshToken = tokens.RefreshToken;
        this.config.Save();
        if (this.Chat.Channel is { } channel)
            this.Chat.Join(channel, tokens.Login, tokens.AccessToken, force: true);
    }

    private async Task PollAsync()
    {
        try
        {
            var doc = await this.client.GetPublicAsync(MusicDoc, this.life.Token).ConfigureAwait(false);
            var before = this.DjChannel;
            var channel = doc?.Str("channel") is { Length: > 0 } c ? c : null;
            this.DjChannel = channel;
            this.DjSetBy = doc?.Str("by") is { } by && !by.Contains('@') ? by : "";
            this.DjSetAt = doc?.Num("at") is { } at ? DateTimeOffset.FromUnixTimeMilliseconds((long)at) : null;
            this.TwitchClientId = doc?.Str("twitchClientId") ?? "";
            this.DjError = null;

            var first = !this.loaded;
            this.loaded = true;
            if (channel != before || first)
                await Plugin.Framework.RunOnFrameworkThread(() => this.OnDjChanged(channel, first)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ApolloException e) when (e.Kind == ApolloNCC.Api.ApolloError.Denied)
        {
            this.DjError = "The Apollo web app doesn't have Apollo Music's update yet, so the DJ can't be read.";
        }
        catch (Exception e)
        {
            this.DjError = e is ApolloException ? e.Message : "Couldn't check who the DJ is.";
            Plugin.Log.Debug(e, "Could not read the DJ");
        }
        finally
        {
            this.polling = false;
        }
    }

    private void OnDjChanged(string? channel, bool first)
    {
        if (channel == null)
        {
            if (this.Player.IsOn)
                this.Player.Stop();
            return;
        }

        // Someone already listening follows the new DJ; with autoplay on, the music starts by itself.
        if (this.Player.IsOn || this.config.AutoPlay)
            this.Player.Play(channel);
        else if (!first)
            Plugin.ChatGui.Print($"[Apollo Music] {channel} is now the DJ. Type /apollomusic to listen.");
    }

    private async Task LoadAccountAsync(CancellationToken ct)
    {
        var session = this.client.Session;
        if (session == null)
            return;
        try
        {
            var account = await this.client.GetAsync($"accounts/{session.Uid}", ct).ConfigureAwait(false);
            var venue = await this.client.GetAsync("config/main", ct).ConfigureAwait(false);
            var role = account?.Str("role") ?? "";
            var admin = session.Uid == AdminUid;
            var maintenance = venue?.Bool("maintenance") == true;
            this.ApolloName = account?.Str("name") is { Length: > 0 } n ? n : session.Email;
            this.CanChooseDj = admin || (!maintenance && role is "owner" or "coowner");
            this.ApolloNotice = this.CanChooseDj
                ? null
                : maintenance && role is "owner" or "coowner"
                    ? "The site is in maintenance mode, so only the administrator can change the DJ right now."
                    : "Only owners and co-owners choose the DJ. You can still listen and chat.";
        }
        catch (ApolloException e) when (e.Kind == ApolloNCC.Api.ApolloError.SignedOut)
        {
            this.SignOutApollo();
            throw;
        }
    }

    /// <summary>
    /// Who listeners see put the DJ on: the character logged in, else the name on the Apollo login. Never the email:
    /// night/music is public. Called on the game's thread, where the character can be read.
    /// </summary>
    private string SetterName()
    {
        if (Plugin.PlayerState.IsLoaded && Plugin.PlayerState.CharacterName is { Length: > 0 } character)
            return character;
        return this.ApolloName.Contains('@') ? "" : this.ApolloName;
    }

    private void SaveMusicDoc(string channel, string clientId, string done)
    {
        var by = this.SetterName();
        this.Run(ct => this.WriteMusicDocAsync(channel, clientId, by, done, ct));
    }

    private async Task WriteMusicDocAsync(string channel, string clientId, string by, string done, CancellationToken ct)
    {
        var fields = new Dictionary<string, object?>
        {
            ["channel"] = channel,
            ["twitchClientId"] = clientId,
            ["by"] = by,
            ["at"] = (double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        try
        {
            await this.client.SetAsync(MusicDoc, fields, ct).ConfigureAwait(false);
        }
        catch (ApolloException e) when (e.Kind == ApolloNCC.Api.ApolloError.Denied)
        {
            throw new ApolloException(this.CanChooseDj
                ? "The web app refused. It may not have Apollo Music's update yet (see the plugin's README)."
                : "Only owners and co-owners can change the DJ.");
        }

        this.ApolloNotice = done;
        this.nextPoll = DateTimeOffset.MinValue;
    }

    private async Task CheckTwitchAsync(CancellationToken ct)
    {
        if (await TwitchAuth.ValidateAsync(this.config.TwitchAccessToken, ct).ConfigureAwait(false) is { } login)
        {
            this.config.TwitchLogin = login;
            return;
        }

        await this.RefreshTwitchAsync(ct).ConfigureAwait(false);
    }

    private async Task RefreshTwitchAsync(CancellationToken ct)
    {
        if (this.config.TwitchRefreshToken.Length == 0 || this.config.TwitchClientId.Length == 0)
        {
            this.SignOutTwitch();
            this.TwitchError = "Your Twitch sign-in has ended. Sign in again to chat.";
            return;
        }

        try
        {
            this.SaveTwitch(await TwitchAuth.RefreshAsync(this.config.TwitchClientId, this.config.TwitchRefreshToken, ct).ConfigureAwait(false));
        }
        catch (TwitchSignedOutException e)
        {
            this.SignOutTwitch();
            this.TwitchError = e.Message;
        }
    }

    /// <summary>Runs one change in the background, noting any error for the window to show.</summary>
    /// <param name="twitch">A Twitch sign-in job: its errors show with the Twitch sign-in, not the Apollo one.</param>
    private void Run(Func<CancellationToken, Task> work, bool twitch = false)
    {
        if (!twitch)
        {
            this.Busy = true;
            this.ApolloError = null;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await work(this.life.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (twitch)
            {
                this.TwitchError = "Couldn't reach Twitch to check your sign-in.";
                Plugin.Log.Warning(e, "Twitch sign-in check failed");
            }
            catch (Exception e)
            {
                this.ApolloError = e is ApolloException ? e.Message : "Something went wrong. See /xllog for details.";
                Plugin.Log.Warning(e, "Apollo Music");
            }
            finally
            {
                if (!twitch)
                    this.Busy = false;
            }
        });
    }
}
