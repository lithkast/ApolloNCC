using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace FitSwap;

/// <summary>Where a button's outfit comes from.</summary>
public enum OutfitKind
{
    /// <summary>Nothing set up yet.</summary>
    Empty,

    /// <summary>A design saved in Glamourer.</summary>
    GlamourerDesign,

    /// <summary>One of the game's glamour plates, from the Glamour Dresser.</summary>
    GlamourPlate,
}

/// <summary>When the outfit's name shows on its button.</summary>
public enum LabelMode
{
    /// <summary>Only while the mouse is over the button, in full.</summary>
    OnHover,

    /// <summary>Always, shortened to one line; in full while the mouse is over it.</summary>
    Always,

    /// <summary>Never; the picture alone.</summary>
    Never,
}

/// <summary>One of the six buttons.</summary>
[Serializable]
public sealed class OutfitSlot
{
    public OutfitKind Kind { get; set; } = OutfitKind.Empty;

    /// <summary>The Glamourer design's id, when <see cref="Kind"/> is a Glamourer design.</summary>
    public Guid DesignId { get; set; } = Guid.Empty;

    /// <summary>The design's name when it was picked, shown if Glamourer is not loaded.</summary>
    public string DesignName { get; set; } = "";

    /// <summary>The glamour plate, 1 to 20, when <see cref="Kind"/> is a glamour plate.</summary>
    public int Plate { get; set; } = 1;

    /// <summary>The text on the button. Empty shows the outfit's own name.</summary>
    public string Label { get; set; } = "";

    /// <summary>The button's picture: a file name inside the plugin's "art" folder, or empty for none.</summary>
    public string Art { get; set; } = "";

    public string DisplayName => this.Label.Length > 0 ? this.Label : this.Kind switch
    {
        OutfitKind.GlamourerDesign => this.DesignName.Length > 0 ? this.DesignName : "Design",
        OutfitKind.GlamourPlate => $"Plate {this.Plate}",
        _ => "",
    };
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const int SlotCount = 6;

    public int Version { get; set; } = 1;

    public List<OutfitSlot> Slots { get; set; } = [];

    /// <summary>The button pressed last, lit up on the deck. -1 for none.</summary>
    public int Active { get; set; } = -1;

    /// <summary>The width of one button, in pixels at 100% scale.</summary>
    public float KeySize { get; set; } = 72f;

    public LabelMode Labels { get; set; } = LabelMode.OnHover;

    /// <summary>Stops the deck from being dragged around by accident.</summary>
    public bool Locked { get; set; }

    /// <summary>
    /// Before a glamour plate goes on, put Glamourer's changes back to the game's own, so the plate shows instead of
    /// the design worn before it.
    /// </summary>
    public bool RevertBeforePlate { get; set; } = true;

    /// <summary>Makes sure there are exactly six buttons, whatever was saved.</summary>
    public void Normalise()
    {
        this.Slots ??= [];
        while (this.Slots.Count < SlotCount)
            this.Slots.Add(new OutfitSlot());
        if (this.Slots.Count > SlotCount)
            this.Slots.RemoveRange(SlotCount, this.Slots.Count - SlotCount);
        for (var i = 0; i < this.Slots.Count; i++)
            this.Slots[i] ??= new OutfitSlot();
        this.KeySize = Math.Clamp(this.KeySize, 40f, 160f);
        if (this.Active is < -1 or >= SlotCount)
            this.Active = -1;
    }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
