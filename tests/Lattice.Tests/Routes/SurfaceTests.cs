using System;
using System.Collections.Generic;
using System.Linq;
using Lattice.Api;
using Lattice.Core.Grid;
using Lattice.Core.Ports;
using Lattice.Core.Routes;
using Lattice.TestKit;
using static Lattice.Tests.Runs.RunBench;

namespace Lattice.Tests.Routes;

/// <summary>
/// <see cref="RouteRequest.Surface"/>: a route drawn on a floor or wall keeps to it, goes round a block on it while that
/// costs no more than hopping over, and otherwise hops over right at the block; a raised end or pin is reached by rising
/// under it; a route whose ends are both on the surface's side never goes behind it. Routes are written as their corner
/// cells, in small cells from <see cref="Origin"/>. Each state bound is the count measured when the search was built,
/// plus a quarter.
/// </summary>
public sealed class SurfaceTests
{
    private static readonly Cell Start = At(2, 2, 2);

    private static SurfacePlane Floor => new(SignedAxis.YPlus, Start.Y);

    private static SurfacePlane Wall => new(SignedAxis.ZPlus, Start.Z);

    private static RouteToggles ToolToggles =>
        RouteBench.Off with { FewestBends = true, KeepOffLines = true, NoBridging = true, KeepPortsFree = true, KeepDoorsAndWindowsClear = true };

    /// <summary>Every cell open but these.</summary>
    private sealed class Blocked(IEnumerable<Cell> cells) : IRouteCells
    {
        private readonly HashSet<Cell> _cells = new(cells);

        public bool Enters(Cell cell, Direction heading) => !_cells.Contains(cell);

        public Lattice.Core.Routes.Refusal Why(Cell cell, Direction heading) =>
            Enters(cell, heading) ? Lattice.Core.Routes.Refusal.None : Lattice.Core.Routes.Refusal.Collides;
    }

    private static RouteOutcome Search(Cell from, Cell to, IEnumerable<Cell> blocked, Option<SurfacePlane> surface, bool fewestBends = true) =>
        new RouteSearch(new CubeGrid(), GridSize.Small, from, to, new Blocked(blocked), fewestBends, RouteLimits.Default,
            SearchOptions.None with { Surface = surface }).Find();

    private static RouteOutcome.Found Found(RouteOutcome outcome) => Assert.IsType<RouteOutcome.Found>(outcome);

    /// <summary>A cell <paramref name="level"/> cells off the floor at (x, z), or off the wall with z read along the wall's y.</summary>
    private static Cell OnPlane(bool wall, int x, int level, int z) => wall ? At(x, z, 2 + level) : At(x, 2 + level, z);

    private static IEnumerable<Cell> Box(int x0, int x1, int y0, int y1, int z0, int z1)
    {
        for (var x = x0; x <= x1; x++)
            for (var y = y0; y <= y1; y++)
                for (var z = z0; z <= z1; z++)
                    yield return At(x, y, z);
    }

    private static string Written(Cell cell) => $"{(cell.X - Origin.X) / 5},{(cell.Y - Origin.Y) / 5},{(cell.Z - Origin.Z) / 5}";

    /// <summary>The route's first cell, every cell where it turns, and its last cell.</summary>
    private static string Corners(IReadOnlyList<Cell> cells)
    {
        var corners = new List<string> { Written(cells[0]) };
        for (var i = 1; i + 1 < cells.Count; i++)
        {
            var (a, b, c) = (cells[i - 1], cells[i], cells[i + 1]);
            if (b.X - a.X != c.X - b.X || b.Y - a.Y != c.Y - b.Y || b.Z - a.Z != c.Z - b.Z)
                corners.Add(Written(b));
        }

        corners.Add(Written(cells[cells.Count - 1]));
        return string.Join(" ", corners);
    }

    private static void AssertFound(RouteOutcome outcome, string corners, int states)
    {
        var found = Found(outcome);
        Assert.Equal(corners, Corners(found.Cells));
        Assert.InRange(found.Expanded, 1, states);
    }

    private static RouteRequest OnFloor(RouteBench bench, Cell from, Cell to, RouteToggles toggles) =>
        bench.Route(bench.Runs.Cable, from, to, toggles) with { Surface = Option.Some(Floor) };

