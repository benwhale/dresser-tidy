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
        public bool Filled;
        public DateTime FilledAt;
        public DateTime StoreClickedAt = DateTime.MinValue;
        public DateTime YesClickedAt = DateTime.MinValue;
        public DateTime TickedAt = DateTime.MinValue;
        public DateTime UntickedAt = DateTime.MinValue;
        public int Retoggles;
        public bool Rechecked;
        public bool HandedToYou;
        public string? HandOverReason;
    }

    private readonly Queue<Job> jobs = new();
    private DateTime nextActionAt = DateTime.MinValue;
    private int delayMs = 800;
    private bool autoConfirm = true;

    public bool IsRunning => jobs.Count > 0;

    /// <summary>The game's Outfit Glamour window is open and waiting for you to click Store / Yes.</summary>
    public bool WaitingForYou => jobs.Count > 0 && jobs.Peek().Phase == Phase.WaitingForYou;

    /// <summary>The plugin has stopped clicking and needs you to finish this outfit by hand.</summary>
    public bool NeedsYou => WaitingForYou && jobs.Peek().HandedToYou;

    /// <summary>Why it handed over to you (null if you chose to click yourself).</summary>
    public string? HandOverReason => jobs.Count > 0 ? jobs.Peek().HandOverReason : null;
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

    public void Start(IEnumerable<OutfitCandidate> outfits, int moveDelayMs, bool autoConfirmOutfits)
    {
        autoConfirm = autoConfirmOutfits;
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
                var piece = FirstPieceInInventory(job.Outfit, OutfitRules.Take());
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
                job.Filled = false;
                job.StoreClickedAt = DateTime.MinValue;
                job.YesClickedAt = DateTime.MinValue;
                job.TickedAt = DateTime.MinValue;
                job.UntickedAt = DateTime.MinValue;
                job.Retoggles = 0;
                job.Rechecked = false;
                job.HandedToYou = !autoConfirm;
                nextActionAt = DateTime.UtcNow.AddMilliseconds(500);
                return;
            }

            case Phase.WaitingForYou:
            {
                Status = job.HandedToYou
                    ? $"{name} ({progress}): waiting for you to click \"Store as Glamour\" and \"Yes\" in the game window."
                    : $"{name} ({progress}): storing it for you...";

                // The game only pre-selects the piece the window was opened with: select the rest.
                if (!job.Filled && TrySelectPieces(name))
                {
                    job.Filled = true;
                    job.FilledAt = DateTime.UtcNow;
                }

                if (job.Filled && !job.HandedToYou && AutoConfirmStep(job, name))
                    return;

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

    /// <summary>
    /// Clicks through the game's windows for you: Store as Glamour, then in the confirmation tick
    /// "store as outfit glamour" and press Yes. If any step doesn't happen when expected, it hands
    /// over to you (the status says what to click) rather than guessing.
    /// Returns true if it did something this tick.
    /// </summary>
    private bool AutoConfirmStep(Job job, string name)
    {
        var now = DateTime.UtcNow;
        var confirm = GameClicks.Addon(SetConvertConfirmAddon);

        if (confirm != null)
        {
            if (job.YesClickedAt != DateTime.MinValue) return false; // waiting for the game

            // Halfway through a re-tick: put the tick back on.
            if (job.UntickedAt != DateTime.MinValue)
            {
                if (!GameClicks.SetCheckBox(confirm, GameClicks.StoreAsOutfitCheckBox, true))
                {
                    HandOver(job, name, "couldn't tick \"store as outfit glamour\"");
                    return true;
                }
                Plugin.Log.Information($"[Outfit] re-ticked \"store as outfit glamour\" for {name} (attempt {job.Retoggles})");
                job.UntickedAt = DateTime.MinValue;
                job.TickedAt = now;
                nextActionAt = now.AddMilliseconds(500);
                return true;
            }

            // First time: tick it (state first, then the click event, so the window sees it).
            if (job.TickedAt == DateTime.MinValue)
            {
                if (!GameClicks.SetCheckBox(confirm, GameClicks.StoreAsOutfitCheckBox, true))
                {
                    HandOver(job, name, "couldn't tick \"store as outfit glamour\"");
                    return true;
                }
                Plugin.Log.Information($"[Outfit] ticked \"store as outfit glamour\" for {name}");
                job.TickedAt = now;
                nextActionAt = now.AddMilliseconds(500);
                return true;
            }

            // Yes still greyed out: the window didn't register the tick. Untick and re-tick, like
            // doing it by hand, up to twice.
            if (!GameClicks.IsButtonEnabled(confirm, GameClicks.YesButton))
            {
                if (job.Retoggles >= 2)
                {
                    HandOver(job, name, "the Yes button stayed greyed out (try unticking and re-ticking \"Store as Outfit Glamour\")");
                    return true;
                }
                job.Retoggles++;
                GameClicks.SetCheckBox(confirm, GameClicks.StoreAsOutfitCheckBox, false);
                Plugin.Log.Information($"[Outfit] Yes is greyed out for {name}; unticking to re-tick");
                job.UntickedAt = now;
                nextActionAt = now.AddMilliseconds(300);
                return true;
            }

            if (!GameClicks.ClickButton(confirm, GameClicks.YesButton))
            {
                HandOver(job, name, "the Yes button isn't available");
                return true;
            }
            Plugin.Log.Information($"[Outfit] clicked Yes for {name}");
            job.YesClickedAt = now;
            nextActionAt = now.AddMilliseconds(500);
            return true;
        }

        if (job.YesClickedAt != DateTime.MinValue)
        {
            // Yes was pressed: give the game time to spend the prisms, else hand over.
            if (now - job.YesClickedAt > TimeSpan.FromSeconds(6))
                HandOver(job, name, "the game didn't confirm after Yes");
            return false;
        }

        if (job.StoreClickedAt == DateTime.MinValue)
        {
            // Let the window redraw with the selected pieces first.
            if (now - job.FilledAt < TimeSpan.FromMilliseconds(800)) return true;

            // Last check: never store a piece the outfit rules exclude.
            if (SelectionProblem() is { } problem)
            {
                if (!job.Rechecked)
                {
                    // The game may have re-selected something on redraw: fix it once more, then look again.
                    job.Rechecked = true;
                    TrySelectPieces(name);
                    job.FilledAt = now;
                    return true;
                }
                HandOver(job, name, problem);
                return true;
            }

            var window = GameClicks.Addon(SetConvertAddon);
            if (!GameClicks.ClickButton(window, GameClicks.StoreAsGlamourButton))
            {
                HandOver(job, name, "the Store as Glamour button isn't available");
                return true;
            }
            Plugin.Log.Information($"[Outfit] clicked Store as Glamour for {name}");
            job.StoreClickedAt = now;
            nextActionAt = now.AddMilliseconds(400);
            return true;
        }

        // Store was clicked but no confirmation appeared.
        if (now - job.StoreClickedAt > TimeSpan.FromSeconds(3))
            HandOver(job, name, "the confirmation didn't appear");
        return false;
    }

    private void HandOver(Job job, string name, string why)
    {
        job.HandedToYou = true;
        job.HandOverReason = why;
        Plugin.Log.Information($"[Outfit] handing {name} over to you: {why}");
        Problems.Add($"{name}: {why}, so it's waiting for you to click");
    }

    private void Done()
    {
        Status = $"Done: made {OutfitsDone} outfit(s)" + (Problems.Count > 0 ? $", {Problems.Count} note(s)." : ".");
        Plugin.Chat.Print($"[DresserTidy] {Status}");
        Finished?.Invoke();
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>
    /// Sets up the selection in the open Outfit Glamour window. First deselects anything the game
    /// pre-selected that the outfit rules exclude (a gearset piece, something you're wearing, an
    /// armoire item), then selects every other piece you have. A piece is selected by setting where
    /// it is in your inventory, then the window is told to redraw. Same approach as HaselTweaks'
    /// "Enhanced Glamour Dresser" auto-fill (https://github.com/Haselnussbomber/HaselTweaks),
    /// extended to the Armoury Chest, the outfit rules, and one quality (NQ or HQ), which the
    /// window requires.
    /// Returns true once the window's data was ready.
    /// </summary>
    private static bool TrySelectPieces(string outfitName)
    {
        if (!AddonVisible(SetConvertAddon)) return false;
        var agent = AgentMiragePrismPrismSetConvert.Instance();
        if (agent == null || agent->Data == null || agent->Data->NumItemsInSet == 0) return false;

        var rules = OutfitRules.Take();
        var im = InventoryManager.Instance();
        var data = agent->Data;
        var changed = false;

        // Deselect anything that breaks the rules.
        foreach (ref var item in data->Items)
        {
            if (item.ItemId == 0 || item.InventoryType == InventoryType.Invalid) continue;
            var why = rules.ExcludedAt(item.ItemId, item.InventoryType)
                      ?? (AlreadyInOutfit(data, item.MirageStoreSetItemColumn) ? "the outfit already has it" : null);
            if (why == null) continue;
            Plugin.Log.Information($"[Outfit] deselected {item.ItemId} for {outfitName}: {why}");
            item.InventoryType = InventoryType.Invalid;
            item.Slot = 0;
            changed = true;
        }

        // Quality already chosen by a remaining selected piece, if any.
        bool? quality = null;
        foreach (ref var item in data->Items)
        {
            if (item.ItemId == 0 || item.InventoryType == InventoryType.Invalid) continue;
            var slot = im->GetInventorySlot(item.InventoryType, (int)item.Slot);
            if (slot != null && slot->ItemId != 0)
            {
                quality = slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
                break;
            }
        }

        // Find copies for each unselected piece that the rules allow, skipping pieces an existing
        // outfit already has (you'd be paying a prism for nothing).
        var found = new List<(int Index, InventoryType Type, ushort Slot, bool Hq)>();
        var i = 0;
        foreach (ref var item in data->Items)
        {
            var index = i++;
            if (item.ItemId == 0 || item.InventoryType != InventoryType.Invalid) continue;
            if (rules.Excluded(item.ItemId) != null) continue;
            if (AlreadyInOutfit(data, item.MirageStoreSetItemColumn)) continue;
            var itemId = item.ItemId;
            foreach (var t in RestoreStep.Bags.Concat(RestoreStep.Armoury))
            {
                var c = im->GetInventoryContainer(t);
                if (c == null || !c->IsLoaded) continue;
                for (var s = 0; s < c->Size; s++)
                {
                    var it = c->GetInventorySlot(s);
                    if (it != null && it->ItemId == itemId)
                        found.Add((index, t, (ushort)s, it->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality)));
                }
            }
        }

        // One quality only: keep the one already selected, else whichever covers more pieces.
        var useHq = quality ?? (found.Where(f => f.Hq).Select(f => f.Index).Distinct().Count() >
                                found.Where(f => !f.Hq).Select(f => f.Index).Distinct().Count());

        var selected = 0;
        foreach (var group in found.Where(f => f.Hq == useHq).GroupBy(f => f.Index))
        {
            var pick = group.First();
            data->Items[pick.Index].InventoryType = pick.Type;
            data->Items[pick.Index].Slot = pick.Slot;
            selected++;
            changed = true;
        }

        Plugin.Log.Information($"[Outfit] selected {selected} more piece(s) for {outfitName} ({(useHq ? "HQ" : "NQ")})");
        if (changed)
            agent->UpdateAddon(4); // redraw the window with the new selection
        return true;
    }

    /// <summary>
    /// When adding to an outfit already in the dresser: does it already have this piece? Checked
    /// two ways (the window's own mask for the outfit, and the game's slot check), and either is enough.
    /// </summary>
    private static bool AlreadyInOutfit(AgentMiragePrismPrismSetConvert.AgentData* data, uint column)
    {
        if (!data->StoreInExistingOutfit || column > 31) return false;
        if (data->SelectedSetIndex < data->ItemSetCount && data->SelectedSetIndex < 5 &&
            (data->ItemSets[(int)data->SelectedSetIndex].SlotUnlockMask & (1u << (int)column)) != 0)
            return true;
        return MirageManager.Instance()->IsSetSlotUnlocked(data->PrismBoxIndex, (int)column);
    }

    /// <summary>Why the current selection can't be stored (a piece breaks the outfit rules, or nothing is selected), or null if it's fine.</summary>
    private static string? SelectionProblem()
    {
        var agent = AgentMiragePrismPrismSetConvert.Instance();
        if (agent == null || agent->Data == null) return "the Outfit Glamour window isn't ready";
        var rules = OutfitRules.Take();
        var any = false;
        foreach (ref var item in agent->Data->Items)
        {
            if (item.ItemId == 0 || item.InventoryType == InventoryType.Invalid) continue;
            any = true;
            if (rules.ExcludedAt(item.ItemId, item.InventoryType) is { } why)
                return $"a selected piece can't go in an outfit ({why})";
            if (AlreadyInOutfit(agent->Data, item.MirageStoreSetItemColumn))
                return "a selected piece is already in the outfit";
        }
        return any ? null : "no pieces are selected";
    }

    private static bool AddonVisible(string name)
    {
        var a = Plugin.GameGui.GetAddonByName(name);
        return !a.IsNull && a.IsVisible;
    }

    /// <summary>Any piece of this outfit in your bags or Armoury Chest, to open the window with.</summary>
    private static (uint ItemId, InventoryType Type, int Slot)? FirstPieceInInventory(OutfitCandidate outfit, OutfitRules.Snapshot rules)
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
                if (it != null && wanted.Contains(it->ItemId) && rules.Excluded(it->ItemId) == null)
                    return (it->ItemId, t, i);
            }
        }
        return null;
    }
}
