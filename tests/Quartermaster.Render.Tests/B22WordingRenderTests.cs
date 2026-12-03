using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;
using Quartermaster.Rules.Expr;

namespace Quartermaster.Render.Tests;

/// <summary>
/// B22 #105 in the dialogs (invented data): the cheat sheet marks a skipped binding "not used"; a typed value outside its choices gives the
/// status "{Var}: Not one of the choices for this piece"; a menu batch's All rows line hides a column every row skips; a refused batch
/// names the row's reason and the row it repeats.
/// </summary>
[Collection(AppDataRootEnv.Name)]
public class B22WordingRenderTests : OtherPiecesTestBase
{
    [Fact]
    public void Cheat_sheet_marks_a_skipped_die_not_used()
    {
        var f = new FormulaDef
        {
            Id = "f", Name = "Test volley", Text = "D1",
            Bindings = new()
            {
                new VariableBinding { Variable = "D1", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6 },
                new VariableBinding { Variable = "D2", Kind = BindingKind.Roll, DiceCount = 1, DiceSides = 6, When = "D1 >= 4" },
            },
        };
        var vars = new List<VariableState>
        {
            new("D1", Value.Of(2), true, false, null),
            new("D2", null, true, false, null, Skipped: true),
        };
        var trace = new FormulaTrace(f, vars, Value.Of(2), "", Array.Empty<OutputPreview>(), null, Array.Empty<DiceEntry>(),
            new Dictionary<string, IReadOnlyList<int>>());
        var rows = CheatSheetModel.Build(trace, new RulesPack());
        Assert.Equal("1d6 — roll it", rows[0].ValueText);
        Assert.Equal(FormulaDialogModel.NotUsedText, rows[1].ValueText);
    }

    private static FormulaDef Cargo() => F("Barge cargo", "U + lookup(Cargo, C, \"Min size\")", new[]
    {
        Own(),
        new VariableBinding { Variable = "C", Kind = BindingKind.Input, ChoicesTable = "t-cargo", ChoicesFilter = "lookup(Cargo, row(), \"Min size\") <= Strength" },
    });

    private (ModuleSession S, PhaseController C) Make(FormulaDef f, Difficulty d = Difficulty.FullyAuto)
    {
        var (s, c) = Open(d, new[] { f });
        s.UpdateRules(p => p with
        {
            Tables = new()
            {
                new TableDef
                {
                    Id = "t-cargo", Name = "Cargo", Kind = TableKind.TwoD, RowKeys = new() { "Grain", "Timber", "Iron" },
                    ColumnKeys = new() { "Min size" }, Cells = new() { new() { "1" }, new() { "4" }, new() { "6" } },
                },
            },
        });
        return (s, c);
    }

    [Fact]
    public void Dialog_status_names_the_choices_refusal()
    {
        var (s, _) = Make(Cargo());
        var m = Dialog(s, "n2");   // Strength 3: Grain only
        m.SetBoxText("C", "Timber");
        var v = m.Evaluate(s.Game!.State);
        Assert.False(v.CanApply);
        Assert.Equal("C: " + InputChoices.NotOneText, v.Status);
        m.SetBoxText("C", "");
        Assert.Equal("Waiting for: C", m.Evaluate(s.Game!.State).Status);
        m.SetBoxText("C", "Grain");
        Assert.True(m.Evaluate(s.Game!.State).CanApply);
    }

    [Fact]
    public void Dialog_status_never_names_a_hidden_box()
    {
        // A guard over the Southern Compact's private Strength: the North seat's typed box stays a host guard (its reason is the box's own).
        var f = F("Guarded", "N", new[]
        {
            Own(),
            new VariableBinding { Variable = "N", Kind = BindingKind.Input, Min = 1, Max = 3, When = "sum(Strength, \"startsWith(name(), \\\"South\\\")\") > 0" },
        });
        var (s, _) = Open(Difficulty.FullyAuto, new[] { f }, strength: Visibility.Private);
        s.SetViewSides(North);
        var m = Dialog(s, "n1");
        m.SetBoxText("N", "9");
        var v = m.Evaluate(s.Game!.State);
        Assert.DoesNotContain("Must be", v.Status);
    }

    private static VariableBinding Str() => new() { Variable = "S", Kind = BindingKind.Unit, Property = "str" };

    private static FormulaDef Volley(string? when = "S < 0") => F("Volley", "S + Y + if(S < 0, X, 0)", new[]
    {
        Str(),
        new VariableBinding { Variable = "X", Kind = BindingKind.Input, Min = 0, Max = 9, When = when },
        new VariableBinding { Variable = "Y", Kind = BindingKind.Input, Min = 0, Max = 9 },
    });

    [Fact]
    public void All_rows_hides_a_column_every_row_skips()
    {
        var (s, c) = Open(Difficulty.FullyAuto, new[] { Volley() });
        var b = new MenuBatchModel(s, c, "f", new[] { "n1", "n2" });
        Assert.False(b.IsAllRowsColumn("X"));   // S (Strength) is never below 0: every row skips X
        Assert.True(b.IsAllRowsColumn("Y"));
        Assert.Equal("", b.AllRows.Cells[b.Variables.ToList().IndexOf("X")]);
        var (s2, c2) = Open(Difficulty.FullyAuto, new[] { Volley(when: null) });
        Assert.True(new MenuBatchModel(s2, c2, "f", new[] { "n1", "n2" }).IsAllRowsColumn("X"));
    }

    [Fact]
    public void Refused_batch_names_the_reason_and_the_repeated_row()
    {
        var f = F("Stamp", "S", new[] { Str() }, new FormulaOutput { Target = OutputTarget.Unit, Property = "str", Op = OutputOp.Set, Expr = "0" })
            with { Precondition = "S > 0", RefusalMessage = "Already stamped" };
        var (s, c) = Open(Difficulty.FullyAuto, new[] { f });
        var b = new MenuBatchModel(s, c, "f", new[] { "n1", "n1" });
        Assert.Equal(0, b.ApplyAll());
        Assert.Equal("Nothing applied: row 2 cannot be applied yet: Already stamped (it repeats row 1).", b.Status);
    }
}