    /// <summary>Real cable straights along z through x, y, z from <paramref name="fromZ"/> to <paramref name="toZ"/>.</summary>
    private static void LineAlongZ(RouteBench bench, int x, int y, int fromZ, int toZ)
    {
        for (var z = fromZ; z <= toZ; z++)
            bench.Runs.Real("StructureCableStraight", At(x, y, z));
    }

    /// <summary>A built floor: iron plates on the floor face of every large cell the run's level lies in, over the given large cells.</summary>
    private static void FloorPlate(RouteBench bench, int fromI, int toI, int fromK, int toK)
    {
        for (var i = fromI; i <= toI; i++)
            for (var k = fromK; k <= toK; k++)
                bench.Runs.Real("StructureWallIron", RouteBench.Large(i, 0, k), bench.Sending(Direction.ZMinus, Direction.YMinus));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void On_a_clear_floor_an_l_keeps_to_the_floor_with_one_corner(bool fewestBends) =>
        AssertFound(Search(Start, At(10, 2, 8), [], Option.Some(Floor), fewestBends), "2,2,2 10,2,2 10,2,8", 34);

    [Fact]
    public void A_one_cell_block_on_the_floor_is_gone_round_on_the_floor() =>
        AssertFound(Search(Start, At(10, 2, 2), [At(6, 2, 2)], Option.Some(Floor)), "2,2,2 2,2,3 10,2,3 10,2,2", 29);

    [Fact]
    public void A_line_across_the_floor_from_z_minus_6_to_6_is_gone_round_at_z_7() =>
        AssertFound(Search(Start, At(10, 2, 2), Box(6, 6, 2, 2, -6, 6), Option.Some(Floor)), "2,2,2 2,2,7 10,2,7 10,2,2", 220);

    [Fact]
    public void A_block_across_the_floor_from_wall_to_wall_is_hopped_right_at_it() =>
        AssertFound(Search(At(0, 2, 0), At(8, 2, 0), Box(4, 4, 2, 2, -40, 40), Option.Some(Floor)), "0,2,0 3,2,0 3,3,0 5,3,0 5,2,0 8,2,0", 643);

    [Fact]
    public void A_two_high_block_across_the_floor_is_hopped_over_never_under()
    {
        var found = Found(Search(At(0, 2, 0), At(8, 2, 0), Box(4, 4, 2, 3, -40, 40), Option.Some(Floor)));

        Assert.Equal("0,2,0 3,2,0 3,4,0 5,4,0 5,2,0 8,2,0", Corners(found.Cells));
        Assert.All(found.Cells, cell => Assert.True(cell.Y >= Start.Y, $"{Written(cell)} is under the floor"));
        Assert.InRange(found.Expanded, 1, 1268);
    }

    [Fact]
    public void A_thick_tall_wall_across_a_forty_cell_run_is_hopped_inside_the_bound()
    {
        var outcome = Search(At(0, 2, 0), At(40, 2, 0), Box(12, 16, 2, 3, -40, 40), Option.Some(Floor));

        AssertFound(outcome, "0,2,0 11,2,0 11,4,0 17,4,0 17,2,0 40,2,0", 5557);
        Assert.True(Found(outcome).Expanded < RouteLimits.Default.ExpansionsFor(40));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(14)]
    [InlineData(-2)]
    [InlineData(-4)]
    [InlineData(-8)]
    public void A_raised_or_lowered_end_is_reached_by_rising_or_dropping_only_under_it(int levels)
    {
        var to = At(10, 2 + levels, 4);

        var found = Found(Search(Start, to, [], Option.Some(Floor)));
        var without = Found(Search(Start, to, [], Option<SurfacePlane>.None));

        Assert.Equal($"2,2,2 10,2,2 10,2,4 {Written(to)}", Corners(found.Cells));
        Assert.All(found.Cells.Where(cell => cell.Y != Start.Y), cell => Assert.True(cell.X == to.X && cell.Z == to.Z, $"{Written(cell)} leaves the floor away from the end"));
        Assert.True(found.Expanded <= without.Expanded, $"{found.Expanded} states with the floor, {without.Expanded} without");
    }

    [Theory]
    [InlineData(false, 2, 95)]
    [InlineData(false, 4, 107)]
    [InlineData(false, 8, 127)]
    [InlineData(true, 2, 95)]
    [InlineData(true, 4, 107)]
    [InlineData(true, 8, 127)]
    public void With_the_cell_under_a_raised_end_blocked_the_route_climbs_beside_it(bool wall, int levels, int states)
    {
        var to = OnPlane(wall, 10, levels, 4);

        var found = Found(Search(Start, to, [OnPlane(wall, 10, 0, 4)], Option.Some(wall ? Wall : Floor)));

        var climb = OnPlane(wall, 10, 0, 3);
        var top = OnPlane(wall, 10, levels, 3);
        Assert.Equal($"2,2,2 10,2,2 {Written(climb)} {Written(top)} {Written(to)}", Corners(found.Cells));
        Assert.InRange(found.Expanded, 1, states);
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, false, 3)]
    [InlineData(false, false, 4)]
    [InlineData(false, false, 6)]
    [InlineData(false, false, 8)]
    [InlineData(false, true, 2)]
    [InlineData(false, true, 4)]
    [InlineData(false, true, 8)]
    [InlineData(true, false, 2)]
    [InlineData(true, false, 6)]
    [InlineData(true, true, 3)]
    [InlineData(true, true, 8)]
    public void Under_a_raised_end_over_a_3x3_patch_or_machine_the_route_climbs_beside_it(bool wall, bool machine, int levels)
    {
        var to = OnPlane(wall, 10, levels, 4);
        var blocked = new List<Cell>();
        for (var x = 9; x <= 11; x++)
            for (var z = 3; z <= 5; z++)
                for (var level = 0; level < (machine ? levels : 1); level++)
                    blocked.Add(OnPlane(wall, x, level, z));

        var found = Found(Search(Start, to, blocked, Option.Some(wall ? Wall : Floor)));

        Assert.Equal($"2,2,2 10,2,2 {Written(OnPlane(wall, 10, levels, 2))} {Written(to)}", Corners(found.Cells));
        Assert.InRange(found.Expanded, 1, 105);
    }

