using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Lattice.Api;
using Lattice.Core.Grid;
using Lattice.Core.Ports;
using Lattice.Core.Support;
using Lattice.TestKit;
using Lattice.TestKit.Catalogue;
using Lattice.TestKit.Fixtures;
using Lattice.TestKit.Scenarios;
using Lattice.Tests.BigBase;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Lattice.Tests.Support;

/// <summary>
/// A fact over the support-parity records (tests/fixtures/generated/support-parity.tsv, copied from
/// LatticeFixtures\support-parity by make-fixtures.ps1) and the game's vanilla catalogue. A missing one skips or fails it
/// as any <see cref="FixtureFactAttribute"/>.
/// </summary>
public sealed class SupportParityFactAttribute() : FixtureFactAttribute(
    MissingSave([SupportParityTests.RecordsFileName, GeneratedBigBaseTests.VanillaCatalogueFileName]));

/// <summary>
/// Lattice's support verdicts match the game's. Each support record of the live probe (what the game's own placement
/// check said about a piece in a scenario) is rebuilt offline over the vanilla catalogue and judged; the verdicts must
/// agree. Game "ok" agrees with a passing finding; game "refused" agrees with a finding that fails or waits. Three
/// kinds of record are left out, each counted in the output:
/// <list type="bullet">
/// <item>the finding asks the game (the game decides it at build, so offline there is nothing to compare);</item>
/// <item>the probe's own Lattice code was turn-not-allowed: that is the builder's reach, not placement validity (a
/// piece that may start only on the floor starts tilted onto it, <c>InventoryManager.cs:1789-1800</c>), and the probe
/// asked the game about turns the builder never offers;</item>
/// <item>the game's message says "blocked by": an overlap depends on the exact built neighbours, which the offline
/// scenario does not rebuild.</item>
/// </list>
/// </summary>
public sealed class SupportParityTests(ITestOutputHelper output)
{
    public const string RecordsFileName = "support-parity.tsv";

    private const string FrameName = "StructureFrame";
    private const string TurnNotAllowed = "turn-not-allowed";
    private const string BlockedBy = "blocked by";
    private const int ColumnCount = 10;
    private const int CellMetres = 2;

    /// <summary>One line of the probe's TSV.</summary>
    internal sealed record Row(
        int Line, string Prefab, string Scenario, int Degrees, bool GameAccepts, string GameMessage, string LatticeCode);

    /// <summary>What Lattice offline says about a record.</summary>
    internal abstract record Ruling
    {
        private Ruling() { }

        public sealed record Accepts : Ruling;

        public sealed record Refuses(string Text) : Ruling;

        public sealed record AsksGame : Ruling;

        /// <summary>The record cannot be rebuilt (a prefab or the frame missing from the catalogue, a scenario the suite does not know): never agreeing.</summary>
        public sealed record CannotJudge(string Why) : Ruling;
    }

    [SupportParityFact]
    public void Lattice_support_verdicts_match_the_games()
    {
        var catalogue = LoadCatalogue();
        var path = Fixtures.Save(RecordsFileName).Reduce("");
        var rows = Parse(File.ReadAllText(path)).Match(
            ok => ok,
            error => throw new XunitException($"{RecordsFileName}: {error}"));

        var support = rows;
        bool Known(Row r) => catalogue.Piece(PrefabHash.Piece(r.Prefab)).IsOk;
        var builderReach = support.Where(r => Known(r) && r.LatticeCode == TurnNotAllowed).ToList();
        var overlap = support.Except(builderReach).Where(Known).Where(r => r.GameMessage.Contains(BlockedBy, StringComparison.Ordinal)).ToList();
        var compared = support.Except(builderReach).Except(overlap).ToList();

        var rulings = compared.Select(row => (Row: row, Ruling: Judge(row, rows, catalogue))).ToList();
        var asksGame = rulings.Count(r => r.Ruling is Ruling.AsksGame);
        var mismatches = rulings.Where(r => !Agrees(r.Row, r.Ruling)).Select(r => Describe(r.Row, r.Ruling)).ToList();

        output.WriteLine(
            $"support-parity: {support.Count} support records; {compared.Count - asksGame - mismatches.Count} agree, "
            + $"{mismatches.Count} disagree; left out: {asksGame} where Lattice asks the game, "
            + $"{builderReach.Count} turn-not-allowed (builder reach), {overlap.Count} blocked by (overlap).");

        Assert.True(
            mismatches.Count == 0,
            $"{mismatches.Count} of {support.Count} support records disagree with the game:{Environment.NewLine}"
            + string.Join(Environment.NewLine, mismatches));
    }

    [Fact]
    public void Parsing_keeps_support_rows_and_leaves_controls_rows_out()
    {
        const string text = "prefab\tclass\trequiresFrame\tscenario\tturn\tgame\tgameMessage\tlattice\tlatticeCode\tlatticeMessage\n"
            + "A\tc\tx\tS1-air\t0\tok\t\tok\t\t\n"
            + "A\tc\tx\tcontrols-floor\t7\tn/a\t\tok\t\t\n"
            + "B\tc\tx\tS2-anchor\t180\trefused\tno\trefused\tx\ty\n";

        var rows = Parse(text).Match(ok => ok, error => throw new XunitException(error));

        Assert.Equal([2, 4], rows.Select(r => r.Line));
        Assert.Equal([true, false], rows.Select(r => r.GameAccepts));
    }

