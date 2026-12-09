using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

/// <summary>One slot of the glamour dresser.</summary>
public sealed class DresserItem
{
    public required uint Index { get; init; }
    public required uint RawId { get; init; }
    public required uint ItemId { get; init; }
    public required bool IsHq { get; init; }
    public required string Name { get; init; }
    public required ushort Icon { get; init; }
    public required string SlotName { get; init; }
    public required uint EquipSlotCategory { get; init; }
    public required byte LevelEquip { get; init; }
    public required byte DyeCount { get; init; }
    public required ulong ModelMain { get; init; }
    public required ulong ModelSub { get; init; }

    /// <summary>This dresser slot is an outfit glamour (several pieces in one slot).</summary>
    public required bool IsOutfit { get; init; }

    /// <summary>Glamour plate numbers (1-20) that use this item, or for an outfit, any of its pieces.</summary>
    public List<int> OnPlates { get; } = new();

    /// <summary>Outfit this loose item belongs to (MirageStoreSetItem row id), if any.</summary>
    public uint? OutfitId { get; set; }

    /// <summary>Cabinet row id, if the armoire accepts it and it isn't in the armoire already.</summary>
    public uint? ArmoireId { get; set; }
    public bool AlreadyInArmoire { get; set; }

    /// <summary>NPC price in gil, if it can be bought from a gil shop.</summary>
    public uint? GilPrice { get; set; }

    /// <summary>Why your character can't wear it (race/gender lock), if so.</summary>
    public string? CantWearReason { get; set; }

    /// <summary>A dye is applied (outfit glamours lose dyes when pieces are stored).</summary>
    public bool IsDyed { get; set; }

    public bool IsOnPlate => OnPlates.Count > 0;
    public string DisplayName => IsHq ? $"{Name} " : Name;
}

/// <summary>A group of loose dresser items that could become one outfit glamour.</summary>
public sealed class OutfitCandidate
{
    public required uint OutfitId { get; init; }
    public required string OutfitName { get; init; }
    public required List<DresserItem> LoosePieces { get; init; }
    public required int TotalPieces { get; init; }

    /// <summary>Pieces of this outfit already in your bags or Armoury Chest (not in a gearset).</summary>
    public required List<string> InventoryPieces { get; init; }

    /// <summary>Pieces kept out of this outfit, with why (gearset, wearing it, belongs in the armoire).</summary>
    public List<string> LeftOut { get; init; } = new();

    /// <summary>Every item id in this outfit.</summary>
    public required HashSet<uint> AllPieceIds { get; init; }

    /// <summary>The outfit is already stored (partly), so the loose pieces can be added to it.</summary>
    public required bool OutfitAlreadyStored { get; init; }

    /// <summary>Dresser slots freed by condensing (a brand-new outfit takes one slot itself).</summary>
    public int SlotsSaved => OutfitAlreadyStored ? LoosePieces.Count : LoosePieces.Count - 1;

    public int PieceCount => LoosePieces.Count + InventoryPieces.Count;
}

/// <summary>A piece an outfit glamour in your dresser doesn't have yet.</summary>
public sealed class MissingPiece
{
    public required uint ItemId { get; init; }
    public required string Name { get; init; }
    public required ushort Icon { get; init; }
    public required byte LevelEquip { get; init; }

    /// <summary>If you already have it somewhere, where (so you can add it), else null.</summary>
    public string? YouHaveIt { get; init; }

    public required List<string> Sources { get; init; }
}

/// <summary>An outfit glamour in your dresser that's missing pieces.</summary>
public sealed class PartialOutfit
{
    public required uint OutfitId { get; init; }
    public required string Name { get; init; }
    public required ushort Icon { get; init; }
    public required int Have { get; init; }
    public required int Total { get; init; }
    public required List<MissingPiece> Missing { get; init; }
}

/// <summary>Dresser items that look the same (same slot and model).</summary>
public sealed class LookalikeGroup
{
    public required List<DresserItem> Items { get; init; }

