using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>B22 #107: a victory condition reads holder(Holder, Prop) on the host's full state. Invented test data.</summary>
public class B22VictoryHolderTests
{
    private static RulesPack Pack(string condition) => new()
    {
        Format = 4,
        Sides = new() { new SideDef { Id = "blue", Name = "Blue" }, new SideDef { Id = "red", Name = "Red" } },
        Properties = new()
        {
            new PropertyDef { Id = "p-won", Name = "WonAt", Scope = PropertyScope.Holders, Default = 0, Visibility = Visibility.Private },
            new PropertyDef { Id = "p-flag", Name = "Flag", Scope = PropertyScope.Holders, Default = 2 },
        },
        Holders = new() { new HolderDef { Id = "h-blue", Name = "BlueRecord", SideId = "blue" } },
        Phases = new() { new PhaseDef { Id = "a", Name = "A" } },
        Victory = new() { new VictoryCondition { Id = "v1", Condition = condition, SideId = "blue" } },
    };

    private static readonly PhasePosition At = new(1, 1, "a", 0);

    private static GameState State()
    {
        var s = new GameState { GameId = "g" };
        s.Apply(new AdvancePhase(null, At, "", "A"));
        return s;
    }

    [Fact]
    public void Holder_value_ends_the_game_when_set()
    {
        var pk = Pack("holder(BlueRecord, WonAt) > 0");
        var s = State();
        string? warned = null;
        Assert.Null(GameEnd.Check(pk, s, At, "a", RunnerFx.Model, m => warned = m));
        Assert.Null(warned);
        s.Apply(new LedgerDelta(LedgerKey.Holder("h-blue"), "p-won", 0, 4, "manual", null, null, null, null));
        Assert.Equal("v1", GameEnd.Check(pk, s, At, "a", RunnerFx.Model, m => warned = m)?.Id);
        Assert.Null(warned);
    }

    [Fact]
    public void Holder_value_reads_default_when_unset() =>
        Assert.Equal("v1", GameEnd.Check(Pack("holder(BlueRecord, Flag) == 2"), State(), At, null, RunnerFx.Model, null)?.Id);

    [Fact]
    public void Holder_unknown_counts_as_not_met()
    {
        string? warned = null;
        Assert.Null(GameEnd.Check(Pack("holder(GreenRecord, Flag) == 2"), State(), At, null, RunnerFx.Model, m => warned = m));
        Assert.StartsWith("Victory condition 1 failed: ", warned);
    }
}
