using Quartermaster.Rules;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>
/// One row of the due list (B5 #62): the schedule row, its label, whether it is due now (else overdue) and the ids of its counters the viewer
/// may act on (in a solo game every counter; possibly none there).
/// </summary>
public sealed record DueRow(ScheduleRow Row, string Label, bool Now, IReadOnlyList<string> PieceIds);

/// <summary>
/// The reinforcement and withdrawal schedule (B5 #62): when a row is reached, which counters it acts on, and the due list. The engine never
/// places or withdraws by itself: a reached row stays listed (due now, then overdue) until a player acts on it (<see cref="MarkScheduled"/>).
/// Everything is read from the state given, so a player's list built from its own view shows only what that player may see and act on.
/// Never throws on bad pack data.
/// </summary>
public static class ScheduleDue
{
    /// <summary>
    /// True when the game at <paramref name="pos"/> is at or past the row: a later turn; or the row's turn and its phase (at its stage when
    /// set); or, in the row's turn, a later phase, except inside the block holding the row's phase, where the stage counts first (a later
    /// repeat is past the row, an earlier one is not). A row whose phase the pack lacks is never reached.
    /// </summary>
    public static bool Reached(RulesPack pack, ScheduleRow row, PhasePosition pos)
    {
        var idx = pack.Phases.FindIndex(p => p.Id == row.PhaseId);
        if (idx < 0) return false;
        if (pos.Turn != row.Turn) return pos.Turn > row.Turn;
        var at = Sequencer.IndexOf(pack, pos);
        var stage = row.Stage ?? 1;
        if (at == idx) return row.Stage == null || pos.Repeat >= row.Stage;
        if (at >= 0 && Sequencer.OuterBlock(pack, idx) is { } block && ReferenceEquals(Sequencer.OuterBlock(pack, at), block))
            return pos.Repeat > stage || (pos.Repeat == stage && at > idx);
        return at > idx;
    }

    /// <summary>True when the row is reached and <paramref name="pos"/> is exactly its turn and phase (and stage when set); a reached row
    /// that is not due now is overdue.</summary>
    public static bool IsNow(RulesPack pack, ScheduleRow row, PhasePosition pos) =>
        Reached(pack, row, pos) && pos.Turn == row.Turn && pos.PhaseId == row.PhaseId && (row.Stage == null || pos.Repeat == row.Stage);

    /// <summary>The row's <see cref="ScheduleRow.Label"/>, else <c>Arrivals, turn {T}</c> / <c>Withdrawals, turn {T}</c> /
    /// <c>Returns, turn {T}</c>.</summary>
    public static string Label(ScheduleRow row) =>
        !string.IsNullOrWhiteSpace(row.Label) ? row.Label.Trim() : row.Action switch
        {
            ScheduleAction.Leave => $"Withdrawals, turn {row.Turn}",
            ScheduleAction.Return => $"Returns, turn {row.Turn}",
            _ => $"Arrivals, turn {row.Turn}",
        };

    /// <summary>The module map a row's <see cref="ScheduleRow.ZoneMapId"/> names: by id, else by name (as a formula's Remove ToMapId); null
    /// when there is no model or no such map.</summary>
    public static MapDef? ZoneMap(ModuleModel? model, string? id) => model == null ? null : ZoneMapIn(model.Maps, id);

    /// <summary>The map <see cref="MapRefs.Find"/> resolves (the one resolver, as the validator uses): trimmed, an exact id first, then an exact name.</summary>
    internal static MapDef? ZoneMapIn(IReadOnlyList<MapDef> maps, string? id) =>
        MapRefs.Find(maps, id);

    /// <summary>
    /// The counters of a row in <paramref name="s"/>: the pieces matching its <see cref="ScheduleRow.Piece"/> filter (none when blank); Arrive
    /// and Return keep those on the zone map (none without one), Leave those not on it (every matching piece without a zone map). In a
    /// player view another side's masked placeholders are never counters.
    /// </summary>
    public static IReadOnlyList<PieceInstance> Counters(RulesPack pack, GameState s, ModuleModel? model, ScheduleRow row)
    {
        if (string.IsNullOrWhiteSpace(row.Piece)) return Array.Empty<PieceInstance>();
        var zone = string.IsNullOrWhiteSpace(row.ZoneMapId) ? null : ZoneMap(model, row.ZoneMapId)?.Id ?? row.ZoneMapId.Trim();
        if (zone == null && row.Action != ScheduleAction.Leave) return Array.Empty<PieceInstance>();
        var match = PieceFilter.Compile(row.Piece, s, pack, model);
        return s.Pieces.Values.Where(p => p != null && !(s.IsPlayerView && PlayerView.IsPlaceholder(p))
            && (zone == null || (p.MapId == zone) == (row.Action != ScheduleAction.Leave)) && match(p)).ToList();
    }

