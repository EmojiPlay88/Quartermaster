using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

public sealed class PieceInstance
{
    public string Id { get; set; } = "";
    /// <summary>Type string with prototypes already expanded (VASSAL PieceCloner semantics); never contains "prototype" traits unless one could not be resolved.</summary>
    public string TypeString { get; set; } = "";
    /// <summary>Per-trait state aligned 1:1 to the (prototype-expanded) <see cref="TypeString"/> trait chain.</summary>
    public List<string> TraitStates { get; set; } = new();
    public string? StackId { get; set; }
    public string MapId { get; set; } = "";
    public PointD Pos { get; set; }
    public List<PointD> Trail { get; set; } = new();
    public bool TrailVisible { get; set; }
    public bool Moved { get; set; }
}

public sealed class StackInstance
{
    public string Id { get; set; } = "";
    public string MapId { get; set; } = "";
    public PointD Pos { get; set; }
    /// <summary>Bottom to top.</summary>
    public List<string> PieceIds { get; set; } = new();
    public bool Expanded { get; set; }
}

public sealed class GameState
{
    /// <summary>Insertion order is the deterministic draw order.</summary>
    public OrderedDictionary<string, PieceInstance> Pieces { get; set; } = new();
    public OrderedDictionary<string, StackInstance> Stacks { get; set; } = new();
    public List<string> MapOrder { get; set; } = new();
    public long NextStackSeq { get; set; }
    /// <summary>Ledger key (see LedgerKey) -> property id -> value.</summary>
    public OrderedDictionary<string, OrderedDictionary<string, double>> Ledgers { get; set; } = new();
    /// <summary>
    /// Keyed values (B6): ledger key -> property id -> value key (a hex name, a turn number or a table row key) -> value. Null when empty, so
    /// older saves keep their bytes (a reducer that empties it sets it back to null). <see cref="Ledgers"/> never holds a keyed property's value.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OrderedDictionary<string, OrderedDictionary<string, OrderedDictionary<string, double>>>? Keyed { get; set; }
    public List<LedgerEntry> LedgerHistory { get; set; } = new();
    public List<DiceEntry> DiceHistory { get; set; } = new();
    public List<LogEntry> Log { get; set; } = new();
    public string Notes { get; set; } = "";
    /// <summary>Empty = solo (one implicit player holding every side).</summary>
    public List<PlayerDef> Players { get; set; } = new();
    /// <summary>Identifies this game across saves (GUID "N" format); empty only in bare test states.</summary>
    public string GameId { get; set; } = "";
    public TurnState Turn { get; set; } = new(1, null);
    /// <summary>Null = before turn 1.</summary>
    public PhasePosition? Position { get; set; }
    /// <summary>The position whose end-of-phase entries have run this pass (set by <see cref="EndPhase"/>, cleared by
    /// <see cref="AdvancePhase"/>); null when they have not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PhasePosition? EndedAt { get; set; }
    /// <summary>Where the current phase's start entries stopped for an answer (set by <see cref="SetStartCursor"/>, cleared by
    /// <see cref="AdvancePhase"/>); null when none are left (or in an older save).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StartCursor? StartCursor { get; set; }
    public Difficulty Difficulty { get; set; } = Difficulty.SemiAuto;
    public List<int> Ticked { get; set; } = new();
    /// <summary>Ids of the checklist items ticked by id this phase (items with an id); null when none. Cleared on phase change like <see cref="Ticked"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TickedIds { get; set; }
    public List<int> Acknowledged { get; set; } = new();
    public List<PendingRun> Pending { get; set; } = new();
    /// <summary>Alert ids hidden until the turn number changes.</summary>
    public List<string> HiddenAlerts { get; set; } = new();
    /// <summary>Phases skipped (condition false) since the current turn began; null when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SkippedPhase>? SkippedPhases { get; set; }
    /// <summary>True for a player's filtered view (PlayerView.For); a missing Private value there may be hidden, so filters do not read its Default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsPlayerView { get; set; }
    /// <summary>The sides a player view was made for (PlayerView.For); null in a full state. Their own holders are never stripped, so a
    /// missing value there reads its Default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ViewSides { get; set; }
    /// <summary>B11: only on a player view (PlayerView.For): the held side ids with a counter on a map the view cannot see (a captive on
    /// another side's chart), ordinal; null when none, and always in a full state (so saves never carry it). The aggregate verdict
    /// (<see cref="AggregateVisibility"/>) reads it so a guest decides as the host does; it tells a player only that its own side has a counter
    /// out of its sight.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ViewHeldOnHiddenMaps { get; set; }
    /// <summary>Set when the game has ended (<see cref="EndGame"/>, B5 #73); null while it goes on. Public: a player view keeps it. Omitted
    /// when null, so older saves keep their bytes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GameOverState? GameOver { get; set; }
    /// <summary>B12 #114: a game end waiting for a player's confirm (<see cref="ProposeEnd"/>); null otherwise and once the game is over.
    /// Public: a player view keeps it (it reveals nothing hidden: the game is not over). Omitted when null, so older saves keep their bytes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GameOverState? EndPending { get; set; }
    /// <summary>Ids of the schedule rows a player has acted on (<see cref="MarkScheduled"/>, B5 #62), in the order done; null when none.
    /// Public: a player view keeps it. Omitted when null, so older saves keep their bytes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ScheduleDone { get; set; }

