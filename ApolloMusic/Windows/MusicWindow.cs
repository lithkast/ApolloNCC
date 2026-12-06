using System;
using System.Numerics;
using ApolloMusic.Services;
using ApolloMusic.Twitch;
using ApolloNCC.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace ApolloMusic.Windows;

public sealed class MusicWindow : Window, IDisposable
{
    private static readonly (Quality Value, string Label)[] Qualities =
    [
        (Quality.AudioOnly, "Audio only"),
        (Quality.Low, "Low (360p)"),
        (Quality.Medium, "Medium (480p)"),
        (Quality.High, "High (720p)"),
        (Quality.Source, "Source (best)"),
    ];

    private readonly Configuration config;
    private readonly MusicState state;
    private readonly VideoTexture video = new();
    private readonly SettingsTab settings;

    private string message = "";
    private string? sendError;
    private bool sending;
    private int seenChat = -1;
    private bool chatAtBottom = true;
    private bool focusInput;
    private bool jumpToSettings;
    private bool jumpToListen;

    public MusicWindow(Configuration config, MusicState state)
        : base("Apollo Music###ApolloMusic")
    {
        this.config = config;
        this.state = state;
        this.settings = new SettingsTab(config, state);
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 360),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        this.Size = new Vector2(980, 600);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void ShowListen()
    {
        this.IsOpen = true;
        this.jumpToListen = true;
    }

    public void ShowSettings()
    {
        this.IsOpen = true;
        this.jumpToSettings = true;
    }

    public void Dispose() => this.video.Dispose();

