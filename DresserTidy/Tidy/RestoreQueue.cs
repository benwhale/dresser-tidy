using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DresserTidy.Tidy;

/// <summary>
/// Restores dresser items to your inventory one at a time using the game's own "Restore Item"
/// (MirageManager.RestorePrismBoxItem). Each restore waits for the dresser slot to empty before the
/// next. Items that won't restore (no space, a unique item you already hold) are skipped and listed.
/// Only single items are restored; outfit glamours are left alone.
/// </summary>
public sealed unsafe class RestoreQueue
{
    private const int MaxAttempts = 2;
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(3);

    private sealed class Job
    {
        public required DresserItem Item { get; init; }
        public int Attempts;
        public DateTime IssuedAt = DateTime.MinValue;
    }

    private readonly Queue<Job> jobs = new();
    private DateTime nextActionAt = DateTime.MinValue;
    private int delayMs = 400;

    public bool IsRunning => jobs.Count > 0;
    public int Done { get; private set; }
    public List<string> Failed { get; } = new();
    public string Status { get; private set; } = "";

    public event Action? Finished;

    public void Start(IEnumerable<DresserItem> items, int restoreDelayMs)
    {
        jobs.Clear();
        Done = 0;
        Failed.Clear();
        delayMs = Math.Clamp(restoreDelayMs, 150, 2000);
        foreach (var i in items)
            if (!i.IsOutfit) jobs.Enqueue(new Job { Item = i });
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

        var mm = MirageManager.Instance();
        var job = jobs.Peek();
        var current = mm->PrismBoxItemIds[(int)job.Item.Index];

        if (job.IssuedAt != DateTime.MinValue && current != job.Item.RawId)
        {
            jobs.Dequeue();
            Done++;
            Next();
            return;
        }

        if (job.IssuedAt != DateTime.MinValue && DateTime.UtcNow - job.IssuedAt < ConfirmTimeout) return;

        if (job.IssuedAt == DateTime.MinValue && current != job.Item.RawId)
        {
            Skip(job, "it's no longer in that dresser slot (refresh and try again)");
            return;
        }

        if (job.Attempts >= MaxAttempts)
        {
            Skip(job, "the game didn't confirm the restore");
            return;
        }

        job.Attempts++;
        job.IssuedAt = DateTime.UtcNow;
        Plugin.Log.Debug($"RestorePrismBoxItem({job.Item.Index}) for {job.Item.Name}");
        if (!mm->RestorePrismBoxItem(job.Item.Index))
        {
            Skip(job, "the game refused: no free inventory space, or you already hold this unique item");
            return;
        }
        Status = $"Restoring {job.Item.Name} ({Done + 1} of {Done + Failed.Count + jobs.Count})";
    }

    private void Skip(Job job, string reason)
    {
        jobs.Dequeue();
        Failed.Add($"{job.Item.Name}: {reason}");
        Plugin.Log.Warning($"Skipped {job.Item.Name}: {reason}");
        Next();
    }

    private void Next()
    {
        nextActionAt = DateTime.UtcNow.AddMilliseconds(delayMs);
        if (jobs.Count > 0) return;
        Status = Failed.Count == 0 ? $"Done: restored {Done}." : $"Done: restored {Done}, skipped {Failed.Count}.";
        Plugin.Chat.Print($"[DresserTidy] {Status}");
        Finished?.Invoke();
    }

    /// <summary>Free slots in your four inventory bags (restored gear can also land in the Armoury Chest).</summary>
    public static int FreeBagSlots()
    {
        var im = InventoryManager.Instance();
        var free = 0;
        foreach (var t in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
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
