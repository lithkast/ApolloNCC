using System;
using ApolloMusic.Services;
using ApolloMusic.Twitch;
using ApolloNCC.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Utility;

namespace ApolloMusic.Windows;

public sealed class SettingsTab(Configuration config, MusicState state)
{
    private string email = config.ApolloEmail;
    private string password = "";
    private string djLink = "";
    private string? djLinkError;
    private string clientId = "";
    private bool clientIdLoaded;

    public void Draw()
    {
        if (!ImGui.BeginChild("settings"))
        {
            ImGui.EndChild();
            return;
        }

        this.DrawTwitch();
        this.DrawListening();
        this.DrawApollo();
        if (state.CanChooseDj)
            this.DrawDjBooth();
        ImGui.EndChild();
    }

    private void DrawTwitch()
    {
        Theme.Section("Twitch (to chat)");
        if (state.TwitchLogin is { } login)
        {
            ImGui.TextColored(Theme.Good, $"Signed in to Twitch as {login}.");
            if (ImGui.Button("Sign out of Twitch"))
                state.SignOutTwitch();
        }
        else if (state.TwitchCode is { } code)
        {
            ImGui.TextUnformatted("On Twitch, confirm this code:");
            ImGui.SetWindowFontScale(1.6f);
            ImGui.TextColored(Theme.GoldBright, code.Code);
            ImGui.SetWindowFontScale(1f);
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy"))
                ImGui.SetClipboardText(code.Code);
            if (ImGui.Button("Open Twitch in my browser"))
                Util.OpenLink(code.Url);
            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
                state.CancelTwitchSignIn();
            Theme.Muted($"Waiting for you to confirm... (the code works for another {Theme.Clock(code.Expires - DateTimeOffset.UtcNow)})");
        }
        else
        {
            Theme.Wrapped(Theme.TextMuted,
                "Watching and listening need no sign-in. To chat, sign in with your own Twitch account: what you type here " +
                "is posted as you, as if you typed it on twitch.tv. The plugin never sees your Twitch password.");
            ImGui.BeginDisabled(state.TwitchClientId.Length == 0);
            if (ImGui.Button("Sign in with Twitch"))
                state.StartTwitchSignIn();
            ImGui.EndDisabled();
            if (state.TwitchClientId.Length == 0 && state.DjLoaded)
                Theme.Muted("Chat sign-in isn't set up yet: an owner or co-owner adds it in the DJ booth.");
        }

        if (state.TwitchError is { } error)
            Theme.Wrapped(Theme.Bad, error);
    }

    private void DrawListening()
    {
        Theme.Section("Listening");
        var changed = false;
        var autoPlay = config.AutoPlay;
        if (ImGui.Checkbox("Start the music by itself whenever a DJ is on", ref autoPlay))
        {
            config.AutoPlay = autoPlay;
            changed = true;
        }

        var playClosed = config.PlayWhileClosed;
        if (ImGui.Checkbox("Keep playing when this window is closed", ref playClosed))
        {
            config.PlayWhileClosed = playClosed;
            changed = true;
        }

        var showChat = config.ShowChat;
        if (ImGui.Checkbox("Show the Twitch chat", ref showChat))
        {
            config.ShowChat = showChat;
            changed = true;
        }

        if (changed)
            config.Save();
        Theme.Muted("\"/apollomusic stop\" stops the music from anywhere.");
    }

    private void DrawApollo()
    {
        Theme.Section("Apollo web app (owners and co-owners)");
        if (state.ApolloSignedIn)
        {
            ImGui.TextColored(Theme.Good, $"Signed in as {(state.ApolloName.Length > 0 ? state.ApolloName : state.ApolloEmail)}.");
            Theme.Muted(state.ApolloEmail);
            if (ImGui.Button("Sign out##apollo"))
            {
                state.SignOutApollo();
                this.password = "";
            }
        }
        else
        {
            Theme.Wrapped(Theme.TextMuted,
                "Not needed to listen. Owners and co-owners sign in with their apolloncc.org email and password to choose the DJ.");
            var width = 320 * Theme.Scale;
            ImGui.SetNextItemWidth(width);
            ImGui.InputText("Email", ref this.email, 120);
            ImGui.SetNextItemWidth(width);
            var enter = ImGui.InputText("Password", ref this.password, 120, ImGuiInputTextFlags.Password | ImGuiInputTextFlags.EnterReturnsTrue);
            var ready = !string.IsNullOrWhiteSpace(this.email) && this.password.Length > 0 && !state.Busy;
            ImGui.BeginDisabled(!ready);
            if ((ImGui.Button("Sign in##apollo") || enter) && ready)
            {
                state.SignInApollo(this.email, this.password);
                this.password = "";
            }

            ImGui.EndDisabled();
        }

        if (state.ApolloNotice is { } notice)
            Theme.Wrapped(state.CanChooseDj ? Theme.Good : Theme.TextMuted, notice);
        if (state.ApolloError is { } error)
            Theme.Wrapped(Theme.Bad, error);
    }

    private void DrawDjBooth()
    {
        Theme.Section("DJ booth");
        if (state.DjChannel is { } channel)
            ImGui.TextUnformatted($"On now: {channel}{(state.DjSetBy.Length > 0 ? $" (put on by {state.DjSetBy})" : "")}");
        else
            Theme.Muted("No DJ is on.");

        ImGui.SetNextItemWidth(360 * Theme.Scale);
        var enter = ImGui.InputTextWithHint("##djlink", "https://www.twitch.tv/... or a channel name", ref this.djLink, 200, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        ImGui.BeginDisabled(state.Busy || this.djLink.Trim().Length == 0);
        if ((ImGui.Button("Put this DJ on") || enter) && !state.Busy && this.djLink.Trim().Length > 0)
        {
            if (TwitchStream.ChannelFromLink(this.djLink) is { } name)
            {
                state.SetDj(name);
                this.djLink = "";
                this.djLinkError = null;
            }
            else
            {
                this.djLinkError = "That isn't a Twitch link or channel name.";
            }
        }

        ImGui.EndDisabled();
        ImGui.BeginDisabled(state.Busy || state.DjChannel == null);
        if (ImGui.Button("Take the DJ off"))
            state.SetDj(null);
        ImGui.EndDisabled();
        if (this.djLinkError != null)
            ImGui.TextColored(Theme.Bad, this.djLinkError);
        Theme.Wrapped(Theme.TextMuted, "Everyone with Apollo Music switches to the new DJ within about 15 seconds.");

        ImGui.Spacing();
        ImGui.TextUnformatted("Twitch app for chat sign-in");
        if (!this.clientIdLoaded && state.DjLoaded)
        {
            this.clientId = state.TwitchClientId;
            this.clientIdLoaded = true;
        }

        ImGui.SetNextItemWidth(360 * Theme.Scale);
        ImGui.InputTextWithHint("##clientid", "Client ID from dev.twitch.tv", ref this.clientId, 64);
        ImGui.SameLine();
        ImGui.BeginDisabled(state.Busy || this.clientId.Trim() == state.TwitchClientId);
        if (ImGui.Button("Save##clientid"))
            state.SetTwitchClientId(this.clientId);
        ImGui.EndDisabled();
        Theme.Wrapped(Theme.TextMuted,
            "Set once. Register an application at dev.twitch.tv/console (Client Type: Public, OAuth Redirect URL: " +
            "http://localhost) and paste its Client ID here. Listeners then sign in to chat through it.");
    }
}
