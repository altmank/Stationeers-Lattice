using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lattice.Api;
using Lattice.Core.Catalogue;
using Lattice.Core.Ports;
using Lattice.TestKit.Catalogue;
using static Lattice.Tests.Catalogue.Prefabs;

namespace Lattice.Tests.Catalogue;

public sealed class CatalogueDataFileTests
{
    private static (PrefabCatalogue Catalogue, string Text) Written()
    {
        var catalogue = new PrefabCatalogue(SampleGame.Source());
        var report = catalogue.ReadAll();
        var text = new StringWriter();
        CatalogueDataFile.Write(catalogue, report, TimeSpan.FromMilliseconds(1234), text);
        return (catalogue, text.ToString());
    }

    [Fact]
    public void The_written_file_reads_back_through_the_test_kit_as_the_same_facts()
    {
        var (catalogue, text) = Written();

        var read = Ok(CatalogueFile.Read(new StringReader(text), "written.lcat"));

        Assert.Equal(6, read.Pieces.Count);
        Assert.Empty(read.Named("StructureCableStraightBurnt").Kits);
        foreach (var piece in read.Pieces)
            Assert.Equal(Ok(catalogue.Piece(piece.Facts.Key)), piece.Facts);
    }

    [Fact]
    public void An_ends_game_index_and_kind_name_survive_the_file()
    {
        var (_, text) = Written();

        var read = Ok(CatalogueFile.Read(new StringReader(text), "written.lcat"));

        var end = read.Named("StructureCableStraight").Ends[0];
        Assert.Equal(Option.Some(0), end.GameIndex);
        Assert.True(end.GameName.IsSome);
        Assert.Contains(" index=0 game=", text);
    }

    [Fact]
    public void The_support_group_survives_the_round_trip()
    {
        var (_, text) = Written();

        var read = Ok(CatalogueFile.Read(new StringReader(text), "written.lcat"));

        Assert.Equal(Option.Some(SupportGroups.FrameBelow), read.Named("StructureArcFurnace").SupportGroup);
    }

    [Fact]
    public void The_file_says_it_came_from_the_game_how_long_the_load_took_and_what_was_left_out()
    {
        var (_, text) = Written();

        Assert.StartsWith(CatalogueFile.Header + "\n" + CatalogueDataFile.FromGameLine, text.Replace("\r\n", "\n"));
        Assert.Contains("# load-ms 1234", text);
        Assert.Contains("# refused StructureOdd", text);
    }

    [Fact]
    public void Every_kit_is_written_with_its_kind_and_every_option_so_the_files_view_lists_the_games_kits()
    {
        var (catalogue, text) = Written();
        var read = Ok(CatalogueFile.Read(new StringReader(text), "written.lcat"));

        var fromGame = new PieceCatalogue(catalogue.Listing, new CatalogueAdditions(catalogue), PiecePorts.Over(catalogue), Lattice.Core.Styles.Facings.Over(catalogue));
        var fromFile = new PieceCatalogue(read.Listing, new CatalogueAdditions(read), PiecePorts.Over(read), Lattice.Core.Styles.Facings.Over(read));

        Assert.Equal(fromGame.Kits, fromFile.Kits);
        Assert.Equal(catalogue.Listing.Kits.Select(k => k.Kind), read.Listing.Kits.Select(k => k.Kind));
        foreach (var piece in fromFile.Pieces)
            Assert.Equal(Ok(fromGame.Piece(piece.Key)), piece);
    }

    [Fact]
    public void Display_names_with_spaces_and_marks_survive_the_file()
    {
        var wall = Piece("StructureModWall", grid: 2.0);
        var source = new CountingSource(
            new[] { Kit("ItemKitModWall", wall) with { DisplayName = "Kit (Mod Wall) #1, grey", Kind = KitKind.Single } },
            new[] { wall },
            displayNames: new Dictionary<PrefabKey, string> { [wall.Key] = "Mod Wall 100%" });
        var catalogue = new PrefabCatalogue(source);
        var text = new StringWriter();
        CatalogueDataFile.Write(catalogue, catalogue.ReadAll(), TimeSpan.Zero, text);

        var read = Ok(CatalogueFile.Read(new StringReader(text.ToString()), "names.lcat"));

        Assert.Equal(catalogue.Listing, read.Listing with { Pieces = ValueList.From(read.Listing.Pieces.Select(p => p with { FirstStep = PrefabCatalogue.FirstStep(wall) })) });
        Assert.Contains("kit ItemKitModWall kind=single name=Kit%20(Mod%20Wall)%20%231%2C%20grey options=StructureModWall", text.ToString());
    }

    private const string StairsType = "Assets.Scripts.Objects.Structures.Stairs";

