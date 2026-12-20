using System;
using System.Globalization;
using System.Text.Json.Nodes;
using Dalamud.Plugin.Ipc;

namespace FitSwap.Services;

/// <summary>
/// Lets ApolloNCC pass on presses from the Apollo phone app: the six buttons, and pressing one. Text in and out, so
/// the plugins share no types. Called on the game's framework thread.
/// </summary>
public sealed class RemoteIpc : IDisposable
{
    private readonly Configuration config;
    private readonly Wardrobe wardrobe;
    private readonly ICallGateProvider<string> stateGate;
    private readonly ICallGateProvider<string, string, string> doGate;
    private readonly ICallGateProvider<string, string> artGate;

    public RemoteIpc(Configuration config, Wardrobe wardrobe)
    {
        this.config = config;
        this.wardrobe = wardrobe;
        this.stateGate = Plugin.PluginInterface.GetIpcProvider<string>("FitSwap.Remote.State");
        this.doGate = Plugin.PluginInterface.GetIpcProvider<string, string, string>("FitSwap.Remote.Do");
        this.artGate = Plugin.PluginInterface.GetIpcProvider<string, string>("FitSwap.Remote.ArtPath");
        this.stateGate.RegisterFunc(this.Describe);
        this.doGate.RegisterFunc(this.Do);
        this.artGate.RegisterFunc(ArtStore.PathOf);
    }

    public void Dispose()
    {
        this.stateGate.UnregisterFunc();
        this.doGate.UnregisterFunc();
        this.artGate.UnregisterFunc();
    }

    private string Describe()
    {
        var slots = new JsonArray();
        foreach (var slot in this.config.Slots)
        {
            slots.Add(new JsonObject
            {
                ["name"] = slot.DisplayName,
                ["kind"] = slot.Kind.ToString(),
                ["art"] = slot.Art,
            });
        }

        return new JsonObject { ["active"] = this.config.Active, ["slots"] = slots }.ToJsonString();
    }

    /// <summary>Empty when it worked, otherwise why it didn't.</summary>
    private string Do(string action, string value)
    {
        if (action != "wear")
            return "This version of Fit Swap can't do that. Update the plugin.";
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > Configuration.SlotCount)
            return $"Buttons go from 1 to {Configuration.SlotCount}.";
        return this.wardrobe.WearNow(n - 1) ?? "";
    }
}
