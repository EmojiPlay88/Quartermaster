using Quartermaster.Rules;
using Quartermaster.Rules.Expr;
using Quartermaster.Vassal;

namespace Quartermaster.Core;

/// <summary>
/// B22 #106: whether an Input's choices filter must be judged on the chooser's own view (<see cref="PlayerView.For"/>), or gives the same
/// list on the full state. Read from the pack, the module and the filter only (never the state), so the host and a guest agree.
/// </summary>
public static class ChooserViews
{
    /// <summary>
    /// False only when the chooser's view would hold exactly what the filter reads: the filter parses; it may not read hidden data
    /// (<see cref="FormulaVariables.FilterMayHide"/>: no non-Public property, holder(), aggregate, hidden lookup or keyed read); it calls no
    /// <c>runs()</c> (a view's log is redacted) and names no property computed from hidden data; <c>side()</c> or <c>alliance()</c> only when
    /// no side's unit filter may read hidden data; and no piece can be hidden or masked from <paramref name="sides"/>
    /// (<see cref="PieceAccess.PiecesMayHide"/>). True otherwise (fail closed).
    /// </summary>
    public static bool Needed(RulesPack pack, ModuleModel? model, string? filter, IReadOnlySet<string> sides)
    {
        if (string.IsNullOrWhiteSpace(filter)) return false;
        Rules.Expr.Expr e;
        try { e = Parser.Parse(filter); }
        catch (ParseError) { return true; }
        if (FormulaVariables.FilterMayHide(pack, filter)) return true;
        if (ExprFacts.CallsFunction(e, "runs")) return true;
        if (Parser.Variables(e).Any(v => FormulaVariables.ComputedFromHidden(pack, pack.PropertyByName(v)))) return true;
        if ((ExprFacts.CallsFunction(e, "side") || ExprFacts.CallsFunction(e, "alliance"))
            && (pack.Sides ?? new List<SideDef>()).Any(x => x != null && FormulaVariables.FilterMayHide(pack, x.UnitFilter)))
            return true;
        return PieceAccess.PiecesMayHide(pack, model, sides);
    }
}
