using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>Where Next Phase (or Start) goes: the position, the phases passed over on the way, and a notice for the phase strip.</summary>
public sealed record PhaseStep(PhasePosition To, IReadOnlyList<SkippedPhase> Skipped, string? Notice);

/// <summary>
/// Phase conditions: a phase whose condition is false is skipped when the game advances. Conditions are evaluated only here, before the
/// controller issues an <see cref="AdvancePhase"/>; replaying that command never re-evaluates them.
/// </summary>
public static class PhaseConditions
{
    public const string GuardNotice = "Every phase was skipped; check the phase conditions";

    /// <summary>
    /// True when the phase runs at <paramref name="at"/>: an empty condition, a true one, or one that fails to parse or evaluate
    /// (fail-open, with <paramref name="error"/> set).
    /// </summary>
    /// <param name="model">Gives grid locations to a hex aggregate inside a whole-game aggregate's filter; without it those are errors.</param>
    public static bool Runs(RulesPack pack, GameState s, PhaseDef phase, PhasePosition at, out string? error, ModuleModel? model = null)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(phase.Condition)) return true;
        try { return Evaluate(pack, s, phase.Condition, at, model).IsTruthy; }
        catch (Exception ex) when (ex is EvalError or ParseError)
        {
            error = ex.Message;
            return true;
        }
    }

    /// <summary>
    /// Evaluates <paramref name="expr"/> in the phase-condition context at <paramref name="at"/> (globals, tables, turn(), stage(), segment(),
    /// phaseside(), whole-game aggregates). Throws <see cref="EvalError"/> or <see cref="ParseError"/>; callers decide fail-open or closed.
    /// </summary>
    internal static Value Evaluate(RulesPack pack, GameState s, string expr, PhasePosition at, ModuleModel? model) =>
        Evaluator.Evaluate(Parser.Parse(expr), new PhaseContext(pack, s, at, model));

    /// <summary>The first position of the game, skipping phases whose condition is false. Null when the pack has no phases.</summary>
    public static PhaseStep? First(RulesPack pack, GameState s, ModuleModel? model = null) =>
        Sequencer.First(pack) is { } first ? Walk(pack, s, first, first, model) : null;

    /// <summary>The position after <paramref name="cur"/>, skipping phases whose condition is false. Null when the pack has no phases.</summary>
    public static PhaseStep? Next(RulesPack pack, GameState s, PhasePosition cur, ModuleModel? model = null) =>
        Next(pack, s, cur, model, false);

    /// <summary>
    /// As <see cref="Next(RulesPack, GameState, PhasePosition, ModuleModel?)"/>, with the player's choice at a block that repeats until a
    /// player stops (<see cref="Sequencer.Next(RulesPack, PhasePosition, bool)"/>). The choice applies to the first step only; skipped
    /// phases after it are walked as Continue.
    /// </summary>
    public static PhaseStep? Next(RulesPack pack, GameState s, PhasePosition cur, ModuleModel? model, bool repeat) =>
        Sequencer.Next(pack, cur, repeat) is { } next ? Walk(pack, s, next, cur, model) : null;

    /// <summary>
    /// Tests candidates from <paramref name="candidate"/> onward. Stops after one full turn of candidates (on reaching the phase and repeat of
    /// <paramref name="origin"/> one turn later, or after every repeat of every phase plus one): then the first candidate is used, with the guard notice.
    /// </summary>
    private static PhaseStep Walk(RulesPack pack, GameState s, PhasePosition candidate, PhasePosition origin, ModuleModel? model)
    {
        var start = candidate;
        var skipped = new List<SkippedPhase>();
        var limit = TurnLength(pack) + 1;
        for (var i = 0; i < limit; i++)
        {
            var phase = pack.Phases[candidate.PhaseIndex];
            if (Runs(pack, s, phase, candidate, out var error, model))
                return new PhaseStep(candidate, skipped, error == null ? null : $"Condition of {phase.Name} failed: {error}; phase not skipped");
            skipped.Add(new SkippedPhase(phase.Id, phase.Name, candidate.Turn, candidate.Repeat));
            if (candidate.PhaseId == origin.PhaseId && candidate.Repeat == origin.Repeat && candidate.Turn > origin.Turn) break;
            candidate = Sequencer.Next(pack, candidate)!;
        }
        return new PhaseStep(start, Array.Empty<SkippedPhase>(), GuardNotice);
    }

    /// <summary>The phase of a position: by id, else by index; null when neither exists.</summary>
    internal static PhaseDef? PhaseAt(RulesPack pack, PhasePosition at) =>
        pack.Phases.FirstOrDefault(p => p.Id == at.PhaseId) ?? (at.PhaseIndex >= 0 && at.PhaseIndex < pack.Phases.Count ? pack.Phases[at.PhaseIndex] : null);

    /// <summary>How many positions one turn has (played as Continue): each phase times the counts of the blocks around it, a block that
    /// repeats until a player stops counting 1.</summary>
    internal static int TurnLength(RulesPack pack)
    {
        var times = Enumerable.Repeat(1, pack.Phases.Count).ToArray();
        foreach (var b in Sequencer.ValidBlocks(pack))
        {
            var f = pack.Phases.FindIndex(p => p.Id == b.FirstPhaseId);
            var l = pack.Phases.FindIndex(p => p.Id == b.LastPhaseId);
            for (var i = f; i <= l; i++) times[i] *= Math.Max(b.Count, 1);
        }
        return times.Sum();
    }

    /// <summary>Reads global properties (Default when unset) and the candidate's turn, stage, segment and side. No pieces, no dice.
    /// <see cref="HolderOwners"/> derives its owner context from it.</summary>
    internal class PhaseContext(RulesPack pack, GameState s, PhasePosition at, ModuleModel? model) : IEvalContext
    {
        private AggregateFilters? _filters;
        /// <summary>Carries the candidate position, so a computed global read here sees its turn, stage and phase side.</summary>
        private AggregateFilters Filters => _filters ??= new(s, pack, model) { At = at };

        public virtual Value GetVariable(string name)
        {
            var def = pack.PropertyByName(name) ?? throw new EvalError($"Unknown property '{name}'");
            if (def.Scope == PropertyScope.Pieces) throw new EvalError($"{name} is not a global property");
            if (def.KeyedBy != null && KeyedFacts.IsKeyed(def)) throw KeyedValues.BareRead(def);   // never the Default of an unkeyed read
            return Value.Of(PropertyValues.GetOrDefault(s, pack, model, LedgerKey.Holder(HolderDef.GlobalId), def, PropertyFacts.IsComputed(def) ? Filters : null));
        }

        public Value Lookup(string tableName, Value row, Value? col) => PieceFilter.LookupTable(pack, tableName, row, col);
        public Value LookupRange(string table, Value row, Value value) => PieceFilter.LookupRangeTable(pack, table, row, value);
        public IReadOnlyList<int> RollDice(int n, int sides) => throw new EvalError("dice() is not available in a phase condition");
        public bool Has(string property) => throw new EvalError("has() is not available in a phase condition");
        public Value PieceName() => throw new EvalError("name() is not available in a phase condition");
        public Value Marker(string key) => throw new EvalError("marker() is not available in a phase condition");
        public double Turn() => at.Turn;
        public double Stage() => at.Repeat;
        public double Segment() => at.Inner;
        public Value PhaseSide() => PieceFilter.PhaseSideValue(pack, PhaseAt(pack, at));
        public Value PhaseAlliance() => PieceFilter.PhaseAllianceValue(pack, PhaseAt(pack, at));
        /// <summary>Whole-game aggregates only: there is no piece, so the hex ones are not available (inside a filter they are, given the model).</summary>
        public virtual Value Aggregate(string fn, string? property, string? filter) =>
            PieceAggregates.Evaluate(fn, property, filter, null, Filters);
        /// <summary>B6: a holder property's keyed value (the Global holder's, or the named holder's); there is no piece, so a Pieces property
        /// is "keyed() needs a unit".</summary>
        public double Keyed(string property, Value key, string? holder) => KeyedValues.Read(s, pack, model, null, property, key, holder, null);
        public double Keyed2(string property, Value key1, Value key2, string? holder) => KeyedValues.Read(s, pack, model, null, property, key1, holder, null, key2);
    }
}
