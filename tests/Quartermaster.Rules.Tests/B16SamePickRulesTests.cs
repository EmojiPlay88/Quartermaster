using System.Text.Json;

namespace Quartermaster.Rules.Tests;

/// <summary>B16 (wishlist 80): "same pick as" in the pack and the validator (invented data).</summary>
public class B16SamePickRulesTests
{
    private const string F = "Formula \"Resupply\": ";

    private static RulesPack Pack(params VariableBinding[] extra) => new()
    {
        Properties = new()
        {
            new PropertyDef { Id = "fuel", Name = "Fuel", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
            new PropertyDef { Id = "ammo", Name = "Ammo", Scope = PropertyScope.Pieces, Visibility = Visibility.Public },
        },
        Formulas = new()
        {
            new FormulaDef
            {
                Id = "f1", Name = "Resupply", Text = "P + A",
                Bindings = new List<VariableBinding> { new() { Variable = "P", Kind = BindingKind.Piece, Property = "fuel" } }.Concat(extra).ToList(),
                Outputs = new() { new FormulaOutput { Target = OutputTarget.Piece, PieceVariable = "A", Property = "ammo", Op = OutputOp.Add, Expr = "1" } },
            },
        },
    };

    private static VariableBinding A(string? same = "P", BindingKind kind = BindingKind.Piece) =>
        new() { Variable = "A", Kind = kind, Property = "ammo", SamePickAs = same };

    private static List<string> Errors(RulesPack p) =>
        RulesValidator.Validate(p, null, null).Where(i => i.Severity == RulesIssueSeverity.Error).Select(i => i.Message).ToList();

    [Fact]
    public void A_good_reader_has_no_error() => Assert.Empty(Errors(Pack(A())));

    [Fact]
    public void Validator_checks_the_source()
    {
        Assert.Contains(F + "variable \"A\" reads its own pick", Errors(Pack(A("A"))));
        Assert.Contains(F + "variable \"A\" reads the pick of \"Nope\", which is not a Piece binding of this formula", Errors(Pack(A("Nope"))));
        var chain = Pack(A(), new VariableBinding { Variable = "B", Kind = BindingKind.Piece, Property = "fuel", SamePickAs = "A" });
        Assert.Contains(F + "variable \"B\" reads the pick of \"A\", which reads another pick itself", Errors(chain));
        var notPiece = Pack(A("N"), new VariableBinding { Variable = "N", Kind = BindingKind.Input });
        Assert.Contains(F + "variable \"A\" reads the pick of \"N\", which is not a Piece binding of this formula", Errors(notPiece));
        Assert.Contains(F + "variable \"A\" has \"same pick as\" but is not a Piece binding", Errors(Pack(A(kind: BindingKind.Unit))));
    }

    [Fact]
    public void A_reader_has_no_filter_or_same_hex_of_its_own()
    {
        Assert.Contains(F + "variable \"A\" reads the pick of \"P\"; its own piece filter is not used, remove it", Errors(Pack(A() with { PieceFilter = "1 == 1" })));
        Assert.Contains(F + "variable \"A\" reads the pick of \"P\"; its own \"same hex\" is not used, clear it", Errors(Pack(A() with { SameHex = true })));
    }

    [Fact]
    public void Pack_json_omits_a_null_source_and_keeps_a_set_one()
    {
        var plain = JsonSerializer.Serialize(Pack(), RulesPackIo.JsonOptions);
        Assert.DoesNotContain("samePickAs", plain);
        var set = JsonSerializer.Serialize(Pack(A()), RulesPackIo.JsonOptions);
        Assert.Contains("\"samePickAs\": \"P\"", set);
        var dir = Path.Combine(Path.GetTempPath(), "qm-b16sp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "p.qmrules");
            RulesPackIo.Save(Pack(A("  ")), path);
            Assert.Null(RulesPackIo.Load(path).Formulas[0].Bindings[1].SamePickAs);
        }
        finally { Directory.Delete(dir, true); }
    }
}
