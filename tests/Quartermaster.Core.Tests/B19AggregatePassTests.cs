using System.Diagnostics;
using Quartermaster.Core;
using Quartermaster.Rules;
using Xunit.Abstractions;
using static Quartermaster.Core.Tests.AggregateMaskingFixture;

namespace Quartermaster.Core.Tests;

/// <summary>B19 #88: one tracked pass shared by every aggregate call of a viewer with the same filter and scope, and a shared verdict cache
/// per state. The verdicts and SeenBy must equal the per-call passes of B11 for every viewer. Invented Riverland data (the B11 fixture).</summary>
public class B19AggregatePassTests(ITestOutputHelper output)
{
    private static string Q(string filter) => "\"" + Esc(filter) + "\"";

    /// <summary>The fixture pack plus two computed properties: Haul (Public, reads the Private Reserve, so Private) and Spare (Public,
    /// applies only where Reserve is above 2).</summary>
    private static RulesPack PackPlus(Variant v)
    {
        var p = Pack(v);
        p.Properties.Add(new PropertyDef { Id = "haul", Name = "Haul", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Expr = "Trucks + Reserve" });
        p.Properties.Add(new PropertyDef { Id = "spare", Name = "Spare", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Expr = "Trucks", AppliesTo = "Reserve > 2" });
        return p;
    }

    private static readonly string[] Filters =
    {
        "", P, "side() == \"Southern Compact\"", "Reserve > 4", "Trucks > 2", "side() == \"Northern League\" and Reserve > 2",
        "Reserve > 2 and side() == \"Northern League\"", "lookup(SideAlliance, side(), \"Alliance\") == 1", "name() == \"SC 1\"", "has(Reserve)",
        "Trucks > 1 or side() == \"Southern Carts\"", "nosuch > 1",
    };

    private static IEnumerable<string> Calls()
    {
        foreach (var f in Filters)
        {
            var q = ", " + Q(f);   // "" matches every counter
            foreach (var prop in new[] { "Trucks", "Reserve", "Tally", "Haul", "Spare" })
            {
                yield return $"sum({prop}{q})";
                yield return $"maxof({prop}{q})";
                yield return $"hexsum({prop}{q})";
            }
            yield return $"countof({Q(f)})";
            yield return $"hexcount({Q(f)})";
        }
    }

    private static IEnumerable<IReadOnlySet<string>> Viewers(RulesPack pack)
    {
        foreach (var side in pack.Sides) yield return SideFacts.Held(pack, new[] { side.Id })!;
        yield return new HashSet<string>(StringComparer.Ordinal);
        yield return new HashSet<string>(StringComparer.Ordinal) { "north" };   // not closed: a set as a caller may pass it
        yield return new HashSet<string>(StringComparer.Ordinal) { "north", "south" };
    }

    /// <summary>Every call's verdict on <paramref name="s"/> for a viewer: all calls in one cache (shared passes), or ungrouped.</summary>
    private static List<bool> Verdicts(GameState s, RulesPack pack, Variant v, IReadOnlySet<string> held, string? self, bool ungrouped)
    {
        AggregateVisibility.UngroupedForTest = ungrouped;
        try
        {
            var cache = new AggregateVisibility.Cache(s, pack, Model(v));
            var me = self != null && s.Pieces.TryGetValue(self, out var p) ? p : null;
            return Calls().Select(c =>
            {
                var (fn, prop, filter) = Call(c);
                return AggregateVisibility.Hidden(s, pack, Model(v), held, fn, prop, filter, me, cache);
            }).ToList();
        }
        finally { AggregateVisibility.UngroupedForTest = false; }
    }

    [Theory]
    [InlineData(Variant.Full)]
    [InlineData(Variant.Captive)]
    [InlineData(Variant.OwnedOnly)]
    [InlineData(Variant.NoHide)]
    public void Shared_pass_verdicts_equal_per_call_verdicts(Variant v)
    {
        var pack = PackPlus(v);
        var full = State(v);
        var compared = 0;
        var hidden = 0;
        foreach (var held in Viewers(pack))
        {
            var view = PlayerView.For(full, pack, Model(v), held);
            foreach (var s in new[] { full, view })
                foreach (var self in new[] { null, "nl1", "sc1", "crate", "nb1" })
                {
                    var grouped = Verdicts(s, pack, v, held, self, ungrouped: false);
                    var single = Verdicts(s, pack, v, held, self, ungrouped: true);
                    Assert.Equal(single, grouped);
                    compared += single.Count;
                    hidden += single.Count(x => x);
                }
        }
        output.WriteLine($"{v}: {compared} verdicts, {hidden} hidden");
        Assert.True(hidden > 0 && hidden < compared, "the sample has both answers");
    }

