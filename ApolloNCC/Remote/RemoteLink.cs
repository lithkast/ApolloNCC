using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ApolloNCC.Api;

namespace ApolloNCC.Remote;

/// <summary>What the game side looks like right now. Music and Fitswap are null when that plugin isn't loaded.</summary>
public sealed record RemoteSnapshot(string Character, Dictionary<string, object?>? Music, Dictionary<string, object?>? Fitswap);

/// <summary>What came of one press. The message may be empty when it worked.</summary>
public readonly record struct RemoteReply(bool Ok, string Message);

/// <summary>The game side of the link. Kept apart so the link can be tested without the game.</summary>
public interface IRemoteHost
{
    Task<RemoteSnapshot> SnapshotAsync();

    /// <summary>Runs one command and says what came of it.</summary>
    Task<RemoteReply> DoAsync(string target, string action, string value);

    /// <summary>A button's picture, made small, as a data: address. Null when it can't be read.</summary>
    Task<string?> PictureAsync(string art);

    void Warn(Exception e, string what);
}

public sealed record RemoteTiming(TimeSpan Watched, TimeSpan Idle, TimeSpan Heartbeat)
{
    public static readonly RemoteTiming Normal = new(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(45));
}

/// <summary>
/// The PC's end of the Apollo phone app. The phone, signed in to the same staff login, leaves commands in
/// remoteCommands/{uid}; this collects them, has the game side run them, and reports back in remoteState/{uid}.
/// See docs/CONTRACT.md in the app's repository.
/// </summary>
public sealed class RemoteLink(Func<FirebaseClient> client, IRemoteHost host, RemoteTiming? timing = null) : IDisposable
{
    private const int Version = 1;
    private const int KeepResults = 10;
    private static readonly TimeSpan CommandLife = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WatchLife = TimeSpan.FromSeconds(120);

    private readonly RemoteTiming timing = timing ?? RemoteTiming.Normal;
    private readonly List<(string Id, Dictionary<string, object?> Result)> results = [];

    private CancellationTokenSource? running;
    private Task loop = Task.CompletedTask;
    private string uid = "";
    private string lastState = "";
    private string lastArt = "";
    private bool reported;
    private DateTimeOffset lastWrite = DateTimeOffset.MinValue;

    public bool IsOn => this.running != null;

    /// <summary>Someone has the remote open on their phone.</summary>
    public bool PhoneConnected { get; private set; }

    /// <summary>Why the remote can't work at the moment, worded for the user.</summary>
    public string? Problem { get; private set; }

    public void Start()
    {
        if (this.running != null)
            return;
        var cts = this.running = new CancellationTokenSource();
        var before = this.loop;
        this.loop = Task.Run(async () =>
        {
            await before.ConfigureAwait(false);
            await this.RunAsync(cts.Token).ConfigureAwait(false);
        });
    }

    public void Stop()
    {
        this.running?.Cancel();
        this.running = null;
        this.PhoneConnected = false;
        this.Problem = null;
    }

    /// <summary>Stops, giving the phone a moment to be told the PC has gone.</summary>
    public void Dispose()
    {
        this.Stop();
        this.loop.Wait(TimeSpan.FromSeconds(1.5));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        this.lastState = this.lastArt = "";
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                wait = await this.StepAsync(ct).ConfigureAwait(false);
                failures = 0;
                this.Problem = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                failures++;
                this.PhoneConnected = false;
                (this.Problem, wait) = e switch
                {
                    ApolloException { Kind: ApolloError.Denied } =>
                        ("The web app doesn't allow the phone remote yet. Its update may still need deploying.", TimeSpan.FromMinutes(2)),
                    ApolloException a => (a.Message, Backoff(failures)),
                    _ => ("The phone remote hit a problem. See /xllog for details.", Backoff(failures)),
                };
                if (e is not ApolloException)
                    host.Warn(e, "Phone remote");
            }