    /// <summary>
    /// The due list at <paramref name="s"/>'s position: reached rows not yet done, in order (turn, stage, phase, pack order); empty when the
    /// game is over or has not started. Each row's <see cref="DueRow.PieceIds"/> are its counters a player holding <paramref name="sides"/>
    /// may act on (<see cref="PieceAccess.CanAct"/> on <paramref name="s"/>); a row with none is left out, except in solo (null sides),
    /// where it is listed without counters.
    /// </summary>
    /// <remarks>B12 #113: the same rows as <see cref="Counters"/> row by row, computed once per state change and viewer sides: the list is
    /// memoised on the state object (its <see cref="GameState.ChangeCount"/>, piece collection, done rows and position), the pack and its
    /// schedule, the model and the sides' ids, so repeated calls on one state return the same list. Each filter text is parsed once per
    /// pack; one side map and one set of aggregate indexes serve every row; an Arrive or Return row visits only the pieces on its zone map.
    /// A direct edit of a piece that bypasses <see cref="GameState.Apply"/> and keeps the piece count is not seen (apply a command).
    /// Edits made in place to a module model or to a view's side lists are not seen either. The list and its rows are shared by every
    /// caller: never cast and change them. Not thread-safe for one state object.</remarks>
    public static IReadOnlyList<DueRow> For(RulesPack pack, GameState s, ModuleModel? model, IReadOnlySet<string>? sides)
    {
        if (s.GameOver != null || s.Position is not { } pos || pack.Schedule is not { Count: > 0 } rows) return Array.Empty<DueRow>();
        var memo = Memos.GetValue(s, _ => new Memo());
        var key = new MemoKey(s.ChangeCount, s.Pieces, s.Pieces?.Count ?? 0, s.ScheduleDone, s.ScheduleDone?.Count ?? 0, pos, pack, rows,
            rows.Count, model, s.IsPlayerView);
        if (!key.Equals(memo.Key))
        {
            memo.Key = key;
            memo.Lists.Clear();
        }
        var sidesKey = sides == null ? "\u0000solo" : string.Join("\n", sides.Where(x => x != null).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal));
        if (memo.Lists.TryGetValue(sidesKey, out var hit)) return hit;
        var list = Compute(pack, s, model, sides, pos, rows);
        memo.Lists[sidesKey] = list;
        return list;
    }

    private sealed record MemoKey(long Changes, object? Pieces, int PieceCount, object? Done, int DoneCount, PhasePosition Pos, RulesPack Pack,
        object Rows, int RowCount, ModuleModel? Model, bool PlayerView);

    private sealed class Memo
    {
        public MemoKey? Key;
        public readonly Dictionary<string, IReadOnlyList<DueRow>> Lists = new(StringComparer.Ordinal);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameState, Memo> Memos = new();

    private static IReadOnlyList<DueRow> Compute(RulesPack pack, GameState s, ModuleModel? model, IReadOnlySet<string>? sides, PhasePosition pos,
        List<ScheduleRow> rows)
    {
        var access = sides == null ? null : new PieceAccess(s, pack, model, sides);
        var done = s.ScheduleDone is { Count: > 0 } d ? new HashSet<string>(d.Where(x => x != null), StringComparer.Ordinal) : null;
        AggregateFilters? filters = null;
        Pool? pool = null;
        var res = new List<(DueRow Due, int Stage, int Phase)>();
        foreach (var row in rows)
        {
            if (row == null || (row.Id != null && done?.Contains(row.Id) == true) || !Reached(pack, row, pos)) continue;
            var ids = new List<string>();
            if (!string.IsNullOrWhiteSpace(row.Piece))
            {
                var zone = string.IsNullOrWhiteSpace(row.ZoneMapId) ? null : ZoneMap(model, row.ZoneMapId)?.Id ?? row.ZoneMapId.Trim();
                var leave = row.Action == ScheduleAction.Leave;
                if (zone != null || leave)
                {
                    pool ??= new Pool(s);
                    var e = PieceFilter.ParseCached(pack, row.Piece);
                    IEnumerable<PieceInstance> found;
                    if (e != null && NameKeyOf(e) is { } key)
                    {
                        // B12: a filter that only compares name() with texts: the pieces of those names, in the state's order. B13 #115: a
                        // name list joined by "and" with a guard: the whole filter evaluated on those pieces only (no other piece can match).
                        found = pool.Named(key.Names).Where(p => leave ? zone == null || p.MapId != zone : p.MapId == zone);
                        if (key.Guard)
                        {
                            filters ??= new AggregateFilters(s, pack, model);
                            found = found.Where(PieceFilter.CompileShared(e, s, pack, filters));
                        }
                    }
                    else
                    {
                        filters ??= new AggregateFilters(s, pack, model);
                        var match = PieceFilter.CompileShared(e, s, pack, filters);
                        IEnumerable<PieceInstance> cand = !leave ? pool.On(zone!) : zone == null ? pool.All : pool.All.Where(p => p.MapId != zone);
                        found = cand.Where(match);
                    }
                    foreach (var p in found)
                        if (access == null || access.CanAct(p.Id)) ids.Add(p.Id);
                }
            }
            if (ids.Count == 0 && sides != null) continue;
            res.Add((new DueRow(row, Label(row), IsNow(pack, row, pos), ids), row.Stage ?? 1, pack.Phases.FindIndex(p => p.Id == row.PhaseId)));
        }
        return res.OrderBy(r => r.Due.Row.Turn).ThenBy(r => r.Stage).ThenBy(r => r.Phase).Select(r => r.Due).ToList();
    }

    /// <summary>The pieces a row may count in one state (not null, not another side's placeholder on a player view), in the state's order
    /// (the order <see cref="Counters"/> gives), grouped by map and by name (as name() compares: ordinal, ignoring case) on first use.</summary>
    private sealed class Pool
    {
        public readonly List<PieceInstance> All;
        private Dictionary<string, List<PieceInstance>>? _byMap;
        private Dictionary<string, List<int>>? _byName;

        public Pool(GameState s) =>
            All = s.Pieces.Values.Where(p => p != null && !(s.IsPlayerView && PlayerView.IsPlaceholder(p))).ToList();

        public IReadOnlyList<PieceInstance> On(string map)
        {
            if (_byMap == null)
            {
                _byMap = new Dictionary<string, List<PieceInstance>>(StringComparer.Ordinal);
                foreach (var p in All)
                {
                    if (p.MapId == null) continue;
                    if (!_byMap.TryGetValue(p.MapId, out var l)) _byMap[p.MapId] = l = new List<PieceInstance>();
                    l.Add(p);
                }
            }
            return _byMap.TryGetValue(map, out var on) ? on : Array.Empty<PieceInstance>();
        }

        public IEnumerable<PieceInstance> Named(IReadOnlyCollection<string> names)
        {
            if (_byName == null)
            {
                _byName = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < All.Count; i++)
                {
                    string n;
                    try { n = PieceInfo.Name(All[i]) ?? ""; }
                    catch (Exception) { continue; }   // as a filter that fails on a piece: no match
                    if (!_byName.TryGetValue(n, out var l)) _byName[n] = l = new List<int>();
                    l.Add(i);
                }
            }
            if (names.Count == 1) return _byName.TryGetValue(names.First(), out var one) ? one.Select(i => All[i]) : Enumerable.Empty<PieceInstance>();
            var at = new SortedSet<int>();
            foreach (var n in names)
                if (_byName.TryGetValue(n, out var l)) at.UnionWith(l);
            return at.Select(i => All[i]);
        }
    }

    /// <summary>The texts a filter compares name() with when it is only <c>name() == "text"</c> (either way round) joined by <c>or</c>
    /// (<c>Guard</c> false: no evaluation needed); or, B13 #115, when it is a chain of <c>and</c> conjuncts at least one of which is such a
    /// name list (<c>Guard</c> true: the texts of every name-list conjunct intersected, the whole filter still evaluated on those pieces).
    /// Null for any other filter. Cached per parsed expression.</summary>
    /// <remarks>Exact because <c>and</c> is true only when every conjunct is truthy and a name list is false for any other name: a piece
    /// outside the texts never matches (false, or an evaluation error, which is no match).</remarks>
    internal static (IReadOnlyCollection<string> Names, bool Guard)? NameKeyOf(Quartermaster.Rules.Expr.Expr e) => NameKeys.GetValue(e, KeyOf).Key;

    private sealed record NameKey((IReadOnlyCollection<string> Names, bool Guard)? Key);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Quartermaster.Rules.Expr.Expr, NameKey> NameKeys = new();

    private static NameKey KeyOf(Quartermaster.Rules.Expr.Expr e)
    {
        if (Names(e) is { } only) return new NameKey((only, false));
        HashSet<string>? names = null;
        foreach (var c in Conjuncts(e))
            if (Names(c) is { } n)
            {
                if (names == null) names = n;
                else names.IntersectWith(n);
            }
        return new NameKey(names == null ? null : (names, true));
    }

    private static IEnumerable<Quartermaster.Rules.Expr.Expr> Conjuncts(Quartermaster.Rules.Expr.Expr e)
    {
        if (e is Quartermaster.Rules.Expr.Binary { Op: "and" } b)
        {
            foreach (var x in Conjuncts(b.Left)) yield return x;
            foreach (var x in Conjuncts(b.Right)) yield return x;
        }
        else yield return e;
    }

    private static HashSet<string>? Names(Quartermaster.Rules.Expr.Expr e)
    {
        switch (e)
        {
            case Quartermaster.Rules.Expr.Binary { Op: "or" } b:
                if (Names(b.Left) is not { } l || Names(b.Right) is not { } r) return null;
                l.UnionWith(r);
                return l;
            case Quartermaster.Rules.Expr.Binary { Op: "==" } b
                when (IsName(b.Left) && b.Right is Quartermaster.Rules.Expr.TextLit) || (IsName(b.Right) && b.Left is Quartermaster.Rules.Expr.TextLit):
                var text = ((b.Left as Quartermaster.Rules.Expr.TextLit) ?? (Quartermaster.Rules.Expr.TextLit)b.Right).Value;
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { text };
            default:
                return null;
        }
    }

    private static bool IsName(Quartermaster.Rules.Expr.Expr e) => e is Quartermaster.Rules.Expr.Call { Function: "name", Args.Count: 0 };
}