    /// <summary>The one worth keeping: on a plate first, then most dye channels, then lowest level (glamours onto more gear), then HQ.</summary>
    public DresserItem Keep => Items
        .OrderByDescending(i => i.IsOnPlate)
        .ThenByDescending(i => i.DyeCount)
        .ThenBy(i => i.LevelEquip)
        .ThenByDescending(i => i.IsHq)
        .First();

    public IEnumerable<DresserItem> Extras => Items.Where(i => !ReferenceEquals(i, Keep));
}

public sealed class ScanResult
{
    public List<DresserItem> Items { get; } = new();
    public int UsedSlots => Items.Count;
    public bool PlatesLoaded { get; init; }
    public bool ArmoireLoaded { get; init; }
    public List<OutfitCandidate> Outfits { get; } = new();
    public List<PartialOutfit> PartialOutfits { get; } = new();
    public List<LookalikeGroup> Lookalikes { get; } = new();
    public string? Error { get; init; }

    public static ScanResult Fail(string error) => new() { Error = error };
}

public static unsafe class DresserScan
{
    public const string DresserAddon = "MiragePrismPrismBox";
    public const int Capacity = 800;

    private static Dictionary<uint, uint>? armoireByItem;
    private static Dictionary<uint, uint>? gilPriceByItem;
    private static Dictionary<uint, List<uint>>? outfitsByItem;

    public static bool DresserOpen
    {
        get
        {
            var mm = MirageManager.Instance();
            if (mm == null || !mm->PrismBoxLoaded) return false;
            var a = Plugin.GameGui.GetAddonByName(DresserAddon);
            return !a.IsNull && a.IsVisible;
        }
    }

    public static ScanResult Scan()
    {
        var mm = MirageManager.Instance();
        if (mm == null || !mm->PrismBoxLoaded)
            return ScanResult.Fail("Open the glamour dresser (in an inn room) so the plugin can see what's in it.");

        var cabinet = &UIState.Instance()->Cabinet;
        var result = new ScanResult
        {
            PlatesLoaded = mm->GlamourPlatesLoaded,
            ArmoireLoaded = cabinet->IsCabinetLoaded(),
        };

        var itemSheet = Plugin.DataManager.GetExcelSheet<Item>();
        var setSheet = Plugin.DataManager.GetExcelSheet<MirageStoreSetItem>();
        var ps = PlayerState.Instance();

        // Items used by each glamour plate.
        var plateUse = new Dictionary<uint, List<int>>();
        if (mm->GlamourPlatesLoaded)
        {
            for (var p = 0; p < mm->GlamourPlates.Length; p++)
            {
                foreach (var raw in mm->GlamourPlates[p].ItemIds)
                {
                    var id = raw % 1_000_000;
                    if (id == 0) continue;
                    if (!plateUse.TryGetValue(id, out var list)) plateUse[id] = list = new List<int>();
                    if (!list.Contains(p + 1)) list.Add(p + 1);
                }
            }
        }

        for (var i = 0; i < mm->PrismBoxItemIds.Length; i++)
        {
            var raw = mm->PrismBoxItemIds[i];
            if (raw == 0) continue;
            var id = raw % 1_000_000;
            if (!itemSheet.TryGetRow(id, out var item)) continue;

            var isOutfit = setSheet.HasRow(id);
            var entry = new DresserItem
            {
                Index = (uint)i,
                RawId = raw,
                ItemId = id,
                IsHq = raw >= 1_000_000,
                Name = item.Name.ToString(),
                Icon = item.Icon,
                SlotName = isOutfit ? "Outfit" : item.EquipSlotCategory.IsValid ? SlotName(item.EquipSlotCategory.Value) : "",
                EquipSlotCategory = item.EquipSlotCategory.RowId,
                LevelEquip = item.LevelEquip,
                DyeCount = item.DyeCount,
                ModelMain = item.ModelMain,
                ModelSub = item.ModelSub,
                IsOutfit = isOutfit,
            };

            // Plates: an outfit counts as used if any of its pieces is on a plate.
            if (isOutfit)
            {
                foreach (var piece in OutfitPieces(setSheet.GetRow(id)))
                    if (plateUse.TryGetValue(piece, out var plates))
                        foreach (var p in plates) if (!entry.OnPlates.Contains(p)) entry.OnPlates.Add(p);
                entry.OnPlates.Sort();
            }
            else if (plateUse.TryGetValue(id, out var plates))
            {
                entry.OnPlates.AddRange(plates);
            }

            if (!isOutfit)
            {
                entry.IsDyed = mm->PrismBoxStain0Ids[i] != 0 || mm->PrismBoxStain1Ids[i] != 0;

                if (ArmoireByItem.TryGetValue(id, out var cab))
                {
                    entry.ArmoireId = cab;
                    entry.AlreadyInArmoire = result.ArmoireLoaded && cabinet->IsItemInCabinet(cab);
                }

                if (GilPriceByItem.TryGetValue(id, out var price))
                    entry.GilPrice = price;

                if (ps != null && ps->IsLoaded)
                    entry.CantWearReason = CantWear(item, ps->Race, ps->Sex);

                if (OutfitsByItem.TryGetValue(id, out var sets))
                    entry.OutfitId = sets[0];
            }

            result.Items.Add(entry);
        }

        BuildOutfitCandidates(result, setSheet, itemSheet);
        BuildPartialOutfits(result, setSheet, itemSheet);
        BuildLookalikes(result);
        return result;
    }

