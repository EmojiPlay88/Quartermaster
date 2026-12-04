using System.Diagnostics;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Xunit.Abstractions;
using static Quartermaster.Core.Tests.AggregateMaskingFixture;

namespace Quartermaster.Core.Tests;

/// <summary>B11: <see cref="AggregateVisibility.Hidden"/>, the one verdict for piece aggregates, on the invented Riverland fixture
/// (<see cref="AggregateMaskingFixture"/>; rows and values of the batch's global constraints).</summary>
public class AggregateVisibilityTests(ITestOutputHelper output)
{
    internal sealed record Row(string Id, Variant V, string Expr, string? Self, bool Hidden, double? Value, bool SouthViewer = false);

    private static string Q(string filter) => "\"" + Esc(filter) + "\"";
    private const string NL = "side() == \"Northern League\"";
    private const string SC = "side() == \"Southern Compact\"";

    internal static readonly Row[] Rows =
    {
        new("W1", Variant.Full, $"sum(Trucks, {Q(P)})", null, false, 11),
        new("W2", Variant.Full, $"sum(Reserve, {Q(NL)})", null, false, 9),
        new("W3", Variant.Full, $"sum(Trucks, {Q(SC)})", null, true, null),
        new("W4", Variant.Full, $"countof({Q("Reserve > 4")})", null, true, null),
        new("W5", Variant.Full, $"countof({Q(NL + " and Reserve > 4")})", null, false, 1),
        new("W6", Variant.Full, $"countof({Q("Reserve > 4 and " + NL)})", null, true, null),
        new("W7", Variant.Full, "countof(\"\")", null, true, null),
        new("W8", Variant.Captive, $"sum(Trucks, {Q(P)})", null, true, null),
        new("H1", Variant.Full, $"hexsum(Trucks, {Q(P)})", "nl1", false, 7),
        new("H2", Variant.Full, "hexsum(Trucks)", "nl1", true, null),
        new("H3", Variant.Full, $"hexsum(Trucks, {Q(SC)})", "nl1", true, null),
        new("H4", Variant.OwnedOnly, $"hexsum(Trucks, {Q(SC)})", "nl1", false, 6),
        new("H5", Variant.OwnedOnly, $"hexsum(Reserve, {Q(SC)})", "nl1", true, null),
        new("H6", Variant.OwnedOnly, $"hexcount({Q("Reserve > 4")})", "nl1", true, null),
        new("H7", Variant.OwnedOnly, $"hexcount({Q(NL + " and Reserve > 4")})", "nl1", false, 1),
        new("H8", Variant.OwnedOnly, "hexsum(Trucks)", "nl1", false, 14),
        new("W9", Variant.OwnedOnly, "sum(Trucks, \"\")", null, true, null),
        new("A1", Variant.Full, $"attachedsum(Trucks, {Q(NL)})", "nl1", false, 2),
        new("A2", Variant.Full, "attachedsum(Trucks)", "nl1", true, null),
        new("S1", Variant.Full, $"sum(Trucks, {Q(P)})", null, true, null, SouthViewer: true),
        new("N1", Variant.NoHide, $"countof({Q(NL)})", null, false, 3),
        new("N2", Variant.NoHide, "sum(Trucks, \"\")", null, false, 33),
        new("N3", Variant.NoHide, $"sum(Reserve, {Q(NL)})", null, false, 9),
        new("N4", Variant.NoHide, "sum(Reserve, \"\")", null, true, null),
        new("N5", Variant.NoHide, $"countof({Q("Reserve > 4")})", null, true, null),
        new("N6", Variant.NoHide, "countof(\"\")", null, false, 8),
        new("N7", Variant.NoHide, $"sum(Trucks, {Q("holder(Depot, Stores) > 0")})", null, true, null),
    };

    private static Row R(string id) => Rows.Single(r => r.Id == id);

