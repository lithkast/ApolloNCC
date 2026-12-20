using System;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace FitSwap.Services;

/// <summary>Changes into the outfit on a button.</summary>
public sealed unsafe class Wardrobe(Configuration config, GlamourerLink glamourer)
{
    public const int PlateCount = 20;

    /// <summary>Puts on the outfit of button <paramref name="index"/> (0 to 5). Only ever runs from the player's own press.</summary>
    public void Wear(int index)
    {
        if (index < 0 || index >= config.Slots.Count)
            return;
        if (config.Slots[index].Kind == OutfitKind.Empty)
        {
            Plugin.ChatGui.Print($"[Fit Swap] Button {index + 1} has no outfit yet. Set it up with /fitswap settings.");
            return;
        }

        Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (Plugin.ObjectTable.LocalPlayer != null && this.WearNow(index) is { } error)
                Plugin.ChatGui.PrintError($"[Fit Swap] {error}");
        });
    }

    /// <summary>
    /// The change itself, on the game's framework thread. Returns why it failed, or null when it worked. Also how a
    /// press on the player's own phone gets here.
    /// </summary>
    public string? WearNow(int index)
    {
        if (index < 0 || index >= config.Slots.Count)
            return "There is no such button.";
        if (Plugin.ObjectTable.LocalPlayer == null)
            return "No character is logged in.";

        var slot = config.Slots[index];
        string? error = null;
        switch (slot.Kind)
        {
            case OutfitKind.Empty:
                return $"Button {index + 1} has no outfit yet.";
            case OutfitKind.GlamourerDesign:
                error = glamourer.Apply(slot.DesignId);
                break;
            case OutfitKind.GlamourPlate:
                if (config.RevertBeforePlate)
                    glamourer.RevertGear();

                // The game answers this itself, and says so in chat if plates can't be used here.
                SendCommand($"/glamourplate {Math.Clamp(slot.Plate, 1, PlateCount)}");
                break;
        }

        if (error != null)
            return error;
        config.Active = index;
        config.Save();
        return null;
    }

    private static void SendCommand(string line)
    {
        var ui = UIModule.Instance();
        if (ui == null)
            return;
        var text = Utf8String.FromString(line);
        try
        {
            ui->ProcessChatBoxEntry(text);
        }
        finally
        {
            text->Dtor(true);
        }
    }
}
