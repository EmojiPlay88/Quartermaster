using Quartermaster.Core;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Core.Tests;

/// <summary>
/// B14 (wishlist 93): keyed()'s holder argument may be a quoted holder name (spaces and punctuation allowed) or a holder id, as well as
/// the bare name it always took; a Private holder value stays hidden per seat. Invented Red/Blue data.
/// </summary>
public class B14KeyedHolderTests
{
    private const string Dock = "Blue Dry Dock: Spares";
    private static readonly IReadOnlySet<string> Red = new HashSet<string> { "red" };
    private static readonly IReadOnlySet<string> Blue = new HashSet<string> { "blue" };
    private static readonly IReadOnlySet<string> Both = new HashSet<string> { "red", "blue" };

    /// <summary>The fixture pack with the blue holder renamed to a name with spaces, and HullCount Private.</summary>
    private static RulesPack Pack(params FormulaDef[] formulas)
    {
        var pack = PlacesFixture.Pack();
        var i = pack.Properties.FindIndex(p => p.Id == "p-hulls");
        pack.Properties[i] = pack.Properties[i] with { Visibility = Visibility.Private };
        var h = pack.Holders.FindIndex(x => x.Id == "blueyard");
        pack.Holders[h] = pack.Holders[h] with { Name = Dock };
        return pack with { Formulas = formulas.ToList() };
    }

    private static GameState State()
    {
        var s = PlacesKit.State();
        PlacesKit.Put(s, "h:blueyard", "p-hulls", "Barge", 8);
        return s;
    }

    private static FormulaTrace Eval(GameState s, string text) => PlacesKit.Run(s, Pack(PlacesKit.F(text)), "r1");

    private static double Read(GameState s, string text)
    {
        var t = Eval(s, text);
        Assert.True(t.Error == null, t.Error);
        return t.Result!.Value.Number;
    }

    [Fact]
    public void Quoted_name_with_spaces_reads_the_holder()
    {
        Assert.Equal(8, Read(State(), $"keyed(HullCount, \"Barge\", \"{Dock}\")"));
        Assert.Equal(8, Read(State(), $"keyed(HullCount, \"Barge\", \"{Dock.ToUpperInvariant()}\")"));   // names match in any case
        Assert.Equal(1, Read(State(), $"keyed(HullCount, \"Raft\", \"{Dock}\")"));   // an unwritten key reads the Default
    }

    [Fact]
    public void Holder_id_quoted_or_bare_reads_the_holder()
    {
        Assert.Equal(8, Read(State(), "keyed(HullCount, \"Barge\", \"blueyard\")"));
        Assert.Equal(8, Read(State(), "keyed(HullCount, \"Barge\", blueyard)"));
    }

    [Fact]
    public void Old_bare_name_form_keeps_its_meaning()
    {
        Assert.Equal(5, Read(State(), "keyed(HullCount, \"Barge\", Boatyard)"));
        Assert.Equal(5, Read(State(), "keyed(HullCount, \"Barge\", \"Boatyard\")"));
    }

    [Fact]
    public void Name_wins_over_another_holders_id()
    {
        // A holder named like another holder's id: the name decides, as the bare form always did.
        var pack = Pack(PlacesKit.F("keyed(HullCount, \"Barge\", \"yard\")"));
        var b = pack.Holders.FindIndex(x => x.Id == "blueyard");
        pack.Holders[b] = pack.Holders[b] with { Name = "yard" };
        var t = PlacesKit.Run(State(), pack, "r1");
        Assert.True(t.Error == null, t.Error);
        Assert.Equal(8, t.Result!.Value.Number);
    }

    [Fact]
    public void Unknown_holder_and_non_literal_fail()
    {
        Assert.Equal("No holder named 'Grey Dock'", Eval(State(), "keyed(HullCount, \"Barge\", \"Grey Dock\")").Error);
        Assert.Equal("No holder named 'Nowhere'", Eval(State(), "keyed(HullCount, \"Barge\", Nowhere)").Error);
        Assert.Equal("keyed() needs a holder name", Eval(State(), "keyed(HullCount, \"Barge\", 1 + 1)").Error);
    }

    [Fact]
    public void Private_holder_value_hidden_per_seat()
    {
        var full = State();
        foreach (var text in new[] { $"keyed(HullCount, \"Barge\", \"{Dock}\")", "keyed(HullCount, \"Barge\", \"blueyard\")", "keyed(HullCount, \"Barge\", blueyard)" })
        {
            // Solo (the full state) sees it.
            Assert.Equal(8, Read(full, text));
            // The holder's side and a player of both sides see it.
            Assert.Equal(8, Read(PlayerView.For(full, Pack(), PlacesKit.Model, Blue), text));
            Assert.Equal(8, Read(PlayerView.For(full, Pack(), PlacesKit.Model, Both), text));
            // The other side's view cannot.
            Assert.Equal("keyed() reads data this player cannot see", Eval(PlayerView.For(full, Pack(), PlacesKit.Model, Red), text).Error);
        }
    }

    [Fact]
    public void Guest_view_hides_the_working_of_a_formula_reading_it()
    {
        // A formula reading the Private holder value by quoted name: its working is hidden from the other side's view, kept for the holder's.
        var f = new FormulaDef
        {
            Id = "f-dock", Name = "Dock check", Text = $"keyed(HullCount, \"Barge\", \"{Dock}\") + 1",
            Outputs = new() { new FormulaOutput { Target = OutputTarget.Unit, Property = "p-str", Op = OutputOp.Set } },
        };
        var pack = Pack(f);
        var full = State();
        var runner = new FormulaRunner(pack, PlacesKit.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t = runner.Run(full, new RunRequest("f-dock", "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t.Error);
        foreach (var c in runner.Commands(t, null, sideId: "red")) full.Apply(c);
        Assert.Contains(full.Log, l => l.Text.Contains($"keyed(HullCount, \"Barge\", \"{Dock}\")"));   // the working quotes the holder
        var red = PlayerView.For(full, pack, PlacesKit.Model, Red);
        Assert.DoesNotContain(red.Log, l => l.Text.Contains("keyed(HullCount"));
        Assert.Null(red.LedgerHistory.Last(e => e.PropertyId == "p-str").Working);
        // The same formula reading the side-less Boatyard by quoted name keeps its working in Red's view.
        var open = f with { Text = "keyed(HullCount, \"Barge\", \"Boatyard\") + 1" };
        var pack2 = Pack(open);
        var full2 = State();
        var runner2 = new FormulaRunner(pack2, PlacesKit.Model, (n, _) => Enumerable.Repeat(1, n).ToList());
        var t2 = runner2.Run(full2, new RunRequest("f-dock", "r1", new Dictionary<string, string>(), new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<int>>()));
        Assert.Null(t2.Error);
        foreach (var c in runner2.Commands(t2, null, sideId: "red")) full2.Apply(c);
        var red2 = PlayerView.For(full2, pack2, PlacesKit.Model, Red);
        Assert.NotNull(red2.LedgerHistory.Last(e => e.PropertyId == "p-str").Working);
    }
}
