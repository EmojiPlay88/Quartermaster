using System.Runtime.CompilerServices;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;

namespace Quartermaster.Core;

/// <summary>
/// Counts applied formula runs for <c>runs()</c> (spec #71) from the log's run stamps (<see cref="LogEntry.AppliedRun"/>, one line per
/// applied run, with its turn and <see cref="LogEntry.Stage"/>). An index is cached per <see cref="GameState.Log"/> list: it is extended
/// with lines appended since the last count, and rebuilt when the list shrinks or its last known line was replaced (undo, step back, load).
/// So a ForEach pass does not rescan the log per unit.
/// </summary>
internal static class RunIndex
{
    /// <summary>Test hook: log lines read into an index on this thread.</summary>
    [ThreadStatic] internal static int ScannedForTest;

    private const string HiddenText = "runs() cannot be counted in this view";

    /// <summary>One applied run: its turn, stage, phase (B21 #96: id, else the logged name of an older stamp), segment and run key.</summary>
    private readonly record struct Stamp(int? Turn, int? Stage, string? PhaseId, string? PhaseName, int? Segment, string? Key);

    private sealed class Index
    {
        public int Count;
        public LogEntry? Last;
        /// <summary>(formula id, piece id or "" for no unit) → each applied run, in log order.</summary>
        public readonly Dictionary<(string Formula, string Piece), List<Stamp>> Runs = new();
        /// <summary>B21 #96: formula id → its applied runs that carry a run key, in log order.</summary>
        public readonly Dictionary<string, List<Stamp>> Keyed = new(StringComparer.Ordinal);
    }

    private static readonly ConditionalWeakTable<List<LogEntry>, Index> Cache = new();

    /// <summary>
    /// The applied runs of <paramref name="formulaId"/> on <paramref name="pieceId"/> (null: runs made without a unit) in
    /// <paramref name="period"/> ("stage": same turn and <see cref="PhasePosition.Repeat"/>; "turn": same turn; "game": all).
    /// Throws <see cref="EvalError"/> for an unknown formula, and, in a player view, for no piece or a piece the viewer does not hold
    /// (<see cref="EvalError.HiddenData"/>: the count may include runs the view cannot see). <paramref name="sides"/> is the caller's
    /// side map, compiled on first use.
    /// </summary>
    public static double Count(GameState s, RulesPack pack, string formulaId, string? pieceId, string period,
        Lazy<Func<PieceInstance, string?>>? sides = null)
    {
        PieceFilter.RefuseInStartingValue("runs");
        if (pack.ById<FormulaDef>(formulaId) is null) throw new EvalError($"runs() names formula \"{formulaId}\", which does not exist");
        if (Ownership.InUnitFilter) throw new EvalError("runs() is not available in a side's unit filter");
        if (s.IsPlayerView)
        {
            if (pieceId == null || !s.Pieces.TryGetValue(pieceId, out var piece)) throw new EvalError(HiddenText) { HiddenData = true };
            var side = (sides ?? PieceFilter.SideMap(s, pack)).Value(piece);
            if (side == null || s.ViewSides?.Contains(side) != true) throw new EvalError(HiddenText) { HiddenData = true };
        }

        var log = s.Log ?? new List<LogEntry>();
        var index = Cache.GetValue(log, _ => new Index());
        lock (index)
        {
            Update(index, log);
            if (!index.Runs.TryGetValue((formulaId, pieceId ?? ""), out var runs)) return CheckPeriod(pack, period, 0);
            return InPeriod(s, pack, runs, period);
        }
    }

    /// <summary>
    /// B21 #96: the applied runs of <paramref name="formulaId"/> by any counter (or none) in <paramref name="period"/> whose run key equals
    /// <paramref name="key"/> (trimmed, ignoring case). The formula must have a run key. A player view never counts them: they include other
    /// counters' runs (<see cref="EvalError.HiddenData"/>).
    /// </summary>
    public static double CountBy(GameState s, RulesPack pack, string formulaId, string period, string key)
    {
        PieceFilter.RefuseInStartingValue("runs");
        var f = pack.ById<FormulaDef>(formulaId) ?? throw new EvalError($"runs() names formula \"{formulaId}\", which does not exist");
        if (string.IsNullOrWhiteSpace(f.RunKey)) throw new EvalError($"runs() counts formula \"{formulaId}\" per key, but it has no run key");
        if (Ownership.InUnitFilter) throw new EvalError("runs() is not available in a side's unit filter");
        if (s.IsPlayerView) throw new EvalError(HiddenText) { HiddenData = true };
        var want = (key ?? "").Trim();
        var log = s.Log ?? new List<LogEntry>();
        var index = Cache.GetValue(log, _ => new Index());
        lock (index)
        {
            Update(index, log);
            if (!index.Keyed.TryGetValue(formulaId, out var runs)) return CheckPeriod(pack, period, 0);
            return InPeriod(s, pack, runs.Where(r => string.Equals(r.Key, want, StringComparison.OrdinalIgnoreCase)).ToList(), period);
        }
    }

