using System.Text.Json.Serialization;
using Quartermaster.Rules;

namespace Quartermaster.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Difficulty { Hardcore, SemiAuto, FullyAuto }

public static class DifficultyText
{
    public static string Display(Difficulty d) => d switch
    {
        Difficulty.Hardcore => "Hardcore",
        Difficulty.SemiAuto => "Semi-automatic",
        Difficulty.FullyAuto => "Fully automatic",
        _ => d.ToString(),
    };
}

/// <summary>Where the game is in the turn sequence. Repeat is 1-based and is 1 outside blocks; in a nested phase it is the outer block's
/// repeat.</summary>
public sealed record PhasePosition(int Turn, int Repeat, string PhaseId, int PhaseIndex)
{
    /// <summary>The inner block's repeat (B5: a block inside another block), 1-based; 0 outside an inner block. Read by <c>segment()</c>.
    /// Part of record equality. Omitted when 0, so older saves keep their bytes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Inner { get; init; }
}

/// <summary>A phase passed over by Next Phase because its condition was false, at the position it would have had.</summary>
public sealed record SkippedPhase(string PhaseId, string Name, int Turn, int Repeat);

public sealed record PendingUnit(string? PieceId, string Label, double? Moved, bool Applied)
{
    /// <summary>The unit's roll group (B4, a <see cref="FormulaDef.GroupRoll"/> formula): "{sideId}/{k}" (<see cref="RollGroups.Assign"/>),
    /// shared by the run's units in one hex of one side; null = rolls its own. Omitted when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Group { get; init; }

    /// <summary>The unit was resolved because its piece was removed by another run (<see cref="ResolveRun.Gone"/>): counted as removed, not
    /// applied, in the batch summary. Omitted when false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Removed { get; init; }
}

/// <summary>A queued formula run awaiting the player. Trigger is "start" or "move".</summary>
public sealed record PendingRun(string Id, string FormulaId, string FormulaName, string Trigger, IReadOnlyList<PendingUnit> Units, bool NeedsInput)
{
    /// <summary>The side whose player answers this run (a start or end entry's <c>AskSideId</c>, spec #72): only players holding it see
    /// and apply it (solo: anyone), and its commands are stamped with it. Omitted when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AskSideId { get; init; }

    /// <summary>The dice each roll group drew (group → key → dice; B4): the first applied unit of a group fixes a key, the group's other
    /// units reuse it (<see cref="RollGroups.SharedFor"/>). Host only: <see cref="PlayerView"/> drops it. Omitted when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>? GroupRolls { get; init; }

    /// <summary>B7 #53: the sealed group this run belongs to (the id of the group's first run): a sealed start entry queues one ask run per
    /// side, all with the same seal. Omitted when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seal { get; init; }

    /// <summary>B23 (B22 review M2): the asker's sides of a sealed question (<c>PhaseController.AskSealed</c>), sorted; null for any other run
    /// and for a question asked by the host with no player view (solo) or saved before B23.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AskedBy { get; init; }

    /// <summary>B7 #53: the side's sealed answer (Input variable → exact typed text, <see cref="SealAnswer"/>), applied when every run of the
    /// group has one. Hidden as the run is: only in the full state and the asked side's view (every view once the game is over). Omitted when
    /// null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? SealedAnswer { get; init; }

    /// <summary>B18 #111: a schedule run's formulas still to run, in order (formula ids; pack data, public): when the run is finished its
    /// applied units are run through the first of them, carrying the rest. Omitted when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Then { get; init; }

    /// <summary>B18 review I1: the schedule row a chained run (<see cref="Then"/>) belongs to, so a phase end can name the row whose later
    /// formulas did not run. Omitted when null (single-formula runs keep their bytes).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RowId { get; init; }
}

/// <summary>
/// Where the phase's start entries stopped (spec #32): at position <paramref name="At"/>, entry <paramref name="Next"/> (0-based) is the next
/// to run once nothing started there is waiting. A <paramref name="Next"/> past the entries counts as done.
/// </summary>
public sealed record StartCursor(PhasePosition At, int Next)
{
    /// <summary>B20 #103: the formula id of the entry at <see cref="Next"/> when the cursor was set, so a pack whose entry list changed
    /// resumes at that entry (<see cref="StartCursors.NextIndex"/>). Null in older saves (resume by index). Omitted when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextFormulaId { get; init; }

    /// <summary>B20 review: which entry with <see cref="NextFormulaId"/> it was, counted from 0 in list order (a formula may be listed more
    /// than once). Omitted when 0, the first (most saves).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int NextOccurrence { get; init; }
}

/// <summary>B20 #103: where a phase's start entries resume.</summary>
public static class StartCursors
{
    /// <summary>The cursor for the entries of <paramref name="entries"/> waiting at <paramref name="next"/> (with its formula id and which
    /// entry with that id it is).</summary>
    public static StartCursor At(PhasePosition at, IReadOnlyList<StartEntry?> entries, int next)
    {
        if (next < 0 || next >= entries.Count || entries[next] is not { FormulaId: { Length: > 0 } id }) return new(at, next);
        var occurrence = 0;
        for (var i = 0; i < next; i++) if (entries[i]?.FormulaId == id) occurrence++;
        return new(at, next) { NextFormulaId = id, NextOccurrence = occurrence };
    }

    /// <summary>
    /// The index of the next start entry of <paramref name="phase"/>:
    /// <list type="bullet">
    /// <item>no formula id (an old save): <see cref="StartCursor.Next"/>;</item>
    /// <item>else the entry that is the same occurrence of that formula (<see cref="StartCursor.NextOccurrence"/>), wherever entries were
    /// inserted or removed above it;</item>
    /// <item>fewer entries with that formula now: the one nearest to the index, the later one on a tie (an entry already run is never run
    /// again);</item>
    /// <item>no entry with that formula left (it was removed): the index. Entries were added or removed above it too, so this may skip an
    /// entry or run one again; the pack changed under a waiting phase, and the index is the best guess left.</item>
    /// </list>
    /// </summary>
    public static int NextIndex(PhaseDef phase, StartCursor cursor)
    {
        var list = phase?.OnStart ?? new List<StartEntry>();
        if (cursor.NextFormulaId is not { } id) return cursor.Next;
        var found = new List<int>();
        for (var i = 0; i < list.Count; i++) if (list[i]?.FormulaId == id) found.Add(i);
        if (found.Count == 0) return cursor.Next;
        if (cursor.NextOccurrence >= 0 && cursor.NextOccurrence < found.Count) return found[cursor.NextOccurrence];
        var best = found[0];
        foreach (var i in found) if (Math.Abs(i - cursor.Next) <= Math.Abs(best - cursor.Next)) best = i;
        return best;
    }
}
