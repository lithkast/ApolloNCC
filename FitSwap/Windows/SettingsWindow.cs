using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using FitSwap.Services;

namespace FitSwap.Windows;

/// <summary>Choosing each button's outfit and picture, and how the deck looks.</summary>
public sealed class SettingsWindow : Window
{
    private static readonly string[] Kinds = ["Nothing", "Glamourer design", "Glamour Dresser plate"];
    private static readonly string[] LabelModes = ["When the mouse is over it", "Always", "Never"];

    private readonly Configuration config;
    private readonly GlamourerLink glamourer;
    private readonly FileDialogManager fileDialog;

    private int selected;
    private string search = "";
    private string? artError;

    public SettingsWindow(Configuration config, GlamourerLink glamourer, FileDialogManager fileDialog)
        : base("Fit Swap Settings###FitSwapSettings")
    {
        this.config = config;
        this.glamourer = glamourer;
        this.fileDialog = fileDialog;
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        this.Size = new Vector2(460, 560);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens the settings, on button <paramref name="slot"/> if it is one (0 to 5).</summary>
    public void Open(int slot)
    {
        if (slot >= 0 && slot < Configuration.SlotCount)
            this.selected = slot;
        this.IsOpen = true;
        this.BringToFront();
    }

    public override void OnOpen() => this.glamourer.Refresh(force: true);

    public override void Draw()
    {
        this.glamourer.Refresh();

        ImGui.TextDisabled("Pick a button, then choose its outfit and picture. Right-click a key on the deck to jump here.");
        ImGui.Spacing();
        this.DrawPicker();
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        this.DrawSlot(this.selected);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        this.DrawDeckOptions();
    }

    /// <summary>The six keys in small, to choose which one to edit.</summary>
    private void DrawPicker()
    {
        var key = 52f * ImGuiHelpers.GlobalScale;
        var gap = 8f * ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        for (var i = 0; i < Configuration.SlotCount; i++)
        {
            var at = start + new Vector2(i * (key + gap), 0);
            ImGui.SetCursorScreenPos(at);
            if (ImGui.InvisibleButton($"pick{i}", new Vector2(key)))
                this.selected = i;
            var hovered = ImGui.IsItemHovered();
            if (hovered && this.config.Slots[i].Kind != OutfitKind.Empty)
                ImGui.SetTooltip(this.config.Slots[i].DisplayName);
            Deck.DrawKey(draw, at, at + new Vector2(key), this.config.Slots[i], i + 1, LabelMode.Never, hovered, false,
                this.selected == i);
        }

        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(Configuration.SlotCount * (key + gap), key + gap * 0.5f));
    }

    private void DrawSlot(int i)
    {
        var slot = this.config.Slots[i];
        ImGui.TextUnformatted($"Button {i + 1}");
        ImGui.Spacing();

        var labelWidth = 90f * ImGuiHelpers.GlobalScale;
        var changed = false;

        Field("Outfit from", labelWidth);
        var kind = (int)slot.Kind;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##kind", ref kind, Kinds, Kinds.Length))
        {
            slot.Kind = (OutfitKind)kind;
            changed = true;
        }

        switch (slot.Kind)
        {
            case OutfitKind.GlamourerDesign:
                changed |= this.DrawDesignPicker(slot, labelWidth);
                break;
            case OutfitKind.GlamourPlate:
                Field("Plate", labelWidth);
                var plate = slot.Plate;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderInt("##plate", ref plate, 1, Wardrobe.PlateCount, "Plate %d"))
                {
                    slot.Plate = Math.Clamp(plate, 1, Wardrobe.PlateCount);
                    changed = true;
                }

                ImGui.Indent(labelWidth);
                ImGui.TextDisabled("Uses the game's /glamourplate, so it works where the game allows plates:");
                ImGui.TextDisabled("cities, inns and other sanctuaries.");
                ImGui.Unindent(labelWidth);
                break;
        }

        if (slot.Kind != OutfitKind.Empty)
        {
            Field("Label", labelWidth);
            var label = slot.Label;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##label", slot.DisplayName, ref label, 40))
            {
                slot.Label = label.Trim().Length == 0 ? "" : label;
                changed = true;
            }
        }

