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
        var slot = config.Slots[index];
        if (slot.Kind == OutfitKind.Empty)
        {
            Plugin.ChatGui.Print($"[Fit Swap] Button {index + 1} has no outfit yet. Set it up with /fitswap settings.");
            return;
        }

        Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (Plugin.ObjectTable.LocalPlayer == null)
                return;

            string? error = null;
            switch (slot.Kind)
            {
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
            {
                Plugin.ChatGui.PrintError($"[Fit Swap] {error}");
                return;
            }

            config.Active = index;
            config.Save();
        });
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
