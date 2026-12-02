using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>B16 (wishlist 87): countpairs(Roll, lo, hi) counts the pairs of dice (1+2, 3+4, ...) whose sum is from lo to hi, as count() reads
/// single dice. Invented data (<see cref="RunnerFx"/>).</summary>
public class B16CountPairsTests
{
    private static VariableBinding In(string v) => new() { Variable = v, Kind = BindingKind.Input };

    private static VariableBinding Roll(string v, int count, string? countExpr = null) =>
        new() { Variable = v, Kind = BindingKind.Roll, DiceCount = count, DiceSides = 6, DiceCountExpr = countExpr };

    private static RulesPack Pack(string text, params VariableBinding[] bindings) =>
        RunnerFx.Pack(f => f with { Text = text, Bindings = bindings.ToList(), Outputs = new() });

    private static FormulaTrace Run(RulesPack pack, Dictionary<string, string>? typed = null, Dictionary<string, IReadOnlyList<int>>? pins = null,
        Dictionary<string, string>? overrides = null) =>
        RunnerFx.Runner(pack, (_, _) => throw new InvalidOperationException("rolled")).Run(RunnerFx.State(),
            RunnerFx.Req(typed: typed, rolls: pins, overrides: overrides));

    private static Dictionary<string, IReadOnlyList<int>> Pin(params int[] dice) => new() { ["R"] = dice };

    [Fact]
    public void Counts_pairs_in_roll_order()
    {
        // pairs: 1+2 = 3, 6+6 = 12, 4+3 = 7
        var t = Run(Pack("countpairs(R, 3, 7)", Roll("R", 6)), pins: Pin(1, 2, 6, 6, 4, 3));
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(2, t.Result!.Value.Number);
        Assert.Equal("countpairs(R, 3, 7) = 2", t.Working);
        Assert.Single(t.Rolls);   // one roll, as count()
        var both = Run(Pack("countpairs(R, 12, 12) * 10 + count(R, 6, 6)", Roll("R", 6)), pins: Pin(1, 2, 6, 6, 4, 3));
        Assert.Equal(12, both.Result!.Value.Number);
    }

    [Fact]
    public void Typed_dice_are_read_as_count_reads_them()
    {
        var t = Run(Pack("countpairs(R, 2, 4)", Roll("R", 4)), overrides: RunnerFx.D(("R", "1 1 5 6")));
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(1, t.Result!.Value.Number);
        var sum = Run(Pack("countpairs(R, 2, 4)", Roll("R", 4)), overrides: RunnerFx.D(("R", "13")));
        Assert.Equal("countpairs() needs each die of R: type them separated by spaces", sum.Error);
    }

    [Fact]
    public void Odd_dice_count_from_an_expression_is_a_run_error()
    {
        var t = Run(Pack("countpairs(R, 2, 12)", In("Planes"), Roll("R", 2, "Planes")), RunnerFx.D(("Planes", "3")), pins: Pin(1, 2, 3));
        Assert.Equal("countpairs() needs an even number of dice; R has 3", t.Error);
        Assert.Null(t.Result);
        var even = Run(Pack("countpairs(R, 2, 12)", In("Planes"), Roll("R", 2, "Planes")), RunnerFx.D(("Planes", "4")), pins: Pin(1, 2, 3, 4));
        Assert.Equal(2, even.Result!.Value.Number);
    }

    [Fact]
    public void Needs_a_roll_binding()
    {
        var t = Run(Pack("countpairs(MP, 1, 6)", In("MP")), RunnerFx.D(("MP", "4")));
        Assert.Equal("countpairs() needs a roll binding, not MP", t.Error);
    }
}
