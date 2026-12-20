using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ApolloNCC.Api;
using ApolloNCC.Remote;
using Xunit;

public sealed class FakeGame : IRemoteHost
{
    public readonly List<string> Ran = [];
    public int Volume = 60;
    public bool Broken;
    public string Art = "key1-a.png";

    public Task<RemoteSnapshot> SnapshotAsync() => Task.FromResult(new RemoteSnapshot("Eris Descordia@Gilgamesh",
        RemoteLink.FromJson($$"""{"dj":"djtest","status":"Playing","on":true,"volume":{{this.Volume}},"muted":false,"quality":"Medium"}"""),
        RemoteLink.FromJson($$"""{"active":1,"slots":[{"name":"Work","kind":"GlamourPlate","art":"{{this.Art}}"}]}""")));

    public Task<RemoteReply> DoAsync(string target, string action, string value)
    {
        var said = this.Do(target, action, value);
        return Task.FromResult(new RemoteReply(target == "wages" || said.Length == 0, said));
    }

    private string Do(string target, string action, string value)
    {
        if (this.Broken)
            throw new InvalidOperationException("boom");
        lock (this.Ran)
            this.Ran.Add($"{target}.{action}={value}");
        if (action == "volume")
            this.Volume = int.Parse(value);
        if (target == "wages")
            return "Asked Test Alt to trade.";
        return action == "wear" && value == "6" ? "Button 6 has no outfit yet." : "";
    }

    public Task<string?> PictureAsync(string art) => Task.FromResult<string?>("data:image/jpeg;base64,AAAA");

    public void Warn(Exception e, string what)
    {
    }
}

/// <summary>Each test signs up its own staff login, so they can't disturb each other.</summary>
public sealed class RemoteLinkTests
{
    private static readonly string Server = Environment.GetEnvironmentVariable("APOLLO_TEST_SERVER")
        ?? throw new InvalidOperationException("Run these through run.mjs.");

