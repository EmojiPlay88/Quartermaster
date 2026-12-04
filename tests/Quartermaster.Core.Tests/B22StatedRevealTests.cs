using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>
/// B22 #112: a Reveal the owner states. The engine checks the stated value (or window) against the stored value and the margin, then logs
/// only what was stated; outside the margin the run fails with a text that names no value; only a player who sees the value may state it.
/// The random-window Reveal is unchanged. Invented data: Blue (<c>blue</c>) and Red (<c>red</c>).
/// </summary>
public class B22StatedRevealTests
{
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };

    private static RulesPack Pack(FormulaOutput output) => new()
    {
        Format = 4,
        Sides = new()
        {
            new SideDef { Id = "blue", Name = "Blue", UnitFilter = "startsWith(name(), \"Blue\")" },
            new SideDef { Id = "red", Name = "Red", UnitFilter = "startsWith(name(), \"Red\")" },
        },
        Properties = new()
        {
            new PropertyDef { Id = "str", Name = "Grade", Scope = PropertyScope.Pieces, Default = 2, Visibility = Visibility.Private },
            new PropertyDef { Id = "dummy", Name = "Dummy", Scope = PropertyScope.Pieces, Default = 0, Visibility = Visibility.Private },
            new PropertyDef { Id = "pub", Name = "Banner", Scope = PropertyScope.Pieces, Default = 4, Visibility = Visibility.Public },
        },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f", Name = "Declare", Text = "1",
                Bindings = new()
                {
                    new VariableBinding { Variable = "Told", Kind = BindingKind.Input, Min = 0, Max = 20 },
                    new VariableBinding { Variable = "Upto", Kind = BindingKind.Input, Min = 0, Max = 20, When = "Told >= 0" },
                    new VariableBinding { Variable = "Fake", Kind = BindingKind.Unit, Property = "dummy" },
                },
                Outputs = new() { output },
            },
        },
    };

    private static FormulaOutput Stated(string margin = "2", string? to = null) => new()
    {
        Action = OutputAction.Reveal, Target = OutputTarget.Unit, Property = "str", Margin = margin, Stated = "Told", StatedTo = to,
    };

    private static GameState State(double grade = 5, double dummy = 0)
    {
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "Blue Scout", str: grade);
        EffectFx.Add(s, "r1", "Red Guard", x: 160, str: 1);
        s.Ledgers[LedgerKey.Piece("b1")]["dummy"] = dummy;
        return s;
    }

    private static FormulaRunner Runner(RulesPack pack, List<(int, int)>? calls = null) =>
        new(pack, EffectFx.Model, (n, sides) => { calls?.Add((n, sides)); return Enumerable.Repeat(1, n).ToList(); });

    private static FormulaTrace Run(FormulaRunner runner, GameState s, string told, string? upto = null, IReadOnlySet<string>? pickSides = null)
    {
        var typed = new Dictionary<string, string> { ["Told"] = told };
        if (upto != null) typed["Upto"] = upto;
        return runner.Run(s, new RunRequest("f", "b1", typed, new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<int>>(),
            PickSides: pickSides));
    }

    private static List<string> Lines(IReadOnlyList<GameCommand> cmds) =>
        cmds.OfType<AddLogLine>().Where(l => l.Kind == LogKind.System).Select(l => l.Text).ToList();

    [Theory]
    [InlineData("5")]
    [InlineData("3")]
    [InlineData("7")]
    public void Stated_value_within_margin_is_shown_as_stated(string told)
    {
        var calls = new List<(int, int)>();
        var runner = Runner(Pack(Stated()), calls);
        var t = Run(runner, State(5), told, pickSides: Blue);
        Assert.Null(t.Error);
        Assert.Equal(new[] { $"Blue Scout: Grade {told}" }, Lines(runner.Commands(t, null)));
        Assert.Empty(calls);   // no window die is drawn
    }

    [Theory]
    [InlineData("8")]
    [InlineData("2")]
    public void Stated_value_outside_margin_is_refused_without_naming_it(string told)
    {
        var t = Run(Runner(Pack(Stated())), State(5), told, pickSides: Blue);
        Assert.Equal("The stated Grade is not allowed", t.Error);
        Assert.DoesNotContain("5", t.Error);
    }

    [Theory]
    [InlineData("4", "6", null)]
    [InlineData("5", "5", null)]
    [InlineData("3", "6", "The stated Grade is not allowed")]   // wider than the margin
    [InlineData("6", "8", "The stated Grade is not allowed")]   // does not hold the value
    [InlineData("6", "4", "The stated Grade is not allowed")]   // upside down
    public void Stated_window(string lo, string hi, string? error)
    {
        var pack = Pack(Stated(to: "Upto"));
        var runner = Runner(pack);
        var t = Run(runner, State(5), lo, hi, Blue);
        Assert.Equal(error, t.Error);
        if (error == null) Assert.Equal(new[] { $"Blue Scout: Grade between {lo} and {hi}" }, Lines(runner.Commands(t, null)));
    }

    [Fact]
    public void Only_a_player_who_sees_the_value_may_state_it()
    {
        var runner = Runner(Pack(Stated()));
        Assert.Equal("Only a player who sees this Grade can state it", Run(runner, State(5), "5", pickSides: Red).Error);
        Assert.Null(Run(runner, State(5), "5", pickSides: Blue).Error);
        Assert.Null(Run(runner, State(5), "5").Error);   // solo
        var redView = PlayerView.For(State(5), Pack(Stated()), EffectFx.Model, Red);
        Assert.Equal("Only a player who sees this Grade can state it", Run(runner, redView, "5").Error);
    }

    [Fact]
    public void A_dummy_is_revealed_like_any_counter()
    {
        // A dummy (stored Grade 0) may be stated as anything within a wide margin: the line is the same as a real counter's.
        var output = Stated(margin: "if(Fake == 1, 20, 2)");
        var real = Runner(Pack(output));
        var dummy = Runner(Pack(output));
        var t1 = Run(real, State(5, dummy: 0), "6", pickSides: Blue);
        var t2 = Run(dummy, State(0, dummy: 1), "6", pickSides: Blue);
        Assert.Null(t1.Error);
        Assert.Null(t2.Error);
        Assert.Equal(Lines(real.Commands(t1, null)), Lines(dummy.Commands(t2, null)));
    }

    [Fact]
    public void Random_window_reveal_unchanged()
    {
        var calls = new List<(int, int)>();
        var pack = Pack(Stated() with { Stated = null });
        var runner = Runner(pack, calls);
        var t = Run(runner, State(5), "1", pickSides: Blue);
        Assert.Null(t.Error);
        Assert.Equal(new[] { "Blue Scout: Grade between 5 and 7" }, Lines(runner.Commands(t, null)));
        Assert.Single(calls);
    }

    [Fact]
    public void Another_side_may_not_state_a_masked_counters_public_value()
    {
        var pack = Pack(Stated() with { Property = "pub" });
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "Blue Scout", traits: new[] { (EffectFx.Mask, "local;") });
        var runner = Runner(pack);
        Assert.Equal("Only a player who sees this Banner can state it", Run(runner, s, "4", pickSides: Red).Error);
        Assert.Null(Run(runner, s, "4", pickSides: Blue).Error);   // the owner sees through its own mask
    }

    [Fact]
    public void A_margin_over_data_hidden_from_the_owner_is_refused_before_it_is_read()
    {
        // B22 review I2: the margin counts Red's counters of Grade over 3 (Red's Private values, hidden from Blue, who states). Checked
        // against it, Blue's previews would tell that count. The refusal is the same whatever the count and names no value.
        var pack = Pack(Stated(margin: "if(countof(\"Grade > 3\") > 1, 20, 0)"));
        var runner = Runner(pack);
        var low = State(5);
        var high = State(5);
        high.Ledgers[LedgerKey.Piece("r1")]["str"] = 4;
        var outside = Run(runner, low, "9", pickSides: Blue).Error;
        var inside = Run(runner, high, "9", pickSides: Blue).Error;
        Assert.Equal("The margin for Grade cannot be used with a stated value", outside);
        Assert.Equal(outside, inside);
        Assert.Null(Run(runner, low, "5").Error);   // solo (no chooser, full state): nothing to probe
    }

    [Fact]
    public void A_masked_counters_stated_line_names_it_as_other_players_see_it_and_reaches_them()
    {
        // B22 review I3: the stated line of a masked counter uses the placeholder's name, so another side's view keeps it (a line with the
        // real name is dropped there, as the counter's name is hidden).
        var pack = Pack(Stated());
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "Blue Scout", str: 5, traits: new[] { (EffectFx.Mask, "blue;") });
        var runner = Runner(pack);
        var t = Run(runner, s, "6", pickSides: Blue);
        Assert.Null(t.Error);
        var cmds = runner.Commands(t, null);
        Assert.Equal(new[] { $"{PieceChoices.UnknownName}: Grade 6" }, Lines(cmds));
        foreach (var c in cmds) s.Apply(c);
        var redView = PlayerView.For(s, pack, EffectFx.Model, Red);
        Assert.Contains(redView.Log, l => l.Text == $"{PieceChoices.UnknownName}: Grade 6");
        Assert.DoesNotContain(redView.Log, l => l.Text.Contains("Blue Scout", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_masked_counters_random_window_line_names_it_as_other_players_see_it_and_reaches_them()
    {
        // B23: the random-window Reveal names a masked counter as I3 names a stated one, so the line reaches the sides it is masked from
        // (before B23 its real name made PlayerView drop it there).
        var pack = Pack(Stated() with { Stated = null });
        var s = new GameState { GameId = "g" };
        EffectFx.Add(s, "b1", "Blue Scout", str: 5, traits: new[] { (EffectFx.Mask, "blue;") });
        var runner = Runner(pack, new List<(int, int)>());
        var t = Run(runner, s, "1", pickSides: Blue);
        Assert.Null(t.Error);
        var cmds = runner.Commands(t, null);
        Assert.Equal(new[] { $"{PieceChoices.UnknownName}: Grade between 5 and 7" }, Lines(cmds));
        foreach (var c in cmds) s.Apply(c);
        var redView = PlayerView.For(s, pack, EffectFx.Model, Red);
        Assert.Contains(redView.Log, l => l.Text == $"{PieceChoices.UnknownName}: Grade between 5 and 7");
        Assert.DoesNotContain(redView.Log, l => l.Text.Contains("Blue Scout", StringComparison.OrdinalIgnoreCase));
    }
}
