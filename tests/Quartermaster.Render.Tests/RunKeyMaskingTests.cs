using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

/// <summary>B21 #96: a formula counting runs per run key is the host's to work out in a player view (hot-seat), invented Riverland data.</summary>
[Collection(AppDataRootEnv.Name)]
public class RunKeyMaskingTests : AggregateMaskingSessionBase
{
    private ModuleSession KeyedSession()
    {
        var s = Session();
        s.UpdateRules(p =>
        {
            var formulas = p.Formulas.ToList();
            formulas.Add(Formula("cross", "Cross", "1") with { RunKey = "name()" });
            formulas.Add(Formula("own-runs", "Own runs", "runs(\"cross\", \"turn\")"));
            formulas.Add(Formula("keyed-runs", "Keyed runs", "runs(\"cross\", \"turn\", name())"));
            return p with { Formulas = formulas };
        });
        return s;
    }

    [Fact]
    public void Own_runs_shown_keyed_runs_hidden()
    {
        var s = KeyedSession();
        s.SetViewSides(North);
        var (m, _) = Dialog(s, "own-runs", "nl1");
        Assert.DoesNotContain(FormulaMasking.RunsCallInput, m.Hidden);
        var (mk, vk) = Dialog(s, "keyed-runs", "nl1");
        Assert.Contains(FormulaMasking.RunsCallInput, mk.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, vk.ResultText);
    }

    [Fact]
    public void Run_key_edit()
    {
        var f = new FormulaDef { Id = "f", Name = "F", Text = "1" };
        Assert.Equal("hex()", FormulaEdit.WithRunKey(f, "  hex() ").RunKey);
        Assert.Null(FormulaEdit.WithRunKey(f, " ").RunKey);
    }
}
