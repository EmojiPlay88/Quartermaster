using Quartermaster.Core;
using Quartermaster.Render;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

/// <summary>B21 #85: the formula masking of an attached* call over an attachment relation (hot-seat), on the invented Riverland session.
/// NL 1 has HqNo 7; NL 2 and NL 5 have Link 7; SK 1 (on the south's chart) has Link 8, SC 1 has HqNo 8.</summary>
[Collection(AppDataRootEnv.Name)]
public class AttachRelationMaskingTests : AggregateMaskingSessionBase
{
    private ModuleSession RelationSession()
    {
        var s = Session();
        s.UpdateRules(p =>
        {
            var props = p.Properties.ToList();
            props.Add(new PropertyDef { Id = "link", Name = "Link", Scope = PropertyScope.Pieces, Visibility = Visibility.Public });
            props.Add(new PropertyDef { Id = "hqno", Name = "HqNo", Scope = PropertyScope.Pieces, Visibility = Visibility.Public });
            var formulas = p.Formulas.ToList();
            formulas.Add(Formula("own-attached", "Own attached", "attachedsum(Trucks, \"" + Esc(P) + "\", \"Link = HqNo\")"));
            formulas.Add(Formula("all-attached", "All attached", "attachedsum(Trucks, \"\", \"Link = HqNo\")"));
            return p with { Properties = props, Formulas = formulas };
        });
        var st = State(Variant.Full);
        void Set(string piece, string prop, double v) => st.Ledgers[LedgerKey.Piece(piece)][prop] = v;
        Set("nl1", "hqno", 7);
        Set("nl2", "link", 7);
        Set("nl5", "link", 7);
        Set("sc1", "hqno", 8);
        Set("sk1", "link", 8);
        s.Game!.ReplaceWithSnapshot(st);
        return s;
    }

    [Fact]
    public void Own_pact_relation_sum_is_shown()
    {
        var s = RelationSession();
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "own-attached", "nl1");
        Assert.DoesNotContain(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal("4", v.ResultText);
    }

    [Fact]
    public void Relation_sum_without_side_test_is_hidden()
    {
        var s = RelationSession();
        s.SetViewSides(North);
        var (m, v) = Dialog(s, "all-attached", "nl1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        Assert.Equal(FormulaMasking.HiddenText, v.ResultText);
    }

    [Fact]
    public void Relation_sum_on_an_enemy_headquarters_counting_the_enemy_is_hidden()
    {
        var s = RelationSession();
        s.SetViewSides(North);
        var (m, _) = Dialog(s, "all-attached", "sc1");
        Assert.Contains(FormulaMasking.AggregateCallInput, m.Hidden);
        // the north's own-pact filter on the enemy headquarters: shown to the north (its Public key, none attached) ...
        var (mo, vo) = Dialog(s, "own-attached", "sc1");
        Assert.DoesNotContain(FormulaMasking.AggregateCallInput, mo.Hidden);
        Assert.Equal("0", vo.ResultText);
        // ... and hidden from the south, whom it does not let count the north's counters
        s.SetViewSides(South);
        var (ms, _) = Dialog(s, "own-attached", "sc1");
        Assert.Contains(FormulaMasking.AggregateCallInput, ms.Hidden);
    }
}
