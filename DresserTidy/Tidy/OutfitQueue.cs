using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace DresserTidy.Tidy;

/// <summary>
/// Turns loose dresser pieces into outfit glamours, one outfit at a time, through the game's own
/// Outfit Glamour window:
///   1. restore that outfit's loose pieces from the dresser (one by one, each confirmed),
///   2. open the game's Outfit Glamour window for that outfit, already filled in
///      (AgentMiragePrismPrismSetConvert.Open, the same thing the dresser's button does),
///   3. you check it and click "Store as Glamour" then "Yes" (that's when prisms are spent),
///   4. once the game confirms (prisms spent), move on to the next outfit.
/// Calling the store function directly is accepted locally but ignored by the server, so the
/// game's window is the reliable route. If you close the window without storing, or anything
/// fails, the whole run stops so it doesn't keep pulling more items out.
/// </summary>
public sealed unsafe class OutfitQueue
{
    public const string SetConvertAddon = "MiragePrismPrismSetConvert";
    public const string SetConvertConfirmAddon = "MiragePrismPrismSetConvertC";
    private static readonly TimeSpan ClosedGrace = TimeSpan.FromSeconds(2);

    private enum Phase { Restoring, Opening, WaitingForYou }

    private sealed class Job
    {
        public required OutfitCandidate Outfit { get; init; }
        public required List<RestoreStep> Restores { get; init; }
        public int RestoreIndex;
        public Phase Phase = Phase.Restoring;
        public int PrismsBefore;
        public DateTime OpenedAt;
        public DateTime? WindowGoneSince;
    }

    private readonly Queue<Job> jobs = new();
    private DateTime nextActionAt = DateTime.MinValue;
    private int delayMs = 800;

    public bool IsRunning => jobs.Count > 0;

    /// <summary>The game's Outfit Glamour window is open and waiting for you to click Store / Yes.</summary>
    public bool WaitingForYou => jobs.Count > 0 && jobs.Peek().Phase == Phase.WaitingForYou;
    public string? CurrentOutfit => jobs.Count > 0 ? jobs.Peek().Outfit.OutfitName : null;
    public int OutfitsDone { get; private set; }
    public int OutfitsTotal { get; private set; }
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
        Problems.Clear();
        delayMs = Math.Clamp(moveDelayMs, 300, 3000);
        foreach (var o in outfits)
            jobs.Enqueue(new Job { Outfit = o, Restores = o.LoosePieces.Select(p => new RestoreStep(p)).ToList() });
        OutfitsTotal = jobs.Count;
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
        if (!DresserScan.DresserOpen && !AddonVisible(SetConvertAddon)) { Abort("the glamour dresser was closed"); return; }

        var job = jobs.Peek();
        var name = job.Outfit.OutfitName;
        var progress = $"{OutfitsDone + 1} of {OutfitsTotal}";

        switch (job.Phase)
        {
            case Phase.Restoring:
            {
                if (job.RestoreIndex >= job.Restores.Count)
                {
                    job.Phase = Phase.Opening;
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
                        // Not fatal: if you already hold a copy, the game window will use that one.
                        Problems.Add($"{name}: couldn't take out {step.Item.Name} ({step.FailReason})");
                        break;
                }
                job.RestoreIndex++;
                nextActionAt = DateTime.UtcNow.AddMilliseconds(delayMs);
                return;
            }

            case Phase.Opening:
            {
                Status = $"{name} ({progress}): opening the Outfit Glamour window";
                var piece = FirstPieceInInventory(job.Outfit);
                if (piece is not { } p)
                {
                    Abort($"none of the {name} pieces are in your bags or Armoury Chest");
                    return;
                }

                var pieceCount = job.Outfit.PieceCount;
                job.PrismsBefore = PrismsOwned();
                if (job.PrismsBefore < pieceCount)
                {
                    Abort($"not enough glamour prisms for {name} (needs about {pieceCount}, you have {job.PrismsBefore})");
                    return;
                }

                var dresser = Plugin.GameGui.GetAddonByName(DresserScan.DresserAddon);
                var dresserId = dresser.IsNull ? (ushort)0 : dresser.Id;
                var agent = AgentMiragePrismPrismSetConvert.Instance();
                Plugin.Log.Information($"[Outfit] opening the Outfit Glamour window for {name} with {p.ItemId} at {p.Type}[{p.Slot}] (dresser addon {dresserId})");
                if (agent == null || !agent->Open(p.ItemId, p.Type, p.Slot, 0, dresserId, true))
                {
                    Abort($"the game wouldn't open the Outfit Glamour window for {name}");
                    return;
                }

                job.Phase = Phase.WaitingForYou;
                job.OpenedAt = DateTime.UtcNow;
                job.WindowGoneSince = null;
                nextActionAt = DateTime.UtcNow.AddMilliseconds(500);
                return;
            }

            case Phase.WaitingForYou:
            {
                Status = $"{name} ({progress}): check the pieces, then click \"Store as Glamour\" and \"Yes\" in the game window.";

                // Prisms spent = the game stored it.
                if (PrismsOwned() < job.PrismsBefore)
                {
                    Plugin.Log.Information($"[Outfit] stored {name}: prisms {job.PrismsBefore} -> {PrismsOwned()}");
                    jobs.Dequeue();
                    OutfitsDone++;
                    // Give the game a moment to settle (and close/refresh its window) before the next outfit.
                    nextActionAt = DateTime.UtcNow.AddMilliseconds(Math.Max(delayMs, 1200));
                    if (jobs.Count == 0) Done();
                    return;
                }

                // You closed the window without storing: stop, don't pull out the next outfit.
                var open = AddonVisible(SetConvertAddon) || AddonVisible(SetConvertConfirmAddon);
                if (open)
                {
                    job.WindowGoneSince = null;
                    return;
                }
                job.WindowGoneSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - job.WindowGoneSince > ClosedGrace && DateTime.UtcNow - job.OpenedAt > ClosedGrace)
                    Abort($"the Outfit Glamour window for {name} was closed without storing (its pieces are in your bags)");
                return;
            }
        }
    }

    private void Done()
    {
        Status = $"Done: made {OutfitsDone} outfit(s)" + (Problems.Count > 0 ? $", {Problems.Count} note(s)." : ".");
        Plugin.Chat.Print($"[DresserTidy] {Status}");
        Finished?.Invoke();
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static bool AddonVisible(string name)
    {
        var a = Plugin.GameGui.GetAddonByName(name);
        return !a.IsNull && a.IsVisible;
    }

    /// <summary>Any piece of this outfit in your bags or Armoury Chest, to open the window with.</summary>
    private static (uint ItemId, InventoryType Type, int Slot)? FirstPieceInInventory(OutfitCandidate outfit)
    {
        var im = InventoryManager.Instance();
        var wanted = outfit.AllPieceIds;
        foreach (var t in RestoreStep.Bags.Concat(RestoreStep.Armoury))
        {
            var c = im->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var it = c->GetInventorySlot(i);
                if (it != null && wanted.Contains(it->ItemId))
                    return (it->ItemId, t, i);
            }
        }
        return null;
    }
}
