using System;
using System.Collections.Generic;
using System.Linq;
using Lattice.Api;
using Lattice.Core.Catalogue;
using Lattice.Core.Openings;
using Lattice.Core.Ports;
using Lattice.Core.Routes;
using Lattice.Core.Support;
using Lattice.TestKit;
using Lattice.TestKit.Catalogue;
using Lattice.Tests.Runs;
using static Lattice.Tests.Catalogue.Prefabs;
using static Lattice.Tests.Routes.RouteBench;

namespace Lattice.Tests.Routes;

/// <summary>
/// Frames and walls as the game's own prefab fields give them: the pieces come through <see cref="PieceMapper"/> from a
/// <see cref="PrefabData"/> with its <see cref="PrefabData.Support"/>, and the route reads them through
/// <see cref="CatalogueSupportFacts"/>, with no support fake in between.
/// </summary>
public sealed class FrameFactsRouteTests
{
    private const string SteelFrame = "StructureFrameFromGame";
    private const string ModdedFrame = "ModdedPlatformFromGame";

    private static readonly RouteToggles OnFrames = Off with { OnFrames = true };
    private static readonly RouteToggles Hug = Off with { HugFramesAndWalls = true };

    private static SupportFacts Mounting(bool allows) => new(allows, true, false, ValueSet<HostRole>.Empty);

    // A large piece as the game reads a frame-like prefab; the class names say nothing a rule could key on.
    private static NamedPiece FramePiece(string name, string className, Option<SupportFacts> support)
    {
        var prefab = Piece(name, grid: 2.0, types: new[] { Type(className, declares: true) }) with { Support = support };
        var facts = Ok(PieceMapper.Map(prefab, ValueList<KitPlace>.Empty));
        return new NamedPiece(name, ValueList<string>.Empty, facts, ValueMap<ItemKey, string>.Empty);
    }

    private sealed class Rig
    {
        public Rig(Option<SupportFacts> frameSupport)
        {
            var hand = new RunBench().Catalogue;
            var pieces = new List<NamedPiece>(hand.Pieces)
            {
                FramePiece(SteelFrame, "Objects.Structures.Frame", frameSupport),
                FramePiece(ModdedFrame, "ModdedMod.Platform", frameSupport),
            };
            Runs = new RunBench(new FakeCatalogue(pieces, hand.BrokenToolNames, hand.KitLines, hand.ItemLines));
            Bench = new RouteBench(Runs);
            Planner = new RoutePlanner(Runs.Catalogue, Runs.Grid, Runs.Check, Bench.Openings, new CatalogueSupportFacts(Runs.Catalogue), OpeningBands.Default, RouteLimits.Default);
        }

        public RunBench Runs { get; }

        public RouteBench Bench { get; }

        public RoutePlanner Planner { get; }

        public void Row(string piece, int from, int to, int z = 0)
        {
            for (var i = from; i <= to; i++)
                Runs.Real(piece, Large(i, 0, z));
        }

        public Result<RoutePlan, Reason> Try(Cell from, Cell to, RouteToggles toggles) =>
            Planner.Plan(Bench.Route(Runs.Cable, from, to, toggles), Runs.Boards.View, Runs.Query);
    }

    // The top face plane of the frames at Large(i, 0, 0): its decimetre is 120, between the frame cell's centre and the next row.
    private static Cell Top(int i) => new(110 + 20 * i, 120, 110);

    private static bool OverAFrame(Cell cell, int last) =>
        cell.Z == 110 && cell.Y == 120 && cell.X >= 110 && cell.X <= 110 + 20 * last;

    private static readonly Option<SupportFacts> Allows = Option.Some(Mounting(true));

    [Theory]
    [InlineData(SteelFrame)]
    [InlineData(ModdedFrame)]
    public void A_route_in_follow_frames_mode_along_frames_whose_prefab_allows_mounting_is_found_over_them(string piece)
    {
        var rig = new Rig(Allows);
        rig.Row(piece, 0, 5);

        var plan = TestKitIds.Must(rig.Try(Top(0), Top(5), OnFrames));

        Assert.All(plan.Run.Cells, cell => Assert.True(OverAFrame(cell, 5), $"{cell} is not over a frame"));
    }

    [Fact]
    public void Frames_whose_prefab_does_not_allow_mounting_are_no_frames_to_follow()
    {
        var rig = new Rig(Option.Some(Mounting(false)));
        rig.Row(SteelFrame, 0, 5);

        var why = Assert.IsType<Reason>(rig.Try(Top(0), Top(5), OnFrames).TryGetError(out var error) ? error : null);

        Assert.Equal(ReasonCodes.NoRoute, why.Code);
        Assert.Contains("x+:off-frame", why.Facts["stopped"].Split(','));
    }

    [Fact]
    public void Frames_whose_support_facts_were_not_read_are_no_frames_to_follow()
    {
        var rig = new Rig(Option<SupportFacts>.None);
        rig.Row(SteelFrame, 0, 5);

        var why = Assert.IsType<Reason>(rig.Try(Top(0), Top(5), OnFrames).TryGetError(out var error) ? error : null);

        Assert.Equal(ReasonCodes.NoRoute, why.Code);
        Assert.Contains("x+:off-frame", why.Facts["stopped"].Split(','));
    }

    [Fact]
    public void Hugging_follows_frames_whose_prefab_allows_mounting_at_the_same_length()
    {
        var rig = new Rig(Allows);
        rig.Row(SteelFrame, 0, 4, z: 1);
        var (from, to) = (Large(0, 0, 0), Large(4, 0, 1));

        var off = TestKitIds.Must(rig.Try(from, to, Off));
        var hug = TestKitIds.Must(rig.Try(from, to, Hug));

        Assert.Equal(off.Run.Cells.Count, hug.Run.Cells.Count);
        Assert.Contains(off.Run.Cells, c => c.Z < 120 && c.X > 130);
        Assert.All(hug.Run.Cells.Where(c => c.X > 130), c => Assert.True(c.Z >= 120, $"{c} is in open air"));
    }
}
