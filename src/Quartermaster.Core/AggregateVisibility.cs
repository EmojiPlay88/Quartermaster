using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>B11: whether a piece aggregate may show a viewer data it cannot see (spec "The rule"). The one verdict for aggregates:
/// AggregateFilters.HiddenInView, FormulaMasking and the runner's SeenBy call it. Works on the full state and on the viewer's own view
/// alike (same answer). Null or every-side held set: false. Hidden = Today &amp;&amp; Data, Today = FormulaVariables.AggregateCallHidden(pack,
/// fn, property, filter, PieceAccess.PiecesMayHide(pack, model, held)); Today false returns false without a pass.</summary>
/// <remarks>
/// Data is true for a static reason (<see cref="FormulaVariables.AggregateCallStaticHidden"/>, no module model; a hex or attached call
/// whose piece the viewer does not see, has no hex or chart, or whose chart belongs to a side not held), for a seen counter of the scope
/// whose filter reads a value the viewer cannot see (matched or not) or whose counted value it cannot see, and for a phantom (one unseen
/// counter per class the pack and module allow, known only by its side) the filter does not rule out by side() alone. The verdict reads
/// only the counters the viewer sees, their visible values, pack and module facts and the view's own
/// <see cref="GameState.ViewHeldOnHiddenMaps"/>: never an unseen counter, so the verdict itself leaks nothing.
/// </remarks>
public static class AggregateVisibility
{
    /// <summary>Data passes run on this thread (tests read it): B19 #88, one per (held set, filter, scope) not already in a cache, shared by
    /// every call with that filter and scope whatever it totals (before B19: one per call).</summary>
    [ThreadStatic] internal static int Passes;

    /// <summary>Test switch (B19 #88 equivalence tests): decide each call with its own pass, as before B19.</summary>
    [ThreadStatic] internal static bool UngroupedForTest;

    /// <summary>B19 #88: per thread, the verdict cache of each state object (weakly held), so the recalcs of a dialog and the runs on an
    /// unchanged state share their passes; the cache drops its state-dependent memos when the state changes (<see cref="Cache"/>).</summary>
    [ThreadStatic] private static System.Runtime.CompilerServices.ConditionalWeakTable<GameState, Cache>? _shared;

    /// <summary>B19 #88: this thread's shared verdict cache for <paramref name="state"/> (a new one when the pack or module changed). Used by
    /// callers that see a state as it changes by commands (a session's dialogs, a runner outside a pass); a caller that edits a state
    /// directly without applying a command makes its own <see cref="Cache"/>.</summary>
    public static Cache Shared(GameState state, RulesPack pack, ModuleModel? model)
    {
        var table = _shared ??= new();
        if (table.TryGetValue(state, out var c) && ReferenceEquals(c.Pack, pack) && ReferenceEquals(c.Model, model)) return c;
        c = new Cache(state, pack, model);
        table.AddOrUpdate(state, c);
        return c;
    }

    /// <param name="held">The viewer's held set (the B8 closure). <b>Null means no player viewer</b>: the full state read by whoever sees
    /// everything (solo, a player holding every side), so nothing is hidden. A caller with a player view or a player must pass that player's
    /// held set (an empty set for a viewer holding nothing), never null for "unknown viewer".</param>
    /// <param name="cache">Optional memo for one state (see <see cref="Cache"/>); a cache made for another state, pack or model is ignored.</param>
    public static bool Hidden(GameState state, RulesPack pack, ModuleModel? model, IReadOnlySet<string>? held,
        string fn, string? property, string? filter, PieceInstance? self, Cache? cache = null)
        => Hidden(state, pack, model, held, fn, property, filter, self, cache, null);