    private static (PrefabCatalogue Catalogue, string Text) WrittenStairs()
    {
        var free = Piece("StructureModStairs", grid: 2.0, types: new[] { Type(StairsType, declares: true) }) with { Frame = FrameNeed.None };
        var well = Piece("StructureModStairwell", grid: 2.0, types: new[] { Type(StairsType, declares: true) }) with
        {
            Frame = FrameNeed.UnderAny(ValueList.From(new[] { new CellOffset(0, 0, 0), new CellOffset(0, 0, 1) })),
        };
        var catalogue = new PrefabCatalogue(new CountingSource(new[] { Kit("ItemKitModStairs", free, well) }, new[] { free, well }));
        var text = new StringWriter();
        CatalogueDataFile.Write(catalogue, catalogue.ReadAll(), TimeSpan.Zero, text);
        return (catalogue, text.ToString());
    }

    [Fact]
    public void A_stairs_that_asks_no_frame_and_a_stairwells_frame_cells_survive_the_file()
    {
        var (catalogue, text) = WrittenStairs();

        var read = Ok(CatalogueFile.Read(new StringReader(text), "stairs.lcat"));

        Assert.Contains(" frame=none", text);
        Assert.Contains("  frame-cell 0 0 1\n", text.Replace("\r\n", "\n"));
        foreach (var piece in read.Pieces)
            Assert.Equal(Ok(catalogue.Piece(piece.Facts.Key)), piece.Facts);
        Assert.Equal(FrameNeed.None, read.Named("StructureModStairs").Frame);
        Assert.True(read.Named("StructureModStairs").SupportGroup.IsNone);
        Assert.Equal(Option.Some(SupportGroups.FrameBelow), read.Named("StructureModStairwell").SupportGroup);
    }

    [Fact]
    public void A_piece_line_without_a_frame_need_reads_as_a_frame_under_its_own_cell()
    {
        const string old = """
            lattice-catalogue 3
            piece StructureStairs4x2 kit=ItemKitStairs option=0 grid=large support=lattice.support.frame-below
              step material=ItemKitStairs*1 exit=ItemWrench air=no
            """;

        var piece = Ok(CatalogueFile.Read(new StringReader(old), "old.lcat")).Named("StructureStairs4x2");

        Assert.Equal(FrameNeed.OwnCell, piece.Frame);
        Assert.Equal(Option.Some(SupportGroups.FrameBelow), piece.SupportGroup);
    }

    [Theory]
    [InlineData("  frame-cell 0 x 1", 4)]
    [InlineData("  frame-cell 0 1", 4)]
    [InlineData("  frame-cell 0 0 1 2", 4)]
    public void A_frame_cell_line_that_is_not_three_whole_numbers_is_a_read_error_naming_its_line(string line, int lineNumber)
    {
        var text = "lattice-catalogue 3\npiece StructureModStairwell kit=ItemKitModStairs option=0 grid=large support=lattice.support.frame-below\n" +
                   "  step material=ItemKitModStairs*1 exit=ItemWrench air=no\n" + line + "\n";

        var error = Error(CatalogueFile.Read(new StringReader(text), "bad.lcat"));

        Assert.Equal(lineNumber, error.Line);
        Assert.StartsWith("frame-cell needs", error.Problem);
    }

    [Fact]
    public void A_frame_cell_on_a_piece_that_asks_no_frame_is_a_read_error()
    {
        const string text = """
            lattice-catalogue 3
            piece StructureModStairs kit=ItemKitModStairs option=0 grid=large frame=none
              step material=ItemKitModStairs*1 exit=ItemWrench air=no
              frame-cell 0 0 0
            """;

        Assert.Equal(4, Error(CatalogueFile.Read(new StringReader(text), "bad.lcat")).Line);
    }

    [Fact]
    public void A_frame_word_other_than_none_is_a_read_error()
    {
        const string text = """
            lattice-catalogue 3
            piece StructureModStairs kit=ItemKitModStairs option=0 grid=large frame=maybe
              step material=ItemKitModStairs*1 exit=ItemWrench air=no
            """;

        Assert.Equal(2, Error(CatalogueFile.Read(new StringReader(text), "bad.lcat")).Line);
    }

    private static PrefabData Holding(string name, bool mount, bool block, bool needsFrame) =>
        Piece(name, grid: 2.0) with { Support = Option.Some(new SupportFacts(mount, block, needsFrame, ValueSet<HostRole>.Empty)) };

    [Theory]
    [InlineData(true, false, false, "holds=mount")]
    [InlineData(true, true, false, "holds=mount,block")]
    [InlineData(false, false, true, "holds=needs-frame")]
    [InlineData(false, false, false, "holds=none")]
    public void The_support_facts_of_a_piece_survive_the_file(bool mount, bool block, bool needsFrame, string token)
    {
        var piece = Holding("StructureModHolder", mount, block, needsFrame);
        var catalogue = new PrefabCatalogue(new CountingSource(new[] { Kit("ItemKitModHolder", piece) }, new[] { piece }));
        var text = new StringWriter();
        CatalogueDataFile.Write(catalogue, catalogue.ReadAll(), TimeSpan.Zero, text);

        var read = Ok(CatalogueFile.Read(new StringReader(text.ToString()), "holds.lcat"));

        Assert.Contains(" " + token, text.ToString());
        Assert.Equal(Option.Some(new SupportFacts(mount, block, needsFrame, ValueSet<HostRole>.Empty)), read.Named("StructureModHolder").Support);
        Assert.Equal(Ok(catalogue.Piece(piece.Key)), read.Named("StructureModHolder"));
    }