    /// <summary>Fails "stages:N" in a pack without its block (even with no runs to count), else returns <paramref name="n"/>.</summary>
    private static double CheckPeriod(RulesPack pack, string period, double n)
    {
        if (RunPeriods.StageWindow(period) != null && RunPeriods.StagesBlock(pack) == null) throw new EvalError(RunPeriods.StagesBlockError);
        return n;
    }

    private static double InPeriod(GameState s, RulesPack pack, List<Stamp> runs, string period)
    {
        var pos = s.Position;
        int? turn = pos?.Turn, stage = pos?.Repeat;
        if (RunPeriods.StageWindow(period) is { } window)
        {
            var block = RunPeriods.StagesBlock(pack) ?? throw new EvalError(RunPeriods.StagesBlockError);
            var now = Ordinal(pack, block, turn, stage, pos?.PhaseId, null);
            return runs.Count(r => Ordinal(pack, block, r.Turn, r.Stage, r.PhaseId, r.PhaseName) is { } o && now is { } n && o <= n && o > n - window);
        }
        return period switch
        {
            "stage" => runs.Count(r => r.Turn == turn && r.Stage == stage),
            "turn" => runs.Count(r => r.Turn == turn),
            "phase" => runs.Count(r => r.Turn == turn && r.Stage == stage && SamePhase(pack, r, pos)),
            _ => runs.Count,
        };
    }

    /// <summary>B21 #96: a run in the phase (and segment) of <paramref name="pos"/>, matched by phase id. A stamp without one (written before
    /// B21, or by a pack that did not read phases then) is matched by its logged phase name when exactly one phase of the pack has that name;
    /// otherwise it counts in every phase of its turn and stage (its segment is not known either).</summary>
    private static bool SamePhase(RulesPack pack, Stamp r, PhasePosition? pos)
    {
        if (pos == null) return r.PhaseId == null && r.PhaseName == null;
        if (r.PhaseId != null) return r.PhaseId == pos.PhaseId && (r.Segment ?? 0) == pos.Inner;
        var index = UniqueByName(pack, r.PhaseName);
        return index < 0 || pack.Phases[index].Id == pos.PhaseId;
    }

    /// <summary>The index of the one phase named <paramref name="name"/>; -1 when none or several have that name.</summary>
    private static int UniqueByName(RulesPack pack, string? name)
    {
        if (name == null || pack.Phases == null) return -1;
        int found = -1;
        for (int i = 0; i < pack.Phases.Count; i++)
            if (pack.Phases[i] != null && pack.Phases[i].Name == name)
            {
                if (found >= 0) return -1;
                found = i;
            }
        return found;
    }

    /// <summary>B21 #96: the stage's number in play order, (turn − 1) × C + slot: the repeat inside the block, 1 before it, C after it.
    /// Null when the turn or the phase is not known.</summary>
    private static long? Ordinal(RulesPack pack, (int First, int Last, int Count) block, int? turn, int? stage, string? phaseId, string? phaseName)
    {
        if (turn == null) return null;
        var index = phaseId != null ? pack.Phases.FindIndex(p => p != null && p.Id == phaseId)
            : UniqueByName(pack, phaseName);   // an older stamp: by its phase name when unique, else by its stage
        int slot;
        if (index >= 0 && index < block.First) slot = 1;
        else if (index > block.Last) slot = block.Count;
        else if (index >= 0) slot = Math.Clamp(stage ?? 1, 1, block.Count);
        else slot = Math.Clamp(stage ?? 1, 1, block.Count);   // an older stamp of an unknown phase: placed by its stage
        return (long)(turn.Value - 1) * block.Count + slot;
    }

    private static void Update(Index index, List<LogEntry> log)
    {
        if (log.Count < index.Count || (index.Count > 0 && !ReferenceEquals(log[index.Count - 1], index.Last)))
        {
            index.Runs.Clear();
            index.Keyed.Clear();
            index.Count = 0;
            index.Last = null;
        }
        for (var i = index.Count; i < log.Count; i++)
        {
            var e = log[i];
            ScannedForTest++;
            if (e == null || string.IsNullOrEmpty(e.AppliedRun)) continue;
            var key = (e.AppliedRun, e.PieceId ?? "");
            if (!index.Runs.TryGetValue(key, out var list)) index.Runs[key] = list = new();
            var stamp = new Stamp(e.Turn, e.Stage, e.RunPhase, e.Phase, e.Segment, e.RunKey);
            list.Add(stamp);
            if (e.RunKey != null)
            {
                if (!index.Keyed.TryGetValue(e.AppliedRun, out var keyed)) index.Keyed[e.AppliedRun] = keyed = new();
                keyed.Add(stamp);
            }
        }
        index.Count = log.Count;
        index.Last = log.Count == 0 ? null : log[^1];
    }
}