    [Theory]
    [InlineData(Variant.Full)]
    [InlineData(Variant.Captive)]
    [InlineData(Variant.NoHide)]
    public void Shared_pass_SeenBy_equals_per_call_SeenBy(Variant v)
    {
        var pack = PackPlus(v);
        var full = State(v);
        var texts = new[]
        {
            $"sum(Trucks, {Q(P)}) + sum(Reserve, {Q(P)}) + countof({Q(P)}) + hexsum(Trucks, {Q(P)})",
            $"sum(Reserve, {Q("Reserve > 2 and side() == \"Northern League\"")}) + sum(Trucks, {Q("Reserve > 2 and side() == \"Northern League\"")})",
            $"sum(Spare, {Q(P)}) + sum(Haul, {Q(P)}) + sum(Trucks)",
            $"countof({Q("side() == \"Southern Compact\"")}) + sum(Trucks, {Q("side() == \"Southern Compact\"")})",
        };
        foreach (var text in texts)
            foreach (var self in new[] { null, "nl1", "sc1" })
            {
                var f = Formula("t", "T", text);
                var me = self == null ? null : full.Pieces[self];
                AggregateVisibility.UngroupedForTest = true;
                IReadOnlyList<string>? single;
                try { single = AggregateVisibility.SeenBy(full, pack, Model(v), f, me); }
                finally { AggregateVisibility.UngroupedForTest = false; }
                var grouped = AggregateVisibility.SeenBy(full, pack, Model(v), f, me);
                Assert.Equal(single ?? Array.Empty<string>(), grouped ?? Array.Empty<string>());
                Assert.Equal(single == null, grouped == null);
            }
    }

    [Fact]
    public void Calls_sharing_a_filter_and_scope_share_one_pass()
    {
        var pack = PackPlus(Variant.Full);
        var full = State(Variant.Full);
        var cache = new AggregateVisibility.Cache(full, pack, Model(Variant.Full));
        AggregateVisibility.Passes = 0;
        foreach (var c in new[] { $"sum(Trucks, {Q(P)})", $"sum(Reserve, {Q(P)})", $"maxof(Haul, {Q(P)})", $"countof({Q(P)})" })
        {
            var (fn, prop, filter) = Call(c);
            AggregateVisibility.Hidden(full, pack, Model(Variant.Full), North, fn, prop, filter, null, cache);
        }
        Assert.Equal(1, AggregateVisibility.Passes);   // one filter, one scope
        var (f2, p2, x2) = Call($"sum(Trucks, {Q("Trucks > 2")})");
        AggregateVisibility.Hidden(full, pack, Model(Variant.Full), North, f2, p2, x2, null, cache);
        Assert.Equal(2, AggregateVisibility.Passes);   // another filter: its own pass
        var (f3, p3, x3) = Call($"hexsum(Trucks, {Q(P)})");
        AggregateVisibility.Hidden(full, pack, Model(Variant.Full), North, f3, p3, x3, full.Pieces["nl1"], cache);
        Assert.Equal(3, AggregateVisibility.Passes);   // another scope
    }

    [Fact]
    public void Shared_cache_is_reused_until_a_command_changes_the_state()
    {
        var pack = PackPlus(Variant.Full);
        var full = State(Variant.Full);
        var model = Model(Variant.Full);
        var (fn, prop, filter) = Call($"sum(Trucks, {Q("Trucks > 5")})");
        Assert.Same(AggregateVisibility.Shared(full, pack, model), AggregateVisibility.Shared(full, pack, model));
        Assert.NotSame(AggregateVisibility.Shared(full, pack, model), AggregateVisibility.Shared(State(Variant.Full), pack, model));
        Assert.NotSame(AggregateVisibility.Shared(full, pack, model), AggregateVisibility.Shared(full, PackPlus(Variant.Full), model));
        var cache = AggregateVisibility.Shared(full, pack, model);
        AggregateVisibility.Passes = 0;
        Assert.True(AggregateVisibility.Hidden(full, pack, model, North, fn, prop, filter, null, cache));   // a masked SC counter may match
        AggregateVisibility.Hidden(full, pack, model, North, fn, prop, filter, null, AggregateVisibility.Shared(full, pack, model));
        Assert.Equal(1, AggregateVisibility.Passes);
        // a command changes the state: the shared cache works it out again on the new data
        full.Apply(new LedgerDelta(LedgerKey.Piece("nl2"), "trucks", 2, 9, "manual", null, null, null, null));
        AggregateVisibility.Hidden(full, pack, model, North, fn, prop, filter, null, AggregateVisibility.Shared(full, pack, model));
        Assert.Equal(2, AggregateVisibility.Passes);
    }

    [Fact]
    public void Shared_cache_keeps_one_viewer_per_held_set_however_many_set_objects_ask()
    {
        var pack = PackPlus(Variant.Full);
        var full = State(Variant.Full);
        var model = Model(Variant.Full);
        var f = Formula("t", "T", $"sum(Trucks, {Q(P)})");
        var cache = AggregateVisibility.Shared(full, pack, model);
        var (fn, prop, filter) = Call($"sum(Trucks, {Q(P)})");
        for (var i = 0; i < 200; i++)
        {
            AggregateVisibility.Hidden(full, pack, model, new HashSet<string>(North, StringComparer.Ordinal), fn, prop, filter, null, cache);
            AggregateVisibility.SeenBy(full, pack, model, f, null);   // a new held set per side per call
        }
        Assert.True(cache.ViewerCount <= pack.Sides.Count + 1, $"{cache.ViewerCount} viewers");
    }

    // ---- performance ----

    private static readonly string[] Locations = { "A1", "B1", "C1", "A2", "B2", "C2", "A3", "B3", "C3" };

    /// <summary>1300 invented counters: 325 per prefix over Riverland A1..C3 and the charts (each side's own chart every 7th), every 10th SC masked.</summary>
    private static GameState Big()
    {
        var s = new GameState { Players = State(Variant.Full).Players };
        foreach (var prefix in new[] { "NL", "NB", "SC", "SK" })
            for (var i = 0; i < 325; i++)
            {
                var chart = i % 7 == 0 ? (prefix is "NL" or "NB" ? "North Chart" : "South Chart") : null;
                var masked = prefix == "SC" && i % 10 == 0;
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

    /// <summary>A formula reading six whole-game sums over one filter (an own-pact filter whose Private reads come after its side() test):
    /// the dialog's masking verdicts for the North player and the run's SeenBy for every side, per recalc. Before B19 each call was its own
    /// pass (6 for the masking, 6 per alliance for SeenBy); now one per viewer, and none again on an unchanged state. Budgets are generous
    /// (loaded CI runners); the speed-up is measured against the per-call passes in the same run.</summary>
    [Fact]
    public void Perf_six_sums_1300Pieces()
    {
        var pack = PackPlus(Variant.Full);
        var model = Model(Variant.Full);
        var full = Big();
        var own = "(" + P + ") and Reserve >= 0";
        var text = string.Join(" + ", new[] { "Trucks", "Reserve", "Tally", "Trucks", "Reserve", "Tally" }
            .Select((prop, i) => (i % 2 == 0 ? "sum" : "maxof") + $"({prop}, {Q(own)})"));
        var f = Formula("six", "Six sums", text);
        var calls = Quartermaster.Rules.FormulaVariables.AggregateReads(f);
        Assert.Equal(6, calls.Count);

        List<bool> Recalc(AggregateVisibility.Cache? masking)
        {
            var cache = masking ?? new AggregateVisibility.Cache(full, pack, model);
            var verdicts = calls.Select(c => AggregateVisibility.Hidden(full, pack, model, North, c.Function, c.Property, c.Filter, null, cache)).ToList();
            AggregateVisibility.SeenBy(full, pack, model, f, null, masking);
            return verdicts;
        }

        AggregateVisibility.UngroupedForTest = true;
        List<bool> before;
        int beforePasses;
        double perCall;
        try
        {
            before = Recalc(null);
            AggregateVisibility.Passes = 0;
            Recalc(null);
            beforePasses = AggregateVisibility.Passes;
            perCall = BestOf5(() => Recalc(null));
        }
        finally { AggregateVisibility.UngroupedForTest = false; }

        Assert.All(before, hidden => Assert.False(hidden));   // the North player's own-pact sums: visible
        Assert.Equal(before, Recalc(null));
        AggregateVisibility.Passes = 0;
        Recalc(null);
        var afterPasses = AggregateVisibility.Passes;
        var shared = BestOf5(() => Recalc(null));
        var shared0 = AggregateVisibility.Shared(full, pack, model);
        Recalc(shared0);
        AggregateVisibility.Passes = 0;
        var cached = BestOf5(() => Recalc(AggregateVisibility.Shared(full, pack, model)));
        output.WriteLine($"per call {perCall:0.0} ms ({beforePasses} passes), shared pass {shared:0.0} ms ({afterPasses} passes), unchanged state {cached:0.00} ms");
        Assert.Equal(13, beforePasses);   // 6 calls for North, 6 for its alliance in SeenBy, and the first hidden call of the other alliance
        Assert.Equal(3, afterPasses);     // one per viewer
        Assert.Equal(0, AggregateVisibility.Passes);
        // B23: each counter's side is now worked out once per cache, a fixed cost both paths pay, so the margin is smaller than B19's 2x
        // (about 2.7x locally, 1.6x on a CI runner); the pass counts above pin the grouping itself
        Assert.True(shared * 1.25 < perCall, $"shared {shared:0.0} ms against per call {perCall:0.0} ms");
        Assert.True(shared < 400, $"shared {shared:0.0} ms");
        Assert.True(cached < 50, $"cached {cached:0.00} ms");
    }
}
