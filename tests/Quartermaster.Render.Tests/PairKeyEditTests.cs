using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

/// <summary>B21 #89: editing keys of two parts (Workbench output and Ledger edits), invented Riverland data.</summary>
public class PairKeyEditTests
{
    private static readonly RulesPack Pack = new()
    {
        Properties = new() { new PropertyDef { Id = "p-plan", Name = "Planned", Scope = PropertyScope.Holders, KeyedBy = "turn, table:t-hulls" } },
        Tables = new() { new TableDef { Id = "t-hulls", Name = "Hull types", Kind = TableKind.OneD, RowKeys = new() { "Barge", "Tug" }, Cells = new() { new() { "1" }, new() { "2" } } } },
    };

    [Fact]
    public void Output_key2_set_and_cleared()
    {
        var o = FormulaEdit.WithKey2(new FormulaOutput { Action = OutputAction.Write, Key = "1" }, "  \"Tug\" ");
        Assert.Equal("\"Tug\"", o.Key2);
        Assert.Null(FormulaEdit.WithKey2(o, " ").Key2);
        Assert.Equal("\"Tug\"", FormulaEdit.WithOutputAction(o, OutputAction.Write).Key2);
        Assert.Null(FormulaEdit.WithOutputAction(o, OutputAction.Remove).Key2);
    }

    [Fact]
    public void Ledger_edit_key_of_two_parts()
    {
        var p = Pack.Properties[0];
        var global = LedgerKey.Holder(HolderDef.GlobalId);
        Assert.Equal("3\u001FTug", LedgerViewRules.EditKey(Pack, null, p, global, "3\u001Ftug"));
        Assert.Equal("3\u001FTug", LedgerViewRules.EditKey(Pack, null, p, global, "3, tug"));
        Assert.Null(LedgerViewRules.EditKey(Pack, null, p, global, "3"));
        Assert.Null(LedgerViewRules.EditKey(Pack, null, p, global, "3, Raft"));
        Assert.Equal("Planned[3, Tug] 0 → 2", LedgerViewRules.KeyedWorking(p, "3\u001FTug", 0, 2));
    }
}
