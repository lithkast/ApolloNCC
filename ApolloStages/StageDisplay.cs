using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Stagehand.Api;

namespace ApolloStages;

/// <summary>
/// Hands the catalog's stages to the Stagehand plugin as temporary stages and shows the ones that belong where the
/// player is. Stagehand hides every temporary stage when the player changes location, so they are shown again on
/// each move.
/// </summary>
public sealed class StageDisplay : IDisposable
{
    private const string IdPrefix = "ApolloStages.";

    private static readonly TimeSpan AvailabilityCheckEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CatalogMaxAge = TimeSpan.FromMinutes(15);

    private readonly Plugin plugin;
    private readonly IStagehandApi stagehand;

    /// <summary>Temporary stages handed to Stagehand, by stage id, with the definition they were given.</summary>
    private readonly Dictionary<string, string> created = new();

    /// <summary>Temporary stages currently shown.</summary>
    private readonly HashSet<string> visible = new();

    private readonly Dictionary<string, uint?> worldIds = new(StringComparer.OrdinalIgnoreCase);

    private bool eventsHooked;
    private bool refreshPending = true;
    private DateTimeOffset nextAvailabilityCheck = DateTimeOffset.MinValue;

    public StageDisplay(Plugin plugin)
    {
        this.plugin = plugin;
        this.stagehand = StagehandApi.CreateIpcClient(Plugin.PluginInterface);
        Plugin.Framework.Update += this.OnUpdate;
        plugin.Catalog.Changed += this.RequestRefresh;
    }

    public StagehandApiAvailability Availability { get; private set; } = StagehandApiAvailability.StagehandMissing;

    public StageLocation? Location { get; private set; }

    /// <summary>What happened to each stage the last time the display was worked out, by stage id.</summary>
    public IReadOnlyDictionary<string, string> States { get; private set; } = new Dictionary<string, string>();

    /// <summary>Asks for the stages to be worked out again on the next frame.</summary>
    public void RequestRefresh() => this.refreshPending = true;

    public void Dispose()
    {
        Plugin.Framework.Update -= this.OnUpdate;
        this.plugin.Catalog.Changed -= this.RequestRefresh;
        this.UnhookEvents();
        this.DestroyAll();
    }

    private void OnUpdate(IFramework framework)
    {
        var now = DateTimeOffset.UtcNow;
        if (now >= this.nextAvailabilityCheck)
        {
            this.nextAvailabilityCheck = now + AvailabilityCheckEvery;
            var availability = this.CheckAvailability();
            if (availability != this.Availability)
            {
                this.Availability = availability;
                this.created.Clear();
                this.visible.Clear();
                if (availability == StagehandApiAvailability.Available)
                    this.HookEvents();
                else
                    this.UnhookEvents();
                this.refreshPending = true;
            }

            if (Plugin.ClientState.IsLoggedIn)
                this.plugin.Catalog.RefreshIfOlderThan(CatalogMaxAge);
        }

        if (this.refreshPending)
        {
            this.refreshPending = false;
            this.Refresh();
        }
    }

    private StagehandApiAvailability CheckAvailability()
    {
        try
        {
            return this.stagehand.CheckApiAvailability();
        }
        catch (Exception)
        {
            return StagehandApiAvailability.StagehandMissing;
        }
    }

    private void HookEvents()
    {
        if (this.eventsHooked)
            return;
        try
        {
            this.stagehand.LocationChanged += this.OnLocationChanged;
            this.stagehand.LocalStageDefinitionsChanged += this.RequestRefresh;
            this.eventsHooked = true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not listen to Stagehand's events");
        }
    }

    private void UnhookEvents()
    {
        if (!this.eventsHooked)
            return;
        try
        {
            this.stagehand.LocationChanged -= this.OnLocationChanged;
            this.stagehand.LocalStageDefinitionsChanged -= this.RequestRefresh;
        }
        catch (Exception)
        {
            // Stagehand is gone; nothing to unhook from.
        }

        this.eventsHooked = false;
    }

