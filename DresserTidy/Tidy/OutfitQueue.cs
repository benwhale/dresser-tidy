using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

/// <summary>
/// Turns loose dresser pieces into outfit glamours, one outfit at a time:
///   1. restore that outfit's loose pieces from the dresser (one by one, each confirmed),
///   2. store them as an outfit glamour with the game's own function: a new outfit
///      (MirageManager.StoreNewOutfit), or added to one already in the dresser
///      (MirageManager.StoreExistingOutfit),
///   3. wait for the game to confirm (the pieces leave your inventory), then the next outfit.
/// One glamour prism is used per piece stored. Pieces used by a gearset are never stored, and
/// an outfit's pieces must all be the same quality (NQ or HQ), as the game requires.
/// </summary>
public sealed unsafe class OutfitQueue
{
    private const int MaxStoreAttempts = 3;
    private static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RefusedRetryDelay = TimeSpan.FromMilliseconds(1500);

    private enum Phase { Restoring, Storing, WaitingForStore }

    private sealed class Job
    {
        public required OutfitCandidate Outfit { get; init; }
        public required List<RestoreStep> Restores { get; init; }
        public int RestoreIndex;
        public Phase Phase = Phase.Restoring;
        public int StoreAttempts;
        public DateTime StoreIssuedAt;
        public List<uint> StoredItemIds = new();
        public Dictionary<uint, int> CountsBefore = new();
        public int PrismsBefore;
    }

    private readonly Queue<Job> jobs = new();
    private DateTime nextActionAt = DateTime.MinValue;
    private int delayMs = 800;

    public bool IsRunning => jobs.Count > 0;
    public int OutfitsDone { get; private set; }
    public int PiecesStored { get; private set; }
    public List<string> Problems { get; } = new();
    public string Status { get; private set; } = "";

    public event System.Action? Finished;

    // ---- Planning ------------------------------------------------------------------------------

    private static uint? glamourPrismId;

    /// <summary>The Glamour Prism item, found by its English name so it works in any client language.</summary>
    public static uint GlamourPrismId =>
        glamourPrismId ??= Plugin.DataManager.GetExcelSheet<Item>(ClientLanguage.English)
            .FirstOrDefault(i => i.Name.ToString() == "Glamour Prism").RowId;

    public static int PrismsOwned()
    {
        var id = GlamourPrismId;
        return id == 0 ? 0 : InventoryManager.Instance()->GetInventoryItemCount(id);
    }

    public void Start(IEnumerable<OutfitCandidate> outfits, int moveDelayMs)
    {
        jobs.Clear();
        OutfitsDone = 0;
        PiecesStored = 0;
        Problems.Clear();
        delayMs = Math.Clamp(moveDelayMs, 300, 3000);
        foreach (var o in outfits)
            jobs.Enqueue(new Job { Outfit = o, Restores = o.LoosePieces.Select(p => new RestoreStep(p)).ToList() });
        nextActionAt = DateTime.UtcNow;
        Status = jobs.Count > 0 ? "Making outfits..." : "Nothing to do.";
    }

    public void Abort(string reason)
    {
        if (jobs.Count == 0) return;
        jobs.Clear();
        Status = $"Stopped: {reason}. Made {OutfitsDone} outfit(s).";
        Plugin.Chat.PrintError($"[DresserTidy] Stopped: {reason}.");
        Finished?.Invoke();
    }

    // ---- Running -------------------------------------------------------------------------------

