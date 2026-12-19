using System;
using System.Collections.Generic;
using System.Linq;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;

namespace FitSwap.Services;

/// <summary>Talks to Glamourer through its IPC. Every call copes with Glamourer being missing, off, or still loading.</summary>
public sealed class GlamourerLink
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(10);

    private readonly GetDesignList getDesigns;
    private readonly ApplyDesign applyDesign;
    private readonly RevertState revertState;

    private DateTimeOffset lastRefresh = DateTimeOffset.MinValue;

    public GlamourerLink()
    {
        var pi = Plugin.PluginInterface;
        this.getDesigns = new GetDesignList(pi);
        this.applyDesign = new ApplyDesign(pi);
        this.revertState = new RevertState(pi);
    }

    /// <summary>Saved designs by name, as of the last refresh. Empty when Glamourer is not reachable.</summary>
    public IReadOnlyList<(Guid Id, string Name)> Designs { get; private set; } = [];

    /// <summary>Whether Glamourer answered the last time we asked.</summary>
    public bool Available { get; private set; }

    /// <summary>Fetches the design list again, at most every few seconds unless forced.</summary>
    public void Refresh(bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        if (!force && now - this.lastRefresh < RefreshEvery)
            return;
        this.lastRefresh = now;

        try
        {
            this.Designs = this.getDesigns.Invoke()
                .Select(kv => (kv.Key, kv.Value))
                .OrderBy(d => d.Value, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            this.Available = true;
        }
        catch
        {
            this.Designs = [];
            this.Available = false;
        }
    }

    public string? NameOf(Guid id)
    {
        foreach (var d in this.Designs)
        {
            if (d.Id == id)
                return d.Name;
        }

        return null;
    }

    /// <summary>Puts a saved design on the local player. Returns why it failed, or null when it worked.</summary>
    public string? Apply(Guid design)
    {
        try
        {
            var ec = this.applyDesign.Invoke(design, 0, 0, ApplyFlagEx.DesignDefault);
            return ec switch
            {
                GlamourerApiEc.Success or GlamourerApiEc.NothingDone => null,
                GlamourerApiEc.DesignNotFound => "Glamourer no longer has that design. Pick it again in /fitswap settings.",
                GlamourerApiEc.ActorNotFound or GlamourerApiEc.ActorNotHuman => "Glamourer could not find your character.",
                GlamourerApiEc.InvalidKey => "Your appearance is locked by another plugin.",
                _ => $"Glamourer could not apply it ({ec}).",
            };
        }
        catch
        {
            this.Available = false;
            return "Glamourer is not installed or not loaded.";
        }
    }

    /// <summary>Undoes Glamourer's gear changes on the local player, so what the game shows is what it has.</summary>
    public void RevertGear()
    {
        try
        {
            this.revertState.Invoke(0, 0, ApplyFlag.Equipment);
        }
        catch
        {
            // Glamourer is not there, so there is nothing of its to undo.
        }
    }
}
