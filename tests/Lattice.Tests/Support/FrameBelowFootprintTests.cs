using Lattice.Api;
using Lattice.Core.Catalogue;
using Lattice.Core.Ports;
using Lattice.Core.Support;
using static Lattice.Tests.Support.SupportBench;

namespace Lattice.Tests.Support;

/// <summary>
/// The frame-below rule as each prefab's own frame flag and cells ask it (<c>Stairs.CanConstruct</c>,
/// <c>HeatExchangerBase.CanConstruct</c>). A stairwell two large cells long along its own +Z is held by a frame under
/// either cell, each moved one cell down along its up; a plain frame-below piece of the same length looks under its
/// anchor cell alone; a stairs or a heat exchanger whose prefab asks no frame stands anywhere, and the game's own check
/// answers for it. Every case runs at turn 0 and turned to face -Z (180 degrees).
/// </summary>
public sealed class FrameBelowFootprintTests
{
    private const string Plain = "ModBigMachine";
    private const string Stairwell = "ModStairwell";
    private const string Stairs = "ModStairs";
    private const string Exchanger = "ModHeatExchanger";
    private const string FloorMachine = "ModFloorMachine";
    private const string Frame = "StructureFrameIron";
    private const string Wall = "StructureWallIron";

    /// <summary>Builds <paramref name="below"/> under the cell <paramref name="along"/> cells along the piece's own +Z; judges the piece.</summary>
    private static Finding Judge(string piece, string below, int along, int turn)
    {
        var sign = turn == 0 ? 1 : -1;
        var built = Scenario()
            .Built(below, Large(0, 0, sign * along))
            .Ghost(piece, Large(0, 1, 0), out var ghost, turn)
            .Build();
        return Verdict(Ready(Order(built)), ghost);
    }

    /// <summary>Judges the piece alone at <paramref name="at"/>, with nothing built anywhere.</summary>
    private static Finding InTheAir(string piece, Cell at, int turn)
    {
        var built = Scenario().Ghost(piece, at, out var ghost, turn).Build();
        return Verdict(Ready(Order(built)), ghost);
    }

    private static int Turned(int degrees) => degrees == 0 ? 0 : Facing(Direction.ZMinus);

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_plain_piece_with_a_frame_below_its_anchor_cell_passes(int degrees) =>
        Assert.IsType<Finding.Passes>(Judge(Plain, Frame, 0, Turned(degrees)));

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_plain_piece_with_a_frame_below_its_second_cell_only_still_needs_one_under_its_anchor(int degrees) =>
        AssertNeedsSupport(Judge(Plain, Frame, 1, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_plain_piece_with_no_frame_below_either_cell_needs_one(int degrees) =>
        AssertNeedsSupport(Judge(Plain, Frame, 5, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_stairwell_with_a_frame_below_its_anchor_cell_only_passes(int degrees) =>
        Assert.IsType<Finding.Passes>(Judge(Stairwell, Frame, 0, Turned(degrees)));

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_stairwell_with_a_frame_below_its_second_cell_only_passes(int degrees) =>
        Assert.IsType<Finding.Passes>(Judge(Stairwell, Frame, 1, Turned(degrees)));

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_stairwell_with_no_frame_below_either_cell_needs_one(int degrees) =>
        AssertNeedsSupport(Judge(Stairwell, Frame, 5, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_stairwell_with_only_a_wall_below_its_second_cell_needs_a_frame(int degrees) =>
        AssertNeedsSupport(Judge(Stairwell, Wall, 1, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void Stairs_whose_prefab_asks_no_frame_pass_in_the_air(int degrees)
    {
        Assert.IsType<Finding.Passes>(InTheAir(Stairs, Large(0, 5, 0), Turned(degrees)));
        AssertNeedsSupport(InTheAir(Plain, Large(0, 5, 0), Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_heat_exchanger_whose_prefab_asks_no_frame_passes_in_the_air(int degrees)
    {
        var high = new Cell(10, 100, 10);
        Assert.IsType<Finding.Passes>(InTheAir(Exchanger, high, Turned(degrees)));
        AssertNeedsSupport(InTheAir(FloorMachine, high, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");
    }

    [Fact]
    public void A_piece_whose_prefab_asks_no_frame_takes_no_support_group() =>
        Assert.True(Pieces.Named(Stairs).SupportGroup.IsNone);
}
