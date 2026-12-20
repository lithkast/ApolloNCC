using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ApolloNCC.Services;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;

namespace ApolloNCC.Remote;

/// <summary>Reaches Apollo Music and Fit Swap through Dalamud's IPC, copes with either being missing. Wages are ApolloNCC's own.</summary>
public sealed class GameHost(Wages wages) : IRemoteHost
{
    private const int PictureSize = 160;

    private readonly ICallGateSubscriber<string> musicState = Plugin.PluginInterface.GetIpcSubscriber<string>("ApolloMusic.Remote.State");
    private readonly ICallGateSubscriber<string, string, string> musicDo = Plugin.PluginInterface.GetIpcSubscriber<string, string, string>("ApolloMusic.Remote.Do");
    private readonly ICallGateSubscriber<string> fitState = Plugin.PluginInterface.GetIpcSubscriber<string>("FitSwap.Remote.State");
    private readonly ICallGateSubscriber<string, string, string> fitDo = Plugin.PluginInterface.GetIpcSubscriber<string, string, string>("FitSwap.Remote.Do");
    private readonly ICallGateSubscriber<string, string> fitArt = Plugin.PluginInterface.GetIpcSubscriber<string, string>("FitSwap.Remote.ArtPath");

    public Task<RemoteSnapshot> SnapshotAsync() => Plugin.Framework.RunOnFrameworkThread(() =>
    {
        var character = Plugin.ClientState.IsLoggedIn && Plugin.PlayerState.IsLoaded &&
                        Plugin.PlayerState.HomeWorld.ValueNullable?.Name.ExtractText() is { Length: > 0 } world
            ? $"{Plugin.PlayerState.CharacterName}@{world}"
            : "";
        return new RemoteSnapshot(character, Read(this.musicState), Read(this.fitState));
    });

    public Task<RemoteReply> DoAsync(string target, string action, string value) =>
        target == "wages" ? wages.PayAsync(value) : Plugin.Framework.RunOnFrameworkThread(() => this.PassOn(target, action, value));

    private RemoteReply PassOn(string target, string action, string value)
    {
        var (gate, name) = target == "music" ? (this.musicDo, "Apollo Music") : (this.fitDo, "Fit Swap");
        try
        {
            var problem = gate.InvokeFunc(action, value) ?? "";
            return new RemoteReply(problem.Length == 0, problem);
        }
        catch (IpcNotReadyError)
        {
            return new RemoteReply(false, $"{name} isn't running in the game, or needs an update.");
        }
    }

    public async Task<string?> PictureAsync(string art)
    {
        try
        {
            var path = await Plugin.Framework.RunOnFrameworkThread(() => this.fitArt.InvokeFunc(art)).ConfigureAwait(false);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;

            using var full = await Plugin.TextureProvider.GetFromFile(new FileInfo(path)).RentAsync().ConfigureAwait(false);
            var scale = Math.Min(1f, (float)PictureSize / Math.Max(full.Width, full.Height));
            var size = new TextureModificationArgs
            {
                NewWidth = Math.Max(1, (int)(full.Width * scale)),
                NewHeight = Math.Max(1, (int)(full.Height * scale)),
                MakeOpaque = true,
            };
            using var small = await Plugin.TextureProvider.CreateFromExistingTextureAsync(full, size, leaveWrapOpen: true).ConfigureAwait(false);

            var jpeg = Plugin.TextureReadback.GetSupportedImageEncoderInfos()
                .First(c => c.Extensions.Contains(".jpg", StringComparer.OrdinalIgnoreCase));
            using var bytes = new MemoryStream();
            await Plugin.TextureReadback.SaveToStreamAsync(small, jpeg.ContainerGuid, bytes,
                new Dictionary<string, object> { ["ImageQuality"] = 0.8f }, leaveWrapOpen: true, leaveStreamOpen: true).ConfigureAwait(false);
            return "data:image/jpeg;base64," + Convert.ToBase64String(bytes.ToArray());
        }
        catch (Exception e)
        {
            // the button still works on the phone, just without its picture
            this.Warn(e, "Phone remote: could not read a button's picture");
            return null;
        }
    }

    public void Warn(Exception e, string what) => Plugin.Log.Warning(e, what);

    private static Dictionary<string, object?>? Read(ICallGateSubscriber<string> gate)
    {
        try
        {
            return RemoteLink.FromJson(gate.InvokeFunc());
        }
        catch (IpcNotReadyError)
        {
            return null;
        }
    }
}
