using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

/// <summary>
/// B22 #106: with a hot-seat holder, a choices filter over ~80 invented kinds builds at most one player view per dialog state (none when the
/// filter reads nothing hidden), and a pending-run batch builds one for every row and column. The lists are the same as before.
/// </summary>
[Collection(AppDataRootEnv.Name)]
public class B22ChooserViewRenderTests : OtherPiecesTestBase
{
    private const string PublicFilter = "lookup(Kinds, row(), \"Need\") <= Salvage + 3";
    private const string HiddenFilter = "lookup(Kinds, row(), \"Need\") <= sum(Strength, \"startsWith(name(), \\\"South\\\")\") - 9";

    private static FormulaDef Pick(string filter) => F("Pick kind", "lookup(Kinds, K)", new[]
    {
        Own(),
        new VariableBinding { Variable = "K", Kind = BindingKind.Input, ChoicesTable = "t-kinds", ChoicesFilter = filter },
    });

    private (ModuleSession S, PhaseController C) Make(string filter, Visibility strength)
    {
        var (s, c) = Open(Difficulty.SemiAuto, new[] { Pick(filter) }, strength: strength, phases: NorthStart());
        var keys = Enumerable.Range(1, 80).Select(i => $"Kind {i:00}").ToList();
        s.UpdateRules(p => p with
        {
            Tables = new()
            {
                new TableDef
                {
                    Id = "t-kinds", Name = "Kinds", Kind = TableKind.OneD, RowKeys = keys, ColumnKeys = new() { "Need" },
                    Cells = Enumerable.Range(1, 80).Select(i => new List<string> { (i % 7).ToString() }).ToList(),
                },
            },
        });
        return (s, c);
    }

    private static IReadOnlyList<string>? Choices(DialogView v) => v.Boxes.Single(b => b.Variable == "K").Choices;

    [Fact]
    public void Hidden_filter_one_view_per_dialog_state()
    {
        var (s, _) = Make(HiddenFilter, Visibility.Private);
        s.SetViewSides(North);
        _ = s.View;
        var m = Dialog(s, "n1");
        PlayerView.Builds = 0;
        m.Calculate(s.Game!.State);
        var v = m.Evaluate(s.Game!.State);
        m.SetBoxText("K", "Kind 03");
        v = m.Evaluate(s.Game!.State);
        m.Evaluate(s.Game!.State);
        Assert.Equal(1, PlayerView.Builds);
        Assert.NotNull(Choices(v));
    }

    [Fact]
    public void Public_filter_builds_no_view_and_lists_the_same()
    {
        var (s, _) = Make(PublicFilter, Visibility.Public);
        s.SetViewSides(North);
        _ = s.View;
        var m = Dialog(s, "n1");
        PlayerView.Builds = 0;
        m.SetBoxText("K", "Kind 06");   // Need 6 > Salvage 0 + 3
        var v = m.Evaluate(s.Game!.State);
        Assert.Equal(0, PlayerView.Builds);
        var expected = InputChoices.For(PlayerView.For(s.Game!.State, s.Rules!, s.Model, North), s.Rules!, s.Model, s.Rules!.ById<FormulaDef>("f")!, "K", "n1");
        Assert.Equal(expected, Choices(v));
    }

    [Fact]
    public void Batch_one_view_for_every_row()
    {
        var (s, c) = Make(HiddenFilter, Visibility.Private);
        c.Start();
        var run = Assert.Single(s.Game!.State.Pending);
        s.SetViewSides(North);
        _ = s.View;
        var b = new BatchModel(s, c, run.Id);
        PlayerView.Builds = 0;
        for (var i = 0; i < b.RowCount; i++) b.ChoicesFor("K", i);
        for (var i = 0; i < b.RowCount; i++) b.Row(i);
        Assert.True(b.RowCount >= 2);
        Assert.Equal(1, PlayerView.Builds);
    }
}
