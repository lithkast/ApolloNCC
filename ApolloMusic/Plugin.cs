using ApolloMusic.Services;
using ApolloMusic.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace ApolloMusic;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/apollomusic";

    private readonly WindowSystem windows = new("ApolloMusic");
    private readonly Configuration config;
    private readonly MusicState state;
    private readonly MusicWindow window;
    private readonly RemoteIpc remote;

    public Plugin()
    {
        this.config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.state = new MusicState(this.config);
        this.window = new MusicWindow(this.config, this.state);
        this.windows.AddWindow(this.window);
        this.remote = new RemoteIpc(this.config, this.state);

        CommandManager.AddHandler(Command, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "Open Apollo Music: the DJ's stream and chat. \"/apollomusic settings\" opens its settings, " +
                          "\"/apollomusic stop\" stops the music.",
        });

        PluginInterface.UiBuilder.Draw += this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += this.window.ShowListen;
        PluginInterface.UiBuilder.OpenConfigUi += this.window.ShowSettings;
        Framework.Update += this.OnUpdate;
    }

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public void Dispose()
    {
        this.remote.Dispose();
        Framework.Update -= this.OnUpdate;
        PluginInterface.UiBuilder.Draw -= this.windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= this.window.ShowListen;
        PluginInterface.UiBuilder.OpenConfigUi -= this.window.ShowSettings;
        CommandManager.RemoveHandler(Command);
        this.windows.RemoveAllWindows();

        // the player first, so VLC has stopped handing frames over before the texture goes
        this.state.Dispose();
        this.window.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "settings" or "config":
                this.window.ShowSettings();
                break;
            case "stop":
                this.state.Player.Stop();
                break;
            default:
                this.window.Toggle();
                break;
        }
    }

    private void OnUpdate(IFramework framework) => this.state.Tick(this.window.IsOpen);
}