    private static bool Verdict(GameState s, Variant v, IReadOnlySet<string> held, string expr, string? self, AggregateVisibility.Cache? cache = null)
    {
        var (fn, p, f) = Call(expr);
        // the cache's own pack (Pack(v) is a new object each call, for which a cache is never used)
        var pack = cache != null && ReferenceEquals(cache.State, s) ? cache.Pack : Pack(v);
        return AggregateVisibility.Hidden(s, pack, Model(v), held, fn, p, f, self == null ? null : s.Pieces[self], cache);
    }

    private static GameState ViewOf(GameState full, Variant v, IReadOnlySet<string> held) => PlayerView.For(full, Pack(v), Model(v), held);

    /// <summary>The row's verdict for its viewer; for a visible row also its value on the viewer's own view and on the full state.</summary>
    private static void Check(Row r)
    {
        var held = r.SouthViewer ? South : North;
        var full = State(r.V);
        Assert.True(r.Hidden == Verdict(full, r.V, held, r.Expr, r.Self), r.Id + " verdict on the full state");
        var view = ViewOf(full, r.V, held);
        Assert.True(view.IsPlayerView);
        Assert.True(r.Hidden == Verdict(view, r.V, held, r.Expr, r.Self), r.Id + " verdict on the view");
        if (r.Hidden)
        {
            var ex = Assert.Throws<EvalError>(() => Value(view, r.V, r.Expr, r.Self));
            Assert.True(ex.HiddenData, r.Id);
            return;
        }
        Assert.Equal(r.Value!.Value, Value(view, r.V, r.Expr, r.Self).Number);
        Assert.Equal(r.Value!.Value, Value(full, r.V, r.Expr, r.Self).Number);
    }

    [Theory]
    [InlineData("W1")] [InlineData("W2")] [InlineData("W3")] [InlineData("W4")] [InlineData("W5")] [InlineData("W6")] [InlineData("W7")]
    public void Whole_game_rows_W1_to_W7(string id) => Check(R(id));

    [Theory]
    [InlineData("H1")] [InlineData("H2")] [InlineData("H3")]
    public void Hex_rows_H1_to_H3(string id) => Check(R(id));

    [Theory]
    [InlineData("A1")] [InlineData("A2")]
    public void Attached_rows_A1_A2(string id) => Check(R(id));

    [Theory]
    [InlineData("H4")] [InlineData("H5")] [InlineData("H6")] [InlineData("H7")] [InlineData("H8")] [InlineData("W9")]
    public void Owned_only_rows_H4_to_H8_W9(string id) => Check(R(id));

    [Fact]
    public void South_viewer_S1() => Check(R("S1"));

    [Fact]
    public void Captive_W8_hidden_and_view_lists_north()
    {
        Check(R("W8"));
        var captive = State(Variant.Captive);
        Assert.Equal(new[] { "north" }, ViewOf(captive, Variant.Captive, North).ViewHeldOnHiddenMaps);
        Assert.Null(ViewOf(captive, Variant.Captive, South).ViewHeldOnHiddenMaps);   // NL 9 is not south's
        Assert.Null(ViewOf(State(Variant.Full), Variant.Full, North).ViewHeldOnHiddenMaps);
        Assert.Null(ViewOf(State(Variant.Full), Variant.Full, South).ViewHeldOnHiddenMaps);
        Assert.Null(captive.ViewHeldOnHiddenMaps);   // never on a full state
        Assert.DoesNotContain("viewHeldOnHiddenMaps", System.Text.Json.JsonSerializer.Serialize(ViewOf(State(Variant.Full), Variant.Full, North), QuartermasterJson.Options));
    }

    [Fact]
    public void Hidden_does_not_depend_on_unseen_counter_presence()
    {
        var h3 = R("H3").Expr;
        var full = State(Variant.Full);
        Assert.True(Verdict(full, Variant.Full, North, h3, "nl1"));   // SC 1 in the hex
        Assert.True(Verdict(full, Variant.Full, North, h3, "nl2"));   // next to masked SC 2
        full.Pieces["nb1"].Pos = At("C3");
        Assert.Equal("C3", PieceInfo.Location(full.Pieces["nb1"], Model(Variant.Full)));
        Assert.True(Verdict(full, Variant.Full, North, h3, "nb1"));   // alone
        foreach (var self in new[] { "nl1", "nl2", "nb1" })
            Assert.True(Verdict(ViewOf(full, Variant.Full, North), Variant.Full, North, h3, self), self);

        var noSc2 = State(Variant.Full);
        noSc2.Pieces.Remove("sc2");
        Assert.True(Verdict(noSc2, Variant.Full, North, R("W3").Expr, null));
        Assert.True(Verdict(ViewOf(noSc2, Variant.Full, North), Variant.Full, North, R("W3").Expr, null));
    }

