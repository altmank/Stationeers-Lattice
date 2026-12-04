using Lattice.Api;
using Lattice.Core.Catalogue;
using Lattice.Core.Ports;
using Lattice.Core.Support;
using static Lattice.Tests.Support.SupportBench;

namespace Lattice.Tests.Support;

/// <summary>
/// A large FrameBelow piece that spans two large cells along its own +Z (the 4 m run of a stairs). Lattice looks only at
/// the cell below the anchor; the game takes every footprint cell shifted one grid down and accepts when any of them
/// holds a mounting structure. Each case pins today's Lattice verdict and says what the game does.
/// </summary>
public sealed class FrameBelowFootprintTests
{
    private const string Piece = "ModBigMachine";
    private const string Frame = "StructureFrameIron";
    private const string Wall = "StructureWallIron";

    /// <summary>Builds one support under the cell <paramref name="along"/> cells along the piece's own +Z; judges the piece.</summary>
    private static Finding Judge(string below, int along, int turn)
    {
        var sign = turn == 0 ? 1 : -1;
        var built = Scenario()
            .Built(below, Large(0, 0, sign * along))
            .Ghost(Piece, Large(0, 1, 0), out var piece, turn)
            .Build();
        return Verdict(Ready(Order(built)), piece);
    }

    private static int Turned(int degrees) => degrees == 0 ? 0 : Facing(Direction.ZMinus);

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void Frame_below_the_anchor_cell_only_passes_and_the_game_passes_too(int degrees) =>
        Assert.IsType<Finding.Passes>(Judge(Frame, 0, Turned(degrees)));

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void Frame_below_the_second_footprint_cell_only_game_accepts_lattice_refuses_today(int degrees)
    {
        // The game accepts: Stairs.cs:32-53 checks every footprint cell shifted down. Run 2 flips this assert to Passes.
        AssertNeedsSupport(Judge(Frame, 1, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void Frame_below_neither_cell_both_refuse(int degrees)
    {
        var built = Scenario()
            .Built(Frame, Large(5, 0, 0))
            .Ghost(Piece, Large(0, 1, 0), out var piece, Turned(degrees))
            .Build();

        AssertNeedsSupport(Verdict(Ready(Order(built)), piece), SupportGroups.FrameBelow, "PlacementRequiresFrame");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    public void A_wall_below_the_second_footprint_cell_only_both_refuse(int degrees) =>
        AssertNeedsSupport(Judge(Wall, 1, Turned(degrees)), SupportGroups.FrameBelow, "PlacementRequiresFrame");
}
