using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

/// <summary>
/// The one rule for what may go into an outfit glamour, used everywhere (outfit list, restoring,
/// opening the window, selecting pieces, and a final check before Store). By default a piece is
/// kept out if:
///  * it's in any gearset (you'd lose it from the gearset), or you're wearing it, and/or
///  * the armoire accepts it (it belongs in the armoire: free and unlimited, and the game's outfit
///    window handles armoire items differently).
/// Each can be switched off in settings (OutfitsSkipGearsetItems / OutfitsSkipArmoireItems).
/// </summary>
public static unsafe class OutfitRules
{
    private static HashSet<uint>? armoireItems;

    public static HashSet<uint> ArmoireItems =>
        armoireItems ??= Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Cabinet>()
            .Where(c => c.Item.RowId != 0).Select(c => c.Item.RowId).ToHashSet();

    /// <summary>A snapshot of what's protected right now (gearsets and what you're wearing change, so take a fresh one each time).</summary>
    public sealed class Snapshot
    {
        public required HashSet<uint> Gearset { get; init; }
        public required HashSet<uint> Wearing { get; init; }
        public required bool SkipGearset { get; init; }
        public required bool SkipArmoire { get; init; }

        /// <summary>Why this item can't go in an outfit, or null if it can.</summary>
        public string? Excluded(uint itemId)
        {
            itemId %= 1_000_000;
            if (SkipGearset && Gearset.Contains(itemId)) return "it's in a gearset";
            if (SkipGearset && Wearing.Contains(itemId)) return "you're wearing it";
            if (SkipArmoire && ArmoireItems.Contains(itemId)) return "it belongs in the armoire";
            return null;
        }

        /// <summary>As <see cref="Excluded(uint)"/>, but also for the exact copy the window picked (a copy straight from what you're wearing).</summary>
        public string? ExcludedAt(uint itemId, InventoryType where) =>
            SkipGearset && where == InventoryType.EquippedItems ? "you're wearing it" : Excluded(itemId);
    }

    public static Snapshot Take()
    {
        var gearset = new HashSet<uint>();
        var module = RaptureGearsetModule.Instance();
        if (module != null)
            foreach (ref var gs in module->Entries)
            {
                if (!gs.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)) continue;
                foreach (ref var gi in gs.Items)
                    if (gi.ItemId != 0) gearset.Add(gi.ItemId % 1_000_000);
            }

        var wearing = new HashSet<uint>();
        var equipped = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped != null && equipped->IsLoaded)
            for (var i = 0; i < equipped->Size; i++)
            {
                var it = equipped->GetInventorySlot(i);
                if (it != null && it->ItemId != 0) wearing.Add(it->ItemId);
            }

        var cfg = Plugin.Config;
        return new Snapshot
        {
            Gearset = gearset,
            Wearing = wearing,
            SkipGearset = cfg?.OutfitsSkipGearsetItems ?? true,
            SkipArmoire = cfg?.OutfitsSkipArmoireItems ?? true,
        };
    }
}
