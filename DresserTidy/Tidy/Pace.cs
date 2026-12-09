using System;

namespace DresserTidy.Tidy;

/// <summary>
/// Human-ish pacing between actions sent to the game. A fixed delay produces a perfectly regular
/// rhythm, which looks mechanical; this varies every pause and adds the occasional longer break,
/// like someone stopping to check what they're doing.
///  * Each pause: the base delay × a random 0.75–1.6, plus up to 120 ms of jitter.
///  * Every 8–20 actions (itself random), an extra 1.5–4.5 s break.
/// </summary>
public static class Pace
{
    private static int untilBreak = Random.Shared.Next(8, 21);

    /// <summary>A varied delay, in milliseconds, for a pause between two small steps (no long breaks).</summary>
    public static int Ms(int baseMs) =>
        (int)(baseMs * (0.75 + (Random.Shared.NextDouble() * 0.85))) + Random.Shared.Next(0, 121);

    /// <summary>The pause after a completed action: varied, and now and then a longer break.</summary>
    public static int AfterAction(int baseMs)
    {
        var ms = Ms(baseMs);
        if (--untilBreak <= 0)
        {
            untilBreak = Random.Shared.Next(8, 21);
            ms += Random.Shared.Next(1500, 4501);
        }
        return ms;
    }

    public static DateTime Next(int baseMs) => DateTime.UtcNow.AddMilliseconds(AfterAction(baseMs));
    public static DateTime Soon(int baseMs) => DateTime.UtcNow.AddMilliseconds(Ms(baseMs));
}