    // ------------------------------------------------------------------------------------------

    private static void BuildOutfitCandidates(ScanResult result, Lumina.Excel.ExcelSheet<MirageStoreSetItem> setSheet, Lumina.Excel.ExcelSheet<Item> itemSheet)
    {
        var storedOutfits = result.Items.Where(i => i.IsOutfit).Select(i => i.ItemId).ToHashSet();
        var loose = result.Items.Where(i => !i.IsOutfit && i.OutfitId != null).GroupBy(i => i.OutfitId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        var rules = OutfitRules.Take();
        var inInventory = OutfitPiecesInInventory(rules);

        foreach (var outfitId in loose.Keys.Union(inInventory.Keys))
        {
            var leftOut = new List<string>();
            var pieces = new List<DresserItem>();
            foreach (var p in loose.GetValueOrDefault(outfitId) ?? new List<DresserItem>())
            {
                if (rules.Excluded(p.ItemId) is { } why) leftOut.Add($"{p.Name} ({why})");
                else pieces.Add(p);
            }
            var held = inInventory.GetValueOrDefault(outfitId) ?? new List<string>();
            var stored = storedOutfits.Contains(outfitId);
            if (!stored && pieces.Count + held.Count < 2) continue; // a lone piece isn't worth an outfit
            if (!setSheet.TryGetRow(outfitId, out var set)) continue;

            result.Outfits.Add(new OutfitCandidate
            {
                OutfitId = outfitId,
                OutfitName = itemSheet.TryGetRow(outfitId, out var setItem) ? setItem.Name.ToString() : $"Outfit #{outfitId}",
                LoosePieces = pieces,
                InventoryPieces = held,
                AllPieceIds = OutfitPieces(set).ToHashSet(),
                TotalPieces = OutfitPieces(set).Count(),
                OutfitAlreadyStored = stored,
                LeftOut = leftOut,
            });
        }
        result.Outfits.Sort((a, b) => b.SlotsSaved != a.SlotsSaved ? b.SlotsSaved.CompareTo(a.SlotsSaved) : b.PieceCount.CompareTo(a.PieceCount));
    }

    /// <summary>Outfit pieces sitting in your bags or Armoury Chest, by outfit. Pieces the outfit rules exclude are left out.</summary>
    private static Dictionary<uint, List<string>> OutfitPiecesInInventory(OutfitRules.Snapshot rules)
    {
        var result = new Dictionary<uint, List<string>>();

        var im = InventoryManager.Instance();
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        foreach (var t in RestoreStep.Bags.Concat(RestoreStep.Armoury))
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it == null || it->ItemId == 0 || rules.Excluded(it->ItemId) != null) continue;
                if (!OutfitsByItem.TryGetValue(it->ItemId, out var sets)) continue;
                var name = items.TryGetRow(it->ItemId, out var row) ? row.Name.ToString() : $"#{it->ItemId}";
                foreach (var set in sets)
                {
                    if (!result.TryGetValue(set, out var list)) result[set] = list = new List<string>();
                    list.Add(name);
                }
            }
        }
        return result;
    }

    private static void BuildLookalikes(ScanResult result)
    {
        foreach (var group in result.Items
                     .Where(i => !i.IsOutfit && i.ModelMain != 0)
                     .GroupBy(i => (i.EquipSlotCategory, i.ModelMain, i.ModelSub))
                     .Where(g => g.Count() > 1))
        {
            result.Lookalikes.Add(new LookalikeGroup { Items = group.ToList() });
        }
        result.Lookalikes.Sort((a, b) => b.Items.Count.CompareTo(a.Items.Count));
    }

    /// <summary>
    /// Outfit glamours in your dresser that are missing pieces, with where to get each one.
    /// "Has this piece" is the game's own check (MirageManager.IsSetSlotUnlocked), by
    /// MirageStoreSetItem column (MainHand, OffHand, Head, Body, Hands, Legs, Feet, Earrings,
    /// Necklace, Bracelets, Ring).
    /// </summary>
    private static void BuildPartialOutfits(ScanResult result, Lumina.Excel.ExcelSheet<MirageStoreSetItem> setSheet, Lumina.Excel.ExcelSheet<Item> itemSheet)
    {
        var mm = MirageManager.Instance();
        var rules = OutfitRules.Take();
        var looseInDresser = result.Items.Where(i => !i.IsOutfit).Select(i => i.ItemId).ToHashSet();

        foreach (var outfit in result.Items.Where(i => i.IsOutfit))
        {
            if (!setSheet.TryGetRow(outfit.ItemId, out var set)) continue;
            var columns = OutfitColumns(set);
            var missing = new List<MissingPiece>();
            var total = 0;
            for (var col = 0; col < columns.Length; col++)
            {
                var id = columns[col];
                if (id == 0) continue;
                total++;
                if (mm->IsSetSlotUnlocked(outfit.Index, col)) continue;
                if (!itemSheet.TryGetRow(id, out var item)) continue;

                string? have = null;
                if (looseInDresser.Contains(id)) have = "Loose in your dresser: use the Outfits tab to add it";
                else if (RestoreStep.InventoryCount(id) > 0)
                    have = rules.Excluded(id) is { } why ? $"In your bags or Armoury Chest, but {why}" : "In your bags or Armoury Chest: use the Outfits tab to add it";
                else if (rules.Wearing.Contains(id)) have = "You're wearing it";

                missing.Add(new MissingPiece
                {
                    ItemId = id,
                    Name = item.Name.ToString(),
                    Icon = item.Icon,
                    LevelEquip = item.LevelEquip,
                    YouHaveIt = have,
                    Sources = ItemSources.Describe(id),
                });
            }
            if (missing.Count == 0) continue;

            result.PartialOutfits.Add(new PartialOutfit
            {
                OutfitId = outfit.ItemId,
                Name = outfit.Name,
                Icon = outfit.Icon,
                Have = total - missing.Count,
                Total = total,
                Missing = missing,
            });
        }
        result.PartialOutfits.Sort((a, b) => a.Missing.Count != b.Missing.Count ? a.Missing.Count.CompareTo(b.Missing.Count) : string.CompareOrdinal(a.Name, b.Name));
    }

    /// <summary>The outfit's pieces by MirageStoreSetItem column (0 where it has no piece for that slot).</summary>
    private static uint[] OutfitColumns(MirageStoreSetItem set) =>
        [set.MainHand.RowId, set.OffHand.RowId, set.Head.RowId, set.Body.RowId, set.Hands.RowId, set.Legs.RowId,
         set.Feet.RowId, set.Earrings.RowId, set.Necklace.RowId, set.Bracelets.RowId, set.Ring.RowId];

    private static IEnumerable<uint> OutfitPieces(MirageStoreSetItem set) =>
        new[] { set.MainHand.RowId, set.OffHand.RowId, set.Head.RowId, set.Body.RowId, set.Hands.RowId, set.Legs.RowId,
                set.Feet.RowId, set.Earrings.RowId, set.Necklace.RowId, set.Bracelets.RowId, set.Ring.RowId }
            .Where(x => x != 0);

    /// <summary>Race sheet ids: 1 Hyur, 2 Elezen, 3 Lalafell, 4 Miqo'te, 5 Roegadyn, 6 Au Ra, 7 Hrothgar, 8 Viera. Sex: 0 male, 1 female.</summary>
    private static string? CantWear(in Item item, byte race, byte sex)
    {
        if (item.EquipRestriction.RowId <= 1 || !item.EquipRestriction.IsValid) return null;
        var r = item.EquipRestriction.Value;
        var raceOk = race switch
        {
            1 => r.Hyur, 2 => r.Elezen, 3 => r.Lalafell, 4 => r.Miqote,
            5 => r.Roegadyn, 6 => r.AuRa, 7 => r.Hrothgar, 8 => r.Viera,
            _ => true,
        };
        var sexOk = sex == 0 ? r.Male : r.Female;
        if (raceOk && sexOk) return null;

        var who = new List<string>();
        if (r.Male && !r.Female) who.Add("male");
        if (r.Female && !r.Male) who.Add("female");
        var races = new (bool Ok, string Name)[]
        {
            (r.Hyur, "Hyur"), (r.Elezen, "Elezen"), (r.Lalafell, "Lalafell"), (r.Miqote, "Miqo'te"),
            (r.Roegadyn, "Roegadyn"), (r.AuRa, "Au Ra"), (r.Hrothgar, "Hrothgar"), (r.Viera, "Viera"),
        };
        if (races.Any(x => !x.Ok)) who.AddRange(races.Where(x => x.Ok).Select(x => x.Name));
        return who.Count > 0 ? $"Only for {string.Join(" ", who)} characters" : "Your character can't wear it";
    }

    private static string SlotName(EquipSlotCategory e)
    {
        if (e.MainHand > 0) return "Main Hand";
        if (e.OffHand > 0) return "Off Hand";
        if (e.Head > 0) return "Head";
        if (e.Body > 0) return "Body";
        if (e.Gloves > 0) return "Hands";
        if (e.Legs > 0) return "Legs";
        if (e.Feet > 0) return "Feet";
        if (e.Ears > 0) return "Earrings";
        if (e.Neck > 0) return "Necklace";
        if (e.Wrists > 0) return "Bracelets";
        if (e.FingerR > 0 || e.FingerL > 0) return "Ring";
        return "";
    }

    private static Dictionary<uint, uint> ArmoireByItem =>
        armoireByItem ??= Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Cabinet>()
            .Where(c => c.Item.RowId != 0)
            .GroupBy(c => c.Item.RowId)
            .ToDictionary(g => g.Key, g => g.First().RowId);

    private static Dictionary<uint, uint> GilPriceByItem
    {
        get
        {
            if (gilPriceByItem != null) return gilPriceByItem;
            var items = Plugin.DataManager.GetExcelSheet<Item>();
            var map = new Dictionary<uint, uint>();
            foreach (var row in Plugin.DataManager.GetSubrowExcelSheet<GilShopItem>())
                foreach (var sub in row)
                {
                    var id = sub.Item.RowId;
                    if (id == 0 || map.ContainsKey(id)) continue;
                    if (items.TryGetRow(id, out var it) && it.PriceMid > 0) map[id] = it.PriceMid;
                }
            return gilPriceByItem = map;
        }
    }

    private static Dictionary<uint, List<uint>> OutfitsByItem
    {
        get
        {
            if (outfitsByItem != null) return outfitsByItem;
            var map = new Dictionary<uint, List<uint>>();
            foreach (var set in Plugin.DataManager.GetExcelSheet<MirageStoreSetItem>())
                foreach (var piece in OutfitPieces(set))
                {
                    if (!map.TryGetValue(piece, out var list)) map[piece] = list = new List<uint>();
                    list.Add(set.RowId);
                }
            return outfitsByItem = map;
        }
    }
}
