using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B20 #77: alliance() and phasealliance(). Invented sides: North Foot and North Carts in alliance "Upper Pact" (spelled two ways),
/// South with no alliance; phases of each side and one without a side.</summary>
public class AllianceFunctionTests
{
    private static PieceInstance Marked(string id, string side)
    {
        var type = SequenceEncoder.Encode(new[] { "mark;" + SequenceEncoder.Encode(new[] { "Side" }, ','), "piece;;;unit.svg;Rifle" }, '\t');
        return new PieceInstance { Id = id, TypeString = type, MapId = "Main Map", TraitStates = new() { side, "" } };
    }

    private static RulesPack Pack() => new()
    {
        Properties = new() { new PropertyDef { Id = "w", Name = "Weather", Scope = PropertyScope.Holders, Default = 1, Visibility = Visibility.Public } },
        Sides = new()
        {
            new SideDef { Id = "foot", Name = "North Foot", UnitFilter = "marker(\"Side\") == \"Red\"", AllianceId = "Upper Pact" },
            new SideDef { Id = "carts", Name = "North Carts", UnitFilter = "marker(\"Side\") == \"Pink\"", AllianceId = "  upper PACT " },
            new SideDef { Id = "south", Name = "South", UnitFilter = "marker(\"Side\") == \"Blue\"" },
        },
        Phases = new()
        {
            new PhaseDef { Id = "PF", Name = "Foot Move", SideId = "foot" },
            new PhaseDef { Id = "PC", Name = "Carts Move", SideId = "carts" },
            new PhaseDef { Id = "PS", Name = "South Move", SideId = "south" },
            new PhaseDef { Id = "PN", Name = "Weather" },
        },
    };

    private static GameState State(params PieceInstance[] pieces)
    {
        var s = new GameState();
        foreach (var p in pieces) s.Pieces[p.Id] = p;
        return s;
    }

    private static void At(GameState s, RulesPack pack, string phaseId) =>
        s.Position = new PhasePosition(1, 1, phaseId, pack.Phases.FindIndex(x => x.Id == phaseId));

    private static bool M(string expr, PieceInstance p, GameState s, RulesPack pack) => PieceFilter.Matches(expr, p, s, RunnerFx.Model, pack);

    [Fact]
    public void Alliance_names_the_canonical_alliance_or_the_side_id()
    {
        var pack = Pack();
        var foot = Marked("f", "Red");
        var cart = Marked("c", "Pink");
        var south = Marked("s", "Blue");
        var none = Marked("n", "Grey");
        var s = State(foot, cart, south, none);
        Assert.True(M("alliance() == \"Upper Pact\"", foot, s, pack));
        Assert.True(M("alliance() == \"Upper Pact\"", cart, s, pack));   // canonical text of the first side of the alliance
        Assert.True(M("alliance() == \"south\"", south, s, pack));        // no alliance: the side id
        Assert.True(M("alliance() == \"\"", none, s, pack));              // no side
    }

    [Fact]
    public void Phasealliance_follows_the_phase_side()
    {
        var pack = Pack();
        var cart = Marked("c", "Pink");
        var south = Marked("s", "Blue");
        var s = State(cart, south);
        Assert.True(M("phasealliance() == \"\"", cart, s, pack));   // before the start
        At(s, pack, "PF");
        Assert.True(M("phasealliance() == \"Upper Pact\"", cart, s, pack));
        Assert.True(M("alliance() == phasealliance()", cart, s, pack));   // an ally in the foot's phase
        Assert.False(M("side() == phaseside()", cart, s, pack));
        Assert.False(M("alliance() == phasealliance()", south, s, pack));
        At(s, pack, "PS");
        Assert.True(M("phasealliance() == \"south\"", south, s, pack));
        At(s, pack, "PN");
        Assert.True(M("phasealliance() == \"\"", south, s, pack));
    }

    [Fact]
    public void Phasealliance_reads_in_a_phase_condition_and_alliance_does_not()
    {
        var pack = Pack();
        var s = State();
        var at = new PhasePosition(1, 1, "PC", 1);
        Assert.Equal("Upper Pact", PhaseConditions.Evaluate(pack, s, "phasealliance()", at, null).Text);
        Assert.Throws<EvalError>(() => PhaseConditions.Evaluate(pack, s, "alliance()", at, null));
    }

    [Fact]
    public void Alliance_in_a_side_unit_filter_does_not_recurse()
    {
        var pack = Pack();
        pack.Sides[0] = pack.Sides[0] with { UnitFilter = "alliance() == \"Upper Pact\"" };
        var p = Marked("f", "Red");
        var s = State(p);
        Assert.Null(Ownership.SideOfPiece(p, s, pack));
    }

    [Fact]
    public void Formula_run_reads_alliance_of_its_unit()
    {
        var pack = Pack() with
        {
            Formulas = new() { new FormulaDef { Id = "f-ally", Name = "Ally test", Text = "if(alliance() == phasealliance(), 1, 0)" } },
        };
        var cart = Marked("c", "Pink");
        var s = State(cart);
        At(s, pack, "PF");
        var trace = RunnerFx.Runner(pack).Run(s, RunnerFx.Req("f-ally", "c"));
        Assert.Null(trace.Error);
        Assert.Equal(1, trace.Result!.Value.Number);
    }
}