    [Fact]
    public void Parsing_fails_naming_the_line_of_a_short_row_or_a_bad_support_row()
    {
        var header = "h\th\th\th\th\th\th\th\th\th\n";

        Assert.Contains("line 3", ParseError(header + "A\tc\tx\tS1-air\t0\tok\t\tok\t\t\nA\tc\tx\tS1-air\t0\n"));
        Assert.Contains("line 2", ParseError(header + "A\tc\tx\tS1-air\t90\tok\t\tok\t\t\n"));
        Assert.Contains("line 2", ParseError(header + "A\tc\tx\tS1-air\t0\tn/a\t\tok\t\t\n"));
    }

    private static Row Record(string prefab, string scenario, int degrees, bool gameAccepts) =>
        new(2, prefab, scenario, degrees, gameAccepts, "", "");

    private static Ruling JudgeOver(Row row, params Row[] more) => Judge(row, [row, .. more], SupportBench.Pieces, SupportBench.Facts());

    [Theory]
    [InlineData("NoSuchPrefab", "S1-air")]
    [InlineData("StructureFrameIron", "S5-beside-y")]
    [InlineData("StructureFrameIron", "S3-other-1,0,0")]
    [InlineData("StructureFrameIron", "S3-other-x,0,0")]
    public void A_record_Lattice_cannot_rebuild_is_a_mismatch_whatever_the_game_said(string prefab, string scenario)
    {
        foreach (var gameAccepts in new[] { true, false })
        {
            var row = Record(prefab, scenario, 0, gameAccepts);
            var ruling = JudgeOver(row);

            Assert.IsType<Ruling.CannotJudge>(ruling);
            Assert.False(Agrees(row, ruling));
        }
    }

    [Fact]
    public void A_frame_below_the_anchor_cell_passes_and_agrees_only_with_game_ok()
    {
        var accepted = Record("ModBigMachine", "S2-anchor", 0, true);
        var refused = Record("ModBigMachine", "S2-anchor", 180, false);

        Assert.True(Agrees(accepted, JudgeOver(accepted)));
        Assert.False(Agrees(refused, JudgeOver(refused)));
    }

    [Theory]
    [InlineData("S1-air")]
    [InlineData("S4-ground")]
    public void A_frame_below_piece_alone_is_refused_and_agrees_only_with_game_refused(string scenario)
    {
        var refused = Record("ModBigMachine", scenario, 0, false);
        var accepted = Record("ModBigMachine", scenario, 0, true);

        Assert.True(Agrees(refused, JudgeOver(refused)));
        Assert.False(Agrees(accepted, JudgeOver(accepted)));
    }

    private static string ParseError(string text) =>
        Parse(text).Match(_ => throw new XunitException("parsed"), error => error);

    private static bool IsSupportScenario(string scenario) =>
        scenario.Length > 1 && scenario[0] == 'S' && scenario[1] is >= '1' and <= '5';

    internal static bool Agrees(Row row, Ruling ruling) =>
        ruling switch
        {
            Ruling.AsksGame => true,
            Ruling.CannotJudge => false,
            Ruling.Accepts => row.GameAccepts,
            _ => !row.GameAccepts,
        };

    private static string Describe(Row row, Ruling ruling) =>
        $"line {row.Line}: {row.Prefab} {row.Scenario} turn {row.Degrees}: game {(row.GameAccepts ? "ok" : "refused")}"
        + $" \"{row.GameMessage}\"; Lattice {ruling switch { Ruling.Accepts => "passes", Ruling.Refuses r => r.Text, Ruling.CannotJudge c => $"cannot judge: {c.Why}", _ => "asks the game" }}";

    private static FakeCatalogue LoadCatalogue()
    {
        var path = Fixtures.Save(GeneratedBigBaseTests.VanillaCatalogueFileName).Reduce("");
        using var reader = new StreamReader(path);
        return TestKitIds.MustRead(CatalogueFile.Read(reader, path));
    }

