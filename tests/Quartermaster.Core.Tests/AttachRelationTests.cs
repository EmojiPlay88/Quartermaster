using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using static Quartermaster.Core.Tests.AggregateMaskingFixture;

namespace Quartermaster.Core.Tests;

/// <summary>B21 #85: attached* over an attachment relation ("Link = HqNo"), wherever the counters are stored; values and the B11 verdict on
/// the invented Riverland fixture. NL 1 is a headquarters with HqNo 7; NL 2 (Riverland) and NL 5 (North Chart) are attached to it; SC 1 is
/// attached to HQ 8; NB 1 has no Link (the Default 7 never attaches).</summary>
public class AttachRelationTests
{
    private static RulesPack Pack(Variant v)
    {
        var p = AggregateMaskingFixture.Pack(v);
        p.Properties.Add(new PropertyDef { Id = "link", Name = "Link", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Default = 7 });
        p.Properties.Add(new PropertyDef { Id = "plink", Name = "PLink", Scope = PropertyScope.Pieces, Visibility = Visibility.Private });
        p.Properties.Add(new PropertyDef { Id = "hqno", Name = "HqNo", Scope = PropertyScope.Pieces, Visibility = Visibility.Public });
        p.Properties.Add(new PropertyDef { Id = "phq", Name = "PHq", Scope = PropertyScope.Pieces, Visibility = Visibility.Private });
        p.Formulas.Add(Formula("muster", "Muster", "attachedsum(Trucks, \"" + Esc(P) + "\", \"Link = HqNo\")"));
        return p;
    }

    private static void Set(GameState s, string piece, string prop, double v)
    {
        var key = LedgerKey.Piece(piece);
        if (!s.Ledgers.TryGetValue(key, out var values)) s.Ledgers[key] = values = new();
        values[prop] = v;
    }

    private static GameState State(Variant v)
    {
        var s = AggregateMaskingFixture.State(v);
        Set(s, "nl1", "hqno", 7); Set(s, "nl1", "phq", 7);
        Set(s, "sc1", "hqno", 8); Set(s, "sc1", "phq", 8);
        Set(s, "nl2", "link", 7); Set(s, "nl2", "plink", 7);
        Set(s, "nl5", "link", 7); Set(s, "nl5", "plink", 7);
        Set(s, "sc1", "link", 8);
        Set(s, "sk1", "link", 8); Set(s, "sk1", "plink", 8);
        return s;
    }

    private static (string Fn, string? Property, string? Filter, string? Relation) CallOf(string expr)
    {
        var call = Assert.IsType<Call>(Parser.Parse(expr));
        var (property, filter) = ExprFacts.AggregateArgs(call);
        return (call.Function, property, filter, ExprFacts.AggregateRelation(call));
    }

    private static Value Eval(GameState s, Variant v, string expr, string? self, RulesPack? pack = null)
    {
        var (fn, p, f, r) = CallOf(expr);
        return PieceAggregates.Evaluate(fn, p, f, self == null ? null : s.Pieces[self], new AggregateFilters(s, pack ?? Pack(v), Model(v)), r);
    }

    private static string Error(GameState s, Variant v, string expr, string? self) =>
        Assert.Throws<EvalError>(() => Eval(s, v, expr, self)).Message;

    private static bool Hidden(GameState s, Variant v, IReadOnlySet<string> held, string expr, string? self)
    {
        var (fn, p, f, r) = CallOf(expr);
        return AggregateVisibility.Hidden(s, Pack(v), Model(v), held, fn, p, f, self == null ? null : s.Pieces[self], null, r);
    }

    private const string Rel = "\"Link = HqNo\"";
    private static string Q(string filter) => "\"" + Esc(filter) + "\"";

    [Fact]
    public void Totals_counters_whose_stored_link_names_the_key_wherever_they_are()
    {
        var s = State(Variant.NoHide);
        Assert.Equal(4, Eval(s, Variant.NoHide, $"attachedsum(Trucks, \"\", {Rel})", "nl1").Number);   // NL 2 (Riverland) + NL 5 (North Chart)
        Assert.Equal(2, Eval(s, Variant.NoHide, $"attachedcount(\"\", {Rel})", "nl1").Number);
        Assert.Equal(2, Eval(s, Variant.NoHide, $"attachedmax(Trucks, \"\", {Rel})", "nl1").Number);
        Assert.Equal(1, Eval(s, Variant.NoHide, $"attachedcount(\"name() == \\\"NL 5\\\"\", {Rel})", "nl1").Number);
        Assert.Equal(14, Eval(s, Variant.NoHide, $"attachedsum(Trucks, \"\", {Rel})", "sc1").Number);   // SC 1 itself (Link 8 = its HqNo) + SK 1
        // the organisation chart form is unchanged
        Assert.Equal(2, Eval(s, Variant.NoHide, "attachedsum(Trucks)", "nl1").Number);
    }

    [Fact]
    public void A_key_never_set_reads_its_default_and_names_nobody()
    {
        var s = State(Variant.NoHide);
        Assert.Equal(0, Eval(s, Variant.NoHide, $"attachedcount(\"\", {Rel})", "nb1").Number);
        Assert.Equal("No piece matches \"\"", Error(s, Variant.NoHide, $"attachedmin(Trucks, \"\", {Rel})", "nb1"));
    }

