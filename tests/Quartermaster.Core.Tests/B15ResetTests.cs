using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B15: a reset to a value (wishlist 98, <see cref="PropertyDef.ResetTo"/>) and the reset line naming only what was reset
/// (wishlist 101). Invented Riverland data.</summary>
public class B15ResetTests
{
    private static ModuleModel Model => PlacesFixture.Model;

    /// <summary>Dawn resets Spotted (Public), Load (Private) and Record (Public, to Cap + 10 on North's boats); Dusk resets Tide (a Public
    /// Global); Noon resets nothing.</summary>
    private static RulesPack Pack(string? recordTo = "Cap + 10") => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "north", Name = "North", UnitFilter = "startsWith(name(), \"North\")" },
            new SideDef { Id = "south", Name = "South", UnitFilter = "startsWith(name(), \"South\")" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "p-spot", Name = "Spotted", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, ResetAt = new() { "dawn" } },
            new PropertyDef { Id = "p-load", Name = "Load", Scope = PropertyScope.Pieces, Visibility = Visibility.Private, ResetAt = new() { "dawn" } },
            new PropertyDef
            {
                Id = "p-rec", Name = "Record", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, ResetAt = new() { "dawn" },
                ResetTo = recordTo, AppliesTo = "startsWith(name(), \"North\")",
            },
            new PropertyDef { Id = "p-cap", Name = "Cap", Scope = PropertyScope.Pieces, Visibility = Visibility.Public, Default = 5 },
            new PropertyDef { Id = "p-tide", Name = "Tide", Scope = PropertyScope.Holders, Visibility = Visibility.Public, ResetAt = new() { "dusk" } },
        },
        Phases = new()
        {
            new PhaseDef { Id = "dawn", Name = "Dawn" },
            new PhaseDef { Id = "noon", Name = "Noon" },
            new PhaseDef { Id = "dusk", Name = "Dusk" },
        },
    };

    private static PhaseDef Phase(RulesPack pk, string id) => pk.ById<PhaseDef>(id)!;

    /// <summary>n1 "North Barge" (Cap 7), n2 "North Raft", s1 "South Barge".</summary>
    private static GameState State()
    {
        var s = new GameState { GameId = "g1" };
        var map = PlacesFixture.MapOf("Riverside");
        s.Pieces["n1"] = PlacesKit.Unit("n1", "North Barge", "", map, PlacesFixture.At("Riverside", "0303"));
        s.Pieces["n2"] = PlacesKit.Unit("n2", "North Raft", "", map, PlacesFixture.At("Riverside", "0304"));
        s.Pieces["s1"] = PlacesKit.Unit("s1", "South Barge", "", map, PlacesFixture.At("Riverside", "0505"));
        Set(s, "n1", "p-cap", 7);
        return s;
    }

    private static void Set(GameState s, string piece, string prop, double v) =>
        s.Apply(new LedgerDelta(LedgerKey.Piece(piece), prop, 0, v, "manual", null, null, null, null));

    private static double? Get(GameState s, string piece, string prop) => Ledger.Get(s, LedgerKey.Piece(piece), prop);

    private static List<string> SystemLines(GameState s) => s.Log.Where(l => l.Kind == LogKind.System).Select(l => l.Text).ToList();

    [Fact]
    public void No_command_for_a_phase_without_resets()
    {
        var pk = Pack();
        Assert.Null(ResetPlan.Build(State(), pk, Model, Phase(pk, "noon")));
    }

    [Fact]
    public void Reset_to_sets_every_applying_piece_from_the_state_before()
    {
        var pk = Pack();
        var s = State();
        Set(s, "n1", "p-rec", 3);
        Set(s, "s1", "p-rec", 4);   // South's boat: Record does not apply, so its value is deleted
        var cmd = ResetPlan.Build(s, pk, Model, Phase(pk, "dawn"))!;
        s.Apply(cmd);
        Assert.Equal(17, Get(s, "n1", "p-rec"));
        Assert.Equal(15, Get(s, "n2", "p-rec"));   // Cap's Default
        Assert.Null(Get(s, "s1", "p-rec"));
        Assert.Equal(7, Get(s, "n1", "p-cap"));   // not reset
    }

    [Fact]
    public void Reset_line_names_held_values_hidden_ones_always_and_reset_to()
    {
        var pk = Pack();
        var s = State();
        Set(s, "n1", "p-spot", 1);
        s.Apply(ResetPlan.Build(s, pk, Model, Phase(pk, "dawn"))!);
        Assert.Contains("Dawn: reset Spotted, Load, Record (to Cap + 10)", SystemLines(s));
        Assert.Null(Get(s, "n1", "p-spot"));

        // Spotted held nothing now: not named. Load (Private) is named whether or not a value was held, so the line tells no seat whether
        // another side's piece held one.
        s.Apply(ResetPlan.Build(s, pk, Model, Phase(pk, "dawn"))!);
        Assert.Equal("Dawn: reset Load, Record (to Cap + 10)", SystemLines(s)[^1]);
        Set(s, "s1", "p-load", 2);
        s.Apply(ResetPlan.Build(s, pk, Model, Phase(pk, "dawn"))!);
        Assert.Equal("Dawn: reset Load, Record (to Cap + 10)", SystemLines(s)[^1]);
        Assert.Null(Get(s, "s1", "p-load"));
    }

    [Fact]
    public void Nothing_held_logs_no_line_but_still_runs_the_reset()
    {
        var pk = Pack();
        var s = State();
        var before = s.Log.Count;
        var cmd = ResetPlan.Build(s, pk, Model, Phase(pk, "dusk"));
        Assert.NotNull(cmd);
        Assert.Equal("", cmd!.Text);
        Assert.Equal(new[] { "p-tide" }, cmd.PropertyIds);
        s.Apply(cmd);
        Assert.Equal(before, s.Log.Count);

        s.Apply(new LedgerDelta(LedgerKey.Holder(HolderDef.GlobalId), "p-tide", 0, 3, "manual", null, null, null, null));
        s.Apply(ResetPlan.Build(s, pk, Model, Phase(pk, "dusk"))!);
        Assert.Equal("Dusk: reset Tide", SystemLines(s)[^1]);
        Assert.Null(Ledger.Get(s, LedgerKey.Holder(HolderDef.GlobalId), "p-tide"));
    }

    [Fact]
    public void Reset_to_error_deletes_with_a_warning()
    {
        var pk = Pack("\"high\"");   // text, not a number
        var s = State();
        Set(s, "n1", "p-rec", 3);
        var log = new DiagnosticLog();
        s.Apply(ResetPlan.Build(s, pk, Model, Phase(pk, "dawn"), log)!);
        Assert.Null(Get(s, "n1", "p-rec"));
        Assert.Null(Get(s, "n2", "p-rec"));
        Assert.Single(log.Items, e => e.Message.Contains("Reset value of \"Record\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Old_reset_command_keeps_bytes_and_replays()
    {
        const string old = "{\"$t\":\"resetProperties\",\"propertyIds\":[\"p-spot\"],\"text\":\"Dawn: reset Spotted\",\"at\":null,\"who\":null}";
        var cmd = JsonSerializer.Deserialize<GameCommand>(old, QuartermasterJson.Options)!;
        Assert.Equal(old, JsonSerializer.Serialize(cmd, QuartermasterJson.Options));
        var s = State();
        s.Apply(cmd);
        Assert.Equal("Dawn: reset Spotted", SystemLines(s)[^1]);
        // a new command with values round-trips them
        var pk = Pack();
        var made = ResetPlan.Build(State(), pk, Model, Phase(pk, "dawn"))!;
        var json = JsonSerializer.Serialize<GameCommand>(made, QuartermasterJson.Options);
        Assert.Contains("\"values\"", json);
        var back = (ResetProperties)JsonSerializer.Deserialize<GameCommand>(json, QuartermasterJson.Options)!;
        Assert.Equal(made.Values!.Count, back.Values!.Count);
    }

    [Fact]
    public void Game_over_hides_nothing_so_only_held_values_are_named()
    {
        var pk = Pack(recordTo: null);
        var s = State();
        s.Apply(new EndGame("North holds the river", new[] { "north" }, null));
        s.Apply(ResetPlan.Build(s, pk, Model, Phase(pk, "dawn"))!);
        Assert.DoesNotContain(SystemLines(s), l => l.StartsWith("Dawn:", StringComparison.Ordinal));
    }
}