    /// <summary>
    /// B21 #85: <see cref="Hidden(GameState, RulesPack, ModuleModel?, IReadOnlySet{string}?, string, string?, string?, PieceInstance?, Cache?)"/>
    /// with an attachment relation ("Relation = Key"; null: the plain call). Not hidden Today
    /// (<see cref="FormulaVariables.AggregateCallHidden(RulesPack, string, string?, string?, bool, string?)"/>): visible. Otherwise hidden when
    /// the relation is static hidden, there is no <paramref name="self"/> or no module model, the viewer does not see <paramref name="self"/>
    /// or its key value is hidden from it; else the verdict of the whole-game call <see cref="ExprFacts.RelationCall"/> gives for the key. The
    /// key is read only on a counter the viewer sees and only when its value is visible to it, so the verdict leaks nothing.
    /// </summary>
    public static bool Hidden(GameState state, RulesPack pack, ModuleModel? model, IReadOnlySet<string>? held,
        string fn, string? property, string? filter, PieceInstance? self, Cache? cache, string? relation)
    {
        if (held == null) return false;
        if (relation != null)
        {
            try
            {
                if (AllHeld(pack, held) || !FormulaVariables.AggregateCallHidden(pack, fn, property, filter, PieceAccess.PiecesMayHide(pack, model, held), relation))
                    return false;
                if (self == null || model == null || FormulaVariables.RelationKeyHidden(pack, fn, filter, relation, out _, data: true)) return true;
                if (cache == null || !ReferenceEquals(cache.State, state) || !ReferenceEquals(cache.Pack, pack) || !ReferenceEquals(cache.Model, model))
                    cache = new Cache(state, pack, model);
                return cache.RelationVerdict(held, fn, property, filter, self, relation);
            }
            catch (Exception) { return true; }   // fail closed
        }
        try
        {
            if (cache == null || !ReferenceEquals(cache.State, state) || !ReferenceEquals(cache.Pack, pack) || !ReferenceEquals(cache.Model, model))
            {
                // Not hidden Today (or every side held): visible whatever the state, so no cache is built (B11 final review M5).
                if (AllHeld(pack, held) || !FormulaVariables.AggregateCallHidden(pack, fn, property, filter, PieceAccess.PiecesMayHide(pack, model, held)))
                    return false;
                cache = new Cache(state, pack, model);
            }
            return cache.Verdict(held, fn, property, filter, self);
        }
        catch (Exception) { return true; }   // fail closed
    }

    /// <summary>The sides (pack order) whose alliance view (SideFacts.Held(pack, [s])) sees every aggregate call of the formula
    /// (FormulaVariables.AggregateReads) on this full state with this run piece; only sides for which some call is hidden Today; null when
    /// none, when the formula has no aggregate reads, or when every player of the state sees everything.</summary>
    public static IReadOnlyList<string>? SeenBy(GameState full, RulesPack pack, ModuleModel? model, FormulaDef f, PieceInstance? self,
        Cache? cache = null)
    {
        if (f == null || pack == null) return null;
        var reads = FormulaVariables.AggregateReads(f);
        if (reads.Count == 0) return null;
        var players = full.Players ?? new List<PlayerDef>();
        if (players.Count == 0 || players.All(p => p == null || HiddenValues.SeesEverything(full, pack, SideFacts.Held(pack, p.Sides ?? Array.Empty<string>()))))
            return null;
        List<string>? seen = null;
        foreach (var side in pack.Sides ?? new List<SideDef>())
        {
            if (side?.Id == null) continue;
            var held = SideFacts.Held(pack, new[] { side.Id })!;
            if (AllHeld(pack, held)) continue;
            var mayHide = PieceAccess.PiecesMayHide(pack, model, held);
            if (!reads.Any(r => FormulaVariables.AggregateCallHidden(pack, r.Function, r.Property, r.Filter, mayHide, r.Relation))) continue;
            cache ??= new Cache(full, pack, model);
            if (reads.All(r => !Hidden(full, pack, model, held, r.Function, r.Property, r.Filter, self, cache, r.Relation))) (seen ??= new()).Add(side.Id);
        }
        return seen;
    }

    private static bool AllHeld(RulesPack pack, IReadOnlySet<string> held) =>
        (pack.Sides ?? new List<SideDef>()).All(x => x == null || held.Contains(x.Id));

    /// <summary>Thrown by the tracking context at the first read the viewer cannot see: the call is hidden.</summary>
    private sealed class HiddenRead : Exception;