            try
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await this.SayGoodbyeAsync().ConfigureAwait(false);
    }

    private static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(60, 3 * Math.Pow(2, Math.Min(failures, 5) - 1)));

    private async Task<TimeSpan> StepAsync(CancellationToken ct)
    {
        var api = client();
        if (api.Session is not { } session)
        {
            this.PhoneConnected = false;
            return this.timing.Idle;
        }

        if (session.Uid != this.uid)
        {
            // someone else signed in: nothing of the last person's carries over
            this.uid = session.Uid;
            this.lastState = this.lastArt = "";
            this.reported = false;
            this.results.Clear();
        }

        var path = $"remoteCommands/{this.uid}";
        var doc = await api.GetAsync(path, ct).ConfigureAwait(false);
        var now = api.ServerNow;
        this.PhoneConnected = Time(doc?.Fields.GetValueOrDefault("watchedAt")) is { } watched && now - watched < WatchLife;

        if (doc != null && ReadCommands(doc) is { Count: > 0 } commands)
        {
            // Claimed (deleted) before any of them runs, and only if nothing changed since they were read. So a command
            // runs at most once, even with two PCs on this login or if the game closes halfway.
            if (!await api.ClaimMapEntriesAsync(path, "cmds", commands.Select(c => c.Id), doc.UpdateTime, ct).ConfigureAwait(false))
                return TimeSpan.FromMilliseconds(100);

            foreach (var c in commands)
            {
                // Once claimed they are all answered, even if the remote is being switched off.
                if (c.At is not { } at || now - at > CommandLife)
                    this.Record(c.Id, new RemoteReply(false, "That press took too long to reach your PC, so it was skipped."), now);
                else
                    this.Record(c.Id, await this.DoAsync(c).ConfigureAwait(false), now);
            }
        }

        if (!this.PhoneConnected)
            return this.timing.Idle;

        await this.ReportAsync(api, ct).ConfigureAwait(false);
        return this.timing.Watched;
    }

    private async Task<RemoteReply> DoAsync(Command c)
    {
        // Only these targets exist. In particular nothing here can type in chat or run a slash command of the phone's
        // choosing, and the phone can't say how much gil to pay: the PC works that out itself.
        if (c.Target is not ("music" or "fitswap") && (c.Target, c.Action) != ("wages", "pay"))
            return new RemoteReply(false, "This version of ApolloNCC can't do that. Update the plugin.");
        try
        {
            return await host.DoAsync(c.Target, c.Action, c.Value).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            host.Warn(e, $"Phone remote: {c.Target} {c.Action}");
            return new RemoteReply(false, "The game could not do that.");
        }
    }

    private void Record(string id, RemoteReply reply, DateTimeOffset now)
    {
        this.results.Add((id, new Dictionary<string, object?>
        {
            ["ok"] = reply.Ok, ["message"] = reply.Message, ["at"] = (double)now.ToUnixTimeMilliseconds(),
        }));
        if (this.results.Count > KeepResults)
            this.results.RemoveRange(0, this.results.Count - KeepResults);
    }

    private async Task ReportAsync(FirebaseClient api, CancellationToken ct)
    {
        var snapshot = await host.SnapshotAsync().ConfigureAwait(false);
        await this.ReportArtAsync(api, snapshot, ct).ConfigureAwait(false);

        var fields = new Dictionary<string, object?>
        {
            ["v"] = Version, ["on"] = true, ["character"] = snapshot.Character,
            ["music"] = snapshot.Music, ["fitswap"] = snapshot.Fitswap,
            ["results"] = this.results.ToDictionary(r => r.Id, r => (object?)r.Result),
        };
        var key = Doc.ToRestFields(fields).ToJsonString();
        var now = DateTimeOffset.UtcNow;
        if (key == this.lastState && now - this.lastWrite < this.timing.Heartbeat)
            return;

        fields["at"] = (double)api.ServerNow.ToUnixTimeMilliseconds();
        await api.SetAsync($"remoteState/{this.uid}", fields, ct).ConfigureAwait(false);
        this.reported = true;
        this.lastState = key;
        this.lastWrite = now;
    }

    private async Task ReportArtAsync(FirebaseClient api, RemoteSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.Fitswap?.GetValueOrDefault("slots") is not List<object?> slots)
            return;
        var arts = slots.OfType<Dictionary<string, object?>>()
            .Select(s => s.GetValueOrDefault("art") as string ?? "").Where(a => a.Length > 0).Distinct().Take(6).ToList();
        var key = string.Join('|', arts);
        if (key == this.lastArt)
            return;

        var pics = new Dictionary<string, object?>();
        foreach (var art in arts)
        {
            if (await host.PictureAsync(art).ConfigureAwait(false) is { Length: < 120_000 } picture)
                pics[art] = picture;
        }

        await api.SetAsync($"remoteArt/{this.uid}", new Dictionary<string, object?> { ["pics"] = pics }, ct).ConfigureAwait(false);
        this.lastArt = key;
    }

    private async Task SayGoodbyeAsync()
    {
        try
        {
            var api = client();
            if (!this.reported || api.Session?.Uid != this.uid)
                return;
            this.reported = false;
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await api.SetAsync($"remoteState/{this.uid}", new Dictionary<string, object?>
            {
                ["v"] = Version, ["on"] = false, ["character"] = "", ["music"] = null, ["fitswap"] = null,
                ["results"] = new Dictionary<string, object?>(), ["at"] = (double)api.ServerNow.ToUnixTimeMilliseconds(),
            }, soon.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The phone notices by itself when the reports stop.
        }
    }

    private sealed record Command(string Id, string Target, string Action, string Value, DateTimeOffset? At);

    private static List<Command> ReadCommands(Doc doc)
    {
        var found = new List<Command>();
        foreach (var (id, value) in doc.Map("cmds"))
        {
            var f = value as Dictionary<string, object?> ?? [];
            string S(string k) => f.GetValueOrDefault(k) as string ?? "";
            found.Add(new Command(id, S("t"), S("a"), S("v"), Time(f.GetValueOrDefault("at"))));
        }

        return found.OrderBy(c => c.At ?? DateTimeOffset.MinValue).ToList();
    }

    private static DateTimeOffset? Time(object? value) =>
        value is string s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>The JSON a plugin hands over by IPC, as plain values Firestore can store. Null if it isn't an object.</summary>
    public static Dictionary<string, object?>? FromJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Plain(doc.RootElement) as Dictionary<string, object?>;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static object? Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => e.EnumerateArray().Select(Plain).ToList(),
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => Plain(p.Value)),
        _ => null,
    };
}