    private void OnLocationChanged(StageLocation location)
    {
        // Stagehand has just hidden every temporary stage.
        this.visible.Clear();
        this.refreshPending = true;
    }

    private void Refresh()
    {
        var states = new Dictionary<string, string>();
        var stages = this.plugin.Catalog.Stages;

        if (this.Availability != StagehandApiAvailability.Available)
        {
            this.Location = null;
            var why = this.Availability switch
            {
                StagehandApiAvailability.StagehandTooOld => "Stagehand needs updating",
                StagehandApiAvailability.StagehandTooNew => "Apollo Stages needs updating for this Stagehand",
                _ => "Stagehand isn't installed or is turned off",
            };
            foreach (var stage in stages)
                states[stage.Entry.Id] = why;
            this.States = states;
            return;
        }

        StageLocation location;
        HashSet<string> ownVisible;
        try
        {
            location = this.stagehand.GetLocation();
            ownVisible = this.stagehand.GetLocalStageDefinitions()
                .Where(s => s.IsVisible)
                .Select(s => s.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Could not ask Stagehand where the player is");
            return;
        }

        this.Location = location;
        var wanted = new Dictionary<string, LoadedStage>();
        foreach (var stage in stages)
        {
            var id = stage.Entry.Id;
            if (!this.IsAt(stage.Entry.Location, location))
                states[id] = "Not here";
            else if (stage.Definition == null)
                states[id] = stage.Error ?? "Not downloaded";
            else if (!this.plugin.Config.ShowStages)
                states[id] = "Turned off";
            else if (ownVisible.Contains(stage.Entry.Name))
                // The venue owner showing their own copy from Stagehand: don't draw it twice.
                states[id] = "You're already showing your own copy";
            else
                wanted[IdPrefix + id] = stage;
        }

        foreach (var stageId in this.created.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            this.Try(() => this.stagehand.TryDestroyTemporaryStage(stageId));
            this.created.Remove(stageId);
            this.visible.Remove(stageId);
        }

        foreach (var (stageId, stage) in wanted)
        {
            var definition = stage.Definition!;
            if (!this.created.TryGetValue(stageId, out var given) || given != definition)
            {
                if (!this.Try(() => this.stagehand.TryCreateOrUpdateTemporaryStage(definition, stageId, $"Apollo: {stage.Entry.Name}")))
                {
                    states[stage.Entry.Id] = "Stagehand couldn't load this stage";
                    continue;
                }

                this.created[stageId] = definition;
                this.visible.Remove(stageId);
            }

            if (!this.visible.Contains(stageId))
            {
                if (this.Try(() => this.stagehand.TrySetTemporaryStageVisible(stageId, true)))
                    this.visible.Add(stageId);
            }

            states[stage.Entry.Id] = this.visible.Contains(stageId) ? "Showing" : "Stagehand couldn't show this stage";
        }

        this.States = states;
    }

    private bool IsAt(StageSpot spot, StageLocation location)
    {
        return this.WorldId(spot.World) == location.WorldId
               && spot.Territory == location.TerritoryId
               && spot.Ward == location.WardId
               && spot.Division == location.DivisionId
               && spot.House == location.HouseId
               && spot.Room == location.RoomId;
    }

    /// <summary>Turns a world name from stages.json into the game's world id.</summary>
    private uint? WorldId(string name)
    {
        if (this.worldIds.TryGetValue(name, out var id))
            return id;
        id = Plugin.DataManager.GetExcelSheet<World>()
            .Where(w => string.Equals(w.Name.ExtractText(), name, StringComparison.OrdinalIgnoreCase))
            .Select(w => (uint?)w.RowId)
            .FirstOrDefault();
        this.worldIds[name] = id;
        return id;
    }

    private void DestroyAll()
    {
        if (this.Availability == StagehandApiAvailability.Available)
        {
            foreach (var stageId in this.created.Keys)
                this.Try(() => this.stagehand.TryDestroyTemporaryStage(stageId));
        }

        this.created.Clear();
        this.visible.Clear();
    }

    private bool Try(Func<bool> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "A Stagehand call failed");
            return false;
        }
    }
}
