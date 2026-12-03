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

    // Hand-placed zone grids: same fractional hex size, sideways, the east origin a few pixels off the west lattice (well under a quarter cell).
    private const string WestSide = "x0=\"10\" y0=\"20\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\"";

    [Theory]
    [InlineData("x0=\"72\" y0=\"360\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\"")]   // one column over, four rows down, about 2-4 px off
    [InlineData("x0=\"7\" y0=\"323\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\"")]    // same column, about 3-4 px off
    [InlineData("x0=\"76\" y0=\"353\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\"")]   // off the other way
    public void Hand_placed_zone_grids_a_few_pixels_off_line_up(string eastHex)
    {
        var continuous = Build(Hex(WestSide));
        var east = Build(Hex(eastHex));
        var zoned = Zoned(Hex(WestSide), Hex(eastHex));
        var west = new[] { (40.0, 50.0), (150.0, 300.0), (260.0, 560.0) };
        var eastPts = new[] { (330.0, 100.0), (500.0, 300.0), (860.0, 540.0) };
        foreach (var (ax, ay) in west)
            foreach (var (bx, by) in eastPts)
            {
                var a = continuous.Snap(new PointD(ax, ay));
                var b = east.Snap(new PointD(bx, by)); // a counter in the east zone sits on an east centre
                var expected = BoardCells.Cells(continuous, a, continuous.Snap(b));
                Assert.NotNull(expected);
                Assert.Equal(expected, BoardCells.Cells(zoned, a, b, out var misaligned));
                Assert.False(misaligned);
                Assert.Equal(expected, BoardCells.Cells(zoned, b, a));
            }
    }

    [Fact]
    public void Hand_placed_hand_count_across_the_seam()
    {
        // Neighbouring cells on either side of the seam: distance 1, then 2 one cell further east.
        var east = Build(Hex("x0=\"72\" y0=\"360\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\""));
        var zoned = Zoned(Hex(WestSide), Hex("x0=\"72\" y0=\"360\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\""));
        var continuous = Build(Hex(WestSide));
        var a = continuous.Snap(new PointD(282, 300));
        var b1 = east.Snap(new PointD(a.X + 74.75, a.Y));
        var b2 = east.Snap(new PointD(a.X + 2 * 74.75, a.Y));
        Assert.True(a.X < 300 && b1.X > 300);
        Assert.Equal(1, BoardCells.Cells(zoned, a, b1));
        Assert.Equal(2, BoardCells.Cells(zoned, a, b2));
    }

    [Theory]
    [InlineData("x0=\"10\" y0=\"340\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\"")]   // rows 21 px (over a quarter) off
    [InlineData("x0=\"30\" y0=\"319\" dx=\"64.3\" dy=\"74.75\" sideways=\"true\"")]   // columns 20 px (over a quarter) off
    [InlineData("x0=\"10\" y0=\"319\" dx=\"64.6\" dy=\"74.75\" sideways=\"true\"")]   // columns drift
    public void Zone_grids_off_by_more_than_a_quarter_cell_do_not_line_up(string eastHex)
    {
        var zoned = Zoned(Hex(WestSide), Hex(eastHex));
        var east = Build(Hex(eastHex));
        var b = east.Snap(new PointD(500, 300));
        Assert.Null(BoardCells.Cells(zoned, new PointD(40, 50), b, out var misaligned));
        Assert.True(misaligned);
    }
}
