using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.Vassal;
using static Quartermaster.Core.Tests.HiddenValuesTests;

namespace Quartermaster.Core.Tests;

/// <summary>B15 (wishlist 84): a line another side sees redacted carries a neutral formula id, so hidden runs of different formulas look
/// the same. Invented Riverland data.</summary>
public class B15RedactedFormulaIdTests
{
    private static readonly IReadOnlySet<string> SouthOnly = new HashSet<string> { South };
    private static readonly IReadOnlySet<string> NorthOnly = new HashSet<string> { North };
    private static ModuleModel Model => RunnerFx.Model;

    private static RulesPack TwoFormulas()
    {
        var pk = Pack();
        pk.RuleRefs.Add(new RuleRef { Id = "rr-a", Label = "Barge rule A" });
        pk.RuleRefs.Add(new RuleRef { Id = "rr-b", Label = "Barge rule B" });
        pk.Formulas.Add(new FormulaDef { Id = "f-barge-loaded", Name = "Barge", Text = "1", PrivateRolls = true, RuleRefId = "rr-a" });
        pk.Formulas.Add(new FormulaDef { Id = "f-barge-empty", Name = "Barge", Text = "1", PrivateRolls = true, RuleRefId = "rr-b" });
        return pk;
    }

    private static GameState TwoRuns()
    {
        var s = new GameState { GameId = "g1" };
        // A public value of North's depot written by each formula, stamped North: South sees the value but not the line.
        s.Apply(new LedgerDelta(LedgerKey.Holder(NorthDepot), "p-stores", 0, 1, "formula", "f-barge-loaded", "rr-a", null, "Stores 0 → 1", SideId: North));
        s.Apply(new LedgerDelta(LedgerKey.Holder(NorthDepot), "p-stores", 1, 2, "formula", "f-barge-empty", "rr-b", null, "Stores 1 → 2", SideId: North));
        // An output-less run's working line, stamped with its side and formula.
        s.Apply(new AddLogLine(LogKind.Calc, "Barge: 1 = 1", SideId: North, FormulaId: "f-barge-loaded") { AppliedRun = "f-barge-loaded" });
        s.Apply(new AddLogLine(LogKind.Calc, "Barge: 1 = 1", SideId: North, FormulaId: "f-barge-empty") { AppliedRun = "f-barge-empty" });
        s.Apply(new RollDice("Barge: R", 1, 6, new[] { 4 }, SideId: North) { FormulaId = "f-barge-loaded" });
        s.Apply(new RollDice("Barge: R", 1, 6, new[] { 2 }, SideId: North) { FormulaId = "f-barge-empty" });
        return s;
    }

    [Fact]
    public void Redacted_lines_of_two_formulas_carry_the_same_neutral_id()
    {
        var pk = TwoFormulas();
        var s = TwoRuns();
        var v = PlayerView.For(s, pk, Model, SouthOnly);
        var calc = v.Log.Where(l => l.Kind == LogKind.Calc).ToList();
        Assert.Equal(2, calc.Count);
        Assert.All(calc, l => Assert.Equal("Northern League ledger changed", l.Text));
        Assert.All(calc, l => Assert.Equal(LogKind.NoWorking, l.FormulaId));
        Assert.All(v.Log.Where(l => l.Kind == LogKind.Formula), l => Assert.Equal(LogKind.NoWorking, l.FormulaId));
        var dice = v.Log.Where(l => l.Kind == LogKind.Dice).ToList();
        Assert.Equal(2, dice.Count);
        Assert.All(dice, l => Assert.Equal("Northern League rolled dice", l.Text));
        Assert.All(dice, l => Assert.Equal(LogKind.NoWorking, l.FormulaId));
        var json = JsonSerializer.Serialize(v, QuartermasterJson.Options);
        Assert.DoesNotContain("f-barge-loaded", json);
        Assert.DoesNotContain("f-barge-empty", json);
        Assert.DoesNotContain("rr-a", json);
        Assert.DoesNotContain("rr-b", json);
    }

    [Fact]
    public void Redacted_dice_entries_stay_hidden_and_neutral()
    {
        var v = PlayerView.For(TwoRuns(), TwoFormulas(), Model, SouthOnly);
        Assert.Equal(2, v.DiceHistory.Count);
        Assert.All(v.DiceHistory, d => Assert.Empty(d.Results));
        Assert.All(v.DiceHistory, d => Assert.Equal("Northern League rolled dice", d.Purpose));
        Assert.All(v.DiceHistory, d => Assert.Equal(LogKind.NoWorking, d.FormulaId));
    }

    [Fact]
    public void Kept_history_entry_of_a_redacted_line_names_no_formula()
    {
        var pk = TwoFormulas();
        var v = PlayerView.For(TwoRuns(), pk, Model, SouthOnly);
        Assert.Equal(2, v.LedgerHistory.Count);   // a public value: the entries stay
        Assert.All(v.LedgerHistory, e => Assert.Equal(LogKind.NoWorking, e.FormulaId));
        Assert.All(v.LedgerHistory, e => Assert.Null(e.RuleRefId));
        Assert.All(v.LedgerHistory, e => Assert.Null(e.Working));
        Assert.Equal("hidden formula", Ledger.SourceLabel(v.LedgerHistory[0], pk));
    }

    [Fact]
    public void Own_view_and_full_state_keep_the_ids()
    {
        var pk = TwoFormulas();
        var s = TwoRuns();
        var own = PlayerView.For(s, pk, Model, NorthOnly);
        Assert.Equal(new[] { "f-barge-loaded", "f-barge-empty" }, own.Log.Where(l => l.Kind == LogKind.Calc).Select(l => l.FormulaId));
        Assert.All(own.Log.Where(l => l.Kind == LogKind.Formula), l => Assert.Null(l.FormulaId));   // a ledger line never had one
        Assert.Equal(new[] { "f-barge-loaded", "f-barge-empty" }, own.Log.Where(l => l.Kind == LogKind.Dice).Select(l => l.FormulaId));
        Assert.Equal(new[] { "f-barge-loaded", "f-barge-empty" }, own.DiceHistory.Select(d => d.FormulaId));
        Assert.Equal(new[] { 4 }, own.DiceHistory[0].Results);
        Assert.Equal(new[] { "rr-a", "rr-b" }, own.LedgerHistory.Select(e => e.RuleRefId));
        Assert.Equal("f-barge-loaded", s.Log.First(l => l.Kind == LogKind.Calc).FormulaId);
        Assert.Equal("f-barge-loaded", s.DiceHistory[0].FormulaId);
    }

    [Fact]
    public void A_view_filtered_again_still_hides()
    {
        // A neutral id is no formula of the pack: a roll with it is private, a working with it hidden (fail closed).
        var pk = TwoFormulas();
        var v = PlayerView.For(TwoRuns(), pk, Model, SouthOnly);
        v.IsPlayerView = false;
        var again = PlayerView.For(v, pk, Model, SouthOnly);
        Assert.All(again.DiceHistory, d => Assert.Empty(d.Results));
        Assert.All(again.Log.Where(l => l.Kind == LogKind.Dice), l => Assert.Equal("Northern League rolled dice", l.Text));
    }
}