    /// <summary>Per state: compiled filters, side map, phantom results per (filter, side name), verdicts per (held key, fn, property,
    /// filter, scope key); per held set (by reference, then by its sorted ids) PiecesMayHide and Today's verdict of each call text, and per
    /// call text the static reasons, which depend on the pack and module only and so survive state changes. The state-dependent memos are
    /// dropped when the state changed: its <see cref="GameState.ChangeCount"/> (bumped by every applied command, SetTraitState and
    /// DropPastTurns included) moved, or, for direct edits that bypass Apply (tests, builders), one of its piece, ledger or log collections
    /// was replaced or changed count. A direct edit that keeps every count (setting a trait state by hand) is not seen: apply a command,
    /// or make a new cache. A rewound or cloned state is another object, for which a cache is never used. Not thread-safe.</summary>
    public sealed class Cache
    {
        internal GameState State { get; }
        internal RulesPack Pack { get; }
        internal ModuleModel? Model { get; }
        /// <summary>The scope indexes (hex, map) and the side map of this state.</summary>
        private AggregateFilters _filters;
        /// <summary>True when <see cref="_filters"/> is this cache's own (renewed on a state change); false when it is a context's.</summary>
        private readonly bool _ownsFilters;
        private readonly Dictionary<string, Quartermaster.Rules.Expr.Expr?> _parsed = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Filter, string Side), bool> _phantoms = new();
        private readonly Dictionary<(string Held, string Fn, string? Property, string? Filter, string Scope), bool> _verdicts = new();
        /// <summary>B19 #88: the shared pass of each (held key, filter, scope).</summary>
        private readonly Dictionary<(string Held, string? Filter, string Scope), ScopePass> _passes = new();
        private readonly Dictionary<string, Viewer> _viewers = new(StringComparer.Ordinal);

        /// <summary>Viewer entries this cache holds (tests: bounded however many set objects ask).</summary>
        internal int ViewerCount => _viewers.Count;
        private readonly Dictionary<(string Fn, string? Property, string? Filter), bool> _static = new();
        private readonly Dictionary<PropertyDef, bool> _appliesHidden = new(ReferenceEqualityComparer.Instance);
        private (long, object?, int, object?, int, object?, int, int, object?) _fingerprint;
        /// <summary>B23: each counter's side, worked out once per state version (its unit filters are the main cost of a pass); dropped with
        /// the other state memos.</summary>
        private Dictionary<PieceInstance, string?> _sideMemo = new(ReferenceEqualityComparer.Instance);
        private Lazy<Func<PieceInstance, string?>>? _sides;

        /// <summary>B23: the side map of <see cref="_filters"/>, memoised per counter until the state changes.</summary>
        private Lazy<Func<PieceInstance, string?>> Sides => _sides ??= new(() =>
        {
            var inner = _filters.Sides;
            var memo = _sideMemo;
            return p =>
            {
                if (p == null) return null;
                if (memo.TryGetValue(p, out var known)) return known;
                return memo[p] = inner.Value(p);
            };
        }, LazyThreadSafetyMode.None);

        /// <summary>B23: a counter's side (memoised, see <see cref="Sides"/>).</summary>
        private string? SideOf(PieceInstance p) => Sides.Value(p);

        public Cache(GameState state, RulesPack pack, ModuleModel? model) : this(new AggregateFilters(state, pack, model), owns: true) { }

        /// <summary>A cache sharing a context's indexes and side map (<see cref="AggregateFilters.HiddenInView"/>).</summary>
        internal Cache(AggregateFilters filters, bool owns = false)
        {
            _filters = filters;
            _ownsFilters = owns;
            State = filters.State;
            Pack = filters.Pack;
            Model = filters.Model;
            _fingerprint = Fingerprint();
        }

        private (long, object?, int, object?, int, object?, int, int, object?) Fingerprint() =>
            (State.ChangeCount, State.Pieces, State.Pieces?.Count ?? 0, State.Ledgers, State.Ledgers?.Count ?? 0, State.Log, State.Log?.Count ?? 0,
                State.LedgerHistory?.Count ?? 0, State.Keyed);

        /// <summary>Drops every memo that depends on the state when it changed since they were made.</summary>
        private void Refresh()
        {
            var now = Fingerprint();
            if (now.Equals(_fingerprint)) return;
            _fingerprint = now;
            _verdicts.Clear();
            _passes.Clear();
            _phantoms.Clear();
            if (_ownsFilters) _filters = new AggregateFilters(State, Pack, Model);
            _sideMemo = new(ReferenceEqualityComparer.Instance);
            _sides = null;
            foreach (var v in _viewers.Values) v.Reset();
        }