    public IEnumerable<StackInstance> StacksOn(string mapId) =>
        Stacks.Values.Where(s => s.MapId == mapId);

    public GameState DeepClone() =>
        JsonSerializer.Deserialize<GameState>(JsonSerializer.Serialize(this, QuartermasterJson.Options), QuartermasterJson.Options)!;

    /// <summary>
    /// Highest trait-state index <see cref="SetTraitState"/> may pad up to. An index past both this and the piece's current states is ignored,
    /// so a hostile save or turn file cannot grow a piece without bound.
    /// </summary>
    public const int MaxTraitStates = 256;

    /// <summary>B11: how many commands <see cref="Apply"/> has applied to this object (every command, logged or not: SetTraitState,
    /// DropPastTurns...). Never serialized (save bytes unchanged) and 0 on a clone; a memo of a state (the aggregate verdict cache,
    /// <see cref="AggregateVisibility.Cache"/>) compares it to know the state changed in place.</summary>
    [JsonIgnore]
    public long ChangeCount { get; private set; }

    /// <summary>Applies one command. Never throws on unknown or missing (null) ids: such commands are ignored.</summary>
    public void Apply(GameCommand c)
    {
        ChangeCount++;
        switch (c)
        {
            case AddPiece a: DoAdd(a); break;
            case MovePieces m: DoMove(m); break;
            case RemovePiece r:
                if (r.PieceId != null && Pieces.TryGetValue(r.PieceId, out var rp))
                {
                    Log.Add(LogBuilder.Delete(this, r, rp.MapId));
                    DetachFromStack(rp);
                    Pieces.Remove(r.PieceId);
                    Ledgers.Remove(LedgerKey.Piece(r.PieceId));
                    if (Keyed != null && Keyed.Remove(LedgerKey.Piece(r.PieceId)) && Keyed.Count == 0) Keyed = null;
                    PruneEmpty();
                }
                break;
            case SetTraitState t:
                if (t.PieceId != null && Pieces.TryGetValue(t.PieceId, out var tp) && t.StateIndex >= 0
                    && (t.StateIndex < tp.TraitStates.Count || t.StateIndex < MaxTraitStates))
                {
                    while (tp.TraitStates.Count <= t.StateIndex) tp.TraitStates.Add("");
                    tp.TraitStates[t.StateIndex] = t.NewState ?? "";
                }
                break;
            case SetStackExpanded e:
                if (e.StackId != null && Stacks.TryGetValue(e.StackId, out var es)) es.Expanded = e.Expanded;
                break;
            case ClearMoved cm:
                foreach (var p in Pieces.Values)
                    if (p.MapId == cm.MapId) p.Moved = false;
                break;
            case LedgerDelta ld: DoLedgerDelta(ld); break;
            case SeedLedger sl: DoSeed(sl); break;
            case RollDice rd:
                DiceHistory.Add(new DiceEntry(DiceHistory.Count + 1, rd.Purpose ?? "", rd.Count, rd.Sides, (rd.Results ?? Array.Empty<int>()).ToList()) { FormulaId = rd.FormulaId });
                Log.Add(LogBuilder.Dice(this, rd));
                break;
            case SetNotes sn:
                Notes = sn.Text ?? "";
                Log.Add(LogBuilder.Notes(this, sn));
                break;
            case SetTurn st:
                if (st.Turn != Turn.Turn) { HiddenAlerts = new(); SkippedPhases = null; }
                Turn = new TurnState(st.Turn, st.Phase);
                Log.Add(LogBuilder.Turn(this, st));
                break;
            case AdvancePhase ap: DoAdvance(ap); break;
            case EndPhase ep:
                if (ep.At != null) EndedAt = ep.At;
                break;
            case SetPlayers sp:
                Players = Core.Players.Clean(sp.Players);
                Log.Add(LogBuilder.Line(this, LogKind.System, LogBuilder.PlayersText(Players), sp.Who, sp.At));
                break;
            case SetDifficulty sd:
                Difficulty = sd.Difficulty;
                Log.Add(LogBuilder.Line(this, LogKind.System, $"Difficulty changed to {DifficultyText.Display(sd.Difficulty)}", sd.Who, sd.At));
                break;
            case TickChecklist tc:
                if (!string.IsNullOrEmpty(tc.ItemId))
                {
                    // An item with an id is ticked by id, so reordering the pack's items keeps the tick on it.
                    var ids = TickedIds ?? new();
                    if (tc.Ticked) { if (!ids.Contains(tc.ItemId, StringComparer.Ordinal)) ids.Add(tc.ItemId); }
                    else ids.RemoveAll(i => string.Equals(i, tc.ItemId, StringComparison.Ordinal));
                    TickedIds = ids.Count == 0 ? null : ids;
                }
                else
                {
                    Ticked ??= new();
                    if (tc.Ticked) { if (!Ticked.Contains(tc.Index)) Ticked.Add(tc.Index); }
                    else Ticked.RemoveAll(i => i == tc.Index);
                }
                Log.Add(LogBuilder.Line(this, LogKind.Turn, (tc.Ticked ? "Done: " : "Not done: ") + tc.Item, tc.Who, tc.At, sideId: tc.SideId));
                break;
            case AcknowledgeWarning aw:
                Acknowledged ??= new();
                if (!Acknowledged.Contains(aw.Index)) Acknowledged.Add(aw.Index);
                Log.Add(LogBuilder.Line(this, LogKind.Turn, "Acknowledged: " + aw.Message, aw.Who, aw.At, sideId: aw.SideId));
                break;
            case QueueRuns qr:
                Pending ??= new();
                foreach (var r in qr.Runs ?? Array.Empty<PendingRun>())
                    if (r != null && r.Units != null) Pending.Add(r);
                break;
            case ResolveRun rr: DoResolve(rr); break;
            case AddLogLine al:
            {
                var line = LogBuilder.Line(this, al.Kind ?? LogKind.System, al.Text ?? "", al.Who, al.At, al.PieceId, al.SideId, al.FormulaId, al.Error, al.AppliedRun, al.RunKey);
                Log.Add(al.SeenBy == null ? line : line with { SeenBy = al.SeenBy.ToList() });
                break;
            }
            case ResetProperties rsp: DoReset(rsp); break;
            case SetStartCursor sc: StartCursor = sc.Cursor; break;
            case HideAlert ha:
                HiddenAlerts ??= new();
                if (!string.IsNullOrEmpty(ha.AlertId) && !HiddenAlerts.Contains(ha.AlertId))
                {
                    HiddenAlerts.Add(ha.AlertId);
                    Log.Add(LogBuilder.Line(this, LogKind.System, "Alert hidden until next turn: " + (string.IsNullOrWhiteSpace(ha.Name) ? ha.AlertId : ha.Name),
                        ha.Who, ha.At));
                }
                break;
            case SteppedBack sb: Log.Add(LogBuilder.SteppedBack(this, sb)); break;
            case DropPastTurns dp: DoDropPastTurns(dp); break;
            case ToggleTrail tt:
                if (tt.PieceId != null && Pieces.TryGetValue(tt.PieceId, out var trp)) trp.TrailVisible = !trp.TrailVisible;
                break;
            case EndGame eg:
                if (GameOver != null) break;
                LogOpenRuns(eg.Who, eg.At);
                Pending = new();
                StartCursor = null;
                GameOver = new GameOverState(eg.Text ?? "", eg.Winners?.Where(w => w != null).ToList(), eg.VictoryId, Position);
                EndPending = null;
                Log.Add(LogBuilder.Line(this, LogKind.Turn, "Game over: " + GameOver.Text, eg.Who, eg.At));
                break;
            case ProposeEnd pe:
                if (GameOver != null || EndPending != null) break;
                EndPending = new GameOverState(pe.Text ?? "", pe.Winners?.Where(w => w != null).ToList(), pe.VictoryId, Position);
                Log.Add(LogBuilder.Line(this, LogKind.Turn, "Game end pending: " + EndPending.Text, pe.Who, pe.At));
                break;
            case SealAnswer sa:
            {
                var at = (Pending ?? new()).FindIndex(r => r != null && r.Id == sa.RunId);
                if (at < 0) break;
                Pending![at] = Pending[at] with { SealedAnswer = new Dictionary<string, string>(sa.Typed ?? new Dictionary<string, string>(), StringComparer.Ordinal) };
                Log.Add(LogBuilder.Line(this, LogKind.Turn, sa.LogText ?? "", sa.Who, sa.At));
                break;
            }
            case MarkScheduled ms:
                if (string.IsNullOrWhiteSpace(ms.RowId) || ScheduleDone?.Contains(ms.RowId, StringComparer.Ordinal) == true) break;
                (ScheduleDone ??= new()).Add(ms.RowId);
                Log.Add(LogBuilder.Line(this, LogKind.Turn, ms.Text ?? "", ms.Who, ms.At));
                break;
            case MarkScheduledRows mr:
            {
                var added = false;
                foreach (var id in mr.RowIds ?? Array.Empty<string>())
                {
                    if (string.IsNullOrWhiteSpace(id) || ScheduleDone?.Contains(id, StringComparer.Ordinal) == true) continue;
                    (ScheduleDone ??= new()).Add(id);
                    added = true;
                }
                if (added) Log.Add(LogBuilder.Line(this, LogKind.Turn, mr.Text ?? "", mr.Who, mr.At));
                break;
            }
        }
    }

