using Quartermaster.Render;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

/// <summary>B20: the Workbench "Asks side" column's choices (a side, a side numbered by a global). Invented data.</summary>
public class AskChoicesTests
{
    private static RulesPack Pack() => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "lead", Name = "Lead", Scope = PropertyScope.Holders, Visibility = Visibility.Public },
            new PropertyDef { Id = "str", Name = "Strength", Scope = PropertyScope.Pieces },
            new PropertyDef { Id = "depot", Name = "Stock", Scope = PropertyScope.Holders, Holders = new() { "h-north" } },
        },
        Sides = new() { new SideDef { Id = "north", Name = "Northern League" }, new SideDef { Id = "south", Name = "Southern Compact" } },
    };

    [Fact]
    public void Choices_offer_sides_and_globals()
    {
        var items = AskChoices.Items(Pack(), new StartEntry { FormulaId = "f" });
        Assert.Equal(new[] { "(none)", "Northern League", "Southern Compact", "Side numbered by Lead" }, items);
    }

    [Fact]
    public void Text_and_apply_round_trip_each_choice()
    {
        var pack = Pack();
        var e = new StartEntry { FormulaId = "f" };
        Assert.Equal("(none)", AskChoices.Text(pack, e));
        Assert.True(AskChoices.TryApply(pack, e, "Side numbered by Lead", out var g));
        Assert.Equal("lead", g.AskSideFrom);
        Assert.Null(g.AskSideId);
        Assert.Equal("Side numbered by Lead", AskChoices.Text(pack, g));
        Assert.True(AskChoices.TryApply(pack, g, "Southern Compact", out var s));
        Assert.Equal("south", s.AskSideId);
        Assert.Null(s.AskSideFrom);
        Assert.True(AskChoices.TryApply(pack, s, "(none)", out var none));
        Assert.Null(none.AskSideId);
        Assert.Null(none.AskSideFrom);
        Assert.False(AskChoices.TryApply(pack, s, "Nobody", out _));
    }

    [Fact]
    public void A_missing_global_shows_as_missing()
    {
        var e = new StartEntry { FormulaId = "f", AskSideFrom = "gone" };
        Assert.Equal("(missing)", AskChoices.Text(Pack(), e));
        Assert.Contains("(missing)", AskChoices.Items(Pack(), e));
    }
}
