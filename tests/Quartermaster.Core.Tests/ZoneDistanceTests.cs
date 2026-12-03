using Quartermaster.Rules.Expr;
using Quartermaster.TestFixtures;
using Quartermaster.Vassal;

namespace Quartermaster.Core.Tests;

/// <summary>B21 #92: distance() between hexes of two zones of one board (invented board "Seams": two hex zones, no background grid).</summary>
public class ZoneDistanceTests
{
    private const string V = "VASSAL.build.";
    private const string BP = "VASSAL.build.module.map.boardPicker.";

    private static string Zone(string name, string path, string x0, string y0, string hOff) =>
        $"<{BP}board.mapgrid.Zone name=\"{name}\" path=\"{path}\" locationFormat=\"$gridLocation$\">" +
        $"<{BP}board.HexGrid x0=\"{x0}\" y0=\"{y0}\" dx=\"60\" dy=\"70\"><{BP}board.mapgrid.HexGridNumbering first=\"H\" hType=\"N\" vType=\"N\" " +
        $"hLeading=\"1\" vLeading=\"1\" hOff=\"{hOff}\" vOff=\"1\"/></{BP}board.HexGrid></{BP}board.mapgrid.Zone>";

    /// <param name="eastY0">35: the east zone's grid continues the west one's; 0: shifted half a hex.</param>
    private static ModuleModel Build(string eastY0, out IDisposable owner)
    {
        var xml = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <{{V}}GameModule name="Fix" version="1" VassalVersion="3.7.1">
              <{{V}}module.Map mapName="Seams"><{{V}}module.map.BoardPicker>
                <{{BP}}Board name="Seams" image="seams.png"><{{BP}}board.ZonedGrid>
                  {{Zone("West", "0,0;300,0;300,600;0,600", "0", "0", "1")}}
                  {{Zone("East", "300,0;900,0;900,600;300,600", "300", eastY0, "6")}}
                </{{BP}}board.ZonedGrid></{{BP}}Board>
              </{{V}}module.map.BoardPicker></{{V}}module.Map>
            </{{V}}GameModule>
            """;
        var fx = new FixtureModule().WithBuildFile(xml).AddImage("seams.png", 900, 600);
        var a = VmodArchive.Open(fx.Build());
        owner = new Both(a, fx);
        return ModuleModelBuilder.Build(a, new DiagnosticLog());
    }

    private sealed class Both(IDisposable a, IDisposable b) : IDisposable
    {
        public void Dispose() { a.Dispose(); b.Dispose(); }
    }

    [Fact]
    public void Distance_across_aligned_zones()
    {
        var m = Build("35", out var o); using var _ = o;
        // West column 2, row 1 to east column 1 (west lattice column 6), row 1: four hexes on one continuous grid.
        Assert.Equal(4, KeyedValues.Distance(m, null, "0302", "0702"));
        Assert.Equal(4, KeyedValues.Distance(m, null, "0702", "0302"));
        Assert.Equal(1, KeyedValues.Distance(m, null, "0602", "0502"));   // across the seam, neighbours
        Assert.Equal(1, KeyedValues.Distance(m, null, "0302", "0303"));   // same zone unchanged
    }

    [Fact]
    public void Distance_across_zones_that_do_not_line_up()
    {
        var m = Build("0", out var o); using var _ = o;
        var e = Assert.Throws<EvalError>(() => KeyedValues.Distance(m, null, "0302", "0702"));
        Assert.Equal("distance(): the grids of \"0302\" and \"0702\" do not line up", e.Message);
        Assert.Equal(1, KeyedValues.Distance(m, null, "0702", "0703"));   // same zone still measured
    }
}
