using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B15 (wishlist 102): runs() on a piece whose run count a view refuses (another side's, no side's, no piece) is a hidden read, so a
/// guard over it is the host's. Invented PhaseFixture pack; temp roots only.</summary>
public class B15RunsGuardTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b15runs-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };

    public B15RunsGuardTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    /// <summary>"Drill" may run once a turn on its piece (a precondition); "Patrol" asks a number only when it ran less than twice.</summary>
    private static readonly FormulaDef Drill = new()
    {
        Id = "f-drill", Name = "Drill", Text = "1", Precondition = "runs(\"f-drill\", \"turn\") < 1",
    };

    private static readonly FormulaDef Patrol = new()
    {
        Id = "f-patrol", Name = "Patrol", Text = "N",
        Bindings = new() { new VariableBinding { Variable = "N", Kind = BindingKind.Input, When = "runs(\"f-patrol\") < 2" } },
    };

    private static readonly FormulaDef Plain = new() { Id = "f-plain", Name = "Plain", Text = "2" };

    private ModuleSession Open()
    {
        var fx = PhaseFixture.Module();
        _fixtures.Add(fx);
        var s = ModuleSession.Open(fx.Build(), Path.Combine(_tmp, "cache"), Path.Combine(_tmp, "root"));
        _sessions.Add(s);
        s.LoadSetup(s.Model.Setups[0], Difficulty.Hardcore);
        s.NewRules("t");
        s.UpdateRules(_ => { var p = PhaseFixture.Pack(s.Archive.Sha256); return p with { Formulas = p.Formulas.Concat(new[] { Drill, Patrol, Plain }).ToList() }; });
        return s;
    }

    private static HashSet<string> Hidden(ModuleSession s, GameState state, FormulaDef f, string? pieceId, IReadOnlySet<string>? sides) =>
        FormulaMasking.HiddenVariables(s.Rules!, s.Model, state, f, pieceId, sides);

    [Fact]
    public void Runs_on_another_sides_piece_is_a_host_guard()
    {
        var s = Open();
        var hidden = Hidden(s, s.Game!.State, Drill, PhaseFixture.RedOne, Blue);
        Assert.Contains(FormulaMasking.RunsCallInput, hidden);
        Assert.Contains(FormulaMasking.PreconditionGuard, FormulaMasking.GuardsOnHidden(Drill, hidden));
        var patrol = Hidden(s, s.Game.State, Patrol, PhaseFixture.RedOne, Blue);
        Assert.Contains("N", FormulaMasking.GuardsOnHidden(Patrol, patrol));
    }

    [Fact]
    public void Runs_on_own_piece_is_not_hidden()
    {
        var s = Open();
        var hidden = Hidden(s, s.Game!.State, Drill, PhaseFixture.BlueOne, Blue);
        Assert.Empty(hidden);
        Assert.Empty(FormulaMasking.GuardsOnHidden(Drill, hidden));
        Assert.Empty(Hidden(s, s.Game.State, Patrol, PhaseFixture.BlueOne, Blue));
    }

    [Fact]
    public void Runs_without_a_run_piece_is_hidden_and_solo_sees_everything()
    {
        var s = Open();
        Assert.Contains(FormulaMasking.RunsCallInput, Hidden(s, s.Game!.State, Drill, null, Blue));
        Assert.Empty(Hidden(s, s.Game.State, Drill, PhaseFixture.RedOne, null));   // solo
        Assert.Empty(Hidden(s, s.Game.State, Drill, PhaseFixture.RedOne, new HashSet<string> { "red", "blue" }));
    }

    [Fact]
    public void A_formula_without_runs_is_unchanged()
    {
        var s = Open();
        Assert.Empty(Hidden(s, s.Game!.State, Plain, PhaseFixture.RedOne, Blue));
    }

    [Fact]
    public void Guest_view_agrees_with_the_host()
    {
        // The guest masks on its own view; the host masks the guest's intent on the full state: the same verdict.
        var s = Open();
        var view = PlayerView.For(s.Game!.State, s.Rules, s.Model, Blue);
        Assert.Equal(Hidden(s, s.Game.State, Drill, PhaseFixture.RedOne, Blue), Hidden(s, view, Drill, PhaseFixture.RedOne, Blue));
        Assert.Equal(Hidden(s, s.Game.State, Drill, PhaseFixture.BlueOne, Blue), Hidden(s, view, Drill, PhaseFixture.BlueOne, Blue));
    }

    // ---- review I1 (#99): a Global-only computed property read through another holder stays hidden ----

    [Fact]
    public void Holder_read_through_a_global_only_computed_is_masked_for_the_other_side()
    {
        var s = Open();
        s.UpdateRules(p => p with
        {
            Holders = p.Holders.Append(new HolderDef { Id = "redcamp", Name = "RedCamp", SideId = "red" }).ToList(),
            Properties = p.Properties.Concat(new[]
            {
                new PropertyDef { Id = "camp-fuel", Name = "CampFuel", Scope = PropertyScope.Holders, Visibility = Visibility.Private },
                new PropertyDef { Id = "gauge", Name = "Gauge", Scope = PropertyScope.Holders, Visibility = Visibility.Public, Expr = "CampFuel",
                    Holders = new() { HolderDef.GlobalId } },
                new PropertyDef { Id = "twice", Name = "Twice", Scope = PropertyScope.Holders, Visibility = Visibility.Public, Expr = "Gauge * 2" },
            }).ToList(),
            Formulas = p.Formulas.Append(new FormulaDef { Id = "f-peek", Name = "Peek", Text = "holder(RedCamp, Twice)" }).ToList(),
        });
        s.Game!.Execute(new LedgerDelta(LedgerKey.Holder("redcamp"), "camp-fuel", 0, 4747, "manual", null, null, null, null));
        var pack = s.Rules!;
        // online guest / host masking of a Blue run: holder(RedCamp, Twice) reads Red's Private fuel, so the formula is masked
        Assert.Contains(FormulaMasking.HolderCallInput, Hidden(s, s.Game.State, pack.ById<FormulaDef>("f-peek")!, PhaseFixture.BlueOne, Blue));
        // hot-seat ledger column: Red's camp value of Twice is hidden from Blue
        Assert.True(HiddenValues.HolderValueHidden(s.Game.State, pack, "redcamp", pack.ById<PropertyDef>("twice"), Blue.Contains));
        Assert.DoesNotContain("4747", System.Text.Json.JsonSerializer.Serialize(PlayerView.For(s.Game.State, pack, s.Model, Blue), QuartermasterJson.Options));
    }
}