    private static readonly string Docs = $"{Server}/v1/projects/apollohr-9b84f/databases/(default)/documents";
    private static readonly RemoteTiming Fast = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(2));
    private static readonly HttpClient Http = new();

    private static async Task<HttpResponseMessage> Admin(HttpMethod method, string url, string json)
    {
        var r = new HttpRequestMessage(method, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        r.Headers.TryAddWithoutValidation("Authorization", "Bearer owner");
        return await Http.SendAsync(r);
    }

    private static async Task<(FirebaseClient Api, string Uid)> Login(bool staff = true)
    {
        var email = $"{Guid.NewGuid():N}@example.test";
        var made = await Admin(HttpMethod.Post, $"{Server}/v1/accounts:signUp?key=x", $$"""{"email":"{{email}}","password":"test-pass-1","returnSecureToken":true}""");
        made.EnsureSuccessStatusCode();
        var api = new FirebaseClient(null, Server);
        var session = await api.SignInAsync(email, "test-pass-1", default);
        if (staff)
        {
            (await Admin(HttpMethod.Patch, $"{Docs}/accounts/{session.Uid}",
                """{"fields":{"role":{"stringValue":"dancer"},"tabs":{"mapValue":{}}}}""")).EnsureSuccessStatusCode();
        }

        return (api, session.Uid);
    }

    private static string Ago(double seconds) => DateTimeOffset.UtcNow.AddSeconds(-seconds).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    private static (string Id, object Value) Cmd(string id, string t, string a, string v, double ago = 0) =>
        (id, new { mapValue = new { fields = new { t = Text(t), a = Text(a), v = Text(v), at = new { timestampValue = Ago(ago) } } } });

    private static object Text(string s) => new { stringValue = s };

    private static async Task Press(string uid, double watchedAgo, params (string Id, object Value)[] cmds) =>
        (await Admin(HttpMethod.Patch, $"{Docs}/remoteCommands/{uid}", JsonSerializer.Serialize(new
        {
            fields = new
            {
                watchedAt = new { timestampValue = Ago(watchedAgo) },
                cmds = new { mapValue = new { fields = cmds.ToDictionary(c => c.Id, c => c.Value) } },
            },
        }))).EnsureSuccessStatusCode();

    private static async Task<Doc> Until(FirebaseClient api, string path, Func<Doc, bool> ready)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await api.GetAsync(path, default) is { } d && ready(d))
                return d;
            await Task.Delay(50);
        }

        throw new TimeoutException($"{path} never got there");
    }

    [Fact]
    public async Task RunsCommandsInOrderReportsAndClearsThem()
    {
        var (api, uid) = await Login();
        var game = new FakeGame();
        using var link = new RemoteLink(() => api, game, Fast);
        await Press(uid, 0, Cmd("b", "music", "volume", "35", 1), Cmd("a", "music", "play", "", 2), Cmd("c", "fitswap", "wear", "6"));
        link.Start();

        var state = await Until(api, $"remoteState/{uid}", d => d.Map("results").Count == 3);
        Assert.Equal(["music.play=", "music.volume=35", "fitswap.wear=6"], game.Ran);
        Assert.Equal(35d, state.Map("music")["volume"]);
        Assert.Equal("Eris Descordia@Gilgamesh", state.Str("character"));
        Assert.Equal(true, ((Dictionary<string, object?>)state.Map("results")["a"]!)["ok"]);
        Assert.Equal("Button 6 has no outfit yet.", ((Dictionary<string, object?>)state.Map("results")["c"]!)["message"]);
        Assert.Empty((await api.GetAsync($"remoteCommands/{uid}", default))!.Map("cmds"));
        Assert.True(link.PhoneConnected);
        Assert.Single((await api.GetAsync($"remoteArt/{uid}", default))!.Map("pics"));
    }

    [Fact]
    public async Task SkipsOldAndUnknownCommands()
    {
        var (api, uid) = await Login();
        var game = new FakeGame();
        using var link = new RemoteLink(() => api, game, Fast);
        await Press(uid, 0, Cmd("old", "music", "play", "", 60), Cmd("chat", "chat", "send", "/shout hi"));
        link.Start();
        var state = await Until(api, $"remoteState/{uid}", d => d.Map("results").Count == 2);
        Assert.Empty(game.Ran);
        Assert.All(state.Map("results").Values, r => Assert.Equal(false, ((Dictionary<string, object?>)r!)["ok"]));
    }

    [Fact]
    public async Task PaysAndPassesOnWhatTheGameSaid()
    {
        var (api, uid) = await Login();
        var game = new FakeGame();
        using var link = new RemoteLink(() => api, game, Fast);
        await Press(uid, 0, Cmd("p", "wages", "pay", "row1"), Cmd("q", "wages", "send", "row1 999999"));
        link.Start();
        var state = await Until(api, $"remoteState/{uid}", d => d.Map("results").Count == 2);
        Assert.Equal(["wages.pay=row1"], game.Ran);
        var paid = (Dictionary<string, object?>)state.Map("results")["p"]!;
        Assert.Equal(true, paid["ok"]);
        Assert.Equal("Asked Test Alt to trade.", paid["message"]);
        Assert.Equal(false, ((Dictionary<string, object?>)state.Map("results")["q"]!)["ok"]);
    }

    [Fact]
    public async Task TwoPcsRunEachCommandOnce()
    {
        var (api, uid) = await Login();
        var game = new FakeGame();
        using var one = new RemoteLink(() => api, game, Fast);
        using var two = new RemoteLink(() => api, game, Fast);
        one.Start();
        two.Start();
        for (var i = 0; i < 10; i++)
        {
            await Press(uid, 0, Cmd($"n{i}", "music", "volume", $"{i}"));
            await Until(api, $"remoteCommands/{uid}", d => d.Map("cmds").Count == 0);
        }

        await Task.Delay(400);
        Assert.Equal(10, game.Ran.Count);
        Assert.Equal(10, game.Ran.Distinct().Count());
    }

    [Fact]
    public async Task StaysQuietUntilWatchedAndSaysGoodbye()
    {
        var (api, uid) = await Login();
        var link = new RemoteLink(() => api, new FakeGame(), Fast);
        link.Start();
        await Press(uid, 600);
        await Task.Delay(700);
        Assert.Null(await api.GetAsync($"remoteState/{uid}", default));

        await Press(uid, 0);
        await Until(api, $"remoteState/{uid}", d => d.Bool("on"));
        link.Dispose();
        await Until(api, $"remoteState/{uid}", d => !d.Bool("on"));
    }

    [Fact]
    public async Task ABrokenPluginIsReportedNotFatal()
    {
        var (api, uid) = await Login();
        var game = new FakeGame { Broken = true };
        using var link = new RemoteLink(() => api, game, Fast);
        await Press(uid, 0, Cmd("x", "music", "play", ""));
        link.Start();
        var state = await Until(api, $"remoteState/{uid}", d => d.Map("results").Count == 1);
        Assert.Equal("The game could not do that.", ((Dictionary<string, object?>)state.Map("results")["x"]!)["message"]);
        Assert.Null(link.Problem);
    }

    [Fact]
    public async Task RulesKeepLoginsApart()
    {
        var (me, _) = await Login();
        var (_, other) = await Login();
        var (mortal, mortalUid) = await Login(staff: false);
        await Press(other, 0);
        foreach (var name in new[] { "remoteCommands", "remoteState", "remoteArt" })
        {
            var read = await Assert.ThrowsAsync<ApolloException>(() => me.GetAsync($"{name}/{other}", default));
            Assert.Equal(ApolloError.Denied, read.Kind);
        }

        var cmd = new Dictionary<string, object?> { ["cmds"] = new Dictionary<string, object?>() };
        Assert.Equal(ApolloError.Denied, (await Assert.ThrowsAsync<ApolloException>(() => me.SetAsync($"remoteCommands/{other}", cmd, default))).Kind);
        Assert.Equal(ApolloError.Denied, (await Assert.ThrowsAsync<ApolloException>(() => mortal.SetAsync($"remoteCommands/{mortalUid}", cmd, default))).Kind);

        var many = new Dictionary<string, object?> { ["cmds"] = Enumerable.Range(0, 21).ToDictionary(i => $"k{i}", i => (object?)"x") };
        var (full, fullUid) = await Login();
        Assert.Equal(ApolloError.Denied, (await Assert.ThrowsAsync<ApolloException>(() => full.SetAsync($"remoteCommands/{fullUid}", many, default))).Kind);
    }
}
