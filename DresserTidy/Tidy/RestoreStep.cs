using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

public enum StepResult
{
    Pending,
    Done,
    Failed,
}

/// <summary>
/// Restores one dresser item to your inventory with the game's own "Restore Item"
/// (MirageManager.RestorePrismBoxItem), and knows when it has really finished.
///
/// The dresser slot empties before the item lands in your inventory, and a restore sent in that
/// gap is refused ("no space" / "already have it"). So a restore only counts as done once the item
/// has left the dresser AND arrived in your inventory. A refusal is retried after a longer pause
/// before giving up, and the failure reason says what was actually wrong.
/// Used by both the plain restore queue and the outfit builder.
/// </summary>
public sealed unsafe class RestoreStep
{
    private const int MaxAttempts = 4;
    private static readonly TimeSpan ArriveTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RefusedRetryDelay = TimeSpan.FromMilliseconds(1500);

    public DresserItem Item { get; }
    public bool IsUnique { get; }
    public string? FailReason { get; private set; }

    /// <summary>Don't call <see cref="Tick"/> again before this.</summary>
    public DateTime WaitUntil { get; private set; } = DateTime.MinValue;

    private int attempts;
    private DateTime issuedAt = DateTime.MinValue;
    private int dresserBefore;
    private int inventoryBefore;

    public RestoreStep(DresserItem item)
    {
        Item = item;
        IsUnique = Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(item.ItemId, out var row) && row.IsUnique;
    }

    public StepResult Tick()
    {
        var now = DateTime.UtcNow;
        if (now < WaitUntil) return StepResult.Pending;

        if (issuedAt != DateTime.MinValue)
        {
            var left = DresserCount(Item.RawId) < dresserBefore;
            var arrived = InventoryCount(Item.ItemId) > inventoryBefore;
            if (left && arrived)
            {
                Plugin.Log.Information($"[Restore] arrived after {(now - issuedAt).TotalMilliseconds:F0} ms: {Item.Name}");
                return StepResult.Done;
            }
            if (now - issuedAt < ArriveTimeout) return StepResult.Pending;

            Plugin.Log.Information($"[Restore] timed out waiting (leftDresser={left} arrived={arrived}): {State(-1)}");
            if (left)
            {
                // Left the dresser but we never saw it arrive. Count it, with extra breathing room.
                WaitUntil = now.AddSeconds(1);
                return StepResult.Done;
            }
            issuedAt = DateTime.MinValue;
        }

        if (attempts >= MaxAttempts)
            return Fail(WhyRefused());

        // Look the item up now rather than trusting the index from the scan: slots can shift.
        var index = DresserIndex(Item.RawId, Item.Index);
        if (index < 0) return Fail("it's no longer in the dresser");

        attempts++;
        dresserBefore = DresserCount(Item.RawId);
        inventoryBefore = InventoryCount(Item.ItemId);
        Plugin.Log.Information($"[Restore] sending: {State(index)}");
        if (!MirageManager.Instance()->RestorePrismBoxItem((uint)index))
        {
            Plugin.Log.Information($"[Restore] game refused before sending: {State(index)}");
            WaitUntil = now.AddMilliseconds(Pace.Ms((int)RefusedRetryDelay.TotalMilliseconds)); // usually just too soon after the last one
            return StepResult.Pending;
        }

        issuedAt = now;
        return StepResult.Pending;
    }

    private StepResult Fail(string reason)
    {
        FailReason = reason;
        Plugin.Log.Warning($"[Restore] skipped ({reason}): {State(-1)}");
        return StepResult.Failed;
    }

    private string WhyRefused()
    {
        if (IsUnique && InventoryCount(Item.ItemId) > 0) return "you already have one and it's unique";
        if (FreeBagSlots() == 0) return "your bags are full";
        return "the game refused it several times (try it again on its own)";
    }

    private string State(int index) =>
        $"item={Item.Name} id={Item.ItemId} raw={Item.RawId} hq={Item.IsHq} unique={IsUnique} " +
        $"dresserIndex={index} inDresser={DresserCount(Item.RawId)} inInventory={InventoryCount(Item.ItemId)} " +
        $"freeBag={FreeBagSlots()} freeArmoury={FreeArmourySlots()} attempt={attempts}";

    // ---- Shared helpers -----------------------------------------------------------------------

    public static int DresserCount(uint rawId)
    {
        var n = 0;
        foreach (var id in MirageManager.Instance()->PrismBoxItemIds)
            if (id == rawId) n++;
        return n;
    }

    public static int DresserIndex(uint rawId, uint preferred)
    {
        var ids = MirageManager.Instance()->PrismBoxItemIds;
        if (preferred < ids.Length && ids[(int)preferred] == rawId) return (int)preferred;
        for (var i = 0; i < ids.Length; i++)
            if (ids[i] == rawId) return i;
        return -1;
    }

    /// <summary>Copies in your bags and Armoury Chest (not equipped), NQ and HQ together.</summary>
    public static int InventoryCount(uint itemId)
    {
        var im = InventoryManager.Instance();
        return im->GetInventoryItemCount(itemId, false, false, true) + im->GetInventoryItemCount(itemId, true, false, true);
    }

    public static int FreeBagSlots() => (int)InventoryManager.Instance()->GetEmptySlotsInBag();

    public static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    public static readonly InventoryType[] Armoury =
    [
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    ];

    public static int FreeArmourySlots()
    {
        var im = InventoryManager.Instance();
        var free = 0;
        foreach (var t in Armoury)
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it != null && it->ItemId == 0) free++;
            }
        }
        return free;
    }
}