    [Fact]
    public void Six_up_over_a_5x5_machine_the_route_climbs_beside_it() =>
        AssertFound(Search(Start, At(10, 8, 4), Box(8, 12, 2, 7, 2, 6), Option.Some(Floor)), "2,2,2 2,2,4 7,2,4 7,8,4 10,8,4", 303);

    [Fact]
    public void A_wall_run_to_a_higher_end_keeps_every_cell_on_the_wall()
    {
        var found = Found(Search(Start, At(10, 8, 2), Box(6, 6, 0, 6, 2, 2), Option.Some(Wall)));

        Assert.All(found.Cells, cell => Assert.Equal(Start.Z, cell.Z));
        Assert.Equal("2,2,2 2,8,2 10,8,2", Corners(found.Cells));
        Assert.InRange(found.Expanded, 1, 22);
    }

    [Fact]
    public void An_end_enclosed_on_the_floor_is_reached_by_one_hop_over_the_enclosure()
    {
        var ring = Box(5, 11, 2, 2, -1, 5).Where(cell => cell.X == At(5, 0, 0).X || cell.X == At(11, 0, 0).X || cell.Z == At(0, 0, -1).Z || cell.Z == At(0, 0, 5).Z);

        AssertFound(Search(Start, At(8, 2, 2), ring, Option.Some(Floor)), "2,2,2 4,2,2 4,3,2 6,3,2 6,2,2 8,2,2", 812);
    }

    [Fact]
    public void A_pin_six_up_is_reached_by_rising_under_it_and_left_without_doubling_back()
    {
        var bench = new RouteBench();

        var plan = bench.Plan(OnFloor(bench, Start, At(12, 2, 2), ToolToggles) with { Via = ValueList.Of(At(8, 8, 2)) });

        Assert.Equal("2,2,2 8,2,2 8,8,2 9,8,2 9,2,2 12,2,2", Corners(plan.Run.Cells));
        Assert.InRange(plan.Expanded, 1, 28);
    }