    /// <summary>For every pending run, the <c>skipped: …</c> line of its open units and its batch summary: what leaving the phase with
    /// runs still open logs (Next Phase and the end of the game).</summary>
    void LogOpenRuns(string? who, DateTimeOffset? at)
    {
        foreach (var r in Pending ?? new())
        {
            if (r?.Units == null) continue;
            var open = r.Units.Where(u => u != null && !u.Applied).ToList();
            if (open.Count > 0)
            {
                var labels = string.Join(", ", open.Take(3).Select(u => u.Label));
                if (open.Count > 3) labels += $" +{open.Count - 3} more";
                Log.Add(LogBuilder.Line(this, LogKind.Calc, $"skipped: {r.FormulaName}, {labels}", who, at, formulaId: LogKind.NoWorking));
            }
            BatchSummary(r, r.Units, who, at);
        }
    }

    void BatchSummary(PendingRun r, IReadOnlyList<PendingUnit> units, string? who, DateTimeOffset? at)
    {
        if (units.Count <= 1) return;
        // A unit removed by another run (B4) is counted apart; with none removed the line is unchanged, so old saves replay the same.
        var removed = units.Count(u => u?.Removed == true);
        var applied = units.Count(u => u?.Applied == true && !u.Removed);
        Log.Add(LogBuilder.Line(this, LogKind.Calc, $"{r.FormulaName}: {units.Count} units, {applied} applied" + (removed > 0 ? $", {removed} removed" : ""),
            who, at, formulaId: LogKind.NoWorking));
    }

