using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace ApolloStages;

/// <summary>
/// Shows the Apollo Night Club &amp; Casino's Stagehand stages (signs, decorations) to anyone with this plugin and
/// Stagehand installed, whenever they are inside the venue. The stages come from the repository, so adding one
/// there reaches every player without a plugin update.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/apollostages";

    private readonly WindowSystem windows = new("ApolloStages");
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        this.Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.Catalog = new StageCatalog(PluginInterface.GetPluginConfigDirectory());
        this.Display = new StageDisplay(this);

        this.mainWindow = new MainWindow(this);
        this.windows.AddWindow(this.mainWindow);

        CommandManager.AddHandler(Command, new CommandInfo((_, _) => this.mainWindow.Toggle())
        {
            HelpMessage = "Show which Apollo stages are loaded, and turn them on or off.",
        });
        PluginInterface.UiBuilder.Draw += this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += this.mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += this.mainWindow.Toggle;

        _ = this.Catalog.RefreshAsync();
    }

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    internal Configuration Config { get; }

    internal StageCatalog Catalog { get; }

    internal StageDisplay Display { get; }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= this.mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= this.mainWindow.Toggle;
        CommandManager.RemoveHandler(Command);
        this.windows.RemoveAllWindows();
        this.Display.Dispose();
        this.Catalog.Dispose();
    }
}
