using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

/// <summary>
/// Restores dresser items to your inventory one at a time using the game's own "Restore Item"
/// (MirageManager.RestorePrismBoxItem).
///
/// Pacing matters: the dresser slot empties before the item actually lands in your inventory, and
/// if the next restore is sent in that gap the game refuses it ("no space" / "already have it").
/// So each restore waits until the item has *arrived* (your inventory count for it goes up), then
/// pauses before the next. A refusal is retried after a longer pause before giving up, and the
/// skip message says what was actually wrong.
/// </summary>
public sealed unsafe class RestoreQueue
{
    private const int MaxAttempts = 4;
    private static readonly TimeSpan ArriveTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RefusedRetryDelay = TimeSpan.FromMilliseconds(1500);

    private sealed class Job
    {
        public required DresserItem Item { get; init; }
        public required bool IsUnique { get; init; }
        public int Attempts;
        public DateTime IssuedAt = DateTime.MinValue;
        public int DresserCountBefore;
        public int InventoryCountBefore;
    }

    private readonly Queue<Job> jobs = new();
    private DateTime nextActionAt = DateTime.MinValue;
    private int delayMs = 800;

    public bool IsRunning => jobs.Count > 0;
    public int Done { get; private set; }
    public List<string> Failed { get; } = new();

    /// <summary>Items that were skipped, with the reason, so the window can keep them ticked and say why.</summary>
    public List<(DresserItem Item, string Reason)> Skipped { get; } = new();
    public string Status { get; private set; } = "";

    public event System.Action? Finished;

    public void Start(IEnumerable<DresserItem> items, int restoreDelayMs)
    {
        jobs.Clear();
        Done = 0;
        Failed.Clear();
        Skipped.Clear();
        delayMs = Math.Clamp(restoreDelayMs, 300, 3000);
        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        foreach (var i in items)
        {
            if (i.IsOutfit) continue;
            var unique = sheet.TryGetRow(i.ItemId, out var row) && row.IsUnique;
            jobs.Enqueue(new Job { Item = i, IsUnique = unique });
        }
        nextActionAt = DateTime.UtcNow;
        Status = jobs.Count > 0 ? "Restoring..." : "Nothing to restore.";
    }

    public void Abort(string reason)
    {
        if (jobs.Count == 0) return;
        jobs.Clear();
        Status = $"Stopped: {reason}. Restored {Done}.";
        Plugin.Chat.PrintError($"[DresserTidy] Stopped: {reason}.");
        Finished?.Invoke();
    }

    public void OnUpdate(IFramework framework)
    {
        if (jobs.Count == 0 || DateTime.UtcNow < nextActionAt) return;
        if (!DresserScan.DresserOpen) { Abort("the glamour dresser was closed"); return; }

        var job = jobs.Peek();

        // Waiting for the last restore to finish: it's done once it has left the dresser AND
        // arrived in your inventory.
        if (job.IssuedAt != DateTime.MinValue)
        {
            var left = DresserCount(job.Item.RawId) < job.DresserCountBefore;
            var arrived = InventoryCount(job.Item) > job.InventoryCountBefore;
            if (left && arrived)
            {
                jobs.Dequeue();
                Done++;
                Next(delayMs);
                return;
            }
            if (DateTime.UtcNow - job.IssuedAt < ArriveTimeout) return;

            if (left)
            {
                // Left the dresser but we never saw it arrive (e.g. it went somewhere we don't count).
                // Treat as done, but give the game extra time before the next one.
                jobs.Dequeue();
                Done++;
                Next(delayMs * 2);
                return;
            }
            // Never left the dresser: try again below.
        }

        if (job.Attempts >= MaxAttempts)
        {
            Skip(job, WhyRefused(job));
            return;
        }

        // Find the item now rather than trusting the index we saw earlier: the dresser can
        // reorder after a restore.
        var index = DresserIndex(job.Item.RawId, job.Item.Index);
        if (index < 0)
        {
            Skip(job, "it's no longer in the dresser");
            return;
        }

        job.Attempts++;
        job.DresserCountBefore = DresserCount(job.Item.RawId);
        job.InventoryCountBefore = InventoryCount(job.Item);
        Plugin.Log.Debug($"RestorePrismBoxItem({index}) for {job.Item.Name}, attempt {job.Attempts}");
        if (!MirageManager.Instance()->RestorePrismBoxItem((uint)index))
        {
            // Usually just too soon after the previous one. Wait longer and try again.
            job.IssuedAt = DateTime.MinValue;
            nextActionAt = DateTime.UtcNow + RefusedRetryDelay;
            Status = $"Waiting for the game... ({job.Item.Name})";
            return;
        }

        job.IssuedAt = DateTime.UtcNow;
        Status = $"Restoring {job.Item.Name} ({Done + 1} of {Done + Failed.Count + jobs.Count})";
    }

    private void Skip(Job job, string reason)
    {
        jobs.Dequeue();
        Failed.Add($"{job.Item.Name}: {reason}");
        Skipped.Add((job.Item, reason));
        Plugin.Log.Warning($"Skipped {job.Item.Name}: {reason}");
        Next(delayMs);
    }

    private void Next(int delay)
    {
        nextActionAt = DateTime.UtcNow.AddMilliseconds(delay);
        if (jobs.Count > 0) return;
        Status = Failed.Count == 0 ? $"Done: restored {Done}." : $"Done: restored {Done}, skipped {Failed.Count}.";
        Plugin.Chat.Print($"[DresserTidy] {Status}");
        Finished?.Invoke();
    }

    /// <summary>Work out the real reason the game kept refusing.</summary>
    private static string WhyRefused(Job job)
    {
        if (job.IsUnique && InventoryCount(job.Item) > 0)
            return "you already have one and it's unique";
        if (FreeBagSlots() == 0)
            return "your bags are full";
        return "the game refused it several times (try it again on its own)";
    }

    private static int DresserCount(uint rawId)
    {
        var mm = MirageManager.Instance();
        var n = 0;
        foreach (var id in mm->PrismBoxItemIds)
            if (id == rawId) n++;
        return n;
    }

    /// <summary>Index of the item in the dresser, preferring the slot we saw it in.</summary>
    private static int DresserIndex(uint rawId, uint preferred)
    {
        var mm = MirageManager.Instance();
        var ids = mm->PrismBoxItemIds;
        if (preferred < ids.Length && ids[(int)preferred] == rawId) return (int)preferred;
        for (var i = 0; i < ids.Length; i++)
            if (ids[i] == rawId) return i;
        return -1;
    }

    private static int InventoryCount(DresserItem item) =>
        InventoryManager.Instance()->GetInventoryItemCount(item.ItemId, item.IsHq, false, true);

    /// <summary>Free slots in your four inventory bags (restored gear can also land in the Armoury Chest).</summary>
    public static int FreeBagSlots() => (int)InventoryManager.Instance()->GetEmptySlotsInBag();
}
