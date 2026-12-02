using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Core.Tests;

/// <summary>B20 #78 (review I3): the side a global numbers, through its Labels table when it has one. Invented sides.</summary>
public class AskedSidesTests
{
    private static RulesPack Pack(bool labels, params SideDef[] sides) => new()
    {
        Properties = new() { new PropertyDef { Id = "ferry", Name = "Ferry", Scope = PropertyScope.Holders, Default = 2, Visibility = Visibility.Public, Labels = labels ? "t-ferry" : null } },
        Tables = new()
        {
            new TableDef
            {
                Id = "t-ferry", Name = "FerryHolders", Kind = TableKind.OneD, RowKeys = new() { "1", "2", "3" }, ColumnKeys = new() { "Value" },
                Cells = new() { new() { "north" }, new() { "Southern Compact" }, new() { "nobody" } },
            },
        },
        Sides = sides.ToList(),
    };

    private static readonly SideDef North = new() { Id = "north", Name = "Northern League" };
    private static readonly SideDef South = new() { Id = "south", Name = "Southern Compact" };
    private static readonly SideDef Air = new() { Id = "north-air", Name = "Northern Balloons" };

    private static GameState With(double ferry)
    {
        var s = new GameState();
        s.Ledgers[LedgerKey.Holder(HolderDef.GlobalId)] = new() { ["ferry"] = ferry };
        return s;
    }

    [Fact]
    public void Without_labels_the_value_is_a_position()
    {
        Assert.Equal("south", AskedSides.Numbered(With(2), Pack(false, North, South), null, "ferry"));
        Assert.Equal("north-air", AskedSides.Numbered(With(2), Pack(false, North, Air, South), null, "ferry"));   // shifts when sides are added
    }

    [Fact]
    public void Labels_name_the_side_by_id_or_name_and_survive_reordered_sides()
    {
        Assert.Equal("south", AskedSides.Numbered(With(2), Pack(true, North, South), null, "ferry"));
        Assert.Equal("south", AskedSides.Numbered(With(2), Pack(true, North, Air, South), null, "ferry"));
        Assert.Equal("north", AskedSides.Numbered(With(1), Pack(true, South, Air, North), null, "ferry"));
    }

    [Fact]
    public void A_label_naming_no_side_names_no_side()
    {
        Assert.Null(AskedSides.Numbered(With(3), Pack(true, North, Air, South), null, "ferry"));
    }
}