        /// <summary>The verdict of one call: Today (memoised per held set and call), the static reasons (per call), then Data.</summary>
        internal bool Verdict(IReadOnlySet<string> held, string fn, string? property, string? filter, PieceInstance? self)
        {
            var v = ViewerFor(held);
            if (v.AllHeld) return false;
            if (!v.Today.TryGetValue((fn, property, filter), out var today))
                v.Today[(fn, property, filter)] = today = FormulaVariables.AggregateCallHidden(Pack, fn, property, filter, v.PiecesMayHide);
            if (!today) return false;
            if (Model == null || StaticHidden(fn, property, filter)) return true;
            Refresh();
            return Decide(v, fn, property, filter, self);
        }

        /// <summary>B21 #85: the data verdict of a relation call (the caller checked Today and the relation's static reasons): hidden when the
        /// viewer does not see <paramref name="self"/> or its key value is hidden from it (the piece value rule, and the applies-to rule for a
        /// counter of a side not held); else the verdict of the whole-game call for the key read on <paramref name="self"/>. A key that is not
        /// a whole number is visible (the call fails the same way for every viewer, on a value the viewer sees).</summary>
        internal bool RelationVerdict(IReadOnlySet<string> held, string fn, string? property, string? filter, PieceInstance self, string relation)
        {
            var v = ViewerFor(held);
            if (v.AllHeld) return false;
            Refresh();
            if (!v.Seen(self)) return true;
            var (rel, keyDef) = PieceAggregates.RelationProperties(fn, relation, Pack);
            var side = SideOf(self);
            if (HiddenValues.PieceValueHidden(Pack, keyDef, side, v.Holds) || (side != null && !v.Holds(side) && AppliesHidden(keyDef))) return true;
            long key;
            try { key = PieceAggregates.RelationKey(State, Pack, Model, self, keyDef, _filters); }
            catch (EvalError) { return false; }
            var whole = ExprFacts.RelationCall(fn, filter, rel.Name, keyDef.Name, key);
            return Verdict(held, whole.Function, property, whole.Filter, null);
        }

        /// <summary>True when the call is visible to this held set whatever the state: every side held, or not hidden Today (memoised).</summary>
        internal bool VisibleToday(IReadOnlySet<string> held, string fn, string? property, string? filter)
        {
            var v = ViewerFor(held);
            return v.AllHeld || (v.Today.TryGetValue((fn, property, filter), out var today) && !today);
        }

        private bool StaticHidden(string fn, string? property, string? filter)
        {
            if (_static.TryGetValue((fn, property, filter), out var known)) return known;
            return _static[(fn, property, filter)] = FormulaVariables.AggregateCallStaticHidden(Pack, fn, property, filter);
        }

        /// <summary>Memo of <see cref="PropertyFacts.AppliesToReadsHidden"/> (pack only).</summary>
        private bool AppliesHidden(PropertyDef def)
        {
            if (_appliesHidden.TryGetValue(def, out var known)) return known;
            return _appliesHidden[def] = PropertyFacts.AppliesToReadsHidden(Pack, def);
        }

        /// <summary>Data for one call (the caller checked Today, the static reasons and the model).</summary>
        private bool Decide(Viewer v, string fn, string? property, string? filter, PieceInstance? self)
        {
            string scope;
            IEnumerable<PieceInstance> pieces;
            var wholeGame = false;
            if (ExprFacts.IsHexAggregate(fn))
            {
                if (self == null || !v.Seen(self)) return true;
                if (PieceInfo.Location(self, Model!) is not { } here) return true;
                scope = "h\u001f" + self.MapId + "\u001f" + here;
                pieces = _filters.InHex(self.MapId, here);
            }
            else if (ExprFacts.IsAttachedAggregate(fn))
            {
                if (self == null || !v.Seen(self)) return true;
                if (PieceAggregates.FormationDisplay(self, Model!) is not { } display) return true;
                if (v.Access.MapHidden(display.Id) || v.Access.MapHidden(display.Name)) return true;
                scope = "a\u001f" + display.Id;
                pieces = _filters.OnMap(display.Id);
            }
            else
            {
                scope = "";
                pieces = State.Pieces.Values;
                wholeGame = true;
            }
            var key = (v.Key, fn, property, filter, scope);
            if (_verdicts.TryGetValue(key, out var known)) return known;
            if (UngroupedForTest)
            {
                Passes++;
                return _verdicts[key] = Data(v, property, filter, pieces, wholeGame);
            }
            if (!_passes.TryGetValue((v.Key, filter, scope), out var pass))
            {
                Passes++;
                _passes[(v.Key, filter, scope)] = pass = Pass(v, filter, pieces, wholeGame);
            }
            return _verdicts[key] = pass.Hidden(this, v, property == null ? null : Pack.PropertyByName(property));
        }

