using System;
using System.Globalization;
using System.Text.Json.Nodes;
using Dalamud.Plugin.Ipc;

namespace ApolloMusic.Services;

/// <summary>
/// Lets ApolloNCC pass on presses from the Apollo phone app: what the player is doing, and the same controls as the
/// Listen tab. Text in and out, so the plugins share no types. Called on the game's framework thread.
/// </summary>
public sealed class RemoteIpc : IDisposable
{
    private readonly Configuration config;
    private readonly MusicState state;
    private readonly ICallGateProvider<string> stateGate;
    private readonly ICallGateProvider<string, string, string> doGate;

    public RemoteIpc(Configuration config, MusicState state)
    {
        this.config = config;
        this.state = state;
        this.stateGate = Plugin.PluginInterface.GetIpcProvider<string>("ApolloMusic.Remote.State");
        this.doGate = Plugin.PluginInterface.GetIpcProvider<string, string, string>("ApolloMusic.Remote.Do");
        this.stateGate.RegisterFunc(this.Describe);
        this.doGate.RegisterFunc(this.Do);
    }

    public void Dispose()
    {
        this.stateGate.UnregisterFunc();
        this.doGate.UnregisterFunc();
    }

    private string Describe() => new JsonObject
    {
        ["dj"] = this.state.DjChannel ?? "",
        ["status"] = this.state.Player.Status.ToString(),
        ["message"] = this.state.Player.Message.Length > 0 ? this.state.Player.Message : this.state.DjError ?? "",
        ["playing"] = this.state.Player.Playing ?? "",
        ["on"] = this.state.Player.IsOn,
        ["volume"] = this.config.Volume,
        ["muted"] = this.config.Muted,
        ["quality"] = this.config.Quality.ToString(),
    }.ToJsonString();

    /// <summary>Empty when it worked, otherwise why it didn't.</summary>
    private string Do(string action, string value)
    {
        switch (action)
        {
            case "play":
                if (this.state.DjChannel == null)
                    return this.state.DjError ?? "No DJ is on right now.";
                this.state.Listen();
                return "";

            case "stop":
                this.state.Player.Stop();
                return "";

            case "volume":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var volume) || volume > 100)
                    return "Volume goes from 0 to 100.";
                this.config.Volume = volume;
                this.config.Save();
                return "";

            case "mute":
                if (!bool.TryParse(value, out var muted))
                    return "Mute is on or off.";
                this.config.Muted = muted;
                this.config.Save();
                return "";

            case "quality":
                if (!Enum.TryParse<Quality>(value, out var quality) || !Enum.IsDefined(quality))
                    return "That isn't a quality Apollo Music has.";
                if (quality == this.config.Quality)
                    return "";
                this.config.Quality = quality;
                this.config.Save();
                this.state.Player.Restart();
                return "";

            default:
                return "This version of Apollo Music can't do that. Update the plugin.";
        }
    }
}