    [Fact]
    public void A_raised_pin_over_a_line_is_climbed_to_beside_the_line()
    {
        var bench = new RouteBench();
        LineAlongZ(bench, 8, 2, -6, 10);

        var plan = bench.Plan(OnFloor(bench, Start, At(12, 2, 2), ToolToggles) with { Via = ValueList.Of(At(8, 6, 2)) });

        Assert.Equal("2,2,2 7,2,2 7,6,2 9,6,2 9,2,2 12,2,2", Corners(plan.Run.Cells));
        Assert.InRange(plan.Expanded, 1, 34);
    }

    [Theory]
    [InlineData("2,2,6 10,2,6", "10,2,2")]
    [InlineData("2,2,6 8,2,6 8,2,10", "12,2,10")]
    public void Pins_on_the_floor_are_the_routes_exact_corners(string pins, string end)
    {
        var bench = new RouteBench();
        var via = pins.Split(' ').Select(Cell).ToArray();

        var plan = bench.Plan(OnFloor(bench, Start, Cell(end), ToolToggles) with { Via = ValueList.From(via) });

        Assert.Equal($"2,2,2 {pins} {end}", Corners(plan.Run.Cells));
        Assert.InRange(plan.Expanded, 1, 23);
    }

    private static Cell Cell(string written)
    {
        var parts = written.Split(',').Select(int.Parse).ToArray();
        return At(parts[0], parts[1], parts[2]);
    }

    [Fact]
    public void A_real_cable_under_a_raised_end_is_climbed_past_beside_it()
    {
        var bench = new RouteBench();
        for (var y = 2; y <= 5; y++)
            bench.Runs.Real("StructureCableStraight", At(10, y, 4), bench.Sending(Direction.ZPlus, Direction.YPlus));

        var plan = bench.Plan(OnFloor(bench, Start, At(10, 6, 4), ToolToggles));

        Assert.Equal("2,2,2 10,2,2 10,2,3 10,6,3 10,6,4", Corners(plan.Run.Cells));
        Assert.InRange(plan.Expanded, 1, 100);
    }

    [Fact]
    public void A_boxed_in_start_is_no_route_and_names_the_cell_behind_the_floor()
    {
        var around = new[] { At(3, 2, 2), At(1, 2, 2), At(2, 3, 2), At(2, 2, 3), At(2, 2, 1) };

        var none = Assert.IsType<RouteOutcome.NoRoute>(Search(Start, At(12, 2, 2), around, Option.Some(Floor)));

        Assert.Equal(ReasonCodes.NoRoute, none.Why.Code);
        Assert.Equal(1, none.Expanded);
        Assert.Contains("y-:behind-surface", none.Why.Facts["stopped"].Split(','));
    }

    [Fact]
    public void A_boxed_in_end_reaches_the_search_limit_not_no_route()
    {
        var to = At(12, 2, 2);
        var around = new[] { At(13, 2, 2), At(11, 2, 2), At(12, 3, 2), At(12, 1, 2), At(12, 2, 3), At(12, 2, 1) };

        var limit = Assert.IsType<RouteOutcome.SearchLimit>(Search(Start, to, around, Option.Some(Floor)));

        Assert.Equal(ReasonCodes.SearchLimit, limit.Why.Code);
        Assert.Equal(RouteLimits.Default.ExpansionsFor(10), limit.Expanded);
    }

