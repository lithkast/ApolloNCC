using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using FitSwap.Services;

namespace FitSwap.Windows;

/// <summary>The deck itself: six outfit keys in a Stream Deck body, small enough to keep at the side of the screen.</summary>
public sealed class DeckWindow : Window
{
    private readonly Configuration config;
    private readonly Wardrobe wardrobe;
    private readonly GlamourerLink glamourer;
    private readonly SettingsWindow settings;

    public DeckWindow(Configuration config, Wardrobe wardrobe, GlamourerLink glamourer, SettingsWindow settings)
        : base("Fit Swap###FitSwapDeck")
    {
        this.config = config;
        this.wardrobe = wardrobe;
        this.glamourer = glamourer;
        this.settings = settings;
        this.RespectCloseHotkey = false;
        this.IsOpen = true;
    }

    public override void PreDraw()
    {
        this.Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar |
                     ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize |
                     ImGuiWindowFlags.NoFocusOnAppearing;
        if (this.config.Locked)
            this.Flags |= ImGuiWindowFlags.NoMove;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
    }

    public override void PostDraw() => ImGui.PopStyleVar(2);

    public override void Draw()
    {
        var key = this.config.KeySize * ImGuiHelpers.GlobalScale;
        var gap = key * 0.2f;
        var bezel = key * 0.28f;
        var top = MathF.Max(bezel, ImGui.GetFrameHeight() + 4 * ImGuiHelpers.GlobalScale);
        var bottom = bezel + ImGui.GetTextLineHeight();
        var rows = (Configuration.SlotCount + Deck.Columns - 1) / Deck.Columns;
        var size = new Vector2(
            bezel * 2 + key * Deck.Columns + gap * (Deck.Columns - 1),
            top + bottom + key * rows + gap * (rows - 1));

        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var max = origin + size;
        var corner = key * 0.3f;

        // the body: dark aluminium with a lighter rim, and a black faceplate the keys sit in
        draw.AddRectFilled(origin + new Vector2(0, 3), max + new Vector2(0, 3), Deck.Rgba(0, 0, 0, 0x70), corner);
        draw.AddRectFilled(origin, max, Deck.Body, corner);
        draw.AddRectFilledMultiColor(origin + new Vector2(corner, 1), new Vector2(max.X - corner, origin.Y + size.Y * 0.35f),
            Deck.BodyHighlight, Deck.BodyHighlight, 0, 0);
        draw.AddRect(origin, max, Deck.BodyEdge, corner, ImDrawFlags.None, 1.5f);
        var plateMin = origin + new Vector2(bezel * 0.55f, top - bezel * 0.45f);
        var plateMax = new Vector2(max.X - bezel * 0.55f, max.Y - bottom + bezel * 0.45f);
        draw.AddRectFilled(plateMin, plateMax, Deck.Faceplate, corner * 0.7f);
        draw.AddRect(plateMin, plateMax, Deck.Rgba(0xFF, 0xFF, 0xFF, 0x10), corner * 0.7f);

        // the maker's mark along the bottom edge
        const string mark = "FIT SWAP";
        var markSize = ImGui.CalcTextSize(mark);
        draw.AddText(new Vector2(origin.X + (size.X - markSize.X) / 2, max.Y - bottom + (bottom - markSize.Y) / 2 + bezel * 0.2f),
            Deck.Logo, mark);

        // the keys
        for (var i = 0; i < Configuration.SlotCount; i++)
        {
            var col = i % Deck.Columns;
            var row = i / Deck.Columns;
            var at = origin + new Vector2(bezel + col * (key + gap), top + row * (key + gap));
            ImGui.SetCursorScreenPos(at);
            var pressed = ImGui.InvisibleButton($"key{i}", new Vector2(key));
            var hovered = ImGui.IsItemHovered();
            var held = ImGui.IsItemActive();
            if (pressed)
                this.wardrobe.Wear(i);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                this.settings.Open(i);
            if (hovered && this.config.Slots[i].Kind == OutfitKind.Empty)
                this.Tooltip(i);

            Deck.DrawKey(draw, at, at + new Vector2(key), this.config.Slots[i], i + 1, this.config.Labels,
                hovered, held, this.config.Active == i);
        }

        // two small buttons in the top bezel: settings and hide
        var icon = ImGui.GetFrameHeight();
        var y = origin.Y + (top - bezel * 0.45f - icon) / 2;
        this.BezelButton(FontAwesomeIcon.Cog, new Vector2(max.X - bezel * 0.55f - icon * 2.1f, y), icon, "Set up the buttons",
            () => this.settings.Toggle());
        this.BezelButton(FontAwesomeIcon.Times, new Vector2(max.X - bezel * 0.55f - icon, y), icon,
            "Hide the deck (/fitswap brings it back)", () => this.IsOpen = false);

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(size);
    }

    private void Tooltip(int i)
    {
        var slot = this.config.Slots[i];
        ImGui.BeginTooltip();
        switch (slot.Kind)
        {
            case OutfitKind.Empty:
                ImGui.TextUnformatted($"Button {i + 1} is empty.");
                ImGui.TextDisabled("Right-click to pick an outfit.");
                break;
            case OutfitKind.GlamourerDesign:
                var name = this.glamourer.NameOf(slot.DesignId) ?? slot.DesignName;
                ImGui.TextUnformatted(slot.DisplayName);
                ImGui.TextDisabled($"Glamourer design: {name}");
                ImGui.TextDisabled("Click to wear it, right-click to change it.");
                break;
            case OutfitKind.GlamourPlate:
                ImGui.TextUnformatted(slot.DisplayName);
                ImGui.TextDisabled($"Glamour Dresser plate {slot.Plate}");
                ImGui.TextDisabled("Click to wear it, right-click to change it.");
                break;
        }

        ImGui.EndTooltip();
    }

    private void BezelButton(FontAwesomeIcon icon, Vector2 at, float size, string tip, Action onClick)
    {
        ImGui.SetCursorScreenPos(at);
        if (ImGui.InvisibleButton($"##{icon}", new Vector2(size)))
            onClick();
        var hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetTooltip(tip);

        var draw = ImGui.GetWindowDrawList();
        var centre = at + new Vector2(size / 2);
        if (hovered)
            draw.AddCircleFilled(centre, size * 0.45f, Deck.Rgba(0xFF, 0xFF, 0xFF, 0x18));

        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push())
        {
            var text = icon.ToIconString();
            var textSize = ImGui.CalcTextSize(text);
            draw.AddText(centre - textSize / 2, hovered ? Deck.Label : Deck.Logo, text);
        }
    }
}
