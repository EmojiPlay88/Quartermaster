using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>
/// Piece sums: sum, countof, maxof and minof over every piece, and hexsum, hexcount, hexmax and hexmin over the pieces in the hex of the piece
/// being evaluated, and attachedsum, attachedcount, attachedmax and attachedmin over the pieces on its organisation chart. Shared by every evaluation context (<see cref="IEvalContext.Aggregate"/>).
/// </summary>
public static class PieceAggregates
{
    /// <summary>How many filter texts the <see cref="AggregateFilters"/> caches compiled on this thread (tests read it).</summary>
    [ThreadStatic] internal static int FilterCompiles;

    /// <summary>Error text of an aggregate a player view cannot answer (after the function name and "() ").</summary>
    public const string HiddenText = "reads data this player cannot see";

    /// <summary>
    /// The value of an aggregate call over the state of <paramref name="ctx"/>. <paramref name="self"/> is the piece being evaluated (null where there
    /// is none: the hex ones then throw "{fn}() is not available here", as they do without a module model). "" matches every piece; an error the
    /// filter raises on a piece fails the whole aggregate (no piece is skipped silently). A piece's value is its ledger value of the property,
    /// else the property's Default (as a Unit binding reads it); a computed one is evaluated (<see cref="PropertyValues"/>) and a piece it does not apply to is skipped; a holder-only property is an error. In a player view, a call that may read
    /// data the viewer cannot see (B11: <see cref="AggregateVisibility.Hidden"/>) is the error "{fn}() reads data this player cannot see":
    /// the view lacks pieces or values, so any answer would be wrong. A call the view may answer skips the placeholders of masked pieces
    /// (the verdict guarantees their real counters do not count) and reads a held piece's unset Private value as its Default, as the host does.
    /// </summary>
    /// <param name="relation">B21 #85: an attached* call's attachment relation ("Relation = Key"; null: the organisation chart). The counters
    /// are those of the whole game (any map, off-map) that pass the filter, have a stored Relation and whose Relation equals
    /// <paramref name="self"/>'s Key (a whole number): the whole-game call <see cref="ExprFacts.RelationCall"/> gives.</param>
    internal static Value Evaluate(string fn, string? property, string? filter, PieceInstance? self, AggregateFilters ctx, string? relation = null)
    {
        PieceFilter.RefuseInStartingValue(fn);   // also when reached through a computed property a starting value reads
        var (s, pack, model) = (ctx.State, ctx.Pack, ctx.Model);
        if (relation != null && self == null) throw new EvalError($"{fn}() is not available here");
        if (s.IsPlayerView && ctx.HiddenInView(fn, property, filter, self, relation)) throw new EvalError($"{fn}() {HiddenText}") { HiddenData = true };
        IEnumerable<PieceInstance> pieces;
        string? compiled = null;
        if (relation != null)
        {
            var (rel, keyDef) = RelationProperties(fn, relation, pack);
            var key = RelationKey(s, pack, model, self!, keyDef, ctx);
            compiled = ExprFacts.RelationCall(fn, filter, rel.Name, keyDef.Name, key).Filter;
            pieces = s.Pieces.Values;
        }
        else if (ExprFacts.IsHexAggregate(fn))
        {
            if (self == null || model == null) throw new EvalError($"{fn}() is not available here");
            var here = PieceInfo.Location(self, model) ?? throw new EvalError($"{Label(self)} is not in a hex");
            pieces = ctx.InHex(self.MapId, here);
        }
        else if (ExprFacts.IsAttachedAggregate(fn))
        {
            if (self == null || model == null) throw new EvalError($"{fn}() is not available here");
            var display = FormationDisplay(self, model) ?? throw new EvalError($"{Label(self)} has no organisation chart");
            pieces = ctx.OnMap(display.Id);
        }
        else pieces = s.Pieces.Values;
        if (s.IsPlayerView && ctx.HasPlaceholders) pieces = pieces.Where(p => !PlayerView.IsPlaceholder(p));
        var text = filter ?? "";
        var match = ctx.Compile(compiled ?? text);
        pieces = pieces.Where(match);
        if (fn is "countof" or "hexcount" or "attachedcount") return Value.Of(pieces.Count());

        var def = (property == null ? null : pack.PropertyByName(property)) ?? throw new EvalError($"Unknown property '{property}'");
        if (def.Scope == PropertyScope.Holders) throw new EvalError($"{def.Name} is not a piece property");
        if (def.KeyedBy != null && KeyedFacts.IsKeyed(def)) throw new EvalError($"{fn}() cannot total keyed property \"{def.Name}\"");
        // a piece where a computed property does not apply is skipped (it has no value there); an error still fails the aggregate
        var values = PropertyFacts.IsComputed(def)
            ? pieces.Select(p => PropertyValues.Get(s, pack, model, LedgerKey.Piece(p.Id), def, ctx)).Where(v => v != null).Select(v => v!.Value)
            : pieces.Select(p => Ledger.GetOrDefault(s, LedgerKey.Piece(p.Id), def));
        switch (fn)
        {
            case "sum" or "hexsum" or "attachedsum":
                return Value.Of(values.Sum());
            case "maxof" or "hexmax" or "attachedmax":
            case "minof" or "hexmin" or "attachedmin":
                var max = fn is "maxof" or "hexmax" or "attachedmax";
                double? best = null;
                foreach (var v in values)
                    if (best == null || (max ? v > best : v < best)) best = v;
                return best is { } b ? Value.Of(b) : throw new EvalError($"No piece matches \"{text}\"");
            default:
                throw new EvalError($"{fn}() is not available here");
        }
    }

