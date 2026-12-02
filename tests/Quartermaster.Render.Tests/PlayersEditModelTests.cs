using Quartermaster.Core;
using Quartermaster.Rules;

namespace Quartermaster.Render.Tests;

public class PlayersEditModelTests
{
    private static RulesPack Pack(params string[] sides) => new()
    {
        Sides = sides.Select(s => new SideDef { Id = s.ToLowerInvariant(), Name = s }).ToList(),
    };

    private static RulesPack Three() => Pack("Red", "Blue", "Green");

    private static PlayersEditModel TwoPlayers(RulesPack pack)
    {
        var m = new PlayersEditModel(pack, Array.Empty<PlayerDef>());
        m.FillTwoPlayersForTests();
        return m;
    }

    [Fact]
    public void Starts_with_one_player_holding_every_side()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        var row = Assert.Single(m.Rows);
        Assert.Equal("Player 1", row.Name);
        Assert.Equal("p1", row.Id);
        Assert.All(row.Held, h => Assert.True(h));
        Assert.Equal(3, row.Held.Length);
        Assert.Empty(m.Result);
    }

    [Fact]
    public void Ticking_a_side_takes_it_from_others()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        var b = m.Add();
        m.SetSide(b, 0, true);
        Assert.True(b.Held[0]);
        Assert.False(m.Rows[0].Held[0]);
        Assert.True(m.Rows[0].Held[1]);
    }

    [Fact]
    public void Remove_disabled_with_one_row()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        Assert.False(m.CanRemove);
        m.Remove(m.Rows[0]);
        Assert.Single(m.Rows);
        m.Add();
        Assert.True(m.CanRemove);
    }

    [Fact]
    public void Add_disabled_at_MaxPlayers()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        while (m.Rows.Count < Players.MaxPlayers) { Assert.True(m.CanAdd); m.Add(); }
        Assert.False(m.CanAdd);
    }

    [Fact]
    public void Twelve_players_allowed()
    {
        // B10 Task 3: a pack with many allied sides seats one player per side, up to 12.
        var names = Enumerable.Range(1, 13).Select(i => "Side" + i).ToArray();
        var players = Enumerable.Range(1, 12).Select(i => new PlayerDef("p" + i, "Player " + i, new[] { "side" + i })).ToList();
        Assert.Equal(12, Players.MaxPlayers);
        Assert.Null(Players.Validate(players, Pack(names.Take(12).ToArray())));
        players.Add(new PlayerDef("p13", "Player 13", new[] { "side13" }));
        Assert.Equal("At most 12 players are allowed.", Players.Validate(players, Pack(names)));
    }

    [Fact]
    public void Removed_id_not_reused()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        var p2 = m.Add();
        Assert.Equal("p2", p2.Id);
        m.Remove(p2);
        Assert.Equal("p3", m.Add().Id);
    }

    [Fact]
    public void Result_empty_for_one_player() =>
        Assert.Empty(new PlayersEditModel(Three(), Array.Empty<PlayerDef>()).Result);

    [Fact]
    public void Result_trims_names()
    {
        var m = TwoPlayers(Three());
        m.SetName(m.Rows[0], "  Anna ");
        Assert.Equal("Anna", m.Result[0].Name);
    }

    [Fact]
    public void Problem_null_for_valid_two_players()
    {
        var m = TwoPlayers(Three());
        m.SetName(m.Rows[0], "Anna");
        m.SetName(m.Rows[1], "Ben");
        Assert.Null(m.Problem);
        Assert.Equal(new[] { "red", "green" }, m.Result[0].Sides);
        Assert.Equal(new[] { "blue" }, m.Result[1].Sides);
    }

    [Fact]
    public void Problem_from_Players_Validate()
    {
        var pack = Three();
        var m = TwoPlayers(pack);
        m.SetSide(m.Rows[0], 0, false);
        Assert.Equal(Players.Validate(m.Result, pack), m.Problem);
        Assert.Equal("Red is not held by any player.", m.Problem);
    }

    [Fact]
    public void Problem_without_pack()
    {
        var m = new PlayersEditModel(null, new[]
        {
            new PlayerDef("p1", "Anna", new[] { "red" }), new PlayerDef("p2", "Ben", new[] { "blue" }),
        });
        Assert.Equal("Open a rules pack to set up players.", m.Problem);
    }

    [Fact]
    public void Hint_without_pack()
    {
        var m = new PlayersEditModel(null, Array.Empty<PlayerDef>());
        Assert.Equal("Open a rules pack to set up players.", m.Hint);
        Assert.False(m.CanAdd);
        Assert.False(m.CanHaveSeveral);
    }

    [Fact]
    public void Hint_with_one_side()
    {
        var m = new PlayersEditModel(Pack("Red"), Array.Empty<PlayerDef>());
        Assert.Equal("The rules pack has fewer than two sides: one player plays everything.", m.Hint);
        Assert.False(m.CanAdd);
    }

    [Fact]
    public void Hint_with_sides()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        Assert.Equal($"Each side is held by exactly one player (at most {Players.MaxPlayers} players).", m.Hint);
        Assert.True(m.CanAdd);
    }

    [Fact]
    public void Changed_fires_on_edits()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        var n = 0;
        m.Changed += () => n++;
        var r = m.Add();
        m.SetName(r, "Ben");
        m.SetSide(r, 0, true);
        m.Remove(r);
        Assert.Equal(4, n);
    }

    [Fact]
    public void Same_ignores_solo_lists_and_respects_order()
    {
        var a = new PlayerDef("p1", "Anna", new[] { "red" });
        var b = new PlayerDef("p2", "Ben", new[] { "blue" });
        Assert.True(PlayersEditModel.Same(Array.Empty<PlayerDef>(), new[] { a }));
        Assert.True(PlayersEditModel.Same(new[] { a, b }, new[] { a, b }));
        Assert.False(PlayersEditModel.Same(new[] { a, b }, new[] { b, a }));
        Assert.False(PlayersEditModel.Same(new[] { a, b }, Array.Empty<PlayerDef>()));
    }

    // ---- B20 #76: a whole alliance in one tick (invented sides) ----

    private static RulesPack Teams() => new()
    {
        Sides = new()
        {
            new SideDef { Id = "nf", Name = "North Foot", AllianceId = "North" },
            new SideDef { Id = "nc", Name = "North Carts", AllianceId = "North" },
            new SideDef { Id = "sf", Name = "South Foot", AllianceId = "South" },
            new SideDef { Id = "sc", Name = "South Carts", AllianceId = "south" },
            new SideDef { Id = "neutral", Name = "Neutral" },
        },
    };

    [Fact]
    public void Alliance_tick_gives_and_takes_every_side_of_the_alliance()
    {
        var m = new PlayersEditModel(Teams(), Array.Empty<PlayerDef>());
        Assert.Equal(new[] { "North", "South" }, m.Alliances.Select(a => a.Name));
        var p1 = m.Rows[0];
        var p2 = m.Add();
        Assert.Equal(true, m.AllianceHeld(p1, 1));
        Assert.Equal(false, m.AllianceHeld(p2, 1));
        var changed = 0;
        m.Changed += () => changed++;
        m.SetAlliance(p2, 1, true);   // taken from player 1, as a side tick takes
        Assert.Equal(1, changed);
        Assert.Equal(new[] { "nf", "nc", "neutral" }, m.Result[0].Sides);
        Assert.Equal(new[] { "sf", "sc" }, m.Result[1].Sides);
        Assert.Null(m.Problem);
        m.SetSide(p2, 3, false);
        Assert.Null(m.AllianceHeld(p2, 1));   // partly held
        m.SetAlliance(p2, 1, true);           // one tick gives the rest
        Assert.Equal(true, m.AllianceHeld(p2, 1));
        m.SetAlliance(p2, 1, false);
        Assert.Equal(false, m.AllianceHeld(p2, 1));
        Assert.Equal(new[] { "nf", "nc", "neutral" }, m.Result[0].Sides);
        Assert.Empty(m.Result[1].Sides);
    }

    [Fact]
    public void No_alliances_means_no_alliance_ticks()
    {
        var m = new PlayersEditModel(Three(), Array.Empty<PlayerDef>());
        Assert.Empty(m.Alliances);
        m.SetAlliance(m.Rows[0], 0, false);   // out of range: nothing happens
        Assert.All(m.Rows[0].Held, h => Assert.True(h));
    }

    [Fact]
    public void Side_choice_offers_alliances_of_two_or_more_offered_sides()
    {
        var sides = Teams().Sides;
        var groups = SideChoiceModel.Alliances(sides.Where(s => s.Id != "nc").ToList());
        Assert.Equal("South", Assert.Single(groups).Name);
        Assert.Equal("All of South", SideChoiceModel.AllianceLabel(groups[0]));
        // "All of" in the side choice means every offered side of the alliance (a side another player holds is not offered); the tip says so
        Assert.Equal("Ticks every side of South offered here; a side of South another player holds is not offered.", SideChoiceModel.OfferedAllianceTip(groups[0]));
    }
}
