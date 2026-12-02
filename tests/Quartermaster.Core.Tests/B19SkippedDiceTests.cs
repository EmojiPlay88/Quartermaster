using System.Text.Json;
using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Core.Tests;

/// <summary>B19 #104: a die of a secret roll skipped by its "Only when" reads, in another side's view, exactly as a rolled one, so the
/// view does not tell which branch the run took. Invented data on the Places fixture (r1 a Red counter, Blue the other side).</summary>
public class B19SkippedDiceTests
{
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };

    /// <summary>"Fog crossing": First (1d6), Second (1d6, only when First is at least 4); the text reads Second only then.</summary>
    private static FormulaDef Crossing(bool privateRolls = true, string? countExpr = null) => new()
    {
        Id = "f-fog", Name = "Fog crossing", Text = "if(First >= 4, First + Second, First)", PrivateRolls = privateRolls,
        Bindings = new()
        {
            new VariableBinding { Variable = "First", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6 },
            new VariableBinding { Variable = "Second", Kind = BindingKind.Roll, DiceCount = 2, DiceSides = 6, When = "First >= 4", DiceCountExpr = countExpr },
        },
    };

    /// <summary>The full state after the formula ran on r1 for Red with First pinned to <paramref name="first"/>.</summary>
    private static GameState After(FormulaDef f, int first)
    {
        var pack = PlacesKit.Pack(f);
        var s = PlacesKit.State();
        var runner = new FormulaRunner(pack, PlacesKit.Model, (n, _) => Enumerable.Repeat(3, n).ToList());
        var t = runner.Run(s, new RunRequest(f.Id, "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>> { ["First"] = new[] { first } }));
        Assert.Null(t.Error);
        Assert.True(t.Result != null, string.Join("; ", t.Variables.Select(v => $"{v.Variable}:{v.Value}:{v.MissingReason}:{v.Skipped}:{v.Waiting}")));
        foreach (var c in runner.Commands(t, null, sideId: "red")) s.Apply(c);
        return s;
    }

    private static GameState View(GameState full, FormulaDef f, IReadOnlySet<string> held) => PlayerView.For(full, PlacesKit.Pack(f), PlacesKit.Model, held);

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, QuartermasterJson.Options);

    [Fact]
    public void Other_side_view_reads_the_same_whichever_branch_ran()
    {
        var f = Crossing();
        var rolled = View(After(f, 5), f, Blue);
        var skipped = View(After(f, 2), f, Blue);
        Assert.Equal(Json(rolled.Log), Json(skipped.Log));
        Assert.Equal(Json(rolled.DiceHistory), Json(skipped.DiceHistory));
        Assert.Equal(2, skipped.DiceHistory.Count);
        Assert.All(skipped.DiceHistory, d =>
        {
            Assert.Equal("Red rolled dice", d.Purpose);
            Assert.Empty(d.Results);
            Assert.Equal(0, d.Count);   // a redacted roll keeps no count either
            Assert.Equal(6, d.Sides);
            Assert.Equal(LogKind.NoWorking, d.FormulaId);
        });
        Assert.Equal(2, skipped.Log.Count(l => l.Kind == LogKind.Dice && l.Text == "Red rolled dice"));
    }

    [Fact]
    public void Owner_and_full_state_see_the_die_not_rolled()
    {
        var f = Crossing();
        var full = After(f, 2);
        Assert.Contains(full.Log, l => l.Kind == LogKind.Dice && l.Text == "Fog crossing: Second: not rolled" && l.FormulaId == "f-fog" && l.PieceId == "r1");
        var entry = full.DiceHistory.Single(d => d.Purpose == "Fog crossing: Second");
        Assert.Empty(entry.Results);
        Assert.Equal(2, entry.Count);
        Assert.Equal(6, entry.Sides);
        var red = View(full, f, Red);
        Assert.Contains(red.Log, l => l.Text == "Fog crossing: Second: not rolled");
        Assert.Contains(red.Log, l => l.Text == "Fog crossing: First: 1d6 = 2");
        // the order of the lines is the order of the dice: First, then Second
        var dice = full.Log.Where(l => l.Kind == LogKind.Dice).Select(l => l.Text).ToList();
        Assert.Equal(new[] { "Fog crossing: First: 1d6 = 2", "Fog crossing: Second: not rolled" }, dice);
    }

    [Fact]
    public void Count_expression_is_not_evaluated_for_a_skipped_die()
    {
        // The count expression rolls a die of its own when evaluated: a skipped Second rolls nothing more and records count 0.
        var f = Crossing(countExpr: "dice(1, 2)");
        var full = After(f, 2);
        Assert.Equal(0, full.DiceHistory.Single(d => d.Purpose == "Fog crossing: Second").Count);
        Assert.Equal(2, full.DiceHistory.Count);
        var f2 = Crossing(countExpr: "First");
        Assert.Equal(Json(View(After(f2, 5), f2, Blue).DiceHistory), Json(View(After(f2, 2), f2, Blue).DiceHistory));
    }

    [Fact]
    public void Formula_without_private_rolls_logs_no_skipped_die()
    {
        var f = Crossing(privateRolls: false);
        var full = After(f, 2);
        Assert.Single(full.DiceHistory);
        Assert.DoesNotContain(full.Log, l => l.Text.Contains("not rolled"));
        // and its rolls stay public with their counts
        Assert.Equal(1, View(full, f, Blue).DiceHistory.Single().Count);
    }

    [Fact]
    public void Skipped_roll_command_round_trips_and_old_rolls_keep_their_bytes()
    {
        var plain = Json<GameCommand>(new RollDice("Roll", 1, 6, new[] { 4 }));
        Assert.DoesNotContain("skipped", plain);
        var skip = Json<GameCommand>(new RollDice("Roll", 1, 6, Array.Empty<int>()) { Skipped = true });
        Assert.Contains("\"skipped\":true", skip.Replace(" ", ""));
        var back = Assert.IsType<RollDice>(JsonSerializer.Deserialize<GameCommand>(skip, QuartermasterJson.Options));
        Assert.True(back.Skipped);
        var full = After(Crossing(), 2);
        var again = JsonSerializer.Deserialize<GameState>(Json(full), QuartermasterJson.Options)!;
        Assert.Equal(Json(full.DiceHistory), Json(again.DiceHistory));
    }

    [Fact]
    public void Trace_lists_the_skipped_roll_at_its_place()
    {
        var pack = PlacesKit.Pack(Crossing());
        var t = new FormulaRunner(pack, PlacesKit.Model, (n, _) => Enumerable.Repeat(3, n).ToList()).Run(PlacesKit.State(),
            new RunRequest("f-fog", "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
                new Dictionary<string, IReadOnlyList<int>> { ["First"] = new[] { 1 } }));
        var s = Assert.Single(t.SkippedRolls);
        Assert.Equal(new SkippedRoll(1, "Fog crossing: Second", 2, 6), s);
        Assert.Single(t.Rolls);
    }
}