    /// <summary>
    /// The organisation display of a piece's formation: the map named by its first SendTo trait that is an organisation display; null when
    /// it has none. Reads the piece's own type, whose prototypes were expanded when the piece was created (<see cref="PieceFactory.FromTypeAndState"/>
    /// and <see cref="SaveImporter"/>'s ReadPiece, through the model's Expander), so a SendTo defined only in a prototype counts, as
    /// <see cref="PieceActions"/> sees it.
    /// </summary>
    public static MapDef? FormationDisplay(PieceInstance p, ModuleModel model)
    {
        foreach (var d in PieceInfo.TypeOf(p).Traits.OfType<SendToDef>())
        {
            if (d.MapName.Length == 0) continue;
            var map = model.Maps.FirstOrDefault(m => m.Name == d.MapName || m.Id == d.MapName);
            if (map is { IsOrgDisplay: true }) return map;
        }
        return null;
    }

    /// <summary>B21 #85: the relation and key properties a relation text names (errors as the evaluator reports them).</summary>
    internal static (PropertyDef Relation, PropertyDef Key) RelationProperties(string fn, string relation, RulesPack pack)
    {
        var r = ExprFacts.Relation(relation) ?? throw new EvalError($"{fn}() relation must read \"Relation = Key\"");
        var rel = pack.PropertyByName(r.Relation) ?? throw new EvalError($"Unknown property '{r.Relation}'");
        var key = pack.PropertyByName(r.Key) ?? throw new EvalError($"Unknown property '{r.Key}'");
        foreach (var p in new[] { rel, key })
        {
            if (p.Scope == PropertyScope.Holders) throw new EvalError($"{p.Name} is not a piece property");
            if (KeyedFacts.IsKeyed(p)) throw new EvalError($"{fn}() relation cannot use keyed property \"{p.Name}\"");
        }
        if (PropertyFacts.IsComputed(rel)) throw new EvalError($"{fn}() relation \"{rel.Name}\" is computed; a counter is attached by a stored value");
        return (rel, key);
    }

    /// <summary>B21 #85: the evaluated counter's key: its value of the key property (ledger value, else Default; a computed one evaluated),
    /// which must be a whole number.</summary>
    internal static long RelationKey(GameState s, RulesPack pack, ModuleModel? model, PieceInstance self, PropertyDef keyDef, AggregateFilters ctx)
    {
        var v = PropertyFacts.IsComputed(keyDef)
            ? PropertyValues.Get(s, pack, model, LedgerKey.Piece(self.Id), keyDef, ctx)
            : Ledger.GetOrDefault(s, LedgerKey.Piece(self.Id), keyDef);
        if (v is not { } n || !double.IsFinite(n) || n != Math.Floor(n) || Math.Abs(n) >= 1e15)
            throw new EvalError($"{Label(self)}'s {keyDef.Name} must be a whole number to name its attached counters");
        return (long)n;
    }

    /// <summary>A piece as the log names it: its name, else "piece".</summary>
    private static string Label(PieceInstance p)
    {
        var n = PieceInfo.Name(p);
        return string.IsNullOrWhiteSpace(n) ? "piece" : n;
    }
}

/// <summary>
/// The per-context state of aggregate calls (one per evaluation context, or per compiled unit filter, so an aggregate in a unit filter does not
/// redo work per piece): each filter text compiled once, the pieces of each hex (built on the first hex call), and in a player view each
/// call's hidden verdict. Nothing is built until an aggregate is evaluated.
/// </summary>
internal sealed class AggregateFilters(GameState s, RulesPack pack, ModuleModel? model)
{
    private Dictionary<string, Func<PieceInstance, bool>>? _cache;
    private Func<string, Func<PieceInstance, bool>>? _compile;
    private Dictionary<(string?, string), List<PieceInstance>>? _hexes;
    private Dictionary<string, List<PieceInstance>>? _maps;
    private AggregateVisibility.Cache? _visibility;
    private IReadOnlySet<string>? _viewHeld;
    /// <summary>Calls visible today for this view (pack and module facts only): answered without asking the verdict again.</summary>
    private HashSet<(string, string?, string?)>? _visibleToday;
    private bool? _hasPlaceholders;

    /// <summary>True when the state holds a masked piece's placeholder (worked out once; only a player view has them).</summary>
    public bool HasPlaceholders => _hasPlaceholders ??= s.IsPlayerView && s.Pieces.Values.Any(p => p != null && PlayerView.IsPlaceholder(p));

    public GameState State => s;
    public RulesPack Pack => pack;

