using System;
using Dalamud.Configuration;

namespace ApolloStages;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Whether the venue's stages are shown at all.</summary>
    public bool ShowStages { get; set; } = true;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