        changed |= this.DrawArt(i, slot, labelWidth);

        if (changed)
            this.config.Save();
    }

    private bool DrawDesignPicker(OutfitSlot slot, float labelWidth)
    {
        Field("Design", labelWidth);
        var current = slot.DesignId == Guid.Empty
            ? "Choose a design…"
            : this.glamourer.NameOf(slot.DesignId) ?? $"{slot.DesignName} (not found)";

        var changed = false;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##design", current, ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.IsWindowAppearing())
            {
                this.search = "";
                this.glamourer.Refresh(force: true);
                ImGui.SetKeyboardFocusHere();
            }

            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##search", "Search designs", ref this.search, 64);
            foreach (var (id, name) in this.glamourer.Designs)
            {
                if (this.search.Length > 0 && !name.Contains(this.search, StringComparison.CurrentCultureIgnoreCase))
                    continue;
                if (ImGui.Selectable($"{name}##{id}", id == slot.DesignId))
                {
                    slot.DesignId = id;
                    slot.DesignName = name;
                    changed = true;
                }
            }

            if (this.glamourer.Designs.Count == 0)
                ImGui.TextDisabled(this.glamourer.Available ? "Glamourer has no saved designs." : "Glamourer is not loaded.");
            ImGui.EndCombo();
        }

        if (!this.glamourer.Available)
        {
            ImGui.Indent(labelWidth);
            ImGui.TextColored(new Vector4(1f, 0.7f, 0.4f, 1f), "Glamourer isn't installed or loaded.");
            ImGui.Unindent(labelWidth);
        }

        // keep the saved name up to date if the design was renamed in Glamourer
        if (this.glamourer.NameOf(slot.DesignId) is { } now && now != slot.DesignName)
        {
            slot.DesignName = now;
            changed = true;
        }

        return changed;
    }

    private bool DrawArt(int i, OutfitSlot slot, float labelWidth)
    {
        Field("Picture", labelWidth);
        var changed = false;
        if (ImGui.Button(slot.Art.Length == 0 ? "Choose a picture…" : "Change picture…"))
        {
            this.artError = null;
            this.fileDialog.OpenFileDialog("Choose a picture for button " + (i + 1), ArtStore.Filter, (ok, files) =>
            {
                if (!ok || files.Count == 0)
                    return;
                try
                {
                    var old = slot.Art;
                    slot.Art = ArtStore.Import(i, files[0]);
                    ArtStore.Delete(old);
                    this.config.Save();
                }
                catch (Exception e)
                {
                    Plugin.Log.Warning(e, "Could not copy a button picture");
                    this.artError = "That picture could not be copied in.";
                }
            }, 1, null, true);
        }

        if (slot.Art.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("Remove picture"))
            {
                ArtStore.Delete(slot.Art);
                slot.Art = "";
                changed = true;
            }
        }

        ImGui.Indent(labelWidth);
        ImGui.TextDisabled("Square pictures look best. Others are cropped to the middle.");
        if (this.artError != null)
            ImGui.TextColored(new Vector4(1f, 0.5f, 0.5f, 1f), this.artError);
        ImGui.Unindent(labelWidth);
        return changed;
    }

    private void DrawDeckOptions()
    {
        ImGui.TextUnformatted("The deck");
        ImGui.Spacing();
        var changed = false;

        var size = this.config.KeySize;
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderFloat("Button size", ref size, 40f, 160f, "%.0f px"))
        {
            this.config.KeySize = size;
            changed = true;
        }

        var labels = (int)this.config.Labels;
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("Show names", ref labels, LabelModes, LabelModes.Length))
        {
            this.config.Labels = (LabelMode)labels;
            changed = true;
        }

        var locked = this.config.Locked;
        if (ImGui.Checkbox("Lock the deck in place", ref locked))
        {
            this.config.Locked = locked;
            changed = true;
        }

        var revert = this.config.RevertBeforePlate;
        if (ImGui.Checkbox("Undo Glamourer's gear before putting on a plate", ref revert))
        {
            this.config.RevertBeforePlate = revert;
            changed = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Without this, a Glamourer design you're wearing can cover the plate's gear.");

        if (changed)
            this.config.Save();
    }

    private static void Field(string label, float width)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine(width);
    }
}