    /// <summary>Tab and newline only; the support rows. A short or long row fails naming its line; so does an unknown turn or verdict on a support row (controls rows carry other values and are left out).</summary>
    internal static Result<IReadOnlyList<Row>, string> Parse(string text)
    {
        var rows = new List<Row>();
        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd('\r');
            if (index == lines.Length - 1 && line.Length == 0)
                continue;
            var number = index + 1;
            var fields = line.Split('\t');
            if (fields.Length != ColumnCount)
                return Result<IReadOnlyList<Row>, string>.Error($"line {number} has {fields.Length} columns, expected {ColumnCount}");
            if (index == 0 || !IsSupportScenario(fields[3]))
                continue;
            if (!int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var degrees) || degrees is not (0 or 180))
                return Result<IReadOnlyList<Row>, string>.Error($"line {number}: turn \"{fields[4]}\" is not 0 or 180");
            if (fields[5] is not ("ok" or "refused"))
                return Result<IReadOnlyList<Row>, string>.Error($"line {number}: game verdict \"{fields[5]}\" is not ok or refused");
            rows.Add(new Row(number, fields[0], fields[3], degrees, fields[5] == "ok", fields[6], fields[8]));
        }

        return Result<IReadOnlyList<Row>, string>.Ok(rows);
    }

    internal static Ruling Judge(Row row, IReadOnlyList<Row> rows, FakeCatalogue catalogue, ISupportFacts? facts = null)
    {
        if (!catalogue.Piece(PrefabHash.Piece(row.Prefab)).IsOk)
            return new Ruling.CannotJudge($"{row.Prefab} is not in the vanilla catalogue");
        if (!catalogue.Piece(PrefabHash.Piece(FrameName)).IsOk)
            return new Ruling.CannotJudge($"{FrameName} is not in the vanilla catalogue");

        var piece = catalogue.Named(row.Prefab);
        var at = Anchored(piece, 0, 1, 0);
        var turn = row.Degrees == 0 ? 0 : SupportBench.Facing(Direction.ZMinus);
        var scenario = Scenario.With(catalogue);
        var ghostAt = at;

        switch (row.Scenario)
        {
            case "S1-air" or "S4-ground":
                break;
            case "S2-anchor":
                scenario = scenario.Built(FrameName, SupportBench.Large(0, 0, 0));
                break;
            case var name when name.StartsWith("S3-other-", StringComparison.Ordinal):
                if (!Offset(name["S3-other-".Length..]).TryGet(out var offset))
                    return new Ruling.CannotJudge($"scenario {name} has an offset off the large grid");
                scenario = scenario.Built(FrameName, SupportBench.Large(offset.X, offset.Y, offset.Z));
                break;
            case "S5-beside-x" or "S5-beside-z":
                var sign = row.Degrees == 0 ? 1 : -1;
                var others = rows
                    .Where(r => r.Prefab == row.Prefab && r.Degrees == row.Degrees && r.Scenario.StartsWith("S3-other-", StringComparison.Ordinal))
                    .Select(r => Offset(r.Scenario["S3-other-".Length..]))
                    .Where(o => o.IsSome)
                    .Select(o => o.Reduce(default(Cell)))
                    .ToList();
                var run = row.Scenario == "S5-beside-z" ? others.Count + 1 : 1;
                var (stepX, stepZ) = row.Scenario == "S5-beside-z" ? (0, sign * run) : (sign, 0);
                ghostAt = Anchored(piece, stepX, 1, stepZ);
                var frames = new[] { SupportBench.Large(0, 0, 0), SupportBench.Large(stepX, 0, stepZ) }
                    .Concat(others.Select(o => SupportBench.Large(o.X, o.Y, o.Z)))
                    .Distinct();
                scenario = scenario.Built(row.Prefab, at, turn);
                foreach (var frame in frames)
                    scenario = scenario.Built(FrameName, frame);
                break;
            default:
                return new Ruling.CannotJudge($"scenario {row.Scenario} is not one the suite knows");
        }

        var built = scenario.Ghost(row.Prefab, ghostAt, out var ghost, turn).Build();
        var outcome = SupportBench.Order(built, facts: facts ?? new CatalogueSupportFacts(built.Catalogue));
        return outcome is not OrderOutcome.Ready ready
            ? new Ruling.AsksGame()
            : ready.Report.Findings.Single(f => f.Ghost == ghost && f is not Finding.Warns) switch
            {
                Finding.Passes => new Ruling.Accepts(),
                Finding.WillFail fails => new Ruling.Refuses($"refuses {fails.Why.Code.Value}"),
                Finding.WaitsFor waits => new Ruling.Refuses($"waits for {waits.Others.Count} ghosts"),
                var other => new Ruling.Refuses($"gives {other.GetType().Name}"),
            };
    }

    /// <summary>The cell of a small piece rests on the floor of its large cell; a large piece sits at the cell's centre.</summary>
    private static Cell Anchored(PieceFacts piece, int x, int y, int z) =>
        piece.Grid == GridSize.Small ? SupportBench.Large(x, y, z) with { Y = SupportBench.Large(x, y, z).Y - 10 } : SupportBench.Large(x, y, z);

    /// <summary>
    /// The large-cell offset of a scenario's "dx,dy,dz" (metres, as the probe writes it) as the cell of the frame under
    /// it, relative to the frame under the anchor; none when it is not whole large cells.
    /// </summary>
    private static Option<Cell> Offset(string text)
    {
        var parts = text.Split(',');
        var metres = parts
            .Select(p => decimal.TryParse(p, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var m) ? m : (decimal?)null)
            .ToList();
        return parts.Length == 3 && metres.All(m => m is { } v && v % CellMetres == 0)
            ? Option.Some(new Cell((int)(metres[0]!.Value / CellMetres), (int)(metres[1]!.Value / CellMetres), (int)(metres[2]!.Value / CellMetres)))
            : Option<Cell>.None;
    }
}