    [Fact]
    public void A_surface_facing_no_direction_is_refused_as_an_invalid_value()
    {
        var bench = new RouteBench();
        var request = bench.Route(bench.Runs.Cable, Start, At(12, 2, 2)) with { Surface = Option.Some(new SurfacePlane(default, Start.Y)) };

        var why = bench.Refusal(request);

        Assert.Equal(ReasonCodes.InvalidValue, why.Code);
        Assert.Equal("surface", why.Facts["problem"]);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    [InlineData(-7)]
    public void A_surface_off_the_kits_grid_is_refused_as_an_invalid_value_never_rounded_to_a_row(int offset)
    {
        var bench = new RouteBench();
        var request = bench.Route(bench.Runs.Cable, Start, At(12, 2, 2), ToolToggles) with
        {
            Surface = Option.Some(new SurfacePlane(SignedAxis.YPlus, Start.Y + offset)),
        };

        var why = bench.Refusal(request);

        Assert.Equal(ReasonCodes.InvalidValue, why.Code);
        Assert.Equal("surface", why.Facts["problem"]);
    }

    [Fact]
    public void A_surface_on_the_grid_at_another_level_than_the_start_is_accepted()
    {
        var bench = new RouteBench();
        var to = At(10, 2, 8);

        var plan = bench.Plan(bench.Route(bench.Runs.Cable, Start, to, ToolToggles) with
        {
            Surface = Option.Some(new SurfacePlane(SignedAxis.YPlus, At(0, 1, 0).Y)),
        });

        Assert.Equal(to, plan.Run.Cells[plan.Run.Cells.Count - 1]);
    }

    [Fact]
    public void A_start_boxed_in_by_lines_on_the_floor_is_refused_naming_behind_surface_below_it()
    {
        var bench = new RouteBench();
        foreach (var cell in new[] { At(3, 2, 2), At(1, 2, 2), At(2, 3, 2), At(2, 2, 3), At(2, 2, 1) })
            bench.Runs.Real("StructureCableStraight", cell);

        var why = bench.Refusal(OnFloor(bench, Start, At(12, 2, 2), RouteBench.Off with { KeepOffLines = true }));

        Assert.Equal(ReasonCodes.NoRoute, why.Code);
        Assert.Contains("y-:behind-surface", why.Facts["stopped"].Split(','));
    }

    [Fact]
    public void With_no_surface_a_route_with_no_tie_is_the_same_cells_as_before()
    {
        var bench = new RouteBench();
        var far = At(18, 2, 2);

        var plan = bench.Plan(bench.Route(bench.Runs.Cable, Start, far, ToolToggles));

        Assert.Equal(Enumerable.Range(2, 17).Select(x => At(x, 2, 2)).ToArray(), plan.Run.Cells.ToArray());
    }

    [Fact]
    public void With_hugging_on_a_real_floor_an_l_keeps_to_the_floor_at_no_more_cost()
    {
        var bench = new RouteBench();
        FloorPlate(bench, -6, 12, -6, 10);
        var to = At(10, 2, 8);

        var hug = bench.Plan(OnFloor(bench, Start, to, ToolToggles with { HugFramesAndWalls = true }));
        var plain = bench.Plan(OnFloor(bench, Start, to, ToolToggles));

        Assert.Equal("2,2,2 10,2,2 10,2,8", Corners(hug.Run.Cells));
        Assert.InRange(hug.Expanded, 1, Math.Min(34, 2 * plain.Expanded));
    }

    [Fact]
    public void With_hugging_on_a_real_floor_a_line_from_wall_to_wall_is_hopped_right_at_it()
    {
        var bench = new RouteBench();
        FloorPlate(bench, -6, 10, -8, 8);
        LineAlongZ(bench, 4, 2, -36, 36);

        var hug = bench.Plan(OnFloor(bench, At(0, 2, 0), At(8, 2, 0), ToolToggles with { HugFramesAndWalls = true }));

        Assert.Equal("0,2,0 3,2,0 3,3,0 5,3,0 5,2,0 8,2,0", Corners(hug.Run.Cells));
        Assert.InRange(hug.Expanded, 1, 643);
    }

    [Fact]
    public void With_hugging_on_a_real_floor_a_thick_tall_line_wall_on_a_forty_cell_run_is_hopped_inside_the_bound()
    {
        var bench = new RouteBench();
        FloorPlate(bench, -9, 18, -9, 8);
        for (var x = 12; x <= 14; x++)
            for (var y = 2; y <= 3; y++)
                LineAlongZ(bench, x, y, -36, 36);

        var hug = bench.Plan(OnFloor(bench, At(0, 2, 0), At(40, 2, 0), ToolToggles with { HugFramesAndWalls = true }));

        Assert.Equal("0,2,0 11,2,0 11,4,0 15,4,0 15,2,0 40,2,0", Corners(hug.Run.Cells));
        Assert.InRange(hug.Expanded, 1, 3809);
    }
}
