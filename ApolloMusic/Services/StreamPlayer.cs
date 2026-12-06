using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ApolloMusic.Twitch;
using LibVLCSharp.Shared;

namespace ApolloMusic.Services;

public enum PlayerStatus
{
    Stopped,
    Connecting,
    Playing,
    Offline,
    Failed,
}

/// <summary>
/// Plays the DJ's Twitch stream with VLC. Sound goes straight to the PC's speakers; video frames go to
/// <see cref="Frames"/> for the window to draw. If the stream drops or the DJ goes offline it keeps trying again
/// for as long as the listener wants it on.
/// </summary>
public sealed class StreamPlayer : IDisposable
{
    private static readonly TimeSpan RetryOffline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryDropped = TimeSpan.FromSeconds(5);

    private readonly Configuration config;

    // Every call into VLC that can block (starting and stopping) runs on a worker, one at a time.
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object stateLock = new();

    private LibVLC? vlc;
    private MediaPlayer? player;
    private Media? media;
    private VideoFrames? frames;
    private CancellationTokenSource? attempt;
    private DateTimeOffset retryAt = DateTimeOffset.MaxValue;
    private volatile bool dropped;
    private volatile bool applyVolume;
    private int appliedVolume = -1;
    private bool appliedMute;
    private bool disposed;

    public StreamPlayer(Configuration config) => this.config = config;

    /// <summary>The channel the listener asked for, while they want it playing; null once stopped.</summary>
    public string? Channel { get; private set; }

    public PlayerStatus Status { get; private set; } = PlayerStatus.Stopped;

    public string Message { get; private set; } = "";

    /// <summary>The quality actually playing, as Twitch names it.</summary>
    public string? Playing { get; private set; }

    /// <summary>Video frames, while a stream with video is playing.</summary>
    public VideoFrames? Frames
    {
        get
        {
            lock (this.stateLock)
                return this.frames;
        }
    }

    public bool IsOn => this.Channel != null;

    public void Play(string channel)
    {
        this.Channel = channel;
        this.Restart();
    }

    /// <summary>Starts again with the current settings (after a quality change, or a new DJ).</summary>
    public void Restart()
    {
        if (this.Channel is not { } channel || this.disposed)
            return;
        this.attempt?.Cancel();
        var cts = this.attempt = new CancellationTokenSource();
        this.retryAt = DateTimeOffset.MaxValue;
        this.Status = PlayerStatus.Connecting;
        this.Message = $"Finding {channel}'s stream...";
        _ = Task.Run(() => this.StartAsync(channel, cts.Token));
    }

    public void Stop()
    {
        this.Channel = null;
        this.attempt?.Cancel();
        this.retryAt = DateTimeOffset.MaxValue;
        this.Status = PlayerStatus.Stopped;
        this.Message = "";
        this.Playing = null;
        _ = Task.Run(this.StopVlcAsync);
    }

    /// <summary>Every frame: volume changes, and trying again after a drop or while the DJ is offline.</summary>
    public void Tick()
    {
        if (this.dropped)
        {
            this.dropped = false;
            if (this.IsOn && this.Status == PlayerStatus.Playing)
            {
                this.Status = PlayerStatus.Connecting;
                this.Message = "The stream dropped. Reconnecting...";
                this.retryAt = DateTimeOffset.UtcNow + RetryDropped;
            }
        }

        if (this.IsOn && DateTimeOffset.UtcNow >= this.retryAt)
            this.Restart();

        var volume = Math.Clamp(this.config.Volume, 0, 100);
        if (this.applyVolume || volume != this.appliedVolume || this.config.Muted != this.appliedMute)
        {
            // under the lock, so the player can't be taken away and freed halfway through
            lock (this.stateLock)
            {
                if (this.player is not { } p)
                    return;
                this.applyVolume = false;
                this.appliedVolume = volume;
                this.appliedMute = this.config.Muted;
                try
                {
                    p.Volume = volume;
                    p.Mute = this.config.Muted;
                }
                catch (Exception e)
                {
                    Plugin.Log.Debug(e, "Could not set the volume");
                }
            }
        }
    }

    public void Dispose()
    {
        this.disposed = true;
        this.attempt?.Cancel();
        this.gate.Wait(TimeSpan.FromSeconds(5));
        try
        {
            this.StopVlc();
            this.vlc?.Dispose();
            this.vlc = null;
        }
        finally
        {
            this.gate.Release();
        }
    }

