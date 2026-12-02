using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.TestFixtures;

namespace Quartermaster.Render.Tests;

/// <summary>B16 (wishlist 100): in the formula dialog an Input fed only by skipped bindings shows "not used", except when a reader's
/// condition reads data hidden from the viewer: then it looks the same either way. Invented Red/Blue data (the B7 fixture).</summary>
[Collection(AppDataRootEnv.Name)]
public class B16UnusedInputRenderTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "qm-b16unused-" + Guid.NewGuid().ToString("N"));
    private readonly List<FixtureModule> _fixtures = new();
    private readonly List<ModuleSession> _sessions = new();

    public B16UnusedInputRenderTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        foreach (var f in _fixtures) f.Dispose();
        try { Directory.Delete(_tmp, true); } catch (IOException) { }
    }

    private static readonly VariableBinding W = new() { Variable = "W", Kind = BindingKind.Unit, Property = "water" };
    private static VariableBinding N => new() { Variable = "N", Kind = BindingKind.Input, Min = 1, Max = 6 };
    private static VariableBinding Salvo(string when) => new() { Variable = "Salvo", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, DiceCountExpr = "N", When = when };

    /// <summary>"f-open": the reader's condition reads a value Blue types; "f-hidden": it reads Red's Private plans.</summary>
    private ModuleSession Open() => B7FormulaMaskingTests.Open(_tmp, _fixtures, _sessions,
        new FormulaDef
        {
            Id = "f-open", Name = "Open salvo", Text = "W + if(U == 1, Salvo, 0)",
            Bindings = new() { W, new VariableBinding { Variable = "U", Kind = BindingKind.Input, Min = 0, Max = 1 }, N, Salvo("U == 1") },
            Outputs = new() { B7FormulaMaskingTests.ToWater },
        },
        new FormulaDef
        {
            Id = "f-hidden", Name = "Hidden salvo", Text = "W + if(A > T, Salvo, 0)",
            Bindings = new()
            {
                W, new VariableBinding { Variable = "A", Kind = BindingKind.Holder, HolderId = "reddepot", Property = "plans" },
                new VariableBinding { Variable = "T", Kind = BindingKind.Input }, N, Salvo("A > T"),
            },
            Outputs = new() { B7FormulaMaskingTests.ToWater },
        },
        new FormulaDef
        {
            // the guarded roll has a fixed dice count: no Input can be "not used" through it
            Id = "f-fixed", Name = "Fixed salvo", Text = "W + if(A > 5, Salvo, 0)",
            Bindings = new()
            {
                W, new VariableBinding { Variable = "A", Kind = BindingKind.Holder, HolderId = "reddepot", Property = "plans" },
                new VariableBinding { Variable = "Salvo", Kind = BindingKind.Roll, DiceCount = 2, DiceSides = 6, When = "A > 5" },
            },
            Outputs = new() { B7FormulaMaskingTests.ToWater },
        });

    private static FormulaDialogModel Dialog(ModuleSession s, string formulaId)
    {
        var m = new FormulaDialogModel(s.Runner!, s.Rules!.ById<FormulaDef>(formulaId)!, PhaseFixture.BlueOne);
        FormulaMasking.Configure(m, s);
        return m;
    }

    [Fact]
    public void An_input_fed_only_by_a_skipped_roll_shows_not_used()
    {
        var s = Open();
        s.SetViewSides(B7FormulaMaskingTests.Blue);
        var m = Dialog(s, "f-open");
        m.SetBoxText("U", "0");
        var v = m.Evaluate(s.Game!.State);
        Assert.Equal(FormulaDialogModel.NotUsedText, v.Boxes.Single(b => b.Variable == "N").Text);
        Assert.True(v.CanApply);
        m.SetBoxText("U", "1");
        v = m.Evaluate(s.Game!.State);
        Assert.NotEqual(FormulaDialogModel.NotUsedText, v.Boxes.Single(b => b.Variable == "N").Text);
        Assert.False(v.CanApply);
    }

    [Fact]
    public void A_reader_guarded_by_hidden_data_never_tells_whether_it_holds()
    {
        var s = Open();
        s.SetViewSides(B7FormulaMaskingTests.Blue);
        var seen = new List<string>();
        foreach (var threshold in new[] { "0", "99999999" })
        {
            var m = Dialog(s, "f-hidden");
            m.SetBoxText("T", threshold);
            var v = m.Evaluate(s.Game!.State);
            var box = v.Boxes.Single(b => b.Variable == "N");
            Assert.NotEqual(FormulaDialogModel.NotUsedText, box.Text);
            seen.Add($"{box.Text}:{box.Enabled}:{box.Tooltip}:{v.Status}:{v.CanApply}");
        }
        Assert.Equal(seen[0], seen[1]);
    }

    [Fact]
    public void No_second_run_when_no_input_can_be_left_unused()
    {
        var s = Open();
        s.SetViewSides(B7FormulaMaskingTests.Blue);
        Assert.Null(Dialog(s, "f-fixed").Evaluate(s.Game!.State).Shown);
        var m = Dialog(s, "f-hidden");
        m.SetBoxText("T", "0");
        Assert.NotNull(m.Evaluate(s.Game!.State).Shown);
    }
}