    void DoAdvance(AdvancePhase a)
    {
        if (a.To == null) return;
        LogOpenRuns(a.Who, a.At);
        var sameTurn = a.To.Turn == Turn.Turn;
        if (!sameTurn) HiddenAlerts = new();
        var skipped = (sameTurn ? SkippedPhases ?? new() : new()).ToList();
        skipped.AddRange((a.Skipped ?? Array.Empty<SkippedPhase>()).Where(k => k != null && k.Turn == a.To.Turn));
        SkippedPhases = skipped.Count == 0 ? null : skipped;
        Position = a.To;
        EndedAt = null;
        StartCursor = null;
        Turn = new TurnState(a.To.Turn, a.ToName);
        Ticked = new(); TickedIds = null; Acknowledged = new(); Pending = new();
        foreach (var k in a.Skipped ?? Array.Empty<SkippedPhase>())
            if (k != null) Log.Add(LogBuilder.LineAt(this, LogKind.Turn, $"Skipped {k.Name} (condition false)", a.Who, a.At, k.Turn, k.Name));
        if (!string.IsNullOrEmpty(a.Notice))
            Log.Add(LogBuilder.Line(this, LogKind.System, a.Notice, a.Who, a.At));
        if (!string.IsNullOrEmpty(a.Reason))
            Log.Add(LogBuilder.Line(this, LogKind.System, a.Reason, a.Who, a.At));
        else
            Log.Add(LogBuilder.Line(this, LogKind.Turn,
                a.From == null ? $"Turn {a.To.Turn} · {a.ToName}" : $"Turn {a.To.Turn} · {a.FromName} → {a.ToName}", a.Who, a.At));
    }