    public void OnUpdate(IFramework framework)
    {
        if (jobs.Count == 0 || DateTime.UtcNow < nextActionAt) return;
        if (!DresserScan.DresserOpen) { Abort("the glamour dresser was closed"); return; }

        var job = jobs.Peek();
        var name = job.Outfit.OutfitName;
        var progress = $"{OutfitsDone + 1} of {OutfitsDone + jobs.Count}";

        switch (job.Phase)
        {
            case Phase.Restoring:
                if (job.RestoreIndex >= job.Restores.Count)
                {
                    job.Phase = Phase.Storing;
                    nextActionAt = DateTime.UtcNow.AddMilliseconds(delayMs);
                    return;
                }
                var step = job.Restores[job.RestoreIndex];
                Status = $"{name} ({progress}): taking out {step.Item.Name}";
                switch (step.Tick())
                {
                    case StepResult.Pending:
                        nextActionAt = step.WaitUntil;
                        return;
                    case StepResult.Failed:
                        // Not fatal: if you already hold a copy, that copy can be used instead.
                        Problems.Add($"{name}: couldn't take out {step.Item.Name} ({step.FailReason})");
                        break;
                }
                job.RestoreIndex++;
                nextActionAt = DateTime.UtcNow.AddMilliseconds(delayMs);
                return;

            case Phase.Storing:
                Status = $"{name} ({progress}): storing as an outfit";
                Store(job);
                return;

            case Phase.WaitingForStore:
                var gone = job.StoredItemIds.All(id => RestoreStep.InventoryCount(id) < job.CountsBefore[id]);
                if (gone)
                {
                    Plugin.Log.Information($"[Outfit] stored {name}: {job.StoredItemIds.Count} pieces");
                    FinishJob(job, success: true);
                    return;
                }
                if (DateTime.UtcNow - job.StoreIssuedAt < StoreTimeout) return;

                Plugin.Log.Information($"[Outfit] timed out waiting for {name}; prisms {job.PrismsBefore} -> {PrismsOwned()}");
                if (PrismsOwned() < job.PrismsBefore)
                {
                    FinishJob(job, success: true); // prisms were spent, so it went through
                    return;
                }
                job.Phase = Phase.Storing; // try again
                nextActionAt = DateTime.UtcNow + RefusedRetryDelay;
                return;
        }
    }

    private void Store(Job job)
    {
        var name = job.Outfit.OutfitName;
        if (job.StoreAttempts >= MaxStoreAttempts)
        {
            Problems.Add($"{name}: the game wouldn't store the outfit");
            FinishJob(job, success: false);
            return;
        }

        if (!Plugin.DataManager.GetExcelSheet<MirageStoreSetItem>().TryGetRow(job.Outfit.OutfitId, out var set))
        {
            Problems.Add($"{name}: unknown outfit");
            FinishJob(job, success: false);
            return;
        }

        // An existing outfit: find it in the dresser now (slots can shift), and skip pieces it already has.
        var existingIndex = -1;
        if (job.Outfit.OutfitAlreadyStored)
        {
            var ids = MirageManager.Instance()->PrismBoxItemIds;
            for (var i = 0; i < ids.Length; i++)
                if (ids[i] % 1_000_000 == job.Outfit.OutfitId) { existingIndex = i; break; }
            if (existingIndex < 0)
            {
                Problems.Add($"{name}: couldn't find the outfit in your dresser any more");
                FinishJob(job, success: false);
                return;
            }
        }

        var pieces = new[]
        {
            set.MainHand.RowId, set.OffHand.RowId, set.Head.RowId, set.Body.RowId, set.Hands.RowId, set.Legs.RowId,
            set.Feet.RowId, set.Earrings.RowId, set.Necklace.RowId, set.Bracelets.RowId, set.Ring.RowId,
        };

        var gearsetItems = GearsetItemIds();
        var found = new (InventoryType Type, ushort Slot, bool Hq)?[pieces.Length];
        for (var k = 0; k < pieces.Length; k++)
        {
            var id = pieces[k];
            if (id == 0) continue;
            if (existingIndex >= 0 && MirageManager.Instance()->IsSetSlotUnlocked((uint)existingIndex, k)) continue;
            if (gearsetItems.Contains(id))
            {
                Problems.Add($"{name}: left out {ItemName(id)} (it's in a gearset)");
                continue;
            }
            found[k] = Locate(id);
        }

        // The game needs every piece in an outfit to be the same quality: use whichever there's more of.
        var hqCount = found.Count(f => f is { Hq: true });
        var nqCount = found.Count(f => f is { Hq: false });
        var useHq = hqCount > nqCount;
        if (hqCount > 0 && nqCount > 0)
            Problems.Add($"{name}: left out {(useHq ? nqCount : hqCount)} {(useHq ? "NQ" : "HQ")} piece(s) (an outfit can't mix NQ and HQ)");

        var containers = new InventoryType[pieces.Length];
        var slots = new ushort[pieces.Length];
        job.StoredItemIds.Clear();
        job.CountsBefore.Clear();
        for (var k = 0; k < pieces.Length; k++)
        {
            containers[k] = InventoryType.Invalid;
            if (found[k] is not { } f || f.Hq != useHq) continue;
            containers[k] = f.Type;
            slots[k] = f.Slot;
            job.StoredItemIds.Add(pieces[k]);
            job.CountsBefore[pieces[k]] = RestoreStep.InventoryCount(pieces[k]);
        }

        if (job.StoredItemIds.Count == 0)
        {
            Problems.Add($"{name}: no pieces to store");
            FinishJob(job, success: false);
            return;
        }

        job.PrismsBefore = PrismsOwned();
        if (job.PrismsBefore < job.StoredItemIds.Count)
        {
            Abort($"not enough glamour prisms for {name} (need {job.StoredItemIds.Count}, have {job.PrismsBefore})");
            return;
        }

        job.StoreAttempts++;
        bool sent;
        fixed (InventoryType* c = containers)
        fixed (ushort* s = slots)
        {
            Plugin.Log.Information($"[Outfit] storing {name} ({(existingIndex >= 0 ? $"existing at {existingIndex}" : "new")}): " +
                                   string.Join(", ", job.StoredItemIds.Select(ItemName)) + $" attempt={job.StoreAttempts}");
            sent = existingIndex >= 0
                ? MirageManager.Instance()->StoreExistingOutfit((uint)existingIndex, c, s)
                : MirageManager.Instance()->StoreNewOutfit(job.Outfit.OutfitId, c, s);
        }

        if (!sent)
        {
            Plugin.Log.Information($"[Outfit] game refused to store {name}");
            nextActionAt = DateTime.UtcNow + RefusedRetryDelay;
            return;
        }

        job.Phase = Phase.WaitingForStore;
        job.StoreIssuedAt = DateTime.UtcNow;
    }