    public override void OnClose()
    {
        if (!this.config.PlayWhileClosed)
            this.state.Player.Stop();
    }

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("tabs"))
            return;

        if (ImGui.BeginTabItem("Listen", this.jumpToListen ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            this.DrawListen();
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("Settings", this.jumpToSettings ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
        {
            this.settings.Draw();
            ImGui.EndTabItem();
        }

        this.jumpToListen = this.jumpToSettings = false;
        ImGui.EndTabBar();
    }

    private void DrawListen()
    {
        this.DrawNowPlaying();
        this.DrawControls();
        ImGui.Spacing();

        var avail = ImGui.GetContentRegionAvail();
        var chat = this.config.ShowChat && this.state.DjChannel != null;
        var audioOnly = this.state.Player.Playing == "audio_only" ||
                        (this.config.Quality == Quality.AudioOnly && this.state.Player.IsOn);
        if (!chat)
        {
            this.DrawStage(avail, audioOnly);
        }
        else if (avail.X >= 720 * Theme.Scale)
        {
            // wide: the stream on the left, chat on the right
            var chatWidth = Math.Clamp(avail.X * 0.34f, 260 * Theme.Scale, 420 * Theme.Scale);
            this.DrawStage(new Vector2(avail.X - chatWidth - ImGui.GetStyle().ItemSpacing.X, avail.Y), audioOnly);
            ImGui.SameLine();
            this.DrawChat(new Vector2(chatWidth, avail.Y));
        }
        else
        {
            var stageHeight = audioOnly ? 70 * Theme.Scale : Math.Min(avail.X * 9 / 16, avail.Y * 0.55f);
            this.DrawStage(new Vector2(avail.X, stageHeight), audioOnly);
            this.DrawChat(new Vector2(avail.X, ImGui.GetContentRegionAvail().Y));
        }
    }

    private void DrawNowPlaying()
    {
        if (this.state.DjChannel is { } channel)
        {
            ImGui.TextColored(Theme.Gold, "ON THE DECKS");
            ImGui.SameLine();
            ImGui.TextColored(Theme.GoldBright, channel);
            ImGui.SameLine();
            if (ImGui.SmallButton("Open on Twitch"))
                Util.OpenLink($"https://www.twitch.tv/{channel}");
            if (this.state.DjSetBy.Length > 0)
            {
                ImGui.SameLine();
                Theme.Muted($"put on by {this.state.DjSetBy}");
            }
        }
        else if (this.state.DjError is { } error)
        {
            ImGui.TextColored(Theme.Warn, error);
        }
        else if (!this.state.DjLoaded)
        {
            Theme.Muted("Checking who the DJ is...");
        }
        else
        {
            ImGui.TextColored(Theme.TextMuted, "There is no DJ on right now. Check back during an event!");
        }

        if (this.state.CanChooseDj)
        {
            ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - (90 * Theme.Scale));
            if (ImGui.SmallButton("Change DJ"))
                this.jumpToSettings = true;
        }
    }

    private void DrawControls()
    {
        var player = this.state.Player;
        if (player.IsOn)
        {
            if (ImGui.Button("Stop"))
            {
                player.Stop();
                this.video.Clear();
            }
        }
        else
        {
            ImGui.BeginDisabled(this.state.DjChannel == null);
            if (ImGui.Button("Listen"))
                this.state.Listen();
            ImGui.EndDisabled();
        }

        ImGui.SameLine();
        var muted = this.config.Muted;
        if (ImGui.Checkbox("Mute", ref muted))
        {
            this.config.Muted = muted;
            this.config.Save();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(140 * Theme.Scale);
        var volume = this.config.Volume;
        if (ImGui.SliderInt("##volume", ref volume, 0, 100, "Volume %d%%"))
            this.config.Volume = volume;
        if (ImGui.IsItemDeactivatedAfterEdit())
            this.config.Save();

        ImGui.SameLine();
        ImGui.SetNextItemWidth(140 * Theme.Scale);
        var current = Array.Find(Qualities, q => q.Value == this.config.Quality).Label ?? "Medium (480p)";
        if (ImGui.BeginCombo("##quality", current))
        {
            foreach (var (value, label) in Qualities)
            {
                if (ImGui.Selectable(label, value == this.config.Quality) && value != this.config.Quality)
                {
                    this.config.Quality = value;
                    this.config.Save();
                    this.video.Clear();
                    player.Restart();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        switch (player.Status)
        {
            case PlayerStatus.Playing:
                ImGui.TextColored(Theme.Good, player.Playing == "audio_only" ? "Playing (audio only)" : $"Playing ({player.Playing})");
                break;
            case PlayerStatus.Connecting:
                Theme.Muted(player.Message);
                break;
            case PlayerStatus.Offline:
                ImGui.TextColored(Theme.Warn, $"{player.Message} Trying again every 30 seconds.");
                break;
            case PlayerStatus.Failed:
                ImGui.TextColored(Theme.Bad, player.Message);
                break;
        }
    }

    /// <summary>The video, kept 16:9 and centred in the space given.</summary>
    private void DrawStage(Vector2 size, bool audioOnly)
    {
        if (!ImGui.BeginChild("stage", size, true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            ImGui.EndChild();
            return;
        }

        var player = this.state.Player;
        if (player.Frames is { } frames)
            this.video.Update(frames);
        else if (!player.IsOn)
            this.video.Clear();

        var area = ImGui.GetContentRegionAvail();
        if (this.video.HasFrame && !audioOnly && player.Status == PlayerStatus.Playing)
        {
            var fit = Math.Min(area.X / this.video.Width, area.Y / this.video.Height);
            var draw = new Vector2(this.video.Width * fit, this.video.Height * fit);
            ImGui.SetCursorPos(ImGui.GetCursorPos() + ((area - draw) / 2));
            ImGui.Image(this.video.Handle, draw);
        }
        else
        {
            var text = !player.IsOn
                ? this.state.DjChannel != null ? "Press Listen to tune in." : "No DJ on right now."
                : audioOnly && player.Status == PlayerStatus.Playing
                    ? "Audio only. Pick a video quality above to see the stream."
                    : player.Status == PlayerStatus.Playing ? "Waiting for the picture..." : player.Message;
            var textSize = ImGui.CalcTextSize(text);
            ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(Math.Max(0, (area.X - textSize.X) / 2), Math.Max(0, (area.Y - textSize.Y) / 2)));
            Theme.Muted(text);
        }

        ImGui.EndChild();
    }

    private void DrawChat(Vector2 size)
    {
        var chat = this.state.Chat;
        ImGui.BeginGroup();
        var inputHeight = ImGui.GetFrameHeightWithSpacing() + (this.sendError != null ? ImGui.GetTextLineHeightWithSpacing() : 0);
        if (ImGui.BeginChild("chat", new Vector2(size.X, size.Y - inputHeight), true))
        {
            if (chat.Status.Length > 0)
                Theme.Muted(chat.Status);
            ImGui.PushTextWrapPos(0);
            foreach (var line in chat.Lines())
            {
                if (line.IsSystem)
                {
                    Theme.Wrapped(Theme.TextMuted, line.Text);
                    continue;
                }

                ImGui.TextColored(line.Colour, line.IsAction ? line.Name : line.Name + ":");
                ImGui.SameLine(0, 4 * Theme.Scale);
                if (line.IsAction)
                    ImGui.TextColored(line.Colour, line.Text);
                else
                    ImGui.TextUnformatted(line.Text);
            }

            ImGui.PopTextWrapPos();

            // follow new messages, unless the reader has scrolled up to read back
            if (chat.Version != this.seenChat && this.chatAtBottom)
                ImGui.SetScrollHereY(1f);
            this.seenChat = chat.Version;
            this.chatAtBottom = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 4;
        }

        ImGui.EndChild();

        if (chat.CanSend)
        {
            ImGui.SetNextItemWidth(size.X - (60 * Theme.Scale));
            if (this.focusInput)
            {
                ImGui.SetKeyboardFocusHere();
                this.focusInput = false;
            }

            var enter = ImGui.InputTextWithHint("##message", $"Chat as {chat.Login}", ref this.message, 500, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine();
            ImGui.BeginDisabled(this.sending || this.message.Trim().Length == 0);
            if ((ImGui.Button("Send") || enter) && !this.sending && this.message.Trim().Length > 0)
                this.Send();
            ImGui.EndDisabled();
        }
        else if (this.state.TwitchLogin == null)
        {
            if (ImGui.Button("Sign in to Twitch to chat"))
                this.jumpToSettings = true;
        }
        else
        {
            Theme.Muted("Connecting to chat...");
        }

        if (this.sendError != null)
            ImGui.TextColored(Theme.Bad, this.sendError);
        ImGui.EndGroup();
    }

    private void Send()
    {
        var text = this.message;
        this.message = "";
        this.sending = true;
        this.sendError = null;
        this.focusInput = true;
        this.chatAtBottom = true;
        _ = this.state.Chat.SendAsync(text).ContinueWith(t =>
        {
            this.sendError = t.IsCompletedSuccessfully ? t.Result : "Couldn't send that.";
            this.sending = false;
        });
    }
}
