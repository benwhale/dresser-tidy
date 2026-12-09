using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

/// <summary>
/// Where an item comes from, worked out from the game's own data:
///  * crafted (which crafter and level),
///  * sold by an NPC for gil,
///  * exchanged at an NPC for other items or currencies (tomestones, seals, MGP, gemstones...),
///  * tradeable, so it can be bought on the market board.
/// Anything else (drops, quests, achievements, store) isn't in that data, so the window links to
/// Garland Tools and Teamcraft, which list every source.
/// </summary>
public static class ItemSources
{
    private static Dictionary<uint, List<string>>? crafted;
    private static Dictionary<uint, uint>? gilPrice;
    private static Dictionary<uint, List<string>>? exchanged;

    public static List<string> Describe(uint itemId)
    {
        var result = new List<string>();
        if (Crafted.TryGetValue(itemId, out var crafts)) result.AddRange(crafts);
        if (GilPrice.TryGetValue(itemId, out var price)) result.Add($"NPC: {price:N0} gil");
        if (Exchanged.TryGetValue(itemId, out var ex)) result.AddRange(ex.Take(3));
        if (Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && !item.IsUntradable)
            result.Add("Market board");
        return result;
    }

    public static string GarlandToolsUrl(uint itemId) => $"https://www.garlandtools.org/db/#item/{itemId}";
    public static string TeamcraftUrl(uint itemId) => $"https://ffxivteamcraft.com/db/en/item/{itemId}";

    private static Dictionary<uint, List<string>> Crafted
    {
        get
        {
            if (crafted != null) return crafted;
            var map = new Dictionary<uint, List<string>>();
            foreach (var r in Plugin.DataManager.GetExcelSheet<Recipe>())
            {
                var id = r.ItemResult.RowId;
                if (id == 0) continue;
                var job = r.CraftType.IsValid ? r.CraftType.Value.Name.ToString() : "Crafted";
                var level = r.RecipeLevelTable.IsValid ? r.RecipeLevelTable.Value.ClassJobLevel : (byte)0;
                var text = level > 0 ? $"Craft: {job} Lv{level}" : $"Craft: {job}";
                if (!map.TryGetValue(id, out var list)) map[id] = list = new List<string>();
                if (!list.Contains(text)) list.Add(text);
            }
            return crafted = map;
        }
    }

    private static Dictionary<uint, uint> GilPrice
    {
        get
        {
            if (gilPrice != null) return gilPrice;
            var items = Plugin.DataManager.GetExcelSheet<Item>();
            var map = new Dictionary<uint, uint>();
            foreach (var row in Plugin.DataManager.GetSubrowExcelSheet<GilShopItem>())
                foreach (var sub in row)
                {
                    var id = sub.Item.RowId;
                    if (id == 0 || map.ContainsKey(id)) continue;
                    if (items.TryGetRow(id, out var it) && it.PriceMid > 0) map[id] = it.PriceMid;
                }
            return gilPrice = map;
        }
    }

    private static Dictionary<uint, List<string>> Exchanged
    {
        get
        {
            if (exchanged != null) return exchanged;
            var items = Plugin.DataManager.GetExcelSheet<Item>();
            var map = new Dictionary<uint, List<string>>();
            foreach (var shop in Plugin.DataManager.GetExcelSheet<SpecialShop>())
            {
                foreach (var entry in shop.Item)
                {
                    var costs = entry.ItemCosts
                        .Where(c => c.ItemCost.RowId != 0 && c.CurrencyCost > 0)
                        .Select(c => $"{c.CurrencyCost:N0} × {CostName(items, c.ItemCost.RowId)}")
                        .ToList();
                    if (costs.Count == 0) continue;
                    var text = "Exchange: " + string.Join(" + ", costs);

                    foreach (var receive in entry.ReceiveItems)
                    {
                        var id = receive.Item.RowId;
                        if (id == 0) continue;
                        if (!map.TryGetValue(id, out var list)) map[id] = list = new List<string>();
                        if (!list.Contains(text)) list.Add(text);
                    }
                }
            }
            return exchanged = map;
        }
    }

    private static string CostName(Lumina.Excel.ExcelSheet<Item> items, uint id) =>
        items.TryGetRow(id, out var it) && !it.Name.IsEmpty ? it.Name.ToString() : "special currency";
}
