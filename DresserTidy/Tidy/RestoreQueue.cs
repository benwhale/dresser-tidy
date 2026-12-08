using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;

namespace DresserTidy.Tidy;

/// <summary>
/// Restores ticked dresser items one at a time (see <see cref="RestoreStep"/> for how each one is
/// paced and confirmed). Outfit glamours are left alone.
/// </summary>
public sealed class RestoreQueue
{
    private readonly Queue<RestoreStep> steps = new();
    private DateTime nextActionAt = DateTime.MinValue;
    private int delayMs = 800;

    public bool IsRunning => steps.Count > 0;
    public int Done { get; private set; }
    public List<string> Failed { get; } = new();

    /// <summary>Items that were skipped, with the reason, so the window can keep them ticked and say why.</summary>
    public List<(DresserItem Item, string Reason)> Skipped { get; } = new();
    public string Status { get; private set; } = "";

    public event System.Action? Finished;

    public void Start(IEnumerable<DresserItem> items, int restoreDelayMs)
    {
        steps.Clear();
        Done = 0;
        Failed.Clear();
        Skipped.Clear();
        delayMs = Math.Clamp(restoreDelayMs, 300, 3000);
        foreach (var i in items)
            if (!i.IsOutfit) steps.Enqueue(new RestoreStep(i));
        nextActionAt = DateTime.UtcNow;
        Status = steps.Count > 0 ? "Restoring..." : "Nothing to restore.";
    }

    public void Abort(string reason)
    {
        if (steps.Count == 0) return;
        steps.Clear();
        Status = $"Stopped: {reason}. Restored {Done}.";
        Plugin.Chat.PrintError($"[DresserTidy] Stopped: {reason}.");
        Finished?.Invoke();
    }

    public void OnUpdate(IFramework framework)
    {
        if (steps.Count == 0 || DateTime.UtcNow < nextActionAt) return;
        if (!DresserScan.DresserOpen) { Abort("the glamour dresser was closed"); return; }

        var step = steps.Peek();
        Status = $"Restoring {step.Item.Name} ({Done + Failed.Count + 1} of {Done + Failed.Count + steps.Count})";
        switch (step.Tick())
        {
            case StepResult.Pending:
                nextActionAt = step.WaitUntil;
                return;
            case StepResult.Done:
                Done++;
                break;
            case StepResult.Failed:
                Failed.Add($"{step.Item.Name}: {step.FailReason}");
                Skipped.Add((step.Item, step.FailReason!));
                break;
        }

        steps.Dequeue();
        nextActionAt = DateTime.UtcNow.AddMilliseconds(delayMs);
        if (steps.Count > 0) return;
        Status = Failed.Count == 0 ? $"Done: restored {Done}." : $"Done: restored {Done}, skipped {Failed.Count}.";
        Plugin.Chat.Print($"[DresserTidy] {Status}");
        Finished?.Invoke();
    }

    /// <summary>Free slots in your four inventory bags.</summary>
    public static int FreeBagSlots() => RestoreStep.FreeBagSlots();
}
