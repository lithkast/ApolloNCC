using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ApolloNCC.Api;
using ApolloNCC.Remote;

// FakePc <server> <email> <password> [folder of art-1.jpg, art-2.jpg ...]
var api = new FirebaseClient(null, args[0]);
await api.SignInAsync(args[1], args[2], default);
using var link = new RemoteLink(() => api, new PretendGame(args.ElementAtOrDefault(3)));
link.Start();
Console.WriteLine("Fake PC ready");
var stop = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.TrySetResult();
};
await stop.Task;

internal sealed class PretendGame(string? pictures) : IRemoteHost
{
    private static readonly string[] Names = ["Work uniform", "Beach day", "Gala gown", "Bouncer black", "Casual", ""];
    private bool on, muted;
    private int volume = 60, active = -1;
    private string quality = "Medium";

    public Task<RemoteSnapshot> SnapshotAsync() => Task.FromResult(new RemoteSnapshot("Test Character@Gilgamesh",
        RemoteLink.FromJson(JsonSerializer.Serialize(new
        {
            dj = "monstercat", status = this.on ? "Playing" : "Stopped", message = "", playing = this.on ? this.quality switch { "AudioOnly" => "audio only", "Low" => "360p", "Medium" => "480p", "High" => "720p", _ => "1080p" } : "", this.on, this.volume, this.muted, this.quality,
        })),
        RemoteLink.FromJson(JsonSerializer.Serialize(new
        {
            this.active,
            slots = Names.Select((n, i) => new { name = n, kind = n.Length > 0 ? "GlamourPlate" : "Empty", art = this.ArtFile(i + 1) != null ? $"art-{i + 1}" : "" }),
        }))));

    public Task<RemoteReply> DoAsync(string target, string action, string value)
    {
        Console.WriteLine($"{target} {action} {value}");
        switch (action)
        {
            case "pay": return Task.FromResult(new RemoteReply(true, "Asked Test Alt to trade. Check the trade in the game and press Trade."));
            case "play": this.on = true; break;
            case "stop": this.on = false; break;
            case "volume": this.volume = int.Parse(value); break;
            case "mute": this.muted = bool.Parse(value); break;
            case "quality": this.quality = value; break;
            case "wear" when value == "4": return Task.FromResult(new RemoteReply(false, "Glamourer no longer has that design. Pick it again in /fitswap settings."));
            case "wear": this.active = int.Parse(value) - 1; break;
            default: return Task.FromResult(new RemoteReply(false, "Not known."));
        }

        return Task.FromResult(new RemoteReply(true, ""));
    }

    public async Task<string?> PictureAsync(string art) =>
        this.ArtFile(int.Parse(art[4..])) is { } f ? "data:image/jpeg;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(f)) : null;

    public void Warn(Exception e, string what) => Console.WriteLine($"{what}: {e.Message}");

    private string? ArtFile(int n) => pictures != null && Path.Combine(pictures, $"art-{n}.jpg") is var f && File.Exists(f) ? f : null;
}