    [Fact]
    public void Errors()
    {
        var s = State(Variant.NoHide);
        Set(s, "nl2", "hqno", 2.5);
        Assert.Equal("NL 2's HqNo must be a whole number to name its attached counters", Error(s, Variant.NoHide, $"attachedsum(Trucks, \"\", {Rel})", "nl2"));
        Assert.Equal("attachedsum() is not available here", Error(s, Variant.NoHide, $"attachedsum(Trucks, \"\", {Rel})", null));
        Assert.Equal("attachedsum() relation must read \"Relation = Key\"", Error(s, Variant.NoHide, "attachedsum(Trucks, \"\", \"Link\")", "nl1"));
        Assert.Equal("Unknown property 'Nope'", Error(s, Variant.NoHide, "attachedsum(Trucks, \"\", \"Nope = HqNo\")", "nl1"));
    }

    [Fact]
    public void Through_a_formula_run()
    {
        var s = State(Variant.NoHide);
        var pack = Pack(Variant.NoHide);
        var t = new FormulaRunner(pack, Model(Variant.NoHide), (n, _) => Enumerable.Repeat(1, n).ToList())
            .Run(s, new RunRequest("muster", "nl1", new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t.Error);
        Assert.Equal(4, t.Result!.Value.Number);
    }

    // ---- B11 verdict ----

    public static IEnumerable<object?[]> VerdictRows() => new[]
    {
        // own-pact filter first, Public link and key: visible, the seen attached counters total 4
        new object?[] { "R1", Variant.Full, $"attachedsum(Trucks, {Q(P)}, {Rel})", "nl1", false, 4.0 },
        // no side test: an unseen counter may be attached
        new object?[] { "R2", Variant.Full, $"attachedsum(Trucks, \"\", {Rel})", "nl1", true, null },
        // a Private link read only after the side test: visible
        new object?[] { "R3", Variant.Full, $"attachedcount({Q(P)}, \"PLink = HqNo\")", "nl1", false, 2.0 },
        // a Private link without a side test: hidden
        new object?[] { "R4", Variant.OwnedOnly, "attachedcount(\"\", \"PLink = HqNo\")", "nl1", true, null },
        // the Public key of an enemy headquarters the viewer sees, own-pact filter: visible (none of the viewer's counters is attached)
        new object?[] { "R5", Variant.OwnedOnly, $"attachedsum(Trucks, {Q(P)}, {Rel})", "sc1", false, 0.0 },
        // counting the enemy's attached counters: one may be unseen (on the enemy's chart)
        new object?[] { "R5b", Variant.OwnedOnly, $"attachedsum(Trucks, {Q("side() == \"Southern Compact\"")}, {Rel})", "sc1", true, null },
        // a Private key of an enemy headquarters: hidden
        new object?[] { "R6", Variant.OwnedOnly, $"attachedsum(Trucks, {Q(P)}, \"Link = PHq\")", "sc1", true, null },
        // the same Private key on an own headquarters: visible
        new object?[] { "R7", Variant.OwnedOnly, $"attachedsum(Trucks, {Q(P)}, \"Link = PHq\")", "nl1", false, 4.0 },
        // a headquarters the viewer does not see (on the enemy's chart): hidden
        new object?[] { "R8", Variant.OwnedOnly, $"attachedsum(Trucks, {Q(P)}, {Rel})", "sk1", true, null },
        // no hide features: a count of every counter attached to an own headquarters is visible
        new object?[] { "R9", Variant.NoHide, $"attachedcount(\"\", {Rel})", "nl1", false, 2.0 },
    };

    [Theory]
    [MemberData(nameof(VerdictRows))]
    public void Verdict_on_the_full_state_and_the_view_agree(string id, Variant v, string expr, string self, bool hidden, double? value)
    {
        var full = State(v);
        Assert.True(hidden == Hidden(full, v, North, expr, self), id + " full");
        var view = PlayerView.For(full, Pack(v), Model(v), North);
        if (view.Pieces.ContainsKey(self))
            Assert.True(hidden == Hidden(view, v, North, expr, self), id + " view");
        if (hidden)
        {
            if (view.Pieces.ContainsKey(self))
                Assert.True(Assert.Throws<EvalError>(() => Eval(view, v, expr, self)).HiddenData, id);
            return;
        }
        Assert.Equal(value!.Value, Eval(view, v, expr, self).Number);
        Assert.Equal(value!.Value, Eval(full, v, expr, self).Number);
    }

    [Fact]
    public void Everything_held_is_never_hidden()
    {
        var all = new HashSet<string>(StringComparer.Ordinal) { "north", "north-boats", "south", "south-carts" };
        Assert.False(Hidden(State(Variant.Full), Variant.Full, all, $"attachedsum(Trucks, \"\", {Rel})", "nl1"));
        Assert.False(Hidden(State(Variant.Full), Variant.Full, null!, $"attachedsum(Trucks, \"\", {Rel})", "nl1"));
    }

    [Fact]
    public void Seen_by_names_the_sides_that_see_the_relation_call()
    {
        var s = State(Variant.Full);
        var pack = Pack(Variant.Full);
        var seen = AggregateVisibility.SeenBy(s, pack, Model(Variant.Full), pack.ById<FormulaDef>("muster")!, s.Pieces["nl1"]);
        Assert.Equal(new[] { "north", "north-boats" }, seen);
    }
}
