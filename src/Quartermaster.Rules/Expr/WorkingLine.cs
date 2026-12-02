using System.Text;
using AstExpr = Quartermaster.Rules.Expr.Expr;

namespace Quartermaster.Rules.Expr;

/// <summary>Renders a formula with values substituted, using math symbols.</summary>
public static class WorkingLine
{
    public static string Render(AstExpr e, string source, Func<string, Value?> values) => Render(e, source, values, null);

    /// <summary>As <see cref="Render(AstExpr, string, Func{string, Value?})"/>; a variable whose value <paramref name="label"/> names
    /// (variable, value → label, null for none) is written "{value} ({label})", e.g. "3 (Fog)".</summary>
    public static string Render(AstExpr e, string source, Func<string, Value?> values, Func<string, Value, string?>? label)
    {
        var sb = new StringBuilder();
        new Writer(source ?? "", values, label, sb).Write(e);
        return sb.ToString();
    }

    internal static bool Parenthesised(AstExpr e, string src)
    {
        if (e.Start < 0 || e.Start >= src.Length || src[e.Start] != '(') return false;
        // A Binary naturally starts where its left operand starts; any wider span means grouping parens.
        if (e is Binary b) return e.Start < b.Left.Start || e.Start + e.Length > b.Right.Start + b.Right.Length;
        return true;
    }

    private sealed class Writer(string src, Func<string, Value?> values, Func<string, Value, string?>? label, StringBuilder sb)
    {
        public void Write(AstExpr e)
        {
            bool paren = Parenthesised(e, src);
            if (paren) sb.Append('(');
            switch (e)
            {
                case NumberLit n: sb.Append(Value.FormatNumber(n.Value)); break;
                case TextLit t: sb.Append(Lexer.Quote(t.Value)); break;
                case BoolLit b: sb.Append(b.Value ? "true" : "false"); break;
                case VarRef v:
                {
                    var val = values(v.Name);
                    sb.Append(val is { } x ? x.Display() : "?");
                    if (val is { } lv && label?.Invoke(v.Name, lv) is { Length: > 0 } l) sb.Append(" (").Append(l).Append(')');
                    break;
                }
                case Unary u:
                    sb.Append(u.Op == "-" ? "−" : "not ");
                    Write(u.Operand);
                    break;
                case Binary b:
                    Write(b.Left);
                    sb.Append(' ').Append(Symbol(b.Op)).Append(' ');
                    Write(b.Right);
                    break;
                case Call c when c.Function is "lookup" or "lookuprange":
                    sb.Append(((VarRef)c.Args[0]).Name).Append('[');
                    for (int i = 1; i < c.Args.Count; i++)
                    {
                        if (i > 1) sb.Append(", ");
                        Write(c.Args[i]);
                    }
                    sb.Append(']');
                    break;
                case Call c when c.Function is "count" or "countpairs":
                    sb.Append(c.Function).Append('(').Append(((VarRef)c.Args[0]).Name);
                    for (int i = 1; i < c.Args.Count; i++)
                    {
                        sb.Append(", ");
                        Write(c.Args[i]);
                    }
                    sb.Append(')');
                    break;
                case Call c when ExprFacts.IsAggregate(c.Function):
                    sb.Append(c.Function).Append('(');
                    for (int i = 0; i < c.Args.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(c.Args[i] is VarRef pn ? pn.Name : Lexer.Quote(((TextLit)c.Args[i]).Value));
                    }
                    sb.Append(')');
                    break;
                case Call c when c.Function == "keyed" && c.Args.Count >= 2:
                    // B6: keyed(Property, key[, Holder]): the property and holder are names, not variables; the key is worked out
                    sb.Append("keyed(").Append(c.Args[0] is VarRef kp ? kp.Name : "?").Append(", ");
                    Write(c.Args[1]);
                    if (c.Args.Count > 2) sb.Append(", ").Append(c.Args[2] switch { VarRef kh => kh.Name, TextLit kt => Lexer.Quote(kt.Value), _ => "?" });
                    sb.Append(')');
                    break;
                case Call c when c.Function == "keyed2" && c.Args.Count >= 3:
                    // B21 #89: keyed2(Property, k1, k2[, Holder])
                    sb.Append("keyed2(").Append(c.Args[0] is VarRef kp2 ? kp2.Name : "?").Append(", ");
                    Write(c.Args[1]);
                    sb.Append(", ");
                    Write(c.Args[2]);
                    if (c.Args.Count > 3) sb.Append(", ").Append(c.Args[3] switch { VarRef kh => kh.Name, TextLit kt => Lexer.Quote(kt.Value), _ => "?" });
                    sb.Append(')');
                    break;
                case Call c when c.Function == "holder":
                    sb.Append("holder(").Append(((VarRef)c.Args[0]).Name).Append(", ").Append(((VarRef)c.Args[1]).Name).Append(')');
                    break;
                case Call c:
                    sb.Append(c.Function).Append('(');
                    for (int i = 0; i < c.Args.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        Write(c.Args[i]);
                    }
                    sb.Append(')');
                    break;
            }
            if (paren) sb.Append(')');
        }
    }

    internal static string Symbol(string op) => op switch
    {
        "*" => "×",
        "/" => "÷",
        "-" => "−",
        "<=" => "≤",
        ">=" => "≥",
        "!=" => "≠",
        "==" => "=",
        _ => op,
    };
}
