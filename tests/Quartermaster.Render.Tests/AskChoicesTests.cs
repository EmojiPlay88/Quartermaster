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
        Assert.Equal(new[] { "(none)", "Northern League", "Southern Compact", "Each unit's own side", "Side numbered by Lead" }, items);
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

    [Fact]
    public void Each_unit_own_side_sets_ask_owner_and_clears_the_others()
    {
        var pack = Pack();
        var e = new StartEntry { FormulaId = "f", ForEach = ForEachMode.Units, AskSideId = "north" };
        Assert.True(AskChoices.TryApply(pack, e, "Each unit's own side", out var o));
        Assert.True(o.AskOwner);
        Assert.Null(o.AskSideId);
        Assert.Equal("Each unit's own side", AskChoices.Text(pack, o));
        Assert.True(AskChoices.TryApply(pack, o, "Side numbered by Lead", out var g));
        Assert.False(g.AskOwner);
        Assert.Equal("lead", g.AskSideFrom);
    }

    [Fact]
    public void Clashing_names_get_their_id_so_each_choice_keeps_its_own_target()
    {
        var pack = Pack() with
        {
            Properties = Pack().Properties.Append(new PropertyDef { Id = "lead2", Name = "Lead", Scope = PropertyScope.Holders }).ToList(),
            Sides = new() { new SideDef { Id = "odd", Name = "Each unit's own side" }, new SideDef { Id = "south", Name = "Southern Compact" } },
        };
        var items = AskChoices.Items(pack, new StartEntry { FormulaId = "f" });
        Assert.Equal(new[] { "(none)", "Each unit's own side (odd)", "Southern Compact", "Each unit's own side", "Side numbered by Lead (lead)", "Side numbered by Lead (lead2)" }, items);
        Assert.True(AskChoices.TryApply(pack, new StartEntry { FormulaId = "f" }, "Side numbered by Lead (lead2)", out var g));
        Assert.Equal("lead2", g.AskSideFrom);
        Assert.Equal("Side numbered by Lead (lead2)", AskChoices.Text(pack, g));
        Assert.True(AskChoices.TryApply(pack, g, "Each unit's own side (odd)", out var o));
        Assert.Equal("odd", o.AskSideId);
        Assert.False(o.AskOwner);
    }
}
