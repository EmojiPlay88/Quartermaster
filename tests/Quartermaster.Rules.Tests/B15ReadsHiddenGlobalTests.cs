namespace Quartermaster.Rules.Tests;

/// <summary>B15 (wishlist 99): <see cref="PropertyFacts.ReadsHidden"/> agrees with the player views for Globals: a Private Global, which
/// every view shows, is not a hidden read. Invented data.</summary>
public class B15ReadsHiddenGlobalTests
{
    private static PropertyDef P(string name, string? expr = null, Visibility vis = Visibility.Public, PropertyScope scope = PropertyScope.Pieces,
        List<string>? holders = null) =>
        new() { Id = "id" + name, Name = name, Expr = expr, Visibility = vis, Scope = scope, Holders = holders };

    private static RulesPack Pack(params PropertyDef[] props) => new()
    {
        Properties = props.ToList(),
        Holders = new() { new HolderDef { Id = "h-camp", Name = "Camp", SideId = "s1" } },
        Sides = new() { new SideDef { Id = "s1", Name = "Uplanders" }, new SideDef { Id = "s2", Name = "Lowlanders" } },
    };

    private static PropertyDef Named(RulesPack pack, string name) => pack.PropertyByName(name)!;

    [Fact]
    public void Piece_property_over_a_private_global_is_not_hidden()
    {
        var pack = Pack(P("Tide", vis: Visibility.Private, scope: PropertyScope.Holders), P("Draft", "Tide + 1"));
        Assert.False(PropertyFacts.ReadsHidden(pack, Named(pack, "Draft")));
        Assert.True(PropertyFacts.IsPublic(pack, Named(pack, "Draft")));
    }

    [Fact]
    public void Piece_property_over_a_private_piece_value_stays_hidden()
    {
        var pack = Pack(P("Crew", vis: Visibility.Private), P("Draft", "Crew + 1"));
        Assert.True(PropertyFacts.ReadsHidden(pack, Named(pack, "Draft")));
    }

    [Fact]
    public void Piece_property_over_a_private_both_scope_value_stays_hidden()
    {
        // a Both-scope name reads the piece's own value on a piece
        var pack = Pack(P("Crew", vis: Visibility.Private, scope: PropertyScope.Both), P("Draft", "Crew + 1"));
        Assert.True(PropertyFacts.ReadsHidden(pack, Named(pack, "Draft")));
    }

    [Fact]
    public void Computed_global_is_followed()
    {
        // a computed Global over a Private Global: seen by everyone
        var open = Pack(P("Tide", vis: Visibility.Private, scope: PropertyScope.Holders),
            P("Flood", "Tide * 2", Visibility.Private, PropertyScope.Holders), P("Draft", "Flood + 1"));
        Assert.False(PropertyFacts.ReadsHidden(open, Named(open, "Draft")));
        // a computed Global over a holder() read of another side's holder: hidden, through the Global too
        var shut = Pack(P("Store", vis: Visibility.Private, scope: PropertyScope.Holders),
            P("Flood", "holder(Camp, Store)", Visibility.Public, PropertyScope.Holders), P("Draft", "Flood + 1"));
        Assert.True(PropertyFacts.ReadsHidden(shut, Named(shut, "Draft")));
    }

    [Fact]
    public void Holder_computed_property_reads_its_own_holder_and_stays_hidden()
    {
        // worked out for every holder (another side's included): its Private read is that holder's value
        var pack = Pack(P("Store", vis: Visibility.Private, scope: PropertyScope.Holders), P("Stock", "Store + 1", scope: PropertyScope.Holders));
        Assert.True(PropertyFacts.ReadsHidden(pack, Named(pack, "Stock")));
        var both = Pack(P("Store", vis: Visibility.Private, scope: PropertyScope.Holders), P("Stock", "Store + 1", scope: PropertyScope.Both));
        Assert.True(PropertyFacts.ReadsHidden(both, Named(both, "Stock")));
    }

    [Fact]
    public void Global_only_computed_property_reads_globals()
    {
        var pack = Pack(P("Tide", vis: Visibility.Private, scope: PropertyScope.Holders),
            P("Flood", "Tide * 2", scope: PropertyScope.Holders, holders: new() { HolderDef.GlobalId }));
        Assert.False(PropertyFacts.ReadsHidden(pack, Named(pack, "Flood")));
    }

    [Fact]
    public void Validator_no_longer_warns_for_a_private_global_read()
    {
        var pack = Pack(P("Tide", vis: Visibility.Private, scope: PropertyScope.Holders), P("Draft", "Tide + 1"));
        Assert.DoesNotContain(RulesValidator.Validate(pack), i => i.Message.Contains("computed from hidden data"));
    }
}