    [Fact]
    public void Filter_reading_enemy_private_hidden_even_without_match()
    {
        Check(R("W4"));
        Check(R("H6"));
        foreach (var (v, expr, self) in new[] { (Variant.Full, "countof(\"Reserve > 100\")", (string?)null), (Variant.OwnedOnly, "hexcount(\"Reserve > 100\")", "nl1") })
        {
            var full = State(v);
            Assert.Equal(0, Value(full, v, expr, self).Number);
            Assert.True(Verdict(full, v, North, expr, self), expr);
            Assert.True(Verdict(ViewOf(full, v, North), v, North, expr, self), expr);
        }
    }

    [Fact]
    public void Verdict_full_state_equals_view()
    {
        foreach (var r in Rows)
            foreach (var v in new[] { r.V, r.V == Variant.Full ? Variant.OwnedOnly : Variant.Full })
                foreach (var held in new[] { North, South })
                {
                    var full = State(v);
                    var self = r.Self;
                    Assert.True(Verdict(full, v, held, r.Expr, self) == Verdict(ViewOf(full, v, held), v, held, r.Expr, self),
                        $"{r.Id} {v} {string.Join("+", held)}");
                }
    }

    [Fact]
    public void Never_more_hidden_than_today()
    {
        foreach (var r in Rows)
            foreach (var v in Enum.GetValues<Variant>())
                foreach (var held in new[] { North, South })
                {
                    var (fn, p, f) = Call(r.Expr);
                    var today = FormulaVariables.AggregateCallHidden(Pack(v), fn, p, f, PieceAccess.PiecesMayHide(Pack(v), Model(v), held));
                    var full = State(v);
                    if (Verdict(full, v, held, r.Expr, r.Self)) Assert.True(today, $"{r.Id} {v}");
                    if (Verdict(ViewOf(full, v, held), v, held, r.Expr, r.Self)) Assert.True(today, $"{r.Id} {v} view");
                }
    }

    [Theory]
    [InlineData("N1")] [InlineData("N2")] [InlineData("N3")] [InlineData("N4")] [InlineData("N5")] [InlineData("N6")] [InlineData("N7")]
    public void No_hide_rows_N1_to_N7(string id)
    {
        Check(R(id));
        Assert.Null(ViewOf(State(Variant.NoHide), Variant.NoHide, North).ViewHeldOnHiddenMaps);
        Assert.Null(ViewOf(State(Variant.NoHide), Variant.NoHide, South).ViewHeldOnHiddenMaps);
    }

    [Fact]
    public void Visible_today_runs_no_pass()
    {
        var full = State(Variant.NoHide);
        var view = ViewOf(full, Variant.NoHide, North);
        AggregateVisibility.Passes = 0;
        Assert.False(Verdict(full, Variant.NoHide, North, R("N2").Expr, null));
        Assert.False(Verdict(view, Variant.NoHide, North, R("N2").Expr, null));
        Assert.Equal(33, Value(view, Variant.NoHide, R("N2").Expr, null).Number);
        Assert.Equal(0, AggregateVisibility.Passes);
        Assert.False(Verdict(full, Variant.NoHide, North, R("N1").Expr, null));   // hidden today: decided on the data
        Assert.Equal(1, AggregateVisibility.Passes);
    }