        /// <summary>B19 #88: one tracked pass of a filter over a scope for a viewer, shared by every call with that filter and scope. It
        /// records whether the filter is hidden whatever is totalled (an unsafe phantom, a hidden read on a seen counter, matched or not, or
        /// any other error: the per-call pass gave true for each of these, or failed closed) and the sides of the matched seen counters. A
        /// call's value is hidden exactly when one of those sides hides it (the piece value rule and the applies-to rule depend on the side
        /// only), so every verdict equals the per-call pass's (<see cref="Data"/>, kept for the equivalence tests).</summary>
        private ScopePass Pass(Viewer v, string? filter, IEnumerable<PieceInstance> pieces, bool wholeGame)
        {
            try
            {
                var e = Parse(filter);
                foreach (var side in v.Phantoms(wholeGame))
                    if (PhantomUnsafe(filter ?? "", e, side)) return ScopePass.HiddenAlways;
                var matched = new ScopePass();
                foreach (var p in pieces)
                {
                    if (p == null || !v.Seen(p)) continue;
                    var side = SideOf(p);
                    if (e != null)
                    {
                        var ctx = new Tracking(new PieceFilter.FilterContext(p, State, Pack, Sides, _filters, heldDefaults: State.IsPlayerView),
                            Pack, side, v.Holds, AppliesHidden);
                        try { if (!Evaluator.Evaluate(e, ctx).IsTruthy) continue; }
                        catch (HiddenRead) { return ScopePass.HiddenAlways; }
                        catch (EvalError ex) when (ex.MissingValue && !ex.HiddenData) { continue; }
                    }
                    matched.Add(side);
                }
                return matched;
            }
            catch (Exception) { return ScopePass.HiddenAlways; }   // fail closed, as the per-call pass's caller does
        }

        /// <summary>B19 #88: what one shared pass found (see <see cref="Pass"/>).</summary>
        private sealed class ScopePass
        {
            public static readonly ScopePass HiddenAlways = new() { _always = true };
            private bool _always;
            private bool _noSide;
            private readonly HashSet<string> _sides = new(StringComparer.Ordinal);

            public void Add(string? side) { if (side == null) _noSide = true; else _sides.Add(side); }

            /// <summary>The verdict of a call totalling <paramref name="def"/> (null: a count, or a property the pack lacks).</summary>
            public bool Hidden(Cache c, Viewer v, PropertyDef? def)
            {
                if (_always) return true;
                if (def == null) return false;
                if (_noSide && HiddenValues.PieceValueHidden(c.Pack, def, null, v.Holds)) return true;
                foreach (var side in _sides)
                    if (HiddenValues.PieceValueHidden(c.Pack, def, side, v.Holds)
                        // a computed value applies only where its applies-to matches (B11 review)
                        || (PropertyFacts.IsComputed(def) && !v.Holds(side) && c.AppliesHidden(def)))
                        return true;
                return false;
            }
        }

        /// <summary>The per-call pass (before B19 #88), kept as the reference of the equivalence tests (<see cref="UngroupedForTest"/>).</summary>
        private bool Data(Viewer v, string? property, string? filter, IEnumerable<PieceInstance> pieces, bool wholeGame)
        {
            var e = Parse(filter);
            // D. Unseen counters, by phantoms: decided from the pack and module only (cheap, cached per filter and side).
            foreach (var side in v.Phantoms(wholeGame))
                if (PhantomUnsafe(filter ?? "", e, side)) return true;
            // C. Seen counters, on the data.
            var def = property == null ? null : Pack.PropertyByName(property);
            foreach (var p in pieces)
            {
                if (p == null || !v.Seen(p)) continue;
                var side = SideOf(p);
                var match = true;
                if (e != null)
                {
                    var ctx = new Tracking(new PieceFilter.FilterContext(p, State, Pack, Sides, _filters, heldDefaults: State.IsPlayerView),
                        Pack, side, v.Holds, AppliesHidden);
                    try { match = Evaluator.Evaluate(e, ctx).IsTruthy; }
                    catch (HiddenRead) { return true; }
                    catch (EvalError ex) when (ex.MissingValue && !ex.HiddenData) { match = false; }
                    // any other error fails closed (the caller catches it)
                }
                if (match && def != null && (HiddenValues.PieceValueHidden(Pack, def, side, v.Holds)
                        // a computed value applies only where its applies-to matches (B11 review)
                        || (PropertyFacts.IsComputed(def) && side != null && !v.Holds(side) && AppliesHidden(def))))
                    return true;
            }
            return false;
        }

