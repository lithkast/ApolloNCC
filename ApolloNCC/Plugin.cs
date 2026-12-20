using System;
using ApolloNCC.Remote;
using ApolloNCC.Services;
using ApolloNCC.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace ApolloNCC;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/apollo";

    private readonly WindowSystem windows = new("ApolloNCC");
    private readonly Configuration config;
    private readonly ApolloState state;
    private readonly Alerts alerts;
    private readonly MainWindow mainWindow;
    private readonly MacroRunner macros = new();
    private readonly Greeter greeter;
    private readonly RemoteLink remote;
    private readonly Wages wages;

    public Plugin()
    {
        this.config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.state = new ApolloState(this.config);
        this.alerts = new Alerts(this.config, this.state);
        this.greeter = new Greeter(this.config, this.state, this.alerts);
        this.wages = new Wages(this.config, this.state);
        this.remote = new RemoteLink(() => this.state.Client, new GameHost(this.wages));
        if (this.config.PhoneRemote)
            this.remote.Start();
        this.mainWindow = new MainWindow(this.config, this.state, this.alerts, this.macros, this.greeter, this.remote, this.wages);
        this.windows.AddWindow(this.mainWindow);

        CommandManager.AddHandler(Command, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Open the Apollo staff window. \"/apollo settings\" opens its settings.",
        });

        PluginInterface.UiBuilder.Draw += this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += this.OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi += this.OpenSettings;
        Framework.Update += this.OnUpdate;
    }

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static ITextureReadbackProvider TextureReadback { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public void Dispose()
    {
        Framework.Update -= this.OnUpdate;
        PluginInterface.UiBuilder.Draw -= this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= this.OpenMain;
        PluginInterface.UiBuilder.OpenConfigUi -= this.OpenSettings;
        CommandManager.RemoveHandler(Command);
        this.windows.RemoveAllWindows();
        this.mainWindow.Dispose();
        this.remote.Dispose();
        this.state.Dispose();
    }

    private void OnUpdate(IFramework framework)
    {
        if (!ClientState.IsLoggedIn)
            return;

        // Which character is logged in. The login is the same on every alt; this only tells Reception which
        // character to send a tell to.
        (string Name, string World)? character =
            PlayerState.IsLoaded && PlayerState.HomeWorld.ValueNullable?.Name.ExtractText() is { Length: > 0 } world
                ? (PlayerState.CharacterName, world)
                : null;

        var now = DateTimeOffset.UtcNow;
        this.state.Tick(now, this.mainWindow.IsOpen ? this.mainWindow.CurrentView : null, character, this.config.BannedPatronAlerts, this.greeter.Enabled);
        this.alerts.Tick(now);
        this.macros.Tick(now);
        this.greeter.Tick(now);
        this.wages.Tick(now);
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("settings", StringComparison.OrdinalIgnoreCase))
            this.OpenSettings();
        else
            this.mainWindow.Toggle();
    }

    private void OpenMain() => this.mainWindow.IsOpen = true;

    private void OpenSettings()
    {
        this.mainWindow.ShowSettings();
        this.mainWindow.IsOpen = true;
    }
}