    /// <summary>B23 perf: one data pass works out each counter's side once (its unit filters), however often the visibility test and the
    /// filter's side() ask for it (before B23: about five times per counter, the main cost of a pass on a pack with many sides).</summary>
    [Fact]
    public void Pass_works_out_each_side_once()
    {
        var full = State(Variant.Full);
        var twice = $"sum(Trucks, {Q(NL + " and side() != \"\" and Trucks >= 0")})";
        Ownership.SideEvaluations = 0;
        Assert.False(Verdict(full, Variant.Full, North, twice, null));
        Assert.InRange(Ownership.SideEvaluations, 1, full.Pieces.Count);
    }

    [Fact]
    public void View_aggregate_skips_placeholders_and_reads_held_defaults()
    {
        var full = State(Variant.Full);
        var view = ViewOf(full, Variant.Full, North);
        Assert.True(PlayerView.IsPlaceholder(view.Pieces["sc2"]));
        Assert.Equal(9, Value(view, Variant.Full, R("W2").Expr, null).Number);   // NL 2's unset Reserve reads its Default 1
        var notNorth = $"countof({Q("side() != \"Northern League\"")})";
        Assert.True(Verdict(view, Variant.Full, North, notNorth, null));
        Assert.True(Assert.Throws<EvalError>(() => Value(view, Variant.Full, notNorth, null)).HiddenData);
        Assert.True(Verdict(full, Variant.Full, North, notNorth, null));
    }

    [Fact]
    public void Warning_with_own_sum_matches_on_view()
    {
        var pack = Pack(Variant.Full);
        var phase = new PhaseDef
        {
            Id = "P", Name = "Supply",
            Warnings = new()
            {
                new PhaseWarning { Condition = $"sum(Trucks, {Q(P)}) > 10", Message = "Pact trucks" },
                new PhaseWarning { Condition = $"sum(Trucks, {Q(SC)}) > 0", Message = "Enemy trucks" },
            },
        };
        pack.Phases[0] = phase;
        pack.Alerts.Add(new AlertDef { Id = "a1", Name = "Pact", Condition = $"sum(Trucks, {Q(P)}) > 10", Message = "Pact trucks" });
        pack.Alerts.Add(new AlertDef { Id = "a2", Name = "Enemy", Condition = $"sum(Trucks, {Q(SC)}) > 0", Message = "Enemy trucks" });
        var full = State(Variant.Full);
        full.Position = new PhasePosition(1, 1, "P", 0);
        var view = PlayerView.For(full, pack, Model(Variant.Full), North);
        Assert.Equal(new[] { "Pact trucks" }, Decisions.Warnings(pack, view, phase, Model(Variant.Full)).Select(w => w.Message));
        Assert.Equal(new[] { "Pact trucks", "Enemy trucks" }, Decisions.Warnings(pack, full, phase, Model(Variant.Full)).Select(w => w.Message));
        var alerts = AlertEngine.Evaluate(view, pack, Model(Variant.Full), phase, null).Select(h => h.Id).ToList();
        Assert.Contains("a1", alerts);
        Assert.DoesNotContain("a2", alerts);
    }

    [Fact]
    public void SeenBy_lists_pact_sides_for_own_sum()
    {
        var full = State(Variant.Full);
        var pack = Pack(Variant.Full);
        Assert.Equal(new[] { "north", "north-boats" }, AggregateVisibility.SeenBy(full, pack, Model(Variant.Full), pack.Formulas.Single(f => f.Id == "pact"), full.Pieces["nl1"]));
        Assert.Equal(new[] { "north", "north-boats" }, AggregateVisibility.SeenBy(full, pack, Model(Variant.Full), pack.Formulas.Single(f => f.Id == "hex-pact"), full.Pieces["nl1"]));
        Assert.Null(AggregateVisibility.SeenBy(full, pack, Model(Variant.Full), pack.Formulas.Single(f => f.Id == "reserve-check"), full.Pieces["nl1"]));
        var solo = State(Variant.Full);
        solo.Players = new();
        Assert.Null(AggregateVisibility.SeenBy(solo, pack, Model(Variant.Full), pack.Formulas.Single(f => f.Id == "pact"), solo.Pieces["nl1"]));
        var noHide = Pack(Variant.NoHide) with { Formulas = new() { Formula("all", "All trucks", "sum(Trucks, \"\")") } };
        Assert.Null(AggregateVisibility.SeenBy(State(Variant.NoHide), noHide, Model(Variant.NoHide), noHide.Formulas[0], null));   // visible today
    }

    // ---- Addendum 2: phantoms read lookup() of a table no property overrides ----

    private const string ByAlliance = "side() != \"\" and lookup(SideAlliance, side(), \"Alliance\") == ";

    [Theory]
    [InlineData(Variant.Full)]
    [InlineData(Variant.NoHide)]
    public void Alliance_lookup_filter_visible_to_that_alliance(Variant v)
    {
        var full = State(v);
        var own = $"sum(Trucks, {Q(ByAlliance + "1")})";
        var count = $"countof({Q(ByAlliance + "1")})";
        Assert.False(Verdict(full, v, North, own, null));
        Assert.False(Verdict(full, v, North, count, null));
        var view = ViewOf(full, v, North);
        Assert.False(Verdict(view, v, North, own, null));
        Assert.Equal(11, Value(view, v, own, null).Number);
        Assert.Equal(11, Value(full, v, own, null).Number);
        Assert.Equal(4, Value(view, v, count, null).Number);
        Assert.False(Verdict(full, v, North, $"hexsum(Trucks, {Q(ByAlliance + "1")})", "nl1"));
        Assert.Equal(7, Value(view, v, $"hexsum(Trucks, {Q(ByAlliance + "1")})", "nl1").Number);
        // negative control: the enemy alliance is counted
        var enemy = $"sum(Trucks, {Q(ByAlliance + "2")})";
        Assert.True(Verdict(full, v, North, enemy, null) || v == Variant.NoHide);   // no-hide: every counter is seen and Trucks is Public
        Assert.True(Verdict(full, v, North, $"countof({Q(ByAlliance + "2 and Reserve > 0")})", null));
        Assert.True(Verdict(view, v, North, $"countof({Q(ByAlliance + "2 and Reserve > 0")})", null));
        // the other alliance sees its own
        Assert.False(Verdict(full, v, South, enemy, null));
        Assert.True(Verdict(full, v, South, own, null) || v == Variant.NoHide);
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Public)]
    public void Alliance_lookup_of_an_overridden_table_stays_hidden(Visibility vis)
    {
        var pack = Pack(Variant.Full);
        pack.Properties.Add(new PropertyDef { Id = "pact", Name = "Pact", Scope = PropertyScope.Pieces, Visibility = vis, OverridesTable = "t-alliance", OverridesColumn = "Alliance" });
        var full = State(Variant.Full);
        var (fn, p, f) = Call($"sum(Trucks, {Q(ByAlliance + "1")})");
        Assert.True(AggregateVisibility.Hidden(full, pack, Model(Variant.Full), North, fn, p, f, null));
        Assert.True(AggregateVisibility.Hidden(PlayerView.For(full, pack, Model(Variant.Full), North), pack, Model(Variant.Full), North, fn, p, f, null));
    }

    [Fact]
    public void Alliance_lookup_with_a_hidden_argument_stays_hidden()
    {
        var full = State(Variant.Full);
        // the row argument reads a value a phantom does not have: unknown, so hidden
        var byName = "countof(" + Q("side() != \"\" and lookup(SideAlliance, name(), \"Alliance\") == 1") + ")";
        var noGuard = "countof(" + Q("lookup(SideAlliance, side(), \"Alliance\") == 1") + ")";
        Assert.True(Verdict(full, Variant.Full, North, byName, null));
        Assert.True(Verdict(full, Variant.Full, North, noGuard, null));   // "" is no row: an error, hidden
    }

    // ---- review fix: applies-to reads ----

    /// <summary>The variant's pack with Trucks applying only to counters whose Reserve is over 4 (directly, or through a Public Cargo whose
    /// own applies-to reads Reserve), and its state with Trucks unset on every Southern counter.</summary>
    private static (RulesPack Pack, GameState State) AppliesToCase(Variant v, bool nested)
    {
        var pack = Pack(v);
        var i = pack.Properties.FindIndex(p => p.Id == "trucks");
        pack.Properties[i] = pack.Properties[i] with { AppliesTo = nested ? "Cargo > 0 or Cargo == 0" : "Reserve > 4" };
        if (nested) pack.Properties.Add(new PropertyDef { Id = "cargo", Name = "Cargo", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, AppliesTo = "Reserve > 4" });
        var s = State(v);
        foreach (var id in new[] { "sc1", "sc2", "sk1" }) s.Ledgers[LedgerKey.Piece(id)].Remove("trucks");
        return (pack, s);
    }

    private static bool Verdict(GameState s, RulesPack pack, Variant v, IReadOnlySet<string> held, string expr, string? self = null)
    {
        var (fn, p, f) = Call(expr);
        return AggregateVisibility.Hidden(s, pack, Model(v), held, fn, p, f, self == null ? null : s.Pieces[self]);
    }

    [Theory]
    [InlineData(Variant.NoHide, false)]
    [InlineData(Variant.OwnedOnly, false)]
    [InlineData(Variant.NoHide, true)]
    [InlineData(Variant.OwnedOnly, true)]
    public void Applies_to_reading_enemy_private_is_a_hidden_read(Variant v, bool nested)
    {
        var (pack, full) = AppliesToCase(v, nested);
        Assert.True(PropertyFacts.AppliesToReadsHidden(pack, pack.PropertyByName("Trucks")));
        var count = "countof(\"Trucks == 0\")";
        Assert.True(Verdict(full, pack, v, North, count), "full");
        var view = PlayerView.For(full, pack, Model(v), North);
        Assert.True(Verdict(view, pack, v, North, count), "view");
        Assert.True(Verdict(full, pack, v, South, count), "south");   // NL 2's Reserve is north's
        // own side first: the applies-to is read only on the viewer's own counters
        var own = $"countof({Q(NL + " and Trucks == 0")})";
        Assert.False(Verdict(full, pack, v, North, own));
        Assert.False(Verdict(view, pack, v, North, own));
        var (fn, p, f) = Call(own);
        Assert.Equal(PieceAggregates.Evaluate(fn, p, f, null, new AggregateFilters(full, pack, Model(v))).Number,
            PieceAggregates.Evaluate(fn, p, f, null, new AggregateFilters(view, pack, Model(v))).Number);
    }

    [Fact]
    public void Public_property_with_hidden_applies_to_is_hidden_today_too()
    {
        // Before the review fix sum(Trucks, "Trucks == 0") was visible today (Trucks Public), leaking which Southern counters have Reserve > 4.
        var (pack, full) = AppliesToCase(Variant.NoHide, nested: false);
        Assert.True(FormulaVariables.AggregateCallHidden(pack, "sum", "Trucks", "Trucks == 0", piecesMayHide: false));
        Assert.True(FormulaVariables.FilterMayHide(pack, "Trucks == 0"));
        Assert.True(Verdict(full, pack, Variant.NoHide, North, "sum(Trucks, \"Trucks == 0\")"));
        var view = PlayerView.For(full, pack, Model(Variant.NoHide), North);
        Assert.True(Assert.Throws<EvalError>(() => PieceAggregates.Evaluate("sum", "Trucks", "Trucks == 0", null, new AggregateFilters(view, pack, Model(Variant.NoHide)))).HiddenData);
        // without the applies-to it stays visible today, with no pass
        AggregateVisibility.Passes = 0;
        Assert.False(Verdict(State(Variant.NoHide), Pack(Variant.NoHide), Variant.NoHide, North, "sum(Trucks, \"Trucks == 0\")"));
        Assert.Equal(0, AggregateVisibility.Passes);
    }

    [Fact]
    public void Held_null_is_never_hidden()
    {
        var full = State(Variant.Full);
        var (fn, p, f) = Call(R("W7").Expr);
        Assert.False(AggregateVisibility.Hidden(full, Pack(Variant.Full), Model(Variant.Full), null, fn, p, f, null));
        Assert.True(AggregateVisibility.Hidden(full, Pack(Variant.Full), Model(Variant.Full), new HashSet<string>(), fn, p, f, null));
    }

    [Fact]
    public void Cache_follows_state_changes()
    {
        var full = State(Variant.Full);
        var cache = new AggregateVisibility.Cache(full, Pack(Variant.Full), Model(Variant.Full));
        Assert.False(Verdict(full, Variant.Full, North, R("W1").Expr, null, cache));
        Add(full, "nl9", "NL 9", "South Chart", null, 10, null);   // a captive: W8
        Assert.True(Verdict(full, Variant.Full, North, R("W1").Expr, null, cache));
        full.Pieces.Remove("nl9");
        Assert.False(Verdict(full, Variant.Full, North, R("W1").Expr, null, cache));
        // a cache for another state is not used
        Assert.True(Verdict(State(Variant.Captive), Variant.Full, North, R("W1").Expr, null, cache));
    }

    /// <summary>T2 review I3: a trait change keeps every count, so only <see cref="GameState.ChangeCount"/> tells the cache. Owned-only
    /// (the module never hides or masks, so a hex has no phantoms): H5, north's hex sum of SC Reserve in NL 1's hex, is hidden while north
    /// sees SC 1 (its Reserve is Private) and shown once SC 1 is hidden or masked by its own trait (no counter of the filter is seen).</summary>
    [Fact]
    public void Cache_follows_trait_and_turn_changes_through_change_count()
    {
        const string hide = "hide;I;Hide it;;;0.3;;false";
        var full = State(Variant.OwnedOnly);
        Add(full, "sc1", "SC 1", "Riverland", "A1", 6, 9, new[] { hide, ObsTrait }, new[] { "null", "null" });
        var cache = new AggregateVisibility.Cache(full, Pack(Variant.OwnedOnly), Model(Variant.OwnedOnly));
        bool Hex() => Verdict(full, Variant.OwnedOnly, North, R("H5").Expr, "nl1", cache);
        Assert.True(Hex());

        var n = full.ChangeCount;
        full.Apply(new SetTraitState("sc1", 0, "p2"));   // hidden
        Assert.Equal(n + 1, full.ChangeCount);
        Assert.False(Hex());
        full.Apply(new SetTraitState("sc1", 0, "null"));
        Assert.True(Hex());
        full.Apply(new SetTraitState("sc1", 1, "p2;"));   // masked
        Assert.False(Hex());
        full.Apply(new SetTraitState("sc1", 1, "null"));
        Assert.True(Hex());

        // A direct edit that keeps every count is not seen; any applied command, DropPastTurns included, makes the cache look again.
        full.Pieces["sc1"].TraitStates[0] = "p2";
        Assert.True(Hex());
        n = full.ChangeCount;
        full.Apply(new DropPastTurns(Array.Empty<string>(), 1));
        Assert.Equal(n + 1, full.ChangeCount);
        Assert.False(Hex());
        full.Pieces["sc1"].TraitStates[0] = "null";
        Assert.False(Hex());
        full.Apply(new DropPastTurns(Array.Empty<string>(), 1));
        Assert.True(Hex());
    }

    // ---- performance ----

    private static readonly string[] Locations = { "A1", "B1", "C1", "A2", "B2", "C2", "A3", "B3", "C3" };

    /// <summary>1200 pieces: 300 per prefix over Riverland A1..C3 and the charts (each side's own chart every 7th), every 10th SC masked.</summary>
    private static GameState Big(Variant v)
    {
        var s = new GameState { Players = State(v).Players };
        foreach (var prefix in new[] { "NL", "NB", "SC", "SK" })
            for (var i = 0; i < 300; i++)
            {
                var chart = i % 7 == 0 ? (prefix is "NL" or "NB" ? "North Chart" : "South Chart") : null;
                var masked = v is Variant.Full && prefix == "SC" && i % 10 == 0;
                Add(s, $"{prefix}{i}", $"{prefix} {i}", chart ?? "Riverland", chart == null ? Locations[i % Locations.Length] : null, i % 5, i % 3 == 0 ? i % 9 : null,
                    masked ? new[] { ObsTrait } : Array.Empty<string>(), masked ? new[] { "south" } : Array.Empty<string>());
            }
        return s;
    }

    private static double BestOf5(Action a)
    {
        var best = double.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            a();
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
        }
        return best;
    }

    /// <summary>Review fix: an aggregate inside a unit filter compiled once and matched over every piece of a 1200-piece view. "Visible today"
    /// (no-hide pack, hexsum(Trucks) Public: no pass) is the path every pack without B11 takes; measured on the pre-B11 master (b8e2e91) with
    /// the same code at 35.3 to 35.9 ms best of 5 (Release, idle machine). Budgets are generous so the test does not flake on loaded CI
    /// runners or a parallel test run: the visible-today path gets about 10x that number (<see cref="VisibleTodayBudgetMs"/>; macOS CI measured 146 ms), and the B11
    /// path (owned maps, an own-pact hex sum; today hidden on a view, so not comparable) is bounded relative to the visible-today path
    /// measured in the same run (80 to 150 ms against 36 locally, up to 13x on CI runners; budget 40x). They catch gross regressions only.</summary>
    private const double VisibleTodayBudgetMs = 400;

    [Fact]
    public void Perf_unit_filter_aggregate_on_view_1200Pieces()
    {
        double Measure(Variant v, string filter)
        {
            var view = ViewOf(Big(v), v, North);
            var pack = Pack(v);
            var count = 0;
            var ms = BestOf5(() =>
            {
                var match = PieceFilter.Compile(filter, view, pack, Model(v));
                count = view.Pieces.Values.Count(match);
            });
            Assert.True(count > 0, filter);
            return ms;
        }
        var plain = Measure(Variant.NoHide, "hexsum(Trucks) > 3");
        var b11 = Measure(Variant.OwnedOnly, $"hexsum(Trucks, {Q(P)}) > 3");
        output.WriteLine($"visible today {plain:0.0} ms, B11 pass {b11:0.0} ms");
        Assert.True(plain < VisibleTodayBudgetMs, $"visible today {plain:0.0} ms");
        Assert.True(b11 < Math.Max(plain, 40) * 40, $"B11 {b11:0.0} ms against visible today {plain:0.0} ms");
    }

    [Fact]
    public void Perf_aggregate_visibility_1200Pieces()
    {
        var full = Big(Variant.Full);
        var view = ViewOf(full, Variant.Full, North);
        var calls = new[] { R("W1").Expr, R("W4").Expr, R("H1").Expr, R("H3").Expr };
        void Round(GameState s)
        {
            var cache = new AggregateVisibility.Cache(s, Pack(Variant.Full), Model(Variant.Full));
            foreach (var c in calls) Verdict(s, Variant.Full, North, c, "NL1", cache);
        }
        Round(full); Round(view);   // warm up
        var onFull = BestOf5(() => Round(full));
        var onView = BestOf5(() => Round(view));
        output.WriteLine($"full {onFull:0.0} ms, view {onView:0.0} ms");
        Assert.True(onFull < 250, $"full {onFull:0.0} ms");
        Assert.True(onView < 250, $"view {onView:0.0} ms");
    }

    [Fact]
    public void Perf_visible_today_no_pass_1200Pieces()
    {
        var full = Big(Variant.NoHide);
        AggregateVisibility.Passes = 0;
        foreach (var c in new[] { R("N2").Expr, $"sum(Trucks, {Q(NL)})" })
            Assert.False(Verdict(full, Variant.NoHide, North, c, null));
        Assert.Equal(0, AggregateVisibility.Passes);
        Verdict(full, Variant.NoHide, North, R("N1").Expr, null);   // warm up
        var ms = BestOf5(() =>
        {
            var cache = new AggregateVisibility.Cache(full, Pack(Variant.NoHide), Model(Variant.NoHide));
            Assert.False(Verdict(full, Variant.NoHide, North, R("N1").Expr, null, cache));
            Assert.False(Verdict(full, Variant.NoHide, North, R("N3").Expr, null, cache));
        });
        output.WriteLine($"N1 + N3 {ms:0.0} ms");
        Assert.True(ms < 250, $"{ms:0.0} ms");   // generous: shared CI runners measured 60-95 ms
    }
}
