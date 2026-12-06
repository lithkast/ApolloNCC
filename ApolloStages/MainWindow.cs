using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Stagehand.Api;

namespace ApolloStages;

/// <summary>/apollostages: whether Stagehand is ready, which stages are loaded, and the on/off switch.</summary>
public sealed class MainWindow : Window
{
    private const string StagehandRepo = "https://github.com/universalconquistador/Stagehand/releases/latest/download/repo.json";

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Bad = new(0.95f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.65f, 0.65f, 0.65f, 1f);

    private readonly Plugin plugin;

    public MainWindow(Plugin plugin)
        : base("Apollo Stages##ApolloStages")
    {
        this.plugin = plugin;
        this.SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 220), MaximumSize = new Vector2(1200, 1000) };
        this.Size = new Vector2(520, 320);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var config = this.plugin.Config;
        var display = this.plugin.Display;
        var catalog = this.plugin.Catalog;

        var show = config.ShowStages;
        if (ImGui.Checkbox("Show the Apollo's stages when I'm at the venue", ref show))
        {
            config.ShowStages = show;
            config.Save();
            display.RequestRefresh();
        }

        ImGui.Spacing();
        if (display.Availability == StagehandApiAvailability.Available)
        {
            ImGui.TextColored(Good, "Stagehand is ready.");
        }
        else
        {
            ImGui.TextColored(Bad, display.Availability switch
            {
                StagehandApiAvailability.StagehandTooOld => "Your Stagehand is too old. Update it in /xlplugins.",
                StagehandApiAvailability.StagehandTooNew => "This Stagehand is newer than Apollo Stages supports. Apollo Stages needs an update.",
                _ => "Stagehand isn't installed or is turned off. Apollo Stages needs it to draw anything.",
            });
            if (display.Availability == StagehandApiAvailability.StagehandMissing)
            {
                ImGui.TextWrapped("To install it: /xlsettings > Experimental > Custom Plugin Repositories, add this link, save, then install Stagehand from /xlplugins.");
                ImGui.SetNextItemWidth(-90);
                var repo = StagehandRepo;
                ImGui.InputText("##stagehandrepo", ref repo, 200, ImGuiInputTextFlags.ReadOnly);
                ImGui.SameLine();
                if (ImGui.Button("Copy"))
                    ImGui.SetClipboardText(StagehandRepo);
            }
        }

        if (display.Location is { } location)
            ImGui.TextColored(Dim, $"You are in: {location.ToString(Plugin.DataManager)}");

        ImGui.Separator();

        var stages = catalog.Stages;
        if (stages.Count == 0)
        {
            ImGui.TextColored(Dim, catalog.IsRefreshing ? "Downloading the stage list..." : "No stages loaded yet.");
        }
        else if (ImGui.BeginTable("stages", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable))
        {
            ImGui.TableSetupColumn("Stage");
            ImGui.TableSetupColumn("Where");
            ImGui.TableSetupColumn("Status");
            ImGui.TableHeadersRow();
            foreach (var stage in stages)
            {
                var spot = stage.Entry.Location;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(stage.Entry.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{spot.World}, ward {spot.Ward}, plot {spot.House}");
                ImGui.TableNextColumn();
                var state = display.States.TryGetValue(stage.Entry.Id, out var s) ? s : stage.Error ?? "Waiting";
                ImGui.TextColored(state == "Showing" ? Good : Dim, state);
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.BeginDisabled(catalog.IsRefreshing);
        if (ImGui.Button(catalog.IsRefreshing ? "Checking..." : "Check for new stages"))
            _ = catalog.RefreshAsync();
        ImGui.EndDisabled();
        if (catalog.LastChecked is { } checkedAt)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"Last checked {checkedAt.ToLocalTime():t}");
        }

        if (catalog.LastError is { } error)
            ImGui.TextColored(Bad, $"Couldn't reach the stage list ({error}). Using the copies saved on this PC.");
    }
}