    private async Task StartAsync(string channel, CancellationToken ct)
    {
        StreamInfo info;
        try
        {
            info = await TwitchStream.LookUpAsync(channel, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "Could not look up the Twitch stream");
            info = new StreamInfo(StreamLookup.Refused, [], "Could not reach Twitch. Check your connection.");
        }

        if (ct.IsCancellationRequested)
            return;

        if (info.Result != StreamLookup.Live)
        {
            this.Status = info.Result == StreamLookup.Offline ? PlayerStatus.Offline : PlayerStatus.Failed;
            this.Message = info.Message;
            this.Playing = null;
            this.retryAt = info.Result == StreamLookup.NoSuchChannel ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow + RetryOffline;
            await this.StopVlcAsync().ConfigureAwait(false);
            return;
        }

        var variant = Pick(info, this.config.Quality);
        await this.gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ct.IsCancellationRequested || this.disposed)
                return;
            this.StopVlc();
            this.StartVlc(variant);
            this.Playing = variant.Name;
            this.Status = PlayerStatus.Playing;
            this.Message = "";
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "VLC could not play the stream");
            this.Status = PlayerStatus.Failed;
            this.Message = "The player could not start. See /xllog for details.";
            this.retryAt = DateTimeOffset.UtcNow + RetryOffline;
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>The highest quality at or below what the listener chose, or the lowest there is.</summary>
    private static StreamVariant Pick(StreamInfo info, Quality quality)
    {
        var audio = info.Variants.FirstOrDefault(v => v.AudioOnly);
        if (quality == Quality.AudioOnly && audio != null)
            return audio;

        var video = info.Variants.Where(v => !v.AudioOnly).OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).ToList();
        if (video.Count == 0)
            return audio ?? info.Variants[0];
        if (quality == Quality.Source)
            return video[0];

        var most = quality switch
        {
            Quality.Low => 360,
            Quality.Medium => 480,
            _ => 720,
        };
        return video.FirstOrDefault(v => v.Height <= most) ?? video[^1];
    }

    private void StartVlc(StreamVariant variant)
    {
        if (this.vlc == null)
        {
            var dir = Path.Combine(Plugin.PluginInterface.AssemblyLocation.DirectoryName!, "libvlc", "win-x64");
            Core.Initialize(dir);
            this.vlc = new LibVLC(
                "--quiet", "--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--no-stats",
                "--no-lua", "--network-caching=3000", "--live-caching=3000");
        }

        var options = variant.AudioOnly ? new[] { ":no-video" } : [];
        this.media = new Media(this.vlc, new Uri(variant.Url), options);
        var p = new MediaPlayer(this.vlc) { EnableHardwareDecoding = false, EnableKeyInput = false, EnableMouseInput = false };

        VideoFrames? f = null;
        if (!variant.AudioOnly)
        {
            // VLC scales every frame to this size, so the texture never has to change when Twitch's quality does
            // (adverts are often a different size from the stream).
            var height = Math.Clamp(variant.Height > 0 ? variant.Height : 480, 240, 720);
            var width = (height * 16 / 9 + 1) & ~1;
            f = new VideoFrames(width, height);
            p.SetVideoFormat("RV32", (uint)f.Width, (uint)f.Height, (uint)f.Pitch);
            p.SetVideoCallbacks(f.Lock, f.Unlock, f.Display);
        }

        p.EndReached += this.OnDropped;
        p.EncounteredError += this.OnDropped;
        p.Playing += this.OnPlaying;

        lock (this.stateLock)
        {
            this.player = p;
            this.frames = f;
        }

        this.appliedVolume = -1;
        p.Play(this.media);
    }

    private async Task StopVlcAsync()
    {
        await this.gate.WaitAsync().ConfigureAwait(false);
        try
        {
            this.StopVlc();
        }
        finally
        {
            this.gate.Release();
        }
    }

    /// <summary>Only with <see cref="gate"/> held, and never from one of VLC's own events.</summary>
    private void StopVlc()
    {
        MediaPlayer? p;
        VideoFrames? f;
        lock (this.stateLock)
        {
            p = this.player;
            f = this.frames;
            this.player = null;
            this.frames = null;
        }

        if (p != null)
        {
            p.EndReached -= this.OnDropped;
            p.EncounteredError -= this.OnDropped;
            p.Playing -= this.OnPlaying;
            try
            {
                p.Stop();
            }
            catch (Exception e)
            {
                Plugin.Log.Debug(e, "VLC complained while stopping");
            }

            p.Dispose();
        }

        // VLC has stopped writing frames now.
        f?.Dispose();
        this.media?.Dispose();
        this.media = null;
    }

    // VLC's events arrive on its own threads, where calling back into VLC can deadlock: only note them here.
    private void OnDropped(object? sender, EventArgs e) => this.dropped = true;

    private void OnPlaying(object? sender, EventArgs e) => this.applyVolume = true;
}
