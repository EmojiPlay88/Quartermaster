using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>
/// B14 (wishlist 93): a guest's formula masking resolves keyed()'s quoted holder name or holder id as the run does, so a read of another
/// side's Private holder value is a hidden input, and an unknown quoted holder fails closed. Invented Red/Blue data.
/// </summary>
public class B14KeyedHolderMaskingTests
{
    private const string Dock = "Blue Dry Dock: Spares";
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };

    private static RulesPack Pack()
    {
        var pack = PlacesFixture.Pack();
        var i = pack.Properties.FindIndex(p => p.Id == "p-hulls");
        pack.Properties[i] = pack.Properties[i] with { Visibility = Visibility.Private };
        var h = pack.Holders.FindIndex(x => x.Id == "blueyard");
        pack.Holders[h] = pack.Holders[h] with { Name = Dock };
        return pack;
    }

    private static GameState State()
    {
        var s = new GameState { GameId = "g1" };
        s.Apply(new SetPlayers(new[] { new PlayerDef("p1", "Ann", new[] { "red" }), new PlayerDef("p2", "Bob", new[] { "blue" }) }));
        return s;
    }

    private static HashSet<string> Hidden(string text, IReadOnlySet<string> sides) =>
        FormulaMasking.HiddenVariables(Pack(), PlacesFixture.Model, State(), new FormulaDef { Id = "f", Name = "Probe", Text = text }, null, sides);

    [Theory]
    [InlineData("keyed(HullCount, \"Barge\", \"" + Dock + "\")")]
    [InlineData("keyed(HullCount, \"Barge\", \"blueyard\")")]
    [InlineData("keyed(HullCount, \"Barge\", blueyard)")]
    public void Other_sides_private_holder_read_is_hidden(string text)
    {
        Assert.Contains(FormulaMasking.KeyedCallInput, Hidden(text, Red));
        Assert.DoesNotContain(FormulaMasking.KeyedCallInput, Hidden(text, Blue));
    }

    [Fact]
    public void Unknown_quoted_holder_fails_closed() =>
        Assert.Contains(FormulaMasking.KeyedCallInput, Hidden("keyed(HullCount, \"Barge\", \"Grey Dock\")", Blue));

    [Fact]
    public void Public_holder_by_quoted_name_is_not_hidden() =>
        Assert.DoesNotContain(FormulaMasking.KeyedCallInput, Hidden("keyed(HullCount, \"Barge\", \"Boatyard\")", Red));
}
