using FitSwap.Services;
using FitSwap.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace FitSwap;

/// <summary>
/// Fit Swap: a small Stream Deck style panel of six outfit buttons. Each button is a Glamourer design or a glamour
/// plate, with a picture the player chooses.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/fitswap";

    private readonly WindowSystem windows = new("FitSwap");
    private readonly Configuration config;
    private readonly DeckWindow deck;
    private readonly SettingsWindow settings;
    private readonly Wardrobe wardrobe;
    private readonly RemoteIpc remote;
    private readonly FileDialogManager fileDialog = new();

    public Plugin()
    {
        this.config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.config.Normalise();

        var glamourer = new GlamourerLink();
        this.wardrobe = new Wardrobe(this.config, glamourer);
        this.remote = new RemoteIpc(this.config, this.wardrobe);
        this.settings = new SettingsWindow(this.config, glamourer, this.fileDialog);
        this.deck = new DeckWindow(this.config, this.wardrobe, glamourer, this.settings);
        this.windows.AddWindow(this.deck);
        this.windows.AddWindow(this.settings);

        CommandManager.AddHandler(Command, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Show or hide the outfit deck. \"/fitswap settings\" sets up the buttons; \"/fitswap 1\" to \"/fitswap 6\" changes outfit.",
        });

        PluginInterface.UiBuilder.Draw += this.Draw;
        PluginInterface.UiBuilder.OpenMainUi += this.ToggleDeck;
        PluginInterface.UiBuilder.OpenConfigUi += this.OpenSettings;
    }

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public void Dispose()
    {
        this.remote.Dispose();
        PluginInterface.UiBuilder.Draw -= this.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= this.ToggleDeck;
        PluginInterface.UiBuilder.OpenConfigUi -= this.OpenSettings;
        CommandManager.RemoveHandler(Command);
        this.windows.RemoveAllWindows();
    }

    private void Draw()
    {
        this.windows.Draw();
        this.fileDialog.Draw();
    }

    private void ToggleDeck() => this.deck.Toggle();

    private void OpenSettings() => this.settings.Open(-1);

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        switch (arg)
        {
            case "":
                this.deck.Toggle();
                break;
            case "settings" or "config" or "setup":
                this.settings.Open(-1);
                break;
            default:
                if (int.TryParse(arg, out var n) && n is >= 1 and <= Configuration.SlotCount)
                    this.wardrobe.Wear(n - 1);
                else
                    ChatGui.PrintError("[Fit Swap] Try /fitswap, /fitswap settings, or /fitswap 1 to /fitswap 6.");
                break;
        }
    }
}