    /// <summary>The position a phase condition is evaluated at (its candidate), read by turn(), stage() and phaseside() of a computed global; null = the game's.</summary>
    public PhasePosition? At { get; init; }
    public ModuleModel? Model => model;

    public Func<string, Func<PieceInstance, bool>> Compile => _compile ??= CompileOnce;

    private Lazy<Func<PieceInstance, string?>>? _sides;

    /// <summary>The side map (<see cref="Ownership.PieceSides"/>) of this state: <see cref="SharedSides"/> when given, else compiled on first use.
    /// Every filter this state compiles, and the computed properties it evaluates, use it, so one evaluation builds the side map once.</summary>
    public Lazy<Func<PieceInstance, string?>> Sides => _sides ??= SharedSides ?? PieceFilter.SideMap(s, pack);

    /// <summary>A side map owned by the caller (a formula pass, <see cref="FormulaRunner.BeginPass"/>), for the same state; null = this object's own.</summary>
    public Lazy<Func<PieceInstance, string?>>? SharedSides { get; init; }

    /// <summary>The side owning a piece (<see cref="Sides"/>); null when none.</summary>
    public string? SideOf(PieceInstance p) => Sides.Value(p);

    private Func<string, string?>? _holderSides;

    /// <summary>B9: each holder's owner in this state (<see cref="Ownership.HolderSides"/>), worked out once per evaluation pass.</summary>
    public Func<string, string?> HolderSides => _holderSides ??= Ownership.HolderSides(s, pack);

    private Func<PieceInstance, bool> CompileOnce(string text)
    {
        _cache ??= new(StringComparer.Ordinal);
        if (_cache.TryGetValue(text, out var hit)) return hit;
        PieceAggregates.FilterCompiles++;
        return _cache[text] = PieceFilter.CompileStrict(text, s, pack, model, Sides, heldDefaults: s.IsPlayerView);
    }

    /// <summary>The pieces on this map at this grid location name, in state order (needs the model; the index is built once).</summary>
    public IReadOnlyList<PieceInstance> InHex(string? mapId, string location)
    {
        if (_hexes == null)
        {
            _hexes = new();
            foreach (var p in s.Pieces.Values)
            {
                if (PieceInfo.Location(p, model!) is not { } at) continue;
                if (!_hexes.TryGetValue((p.MapId, at), out var list)) _hexes[(p.MapId, at)] = list = new();
                list.Add(p);
            }
        }
        return _hexes.TryGetValue((mapId, location), out var found) ? found : Array.Empty<PieceInstance>();
    }

    /// <summary>The pieces on this map (<see cref="PieceInstance.MapId"/> is its id or its name), in state order; the index is built once.</summary>
    public IReadOnlyList<PieceInstance> OnMap(string mapId)
    {
        if (_maps == null)
        {
            _maps = new(StringComparer.Ordinal);
            foreach (var p in s.Pieces.Values)
            {
                if (p.MapId == null) continue;
                if (!_maps.TryGetValue(p.MapId, out var list)) _maps[p.MapId] = list = new();
                list.Add(p);
            }
        }
        var name = model?.Maps.FirstOrDefault(m => m.Id == mapId)?.Name;
        var byId = _maps.TryGetValue(mapId, out var a) ? a : null;
        var byName = name != null && name != mapId && _maps.TryGetValue(name, out var b) ? b : null;
        if (byName == null) return byId ?? (IReadOnlyList<PieceInstance>)Array.Empty<PieceInstance>();
        if (byId == null) return byName;
        var ids = new HashSet<PieceInstance>(byId.Concat(byName));
        return s.Pieces.Values.Where(ids.Contains).ToList();   // keep state order
    }

    /// <summary>
    /// For a player view: true when the call may read data its viewer (<see cref="GameState.ViewSides"/>; none when missing) cannot see,
    /// by the one verdict <see cref="AggregateVisibility.Hidden"/> (B11), the same the host and the formula masking give. One verdict cache
    /// per context.
    /// </summary>
    public bool HiddenInView(string fn, string? property, string? filter, PieceInstance? self, string? relation = null)
    {
        if (relation != null)
        {
            // B21 #85: decided per counter (its key), so no "visible today" memo
            _viewHeld ??= new HashSet<string>(s.ViewSides ?? new List<string>(), StringComparer.Ordinal);
            _visibility ??= new AggregateVisibility.Cache(this);
            return AggregateVisibility.Hidden(s, pack, model, _viewHeld, fn, property, filter, self, _visibility, relation);
        }
        _visibleToday ??= new();
        if (_visibleToday.Contains((fn, property, filter))) return false;
        _viewHeld ??= new HashSet<string>(s.ViewSides ?? new List<string>(), StringComparer.Ordinal);
        _visibility ??= new AggregateVisibility.Cache(this);
        var hidden = AggregateVisibility.Hidden(s, pack, model, _viewHeld, fn, property, filter, self, _visibility);
        if (!hidden && _visibility.VisibleToday(_viewHeld, fn, property, filter)) _visibleToday.Add((fn, property, filter));
        return hidden;
    }
}