    [Fact]
    public void A_piece_whose_support_facts_were_not_read_writes_no_holds_and_reads_back_as_none()
    {
        var piece = Piece("StructureModPlain", grid: 2.0);
        var catalogue = new PrefabCatalogue(new CountingSource(new[] { Kit("ItemKitModPlain", piece) }, new[] { piece }));
        var text = new StringWriter();
        CatalogueDataFile.Write(catalogue, catalogue.ReadAll(), TimeSpan.Zero, text);

        var read = Ok(CatalogueFile.Read(new StringReader(text.ToString()), "plain.lcat"));

        Assert.DoesNotContain("holds=", text.ToString());
        Assert.True(read.Named("StructureModPlain").Support.IsNone);
    }

    [Fact]
    public void A_file_written_with_support_facts_reads_back_through_the_test_kit_writer_as_the_same_token()
    {
        var piece = Holding("StructureModHolder", true, true, false);
        var catalogue = new PrefabCatalogue(new CountingSource(new[] { Kit("ItemKitModHolder", piece) }, new[] { piece }));
        var text = new StringWriter();
        CatalogueDataFile.Write(catalogue, catalogue.ReadAll(), TimeSpan.Zero, text);
        var read = Ok(CatalogueFile.Read(new StringReader(text.ToString()), "holds.lcat"));

        var again = new StringWriter();
        CatalogueFile.Write(read, again);

        Assert.Contains(" holds=mount,block", again.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("mount,")]
    [InlineData(",mount")]
    [InlineData("mount,,block")]
    [InlineData("mount,mount")]
    [InlineData("none,mount")]
    [InlineData("mount,none")]
    [InlineData("none,none")]
    [InlineData("fly")]
    [InlineData("Mount")]
    [InlineData("needs-frame,NEEDS-FRAME")]
    public void A_holds_word_that_is_empty_repeated_unknown_mixed_with_none_or_in_capitals_is_refused(string value)
    {
        var text = "lattice-catalogue 3\npiece StructureModHolder kit=ItemKitModHolder option=0 grid=large holds=" + value +
                   "\n  step material=ItemKitModHolder*1 exit=ItemWrench air=no\n";

        var error = Error(CatalogueFile.Read(new StringReader(text), "bad.lcat"));

        Assert.Equal(2, error.Line);
        Assert.StartsWith("bad holds '" + value + "'", error.Problem);
    }

    private static Lattice.TestKit.FileError Error<T>(Result<T, Lattice.TestKit.FileError> result) where T : notnull =>
        result.TryGetError(out var error) ? error : throw new Xunit.Sdk.XunitException($"Expected a read error, got {result}.");

    [Fact]
    public void A_piece_in_two_kits_is_written_once_under_its_own_kit()
    {
        var (_, text) = Written();

        var read = Ok(CatalogueFile.Read(new StringReader(text), "written.lcat"));

        Assert.Equal(PrefabHash.Kit("ItemKitSensor"), read.Named("StructureGasSensor").Kits[0].Kit);
        Assert.Equal(2, read.Named("StructureGasSensor").Kits.Count);
        Assert.Equal(PrefabHash.Kit("ItemKitFurnaces"), read.Named("StructureArcFurnace").Kits[0].Kit);
    }
}

public sealed class ExportSwitchTests
{
    [Fact]
    public void No_switch_is_no_export() =>
        Assert.True(Ok(ExportSwitch.Parse(new[] { "rocketstation.exe", "-batchmode" })).IsNone);

    [Fact]
    public void The_switch_names_the_file()
    {
        var path = Ok(ExportSwitch.Parse(new[] { "rocketstation.exe", ExportSwitch.Name, @"C:\out\catalogue.lcat" }));

        Assert.Equal(@"C:\out\catalogue.lcat", path.Reduce(""));
    }

    [Fact]
    public void The_switch_without_a_file_is_refused_with_a_reason()
    {
        var reason = Error(ExportSwitch.Parse(new[] { "rocketstation.exe", ExportSwitch.Name }));

        Assert.Equal(ReasonCodes.InvalidValue, reason.Code);
    }

    [Fact]
    public void The_switch_followed_by_another_switch_is_refused() =>
        Assert.True(ExportSwitch.Parse(new[] { ExportSwitch.Name, "-batchmode" }).IsError);
}