    void DoResolve(ResolveRun rr)
    {
        Pending ??= new();
        var idx = Pending.FindIndex(r => r != null && r.Id == rr.RunId);
        if (idx < 0) return;
        var run = Pending[idx];
        var ids = new HashSet<string?>(rr.PieceIds ?? Array.Empty<string?>());
        var units = (run.Units ?? Array.Empty<PendingUnit>()).Where(u => u != null)
            .Select(u => !u.Applied && ids.Contains(u.PieceId) ? u with { Applied = true, Removed = rr.Gone } : u).ToList();
        if (units.All(u => u.Applied))
        {
            Pending.RemoveAt(idx);
            BatchSummary(run, units, rr.Who, rr.At);
        }
        else Pending[idx] = run with { Units = units, GroupRolls = MergeGroupRolls(run.GroupRolls, rr.GroupRolls) };
    }

    /// <summary>The run's group dice with an answer's merged in (new dictionaries; first wins per group and key). Null stays null when the
    /// answer brings none.</summary>
    static IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>? MergeGroupRolls(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>? have,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>? add)
    {
        if (add == null || add.Count == 0) return have;
        var merged = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>(StringComparer.Ordinal);
        foreach (var (g, keys) in have ?? new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<int>>>())
            if (g != null && keys != null) merged[g] = keys;
        foreach (var (g, keys) in add)
        {
            if (g == null || keys == null) continue;
            var into = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal);
            if (merged.TryGetValue(g, out var old)) foreach (var (k, d) in old) into[k] = d;
            foreach (var (k, d) in keys)
                if (k != null && d != null && !into.ContainsKey(k)) into[k] = d.ToArray();
            merged[g] = into;
        }
        return merged;
    }

    void SetLedger(string key, string propertyId, double value)
    {
        if (!Ledgers.TryGetValue(key, out var inner)) Ledgers[key] = inner = new();
        inner[propertyId] = value;
    }

    void SetKeyed(string key, string propertyId, string valueKey, double value)
    {
        Keyed ??= new();
        if (!Keyed.TryGetValue(key, out var props) || props == null) Keyed[key] = props = new();
        if (!props.TryGetValue(propertyId, out var values) || values == null) props[propertyId] = values = new();
        values[valueKey] = value;
    }

    void DoLedgerDelta(LedgerDelta d)
    {
        if (d.Key == null || d.PropertyId == null || !double.IsFinite(d.After)) return;
        if (d.ValueKey != null) SetKeyed(d.Key, d.PropertyId, d.ValueKey, d.After);
        else SetLedger(d.Key, d.PropertyId, d.After);
        LedgerHistory.Add(new LedgerEntry(LedgerHistory.Count + 1, d.Key, d.PropertyId, double.IsFinite(d.Before) ? d.Before : 0,
            d.After, d.Source ?? "manual", d.FormulaId, d.RuleRefId, d.Note, d.Working, Turn.Turn, Turn.Phase) { ValueKey = d.ValueKey, SeenBy = d.SeenBy?.ToList() });
        Log.Add(LogBuilder.Ledger(this, d));
    }

    void DoReset(ResetProperties rp)
    {
        var ids = (rp.PropertyIds ?? Array.Empty<string>()).Where(x => x != null).ToHashSet(StringComparer.Ordinal);
        foreach (var key in Ledgers.Keys.ToList())
        {
            var inner = Ledgers[key];
            if (inner == null) continue;
            var removed = false;
            foreach (var id in ids) removed |= inner.Remove(id);
            if (removed && inner.Count == 0) Ledgers.Remove(key);   // a ledger the reset emptied goes; one that was already empty stays
        }
        RemoveKeyed(ids, _ => true);   // a keyed property that resets loses every key
        foreach (var v in rp.Values ?? Array.Empty<LedgerSeed>())   // B15 #98: reset to a value
            if (v?.Key != null && v.PropertyId != null && ids.Contains(v.PropertyId) && double.IsFinite(v.Value)) SetLedger(v.Key, v.PropertyId, v.Value);
        if (!string.IsNullOrEmpty(rp.Text)) Log.Add(LogBuilder.Line(this, LogKind.System, rp.Text, rp.Who, rp.At));   // B15 #101: no line when nothing was reset
    }

    void DoDropPastTurns(DropPastTurns dp)
    {
        static bool Past(string k, int below) => int.TryParse(k, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var turn)
            && turn < below;
        if (dp.Parts == null)
        {
            var ids = (dp.PropertyIds ?? Array.Empty<string>()).Where(x => x != null).ToHashSet(StringComparer.Ordinal);
            RemoveKeyed(ids, k => Past(k, dp.Turn));
            return;
        }
        // B21 #89: a key of two parts is dropped by its turn part
        var list = dp.PropertyIds ?? Array.Empty<string>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == null) continue;
            int part = i < dp.Parts.Count ? dp.Parts[i] : 0;
            RemoveKeyed(new HashSet<string>(StringComparer.Ordinal) { list[i] }, k =>
            {
                if (part is not (1 or 2)) return Past(k, dp.Turn);   // 0 (or a part no pair has): the whole key   // 0 (or a part no pair has): the whole key
                var bits = k.Split(KeyedValues.PairSeparator);
                return bits.Length == 2 && Past(bits[part - 1], dp.Turn);
            });
        }
    }

    /// <summary>Removes the value keys matching <paramref name="drop"/> of the listed properties from every keyed ledger; whatever is left
    /// empty goes, and <see cref="Keyed"/> becomes null when nothing is left.</summary>
    void RemoveKeyed(HashSet<string> propertyIds, Func<string, bool> drop)
    {
        if (Keyed == null || propertyIds.Count == 0) return;
        foreach (var key in Keyed.Keys.ToList())
        {
            var props = Keyed[key];
            if (props == null) { Keyed.Remove(key); continue; }
            foreach (var id in propertyIds)
            {
                if (!props.TryGetValue(id, out var values)) continue;
                if (values != null)
                    foreach (var vk in values.Keys.Where(drop).ToList()) values.Remove(vk);
                if (values == null || values.Count == 0) props.Remove(id);
            }
            if (props.Count == 0) Keyed.Remove(key);
        }
        if (Keyed.Count == 0) Keyed = null;
    }

    void DoSeed(SeedLedger sl)
    {
        if (sl.Seeds == null) return;
        foreach (var s in sl.Seeds)
        {
            if (s == null || s.Key == null || s.PropertyId == null || !double.IsFinite(s.Value)) continue;
            if (Ledgers.TryGetValue(s.Key, out var inner) && inner.ContainsKey(s.PropertyId)) continue;
            SetLedger(s.Key, s.PropertyId, s.Value);
            LedgerHistory.Add(new LedgerEntry(LedgerHistory.Count + 1, s.Key, s.PropertyId, 0, s.Value, "seed", null, null, null, null, Turn.Turn, Turn.Phase));
        }
    }

    void DoAdd(AddPiece a)
    {
        if (a.PieceId == null || a.TypeString == null || a.MapId == null || Pieces.ContainsKey(a.PieceId)) return;
        var p = new PieceInstance
        {
            Id = a.PieceId, TypeString = a.TypeString, MapId = a.MapId, Pos = a.Pos,
            TraitStates = DecodeState(a.TypeString, a.StateString ?? ""),
        };
        Pieces[a.PieceId] = p;
        Place(new[] { p }, a.MapId, a.Pos, a.StackOnto);
        Log.Add(LogBuilder.Place(this, a));
    }

    /// <summary>Splits a piece state string into per-trait states as the reducer does (one entry with the raw text when the type cannot be read).</summary>
    public static List<string> DecodeState(string typeString, string stateString)
    {
        if (string.IsNullOrEmpty(stateString)) return new();
        try
        {
            var count = PieceTypeParser.Parse(typeString, new DiagnosticLog(), null).Traits.Count;
            return PieceTypeParser.SplitState(stateString, count).ToList();
        }
        catch (Exception)
        {
            return new() { stateString };
        }
    }

    void DoMove(MovePieces m)
    {
        if (m.MapId == null) return;
        var moved = new List<PieceInstance>();
        var seen = new HashSet<PieceInstance>(ReferenceEqualityComparer.Instance);   // a hostile turn file may repeat one id many times
        foreach (var id in m.PieceIds ?? Array.Empty<string>())
            if (id != null && Pieces.TryGetValue(id, out var p) && seen.Add(p)) moved.Add(p);
        if (moved.Count == 0) return;
        foreach (var p in moved) DetachFromStack(p);
        Place(moved, m.MapId, m.Pos, m.StackOnto);
        foreach (var p in moved) { p.Moved = true; p.Trail.Add(p.Pos); }
        PruneEmpty();
        Log.Add(LogBuilder.Move(this, m, moved.Count, moved[0].Id));
    }

    void Place(IReadOnlyList<PieceInstance> ps, string mapId, PointD pos, string? onto)
    {
        StackInstance st;
        if (onto != null && Stacks.TryGetValue(onto, out var existing) && existing.MapId == mapId)
            st = existing;
        else
        {
            st = new StackInstance { Id = "s:" + ps[0].Id + ":" + NextStackSeq++, MapId = mapId, Pos = pos };
            Stacks[st.Id] = st;
        }
        foreach (var p in ps)
        {
            p.StackId = st.Id; p.MapId = mapId; p.Pos = st.Pos;
            st.PieceIds.Add(p.Id);
        }
    }

    void DetachFromStack(PieceInstance p)
    {
        if (p.StackId != null && Stacks.TryGetValue(p.StackId, out var s)) s.PieceIds.Remove(p.Id);
        p.StackId = null;
    }

    void PruneEmpty()
    {
        var empty = Stacks.Where(kv => kv.Value.PieceIds.Count == 0).Select(kv => kv.Key).ToList();
        foreach (var k in empty) Stacks.Remove(k);
    }
}

/// <summary>JSON converter that preserves OrderedDictionary order.</summary>
sealed class OrderedDictionaryConverter<T> : JsonConverter<OrderedDictionary<string, T>>
{
    public override OrderedDictionary<string, T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Expected object.");
        var d = new OrderedDictionary<string, T>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var key = reader.GetString()!;
            reader.Read();
            d[key] = JsonSerializer.Deserialize<T>(ref reader, options)!;
        }
        return d;
    }

    public override void Write(Utf8JsonWriter writer, OrderedDictionary<string, T> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var kv in value)
        {
            writer.WritePropertyName(kv.Key);
            JsonSerializer.Serialize(writer, kv.Value, options);
        }
        writer.WriteEndObject();
    }
}

sealed class OrderedDictionaryConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type t) =>
        t.IsGenericType && t.GetGenericTypeDefinition() == typeof(OrderedDictionary<,>) && t.GetGenericArguments()[0] == typeof(string);

    public override JsonConverter CreateConverter(Type t, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(OrderedDictionaryConverter<>).MakeGenericType(t.GetGenericArguments()[1]))!;
}

public static class QuartermasterJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new OrderedDictionaryConverterFactory() },
    };
}
