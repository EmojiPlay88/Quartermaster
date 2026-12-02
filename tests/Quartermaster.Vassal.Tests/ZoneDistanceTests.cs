using System.Text;
using Quartermaster.Vassal;

namespace Quartermaster.Vassal.Tests;

/// <summary>B21 #92: distance between cells of two zones of one board whose grids line up (invented boards).</summary>
public class ZoneDistanceTests
{
    private const string Pfx = "VASSAL.build.module.map.boardPicker.";

    private static IMapGrid Build(string gridXml)
    {
        var xml = $"<VASSAL.build.module.Map><{Pfx}Board name=\"B\" width=\"900\" height=\"600\">{gridXml}</{Pfx}Board></VASSAL.build.module.Map>";
        var root = BuildFileParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
        var board = root.Descendants("Board").Single();
        return GridFactory.From(board, new DiagnosticLog())!;
    }

    private static string Hex(string attrs) => $"<{Pfx}board.HexGrid {attrs}/>";
    private static string Square(string attrs) => $"<{Pfx}board.SquareGrid {attrs}/>";

    private static string Zone(string name, string path, string grid) =>
        $"<{Pfx}board.mapgrid.Zone name=\"{name}\" path=\"{path}\">{grid}</{Pfx}board.mapgrid.Zone>";

    private const string West = "0,0;300,0;300,600;0,600";
    private const string East = "300,0;900,0;900,600;300,600";

    private static IMapGrid Zoned(string westGrid, string eastGrid) =>
        Build($"<{Pfx}board.ZonedGrid>{Zone("West", West, westGrid)}{Zone("East", East, eastGrid)}</{Pfx}board.ZonedGrid>");

    // The west zone's hex grid: columns 60 px apart, rows 70 px; column 5 (odd) starts at x = 300, its centres at y = 35 + 70 m.
    private const string WestHex = "x0=\"0\" y0=\"0\" dx=\"60\" dy=\"70\"";

    [Fact]
    public void Aligned_hex_zones_measure_as_one_grid()
    {
        var continuous = Build(Hex(WestHex));
        var zoned = Zoned(Hex(WestHex), Hex("x0=\"300\" y0=\"35\" dx=\"60\" dy=\"70\""));
        var points = new[] { (60.0, 175.0), (120.0, 70.0), (420.0, 105.0), (600.0, 280.0), (780.0, 525.0) };
        foreach (var (ax, ay) in points)
            foreach (var (bx, by) in points)
            {
                var a = continuous.Snap(new PointD(ax, ay));
                var b = continuous.Snap(new PointD(bx, by));
                var expected = BoardCells.Cells(continuous, a, b);
                Assert.NotNull(expected);
                Assert.Equal(expected, BoardCells.Cells(zoned, a, b, out var misaligned));
                Assert.False(misaligned);
                Assert.Equal(expected, BoardCells.Cells(zoned, a, b));
            }
    }

    [Fact]
    public void Same_zone_unchanged()
    {
        var zoned = Zoned(Hex(WestHex), Hex("x0=\"300\" y0=\"0\" dx=\"60\" dy=\"70\""));
        var own = Build(Hex("x0=\"300\" y0=\"0\" dx=\"60\" dy=\"70\""));
        var a = own.Snap(new PointD(420, 140));
        var b = own.Snap(new PointD(660, 350));
        Assert.Equal(BoardCells.Cells(own, a, b), BoardCells.Cells(zoned, a, b, out var misaligned));
        Assert.False(misaligned);
    }

    [Fact]
    public void Half_hex_shift_does_not_line_up()
    {
        var zoned = Zoned(Hex(WestHex), Hex("x0=\"300\" y0=\"0\" dx=\"60\" dy=\"70\""));
        Assert.Null(BoardCells.Cells(zoned, new PointD(60, 175), new PointD(420, 140), out var misaligned));
        Assert.True(misaligned);
        Assert.Null(BoardCells.Cells(zoned, new PointD(60, 175), new PointD(420, 140)));
    }

    [Fact]
    public void Other_hex_size_or_orientation_does_not_line_up()
    {
        var bigger = Zoned(Hex(WestHex), Hex("x0=\"300\" y0=\"35\" dx=\"50\" dy=\"70\""));
        Assert.Null(BoardCells.Cells(bigger, new PointD(60, 175), new PointD(400, 105), out var m1));
        Assert.True(m1);
        var sideways = Zoned(Hex(WestHex), Hex("x0=\"300\" y0=\"35\" dx=\"60\" dy=\"70\" sideways=\"true\""));
        Assert.Null(BoardCells.Cells(sideways, new PointD(60, 175), new PointD(420, 105), out var m2));
        Assert.True(m2);
        var square = Zoned(Hex(WestHex), Square("x0=\"300\" y0=\"35\" dx=\"60\" dy=\"70\""));
        Assert.Null(BoardCells.Cells(square, new PointD(60, 175), new PointD(420, 105), out var m3));
        Assert.True(m3);
    }

    [Fact]
    public void Aligned_square_zones_count_king_moves()
    {
        var zoned = Zoned(Square("x0=\"25\" y0=\"25\" dx=\"50\" dy=\"50\""), Square("x0=\"325\" y0=\"75\" dx=\"50\" dy=\"50\""));
        // (25,25) is cell (0,0); (425,125) is cell (8,2) of the west lattice.
        Assert.Equal(8, BoardCells.Cells(zoned, new PointD(25, 25), new PointD(425, 125), out var misaligned));
        Assert.False(misaligned);
        var shifted = Zoned(Square("x0=\"25\" y0=\"25\" dx=\"50\" dy=\"50\""), Square("x0=\"310\" y0=\"75\" dx=\"50\" dy=\"50\""));
        Assert.Null(BoardCells.Cells(shifted, new PointD(25, 25), new PointD(410, 125), out var m2));
        Assert.True(m2);
    }

    [Fact]
    public void Zone_without_grid_is_not_misaligned()
    {
        var zoned = Build($"<{Pfx}board.ZonedGrid>{Zone("West", West, Hex(WestHex))}<{Pfx}board.mapgrid.Zone name=\"East\" path=\"{East}\"/></{Pfx}board.ZonedGrid>");
        Assert.Null(BoardCells.Cells(zoned, new PointD(60, 175), new PointD(420, 105), out var misaligned));
        Assert.False(misaligned);
    }
}