    private void FinishJob(Job job, bool success)
    {
        jobs.Dequeue();
        if (success)
        {
            OutfitsDone++;
            PiecesStored += job.StoredItemIds.Count;
        }
        nextActionAt = DateTime.UtcNow.AddMilliseconds(delayMs);
        if (jobs.Count > 0) return;

        Status = $"Done: made {OutfitsDone} outfit(s) from {PiecesStored} piece(s)" + (Problems.Count > 0 ? $", {Problems.Count} note(s)." : ".");
        Plugin.Chat.Print($"[DresserTidy] {Status}");
        Finished?.Invoke();
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>A copy of the item in your bags or Armoury Chest. Prefers copies without materia.</summary>
    private static (InventoryType, ushort, bool)? Locate(uint itemId)
    {
        var im = InventoryManager.Instance();
        (InventoryType, ushort, bool)? best = null;
        var bestMateria = int.MaxValue;
        foreach (var t in RestoreStep.Bags.Concat(RestoreStep.Armoury))
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it == null || it->ItemId != itemId) continue;
                var materia = it->GetMateriaCount();
                if (materia < bestMateria)
                {
                    best = (t, (ushort)i, it->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality));
                    bestMateria = materia;
                }
            }
        }
        return best;
    }

    private static HashSet<uint> GearsetItemIds()
    {
        var set = new HashSet<uint>();
        var module = RaptureGearsetModule.Instance();
        if (module == null) return set;
        foreach (ref var gs in module->Entries)
        {
            if (!gs.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)) continue;
            foreach (ref var gi in gs.Items)
                if (gi.ItemId != 0) set.Add(gi.ItemId % 1_000_000);
        }
        return set;
    }

    private static string ItemName(uint id) =>
        Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(id, out var it) ? it.Name.ToString() : $"#{id}";
}
