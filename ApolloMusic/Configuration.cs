using System;
using ApolloNCC.Api;
using Dalamud.Configuration;

namespace ApolloMusic;

public enum Quality
{
    AudioOnly,
    Low,
    Medium,
    High,
    Source,
}

/// <summary>Saved per game install. Passwords are never kept: only the tokens each sign-in hands back.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // The Apollo web app sign-in (only owners and co-owners need it, to choose the DJ).
    public string ApolloUid { get; set; } = "";

    public string ApolloEmail { get; set; } = "";

    public string ApolloRefreshToken { get; set; } = "";

    // The Twitch sign-in, to chat. Tokens are tied to the Twitch app (client id) they were issued for.
    public string TwitchClientId { get; set; } = "";

    public string TwitchLogin { get; set; } = "";

    public string TwitchAccessToken { get; set; } = "";

    public string TwitchRefreshToken { get; set; } = "";

    public int Volume { get; set; } = 60;

    public bool Muted { get; set; }

    public Quality Quality { get; set; } = Quality.Medium;

    public bool ShowChat { get; set; } = true;

    /// <summary>Start playing on its own when the DJ goes live, rather than waiting for the Listen button.</summary>
    public bool AutoPlay { get; set; }

    /// <summary>Keep the music going with the window closed (the stream stops only with the Stop button).</summary>
    public bool PlayWhileClosed { get; set; } = true;

    public Session? ApolloSession =>
        this.ApolloUid.Length > 0 && this.ApolloRefreshToken.Length > 0
            ? new Session(this.ApolloUid, this.ApolloEmail, this.ApolloRefreshToken)
            : null;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
