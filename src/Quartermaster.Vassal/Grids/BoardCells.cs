using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Quartermaster.Vassal;

/// <summary>Hex names per board and the distance between two cells of a grid.</summary>
public static class BoardCells
{
    // Per board: trimmed lower-case name -> board-local point of the cell (null: the board does not have that hex).
    private static readonly ConditionalWeakTable<BoardDef, ConcurrentDictionary<string, PointD?>> Index = new();

    /// <summary>
    /// Most names a board's cache keeps that it does not have. A name the board has is always kept (there are no more of those than cells);
    /// a miss is kept only while the cache is smaller than this, so arbitrary text typed by a user (a key, a hex box) cannot grow it without bound.
    /// </summary>
    internal const int MissLimit = 1024;

    /// <summary>Uncached lookups made on this thread (tests only).</summary>
    [ThreadStatic] internal static int Probes;

    /// <summary>
    /// The board that has a hex called <paramref name="name"/>: <paramref name="prefer"/> first, then every board in module order
    /// (maps in <see cref="ModuleModel.Maps"/> order, boards in map order). A board has a hex when the grid's numbering gives a point
    /// inside the board whose own name is the same (trimmed, ordinal ignore-case). <c>Local</c> is the board-local point of the cell.
    /// </summary>
    public static (MapDef Map, BoardDef Board, PointD Local)? Find(ModuleModel model, string name, BoardDef? prefer)
    {
        var key = (name ?? "").Trim();
        if (key.Length == 0) return null;
        if (prefer != null)
        {
            foreach (var map in model.Maps)
                if (map.Boards.Contains(prefer) && Lookup(prefer, key) is { } p) return (map, prefer, p);
        }
        foreach (var map in model.Maps)
            foreach (var board in map.Boards)
                if (!ReferenceEquals(board, prefer) && Lookup(board, key) is { } p) return (map, board, p);
        return null;
    }

    private static PointD? Lookup(BoardDef board, string key)
    {
        if (board.Grid == null) return null;
        var cache = Index.GetValue(board, _ => new ConcurrentDictionary<string, PointD?>(StringComparer.OrdinalIgnoreCase));
        if (cache.TryGetValue(key, out var hit)) return hit;
        Probes++;
        PointD? result = null;
        var pt = board.Grid.LocationToPoint(key);
        if (pt is { } p && p.X >= 0 && p.Y >= 0 && p.X < board.Width && p.Y < board.Height
            && string.Equals(board.Grid.LocationName(p).Trim(), key, StringComparison.OrdinalIgnoreCase))
            result = p;
        if (result != null || cache.Count < MissLimit) cache[key] = result;
        return result;
    }

    /// <summary>Cells between <paramref name="a"/> and <paramref name="b"/> (board-local pixels); null when there is no usable grid.</summary>
    public static int? Cells(IMapGrid? grid, PointD a, PointD b) => Cells(grid, a, b, out _);

    /// <summary>
    /// Cells between <paramref name="a"/> and <paramref name="b"/> (board-local pixels); null when there is no usable grid. B21 #92: two points
    /// in different zones of a zoned grid without a background grid are measured on the first point's zone grid when the two zones' grids line
    /// up (<see cref="LineUp"/>); when both zones have a grid and they do not line up, null with <paramref name="misaligned"/> true.
    /// </summary>
    public static int? Cells(IMapGrid? grid, PointD a, PointD b, out bool misaligned)
    {
        misaligned = false;
        if (grid is ZonedGrid z)
        {
            if (z.ZoneGrids(a, b) is { A: { } ga, B: { } gb })
            {
                if (!LineUp(ga, gb)) { misaligned = true; return null; }
                // b is in the second zone: its own grid gives its cell centre, which then lies well inside one cell of the first grid.
                b = gb.Snap(b);
                grid = ga;
            }
            else grid = z.GridFor(a, b);
        }
        switch (grid)
        {
            case SquareGrid sq:
                if (!sq.TryCell(sq.Snap(a), out var ac, out var ar) || !sq.TryCell(sq.Snap(b), out var bc, out var br)) return null;
                return Math.Max(Math.Abs(ac - bc), Math.Abs(ar - br));
            case HexGrid hex:
                if (!hex.TryCell(hex.Snap(a), out var c1, out var r1) || !hex.TryCell(hex.Snap(b), out var c2, out var r2)) return null;
                var (x1, y1, z1) = ToCube(c1, r1);
                var (x2, y2, z2) = ToCube(c2, r2);
                return Math.Max(Math.Abs(x1 - x2), Math.Max(Math.Abs(y1 - y2), Math.Abs(z1 - z2)));
            default:
                return null;
        }
    }

    /// <summary>
    /// True when every cell centre of <paramref name="b"/> lies well inside one cell of <paramref name="a"/>, so a cell of either grid is a
    /// cell of the other: two hex grids of the same orientation, or two square grids, whose cell sizes agree within 0.1 % and whose origins
    /// differ by whole cells give or take a quarter of a cell in each direction (the origin of <paramref name="b"/> is within Dx/4 and Dy/4
    /// of a centre of <paramref name="a"/>, which is inside that cell for hexes and squares alike). Zone grids are placed by hand, so their
    /// origins are usually a few pixels off the neighbouring lattice; half a cell off (or a different size) is a different lattice.
    /// Zones of one board share its coordinates, so this is "the offset known from the zone positions".
    /// </summary>
    internal static bool LineUp(IMapGrid a, IMapGrid b)
    {
        switch (a, b)
        {
            case (HexGrid ha, HexGrid hb):
                if (ha.Sideways != hb.Sideways || !SameSize(ha.Dx, ha.Dy, hb.Dx, hb.Dy)) return false;
                {
                    // In the (rotated) frame the origin of b is the centre of its column 0 (an even column); it must be near a centre of a.
                    double ox = hb.OriginX - ha.OriginX, oy = hb.OriginY - ha.OriginY;
                    var col = Math.Round(ox / ha.Dx);
                    if (Math.Abs(ox - col * ha.Dx) > ha.Dx / 4) return false;
                    var shift = ((long)col & 1) == 1 ? ha.Dy / 2 : 0;
                    var rows = Math.Round((oy - shift) / ha.Dy);
                    return Math.Abs(oy - shift - rows * ha.Dy) <= ha.Dy / 4;
                }
            case (SquareGrid sa, SquareGrid sb):
                if (!SameSize(sa.Dx, sa.Dy, sb.Dx, sb.Dy)) return false;
                {
                    double ox = sb.OriginX - sa.OriginX, oy = sb.OriginY - sa.OriginY;
                    return Math.Abs(ox - Math.Round(ox / sa.Dx) * sa.Dx) <= sa.Dx / 4 && Math.Abs(oy - Math.Round(oy / sa.Dy) * sa.Dy) <= sa.Dy / 4;
                }
            default:
                return false;
        }
    }

    // Same cell size within 0.1 % (a drift of a quarter cell takes 250 cells to build up).
    private static bool SameSize(double ax, double ay, double bx, double by) =>
        ax > 0 && ay > 0 && Math.Abs(ax - bx) <= ax / 1000 && Math.Abs(ay - by) <= ay / 1000;

    // Odd columns sit half a cell lower ("odd-q").
    private static (int X, int Y, int Z) ToCube(int col, int row)
    {
        int z = row - (col - (col & 1)) / 2;
        return (col, -col - z, z);
    }
}