        private Quartermaster.Rules.Expr.Expr? Parse(string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return null;
            if (_parsed.TryGetValue(filter, out var e)) return e;
            return _parsed[filter] = Parser.Parse(filter);   // a parse error is a static reason; thrown here it fails closed
        }

        /// <summary>True unless the filter rejects a counter of that side name ("" = no side) using only side() and game facts.</summary>
        private bool PhantomUnsafe(string text, Quartermaster.Rules.Expr.Expr? e, string sideName)
        {
            if (e == null) return true;   // "" matches every counter
            if (_phantoms.TryGetValue((text, sideName), out var known)) return known;
            bool unsafeResult;
            try { unsafeResult = Evaluator.Evaluate(e, new Phantom(State, Pack, _filters, sideName)).IsTruthy; }
            catch (Exception) { unsafeResult = true; }   // an unknown read, or any error
            return _phantoms[(text, sideName)] = unsafeResult;
        }

        /// <summary>The viewer of a held set, found by its sorted ids (a copy made from the ids, so later changes to the caller's set do not
        /// reach it). B19 fix: by contents only, not by the set object, so a shared cache living as long as its state holds one viewer per
        /// held set however many set objects ask (a runner makes new sets per side for every run).</summary>
        private Viewer ViewerFor(IReadOnlySet<string> held)
        {
            var ids = held.Where(x => x != null).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var key = string.Join("\u001f", ids);
            if (!_viewers.TryGetValue(key, out var v)) _viewers[key] = v = new Viewer(this, new HashSet<string>(ids, StringComparer.Ordinal), key);
            return v;
        }

        /// <summary>One held set's view of this state: which counters it sees, and its phantom classes.</summary>
        private sealed class Viewer
        {
            private readonly Cache _c;
            private readonly IReadOnlySet<string> _held;
            private readonly Dictionary<string, bool> _seen = new(StringComparer.Ordinal);
            private List<string>? _hexPhantoms, _gamePhantoms;
            public string Key { get; }
            public Func<string, bool> Holds { get; }
            /// <summary>Map answers from the pack (any state); on the full state also the pieces' visibility.</summary>
            public PieceAccess Access { get; private set; }
            /// <summary>Every side of the pack is held: nothing is hidden.</summary>
            public bool AllHeld { get; }
            /// <summary><see cref="PieceAccess.PiecesMayHide"/> for this held set (pack and module only).</summary>
            public bool PiecesMayHide { get; }
            /// <summary>Today's verdict per call text (pack and module only, so kept across state changes).</summary>
            public Dictionary<(string Fn, string? Property, string? Filter), bool> Today { get; } = new();

            public Viewer(Cache c, IReadOnlySet<string> held, string key)
            {
                _c = c;
                _held = held;
                Key = key;
                Holds = held.Contains;
                Access = new PieceAccess(c.State, c.Pack, c.Model, held, c.SideOf);
                AllHeld = AggregateVisibility.AllHeld(c.Pack, held);
                PiecesMayHide = !AllHeld && PieceAccess.PiecesMayHide(c.Pack, c.Model, held);
            }

            /// <summary>Forgets what depends on the state: seen counters and the held sides with a counter on a hidden map.</summary>
            public void Reset()
            {
                _seen.Clear();
                _gamePhantoms = null;
                Access = new PieceAccess(_c.State, _c.Pack, _c.Model, _held, _c.SideOf);
            }

            /// <summary>In the viewer's view as itself: on a view, present and not a placeholder; on the full state visible
            /// (<see cref="PieceAccess.CanSee"/>) and not masked for the viewer, the test <see cref="PlayerView"/> applies.</summary>
            public bool Seen(PieceInstance p)
            {
                if (_c.State.IsPlayerView) return !PlayerView.IsPlaceholder(p);
                if (_seen.TryGetValue(p.Id, out var known)) return known;
                bool seen;
                try { seen = Access.CanSee(p.Id) && !(Access.NotHeld(Access.SideOf(p)) && PieceAccess.Masking(p).Mask != null); }
                catch (Exception) { seen = false; }
                return _seen[p.Id] = seen;
            }

            /// <summary>The side names of the phantom counters of a scope: the trait class (the module may hide or mask: one per side not
            /// held) and, for the whole game, the map class (a map of a side not held: one per side not held, one of no side, one per held
            /// side with a counter on a map the viewer cannot see).</summary>
            public IReadOnlyList<string> Phantoms(bool wholeGame)
            {
                if (!wholeGame) return _hexPhantoms ??= Build(false);
                return _gamePhantoms ??= Build(true);
            }

            private List<string> Build(bool wholeGame)
            {
                var sides = _c.Pack.Sides ?? new List<SideDef>();
                var names = new List<string>();
                void Add(string? n) { if (!names.Contains(n ?? "")) names.Add(n ?? ""); }
                var unheld = sides.Where(s => s != null && !_held.Contains(s.Id)).ToList();
                var mapClass = wholeGame && PieceAccess.MapsMayHide(_c.Pack, _held);
                if (mapClass || PieceAccess.ModuleMayHide(_c.Model!))
                    foreach (var s in unheld) Add(s.Name);
                if (mapClass)
                {
                    Add("");
                    foreach (var id in HeldOnHiddenMaps())
                        Add(sides.FirstOrDefault(s => s != null && s.Id == id)?.Name);
                }
                return names;
            }

            /// <summary>Held sides with a counter on a map the viewer cannot see: the view's own list, or worked out the same way on the full state.</summary>
            private IEnumerable<string> HeldOnHiddenMaps()
            {
                if (_c.State.IsPlayerView) return _c.State.ViewHeldOnHiddenMaps ?? new List<string>();
                var found = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var p in _c.State.Pieces.Values)
                    if (p != null && Access.MapHidden(p.MapId) && Access.SideOf(p) is { } side && _held.Contains(side)) found.Add(side);
                return found;
            }
        }
    }

    /// <summary>A seen counter's filter context that throws <see cref="HiddenRead"/> at a read the viewer cannot see: a piece property value
    /// <see cref="HiddenValues.PieceValueHidden(RulesPack, PropertyDef?, string?, Func{string, bool})"/> hides (has() counts as a read), or
    /// runs() of a counter of no side or of a side not held (a view refuses those). B11 review: on a counter of a side not held, a read of a
    /// property whose applies-to (recursively) may read hidden data (<see cref="PropertyFacts.AppliesToReadsHidden"/>) is hidden too: an unset
    /// value reads its Default, and a computed one applies, only where that applies-to matches, and the inner context evaluates it untracked.</summary>
    private sealed class Tracking(PieceFilter.FilterContext inner, RulesPack pack, string? side, Func<string, bool> holds,
        Func<PropertyDef, bool> appliesHidden) : IEvalContext
    {
        private void Check(string property)
        {
            if (pack.PropertyByName(property) is not { } def || def.Scope == PropertyScope.Holders) return;
            if (HiddenValues.PieceValueHidden(pack, def, side, holds)) throw new HiddenRead();
            if (side != null && !holds(side) && appliesHidden(def)) throw new HiddenRead();
        }

        public Value GetVariable(string name) { Check(name); return inner.GetVariable(name); }
        public bool Has(string property) { Check(property); return inner.Has(property); }
        public double Runs(string formulaId, string period)
        {
            if (side == null || !holds(side)) throw new HiddenRead();
            return inner.Runs(formulaId, period);
        }
        /// <summary>B21 #96: a keyed runs() counts other counters' runs: a hidden read.</summary>
        public double RunsBy(string formulaId, string period, string key) => throw new HiddenRead();
        public Value Lookup(string tableName, Value row, Value? col) => inner.Lookup(tableName, row, col);
        public Value LookupRange(string table, Value row, Value value) => inner.LookupRange(table, row, value);
        public IReadOnlyList<int> RollDice(int n, int sides) => inner.RollDice(n, sides);
        public Value PieceName() => inner.PieceName();
        public Value Marker(string key) => inner.Marker(key);
        public double Layer(string name) => inner.Layer(name);
        public double Turn() => inner.Turn();
        public double Stage() => inner.Stage();
        public double Segment() => inner.Segment();
        public Value Side() => inner.Side();
        public Value PhaseSide() => inner.PhaseSide();
        public Value Alliance() => inner.Alliance();
        public Value PhaseAlliance() => inner.PhaseAlliance();
        public Value MapName() => inner.MapName();
        public Value HolderValue(string holder, string property) => inner.HolderValue(holder, property);
        public Value Aggregate(string fn, string? property, string? filter) => inner.Aggregate(fn, property, filter);
        public Value AggregateBy(string fn, string? property, string? filter, string relation) => inner.AggregateBy(fn, property, filter, relation);
        public Value Row() => inner.Row();
        public Value Hex() => inner.Hex();
        public double Distance(string a, string b) => inner.Distance(a, b);
        public double Keyed(string property, Value key, string? holder) => inner.Keyed(property, key, holder);
        public double Keyed2(string property, Value key1, Value key2, string? holder) => inner.Keyed2(property, key1, key2, holder);
    }

    /// <summary>An unseen counter known only by its side: side() gives the side's name ("" for none); globals, turn, stage, segment and
    /// phaseside read as in a game-level context; lookup() and lookuprange() read a pack table that no property overrides (Addendum 2: its
    /// cells are printed, the same for every counter; the arguments were already read through this context, so a hidden argument is
    /// unknown first); every other read, and a lookup of a table some property overrides, is unknown (an error, so the phantom counts as
    /// matched).</summary>
    private sealed class Phantom(GameState s, RulesPack pack, AggregateFilters filters, string sideName) : IEvalContext
    {
        private static EvalError Unknown() => new("unknown for a counter this player cannot see");

        public Value GetVariable(string name)
        {
            var def = pack.PropertyByName(name) ?? throw Unknown();
            if (def.Scope != PropertyScope.Holders || (def.KeyedBy != null && KeyedFacts.IsKeyed(def))) throw Unknown();
            return PieceFilter.GlobalValue(s, pack, def, filters);
        }

        public Value Side() => Value.Of(sideName);
        public double Turn() => PieceFilter.TurnAt(s, filters);
        public double Stage() => PieceFilter.StageAt(s, filters);
        public double Segment() => PieceFilter.SegmentAt(s, filters);
        public Value PhaseSide() => PieceFilter.PhaseSideAt(s, pack, filters);
        /// <summary>B20 #77: the phantom's alliance, from the side it is known by (the first side of that name).</summary>
        public Value Alliance() => Value.Of(sideName.Length == 0 ? "" : SideFacts.AllianceText(pack, pack.Sides.FirstOrDefault(x => x != null && x.Name == sideName)));
        public Value PhaseAlliance() => PieceFilter.PhaseAllianceAt(s, pack, filters);
        public Value Lookup(string tableName, Value row, Value? col) => PieceFilter.LookupTable(pack, Printed(tableName), row, col);
        public Value LookupRange(string table, Value row, Value value) => PieceFilter.LookupRangeTable(pack, Printed(table), row, value);

        /// <summary>The table's name when no property overrides any of its cells (a cell of an unseen counter could be its own value); else unknown.</summary>
        private string Printed(string tableName)
        {
            if (pack.TableByName(tableName) is not { } t || Quartermaster.Rules.Tables.CellOverrideFacts.Overriders(pack, t.Id).Count > 0) throw Unknown();
            return tableName;
        }
        public IReadOnlyList<int> RollDice(int n, int sides) => throw Unknown();
        public bool Has(string property) => throw Unknown();
        public Value PieceName() => throw Unknown();
        public Value Marker(string key) => throw Unknown();
        public double Layer(string name) => throw Unknown();
        public Value MapName() => throw Unknown();
        public Value HolderValue(string holder, string property) => throw Unknown();
        public Value Aggregate(string fn, string? property, string? filter) => throw Unknown();
        public Value AggregateBy(string fn, string? property, string? filter, string relation) => throw Unknown();
        public double Runs(string formulaId, string period) => throw Unknown();
        public double RunsBy(string formulaId, string period, string key) => throw Unknown();
        public Value Row() => throw Unknown();
        public Value Hex() => throw Unknown();
        public double Distance(string a, string b) => throw Unknown();
        public double Keyed(string property, Value key, string? holder) => throw Unknown();
        public double Keyed2(string property, Value key1, Value key2, string? holder) => throw Unknown();
        public IReadOnlyList<int> DiceOf(string variable) => throw Unknown();
        public IReadOnlyList<int> DiceOf(string variable, string function) => throw Unknown();
        public Value AskSide() => throw Unknown();
    }
}
