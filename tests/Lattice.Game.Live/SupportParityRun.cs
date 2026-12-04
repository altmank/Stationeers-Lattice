using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Assets.Scripts;
using Assets.Scripts.Inventory;
using Assets.Scripts.Serialization;
using Assets.Scripts.Util;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Structures;
using HarmonyLib;
using Lattice.Api;
using Lattice.Core.Catalogue;
using Lattice.Core.Grid;
using Lattice.Core.Board;
using Lattice.Core.EntryPoint;
using Lattice.Core.Ports;
using Lattice.Core.Support;
using Lattice.Core.Logging;
using Lattice.Game.Catalogue;
using Lattice.Game.World;
using UnityEngine;
using Cell = Lattice.Api.Cell;
using Direction = Lattice.Core.Ports.Direction;

namespace Lattice.Game.Live;

/// <summary>What the game says about one placement: it builds, or refuses with its own text.</summary>
internal abstract record GameVerdict
{
    private GameVerdict() { }

    public sealed record Accepts : GameVerdict;

    public sealed record Refuses(string Message) : GameVerdict;

    public bool IsOk => this is Accepts;
}

/// <summary>What Lattice says about the same placement.</summary>
internal abstract record LatticeVerdict
{
    private LatticeVerdict() { }

    public sealed record Accepts : LatticeVerdict;

    /// <summary>It will fail, or wait for other ghosts: anything but a pass.</summary>
    public sealed record Refuses(string Code, string Message) : LatticeVerdict;

    public bool IsOk => this is Accepts;
}

/// <summary>One probe: the same placement asked of the game and of Lattice. Both verdicts are closed types.</summary>
internal sealed record ProbeRecord(
    string Prefab, string Class, string RequiresFrame, string Scenario, int Turn, GameVerdict Game, LatticeVerdict Lattice, long WaitMs)
{
    public bool Agrees => Game.IsOk == Lattice.IsOk;

    public string Line() =>
        $"record {Prefab} {Scenario} turn {Turn} game {GameText(Game)} lattice {LatticeText(Lattice)} {(Agrees ? "agree" : "DISAGREE")} wait {WaitMs} ms";

    public string[] Row() =>
    [
        Prefab, Class, RequiresFrame, Scenario, Turn.ToString(CultureInfo.InvariantCulture),
        Game.IsOk ? "ok" : "refused", Game is GameVerdict.Refuses g ? g.Message : "",
        Lattice.IsOk ? "ok" : "refused", Lattice is LatticeVerdict.Refuses l ? l.Code : "", Lattice is LatticeVerdict.Refuses m ? m.Message : "",
    ];

    private static string GameText(GameVerdict verdict) =>
        verdict is GameVerdict.Refuses refused ? $"refused \"{ParityText.ForLog(refused.Message)}\"" : "ok";

    private static string LatticeText(LatticeVerdict verdict) =>
        verdict is LatticeVerdict.Refuses refused ? $"{refused.Code} \"{ParityText.ForLog(refused.Message)}\"" : "ok";
}

/// <summary>One controls case: where a device's controls are, and whether Lattice warned they are blocked.</summary>
internal sealed record ControlRecord(
    string Prefab, string Host, string Scenario, int Turn, string Anchor, string Front, string Own, string Ahead, string Interact,
    ControlWarning Warning, bool WarningExpected, long WaitMs)
{
    public bool Agrees => (Warning is ControlWarning.Raised) == WarningExpected;

    public string Line() =>
        $"controls {Prefab} {Host} turn {Turn} anchor {Anchor} front {Front} own {Own} ahead {Ahead} interact {Interact} warn {WarnText()} " +
        $"{(Agrees ? "agree" : "DISAGREE")} scenario {Scenario} wait {WaitMs} ms";

    public string[] Row() =>
    [
        Prefab, "", "n/a", $"{Scenario}-{Host}", Turn.ToString(CultureInfo.InvariantCulture),
        "n/a", "", Warning is ControlWarning.Quiet ? "ok" : "warns", Warning is ControlWarning.Raised r ? r.Code : "",
        $"anchor {Anchor} front {Front} own {Own} ahead {Ahead} interact {Interact}" +
        (Warning is ControlWarning.Raised w ? $" warn {w.Message} blockers {w.Blockers} on {w.On}" : ""),
    ];

    private string WarnText() =>
        Warning is ControlWarning.Raised raised
            ? $"\"{ParityText.ForLog(raised.Message)}\" blockers {raised.Blockers} on {raised.On}"
            : "none";
}

internal abstract record ControlWarning
{
    private ControlWarning() { }

    public sealed record Quiet : ControlWarning;

    /// <summary>A warning; <c>On</c> says which device it is on: the planned one or a built one.</summary>
    public sealed record Raised(string Code, string Message, string Blockers, string On) : ControlWarning;
}

internal static class ParityText
{
    /// <summary>Tab and newline out of text that goes into a TSV or a log line.</summary>
    public static string Clean(string text) => Regex.Replace(text ?? "", "[\t\r\n]+", " ");

    /// <summary>For a log line: also the word fail, so a game message cannot trip the run's forbidden <c>\bFAIL\b</c>; the TSV keeps the text.</summary>
    public static string ForLog(string text) => Regex.Replace(Clean(text), @"\bfail\b", "f-ail", RegexOptions.IgnoreCase);
}

/// <summary>A structure the setup puts in the world: by prefab name, where, and turned how.</summary>
internal sealed record Setup(string Prefab, Vector3 At, Quaternion Turn);

/// <summary>One placement to ask about: the piece, where, which turn, and the structures that stand around it first.</summary>
internal sealed record Scenario(string Name, int TurnDegrees, Vector3 PieceAt, Quaternion PieceTurn, IReadOnlyList<Setup> Around);

/// <summary>
/// <c>support-parity</c>, a new world: for every structure prefab Lattice puts in the groups FrameBelow or FrameOrGround, the
/// same placement is asked of the game (<see cref="GamePlacementCheck"/>, the check Lattice's own validation calls) and of
/// Lattice (one ghost through the command path, its finding read once validation is idle). Then, for every prefab with a
/// control side, one ghost with nothing in front of its controls, and one with a frame in front. Disagreement is the finding
/// and is never a FAIL; FAIL is a fault of the run itself.
/// <para>
/// Shared state: each scenario's spawned structures are destroyed, by the Thing <see cref="Scene.Spawn"/> returned, and its
/// ghost removed by id before the next scenario, so the spots are reused. Scenario k stands at spot k modulo
/// <see cref="Spots"/>, 6 m apart, which is three large cells. The probe plan is made once; no command deletes a plan, so
/// it stays and holds no ghost between scenarios. The world is the run's own new world.
/// </para>
/// </summary>
internal static class SupportParityRun
{
    private const float Cell = 2f;
    private const float Lift = 6f;
    private const float Gap = 6f;
    private const int Spots = 8;
    // DIAGNOSTIC: these waits are targets, not measured (no record or test sizes them). Every record line prints its wait in
    // ms; census-parity run 2 sizes the limits from those, and the VM run's ExpectedMinutes and PhaseLimit likewise.
    private const float WaitLimitSeconds = 30f;
    private const int SettleFrames = 3;
    private static readonly string[] WallNames = ["StructureWallFlat", "StructureWallIron", "StructureWall"];
    private static readonly HashSet<string> NamedControls = ["StructureAreaPowerControl", "StructureAreaPowerControlReversed"];

    public static IEnumerator Run(string outDir, Action<string> line)
    {
        void Say(string text) => line("support-parity: " + text);
        var failed = false;
        if (GameManager.GameState != GameState.Running)
        {
            yield return BuilderTurnsRun.NewWorld(Say, () => failed = true);
            if (failed)
                yield break;
        }

        yield return BuilderTurnsRun.WaitLanded(Say, () => failed = true);
        if (failed)
            yield break;
        if (InventoryManager.Parent == null || !LatticeSystem.Current.TryGet(out var system) || system is not LatticeWorld world)
        {
            line("FAIL support-parity: no body or Lattice is not running in this world");
            yield break;
        }

        var stand = InventoryManager.Parent.ThingTransformPosition;
        var area = new Area(Snap(stand.x) + 20f, Snap(stand.y) + Lift, Snap(stand.z) + 20f, Snap(stand.y));
        var probe = new Probe(world, line, Say);
        yield return new WaitForSecondsRealtime(1f); // lets the world settle after the landing; unmeasured, see the limits note above
        yield return probe.Floor(area);
        yield return probe.Prefabs(area);
        yield return probe.Controls(area);
        probe.Finish(outDir);
    }

    private static float Snap(float metres) => Mathf.Floor(metres / Cell) * Cell + Cell / 2f;

    /// <summary>Where the run works: spot 0's centre x and z, the air level of the frame floor, and the ground's cell level.</summary>
    internal sealed record Area(float X, float AirY, float Z, float GroundY)
    {
        public Vector3 Spot(int ordinal, bool ground) => new(X + Gap * (ordinal % Spots), ground ? GroundY : AirY, Z);
    }

    /// <summary>The run's state: both worlds' answers, the records, the counts.</summary>
    internal sealed class Probe(LatticeWorld world, Action<string> line, Action<string> say)
    {
        private readonly GamePlacementCheck _game = new();
        private readonly CubeGrid _grid = new();
        private readonly PrefabCatalogue _catalogue = new(new GamePrefabSource(LogSink.To(line)));
        private readonly List<string[]> _rows = [];
        private readonly Maker _maker = Maker.Create(LatticeIdentity.Mod, "support-parity")
            .Match(static m => m, static r => throw new InvalidOperationException(r.ToString()));
        private Option<PlanId> _plan = Option<PlanId>.None;
        private int _ordinal;
        private int _agree;
        private int _disagree;
        private int _skipped;
        private int _failed;

        private int Probed => _agree + _disagree;

        public IEnumerator Floor(Area area)
        {
            var built = new List<Structure>();
            for (var i = 0; i < 3; i++)
                if (Scene.Spawn(Scene.FrameName, area.Spot(i, false), Quaternion.identity, int.MaxValue) is { } frame)
                    built.Add(frame);
            yield return Frames(SettleFrames);
            say($"floor {built.Count} frames at y {area.AirY.ToString("0.##", CultureInfo.InvariantCulture)}");
            if (built.Count < 3)
                line("FAIL support-parity: the floor frames did not spawn");
            Destroy(built);
            yield return Frames(SettleFrames);
        }

        public IEnumerator Prefabs(Area area)
        {
            var source = new GamePrefabSource(LogSink.To(line));
            foreach (var key in source.Structures)
            {
                if (Facts(key) is not { } piece || !InProbeGroups(piece) || Prefab.Find<Structure>(key.Hash) is not { } prefab)
                    continue;
                var read = FootprintOf(prefab);
                var footprint = read ?? [];
                var requires = RequiresFrameOf(prefab);
                say($"prefab {prefab.name} class {prefab.GetType().Name} requiresFrame {requires} cells {footprint.Length}");
                if (read == null || read.Length == 0)
                    Fault(prefab.name, "the GridBounds local grids cannot be read (cells 0), so no S3 question can be asked");
                say($"footprint {prefab.name} {string.Join(";", footprint.Select(Text))}");
                foreach (var scenario in ScenariosOf(prefab, piece, footprint, area))
                    yield return Ask(prefab, piece, requires, scenario);
            }
        }

        private IEnumerable<Scenario> ScenariosOf(Structure prefab, PieceFacts piece, Vector3[] footprint, Area area)
        {
            foreach (var degrees in new[] { 0, 180 })
            {
                var turn = Quaternion.Euler(0f, degrees, 0f);
                var others = Others(footprint, turn);
                yield return Air(prefab, piece, degrees, turn, area);
                yield return Anchor(prefab, piece, degrees, turn, area);
                foreach (var other in others)
                    yield return Other(prefab, piece, degrees, turn, area, other);
                if (others.Count == 0 && footprint.Length > 0)
                    Skip($"{prefab.name} S3-other turn {degrees}", "one-cell piece");
                yield return Ground(prefab, piece, degrees, turn, area);
                if (prefab is Stairs)
                {
                    yield return Beside(prefab, piece, degrees, turn, area, others, "S5-beside-z", Vector3.forward);
                    yield return Beside(prefab, piece, degrees, turn, area, others, "S5-beside-x", Vector3.right);
                }
            }
        }

        private Scenario Air(Structure prefab, PieceFacts piece, int degrees, Quaternion turn, Area area) =>
            new("S1-air", degrees, Anchored(area.Spot(_ordinal++, false) + Vector3.up * Cell, piece), turn, []);

        private Scenario Anchor(Structure prefab, PieceFacts piece, int degrees, Quaternion turn, Area area)
        {
            var cell = area.Spot(_ordinal++, false) + Vector3.up * Cell;
            return new("S2-anchor", degrees, Anchored(cell, piece), turn, [Frame(cell + Vector3.down * Cell)]);
        }

        private Scenario Other(Structure prefab, PieceFacts piece, int degrees, Quaternion turn, Area area, Vector3 offset)
        {
            var cell = area.Spot(_ordinal++, false) + Vector3.up * Cell;
            return new($"S3-other-{Text(offset)}", degrees, Anchored(cell, piece), turn, [Frame(cell + offset + Vector3.down * Cell)]);
        }

        private Scenario Ground(Structure prefab, PieceFacts piece, int degrees, Quaternion turn, Area area) =>
            new("S4-ground", degrees, Anchored(area.Spot(_ordinal++, true), piece), turn, []);

        private Scenario Beside(Structure prefab, PieceFacts piece, int degrees, Quaternion turn, Area area, List<Vector3> others, string name, Vector3 along)
        {
            var cell = area.Spot(_ordinal++, false) + Vector3.up * Cell;
            var run = others.Count + 1;
            var step = turn * along * Cell * (along == Vector3.forward ? run : 1);
            var around = new List<Setup> { new(prefab.name, Anchored(cell, piece), turn), Frame(cell + Vector3.down * Cell), Frame(cell + step + Vector3.down * Cell) };
            around.AddRange(others.Select(o => Frame(cell + o + Vector3.down * Cell)));
            return new(name, degrees, Anchored(cell + step, piece), turn, around);
        }

        private static Setup Frame(Vector3 at) => new(Scene.FrameName, at, Quaternion.identity);

        /// <summary>A small piece rests on the floor of its large cell; a large one sits at the cell's centre.</summary>
        private static Vector3 Anchored(Vector3 cellCentre, PieceFacts piece) =>
            piece.Grid == GridSize.Small ? cellCentre + Vector3.down * (Cell / 2f) : cellCentre;

        /// <summary>The large cells the piece covers beyond its own, rotated by the turn, one metre-offset each.</summary>
        private static List<Vector3> Others(Vector3[] footprint, Quaternion turn) =>
            footprint
                .Select(f => turn * f)
                .Select(f => new Vector3(Mathf.Round(f.x / Cell) * Cell, Mathf.Round(f.y / Cell) * Cell, Mathf.Round(f.z / Cell) * Cell))
                .Where(f => f != Vector3.zero)
                .Distinct()
                .ToList();

        private IEnumerator Ask(Structure prefab, PieceFacts piece, string requires, Scenario scenario)
        {
            var spawned = new List<Structure>();
            foreach (var setup in scenario.Around)
            {
                var thing = Scene.Spawn(setup.Prefab, setup.At, setup.Turn, int.MaxValue);
                if (thing == null)
                {
                    Fault($"{prefab.name} {scenario.Name}", $"setup structure {setup.Prefab} did not spawn");
                    Destroy(spawned);
                    yield break;
                }

                spawned.Add(thing);
            }

            yield return Frames(SettleFrames);
            var turn = TurnOf(scenario.PieceTurn);
            var placement = new Placement(piece.Key, ToCell(scenario.PieceAt), turn);
            var game = AskGame(placement);
            if (game == null)
            {
                Fault($"{prefab.name} {scenario.Name}", "no cursor for the prefab");
                Destroy(spawned);
                yield break;
            }

            var answer = new LatticeAnswer();
            yield return AskLattice(placement, answer);
            Destroy(spawned);
            yield return Frames(2);
            if (answer.Timeout || answer.Refusal != null)
            {
                Fault($"{prefab.name} {scenario.Name}", answer.Timeout ? $"validation not idle in {WaitLimitSeconds:0} s" : answer.Refusal!);
                yield break;
            }

            Record(new ProbeRecord(prefab.name, prefab.GetType().Name, requires, scenario.Name, scenario.TurnDegrees, game, answer.Verdict, answer.WaitMs));
        }

        /// <summary>The game's answer through the check Lattice's validation uses; none when the prefab has no cursor.</summary>
        private GameVerdict? AskGame(Placement placement)
        {
            var result = _game.Check(placement);
            return result.Match<GameVerdict?>(
                static _ => new GameVerdict.Accepts(),
                reason => reason.Code == ReasonCodes.UnknownPiece ? null : new GameVerdict.Refuses(MessageOf(reason)));
        }

        private void Record(ProbeRecord record)
        {
            _rows.Add(record.Row());
            if (record.Agrees)
                _agree++;
            else
                _disagree++;
            line("support-parity: " + record.Line());
        }

        private void Skip(string what, string why)
        {
            _skipped++;
            line($"support-parity: skip {what}: {why}");
        }

        private void Fault(string what, string why)
        {
            _failed++;
            line($"FAIL support-parity: {what}: {why}");
        }

        public void Finish(string outDir)
        {
            say($"probed {Probed} agree {_agree} disagree {_disagree} skipped {_skipped}");
            foreach (var name in NamedControls.OrderBy(n => n))
            {
                var own = _rows.Where(r => r[0] == name).ToList();
                say($"named {name} records {own.Count}");
            }

            var header = "prefab\tclass\trequiresFrame\tscenario\tturn\tgame\tgameMessage\tlattice\tlatticeCode\tlatticeMessage";
            var text = string.Join("\n", new[] { header }.Concat(_rows.Select(r => string.Join("\t", r.Select(ParityText.Clean)))));
            File.WriteAllText(Path.Combine(outDir, "support-parity.tsv"), text + "\n");
            if (_failed > 0)
                say($"harness faults {_failed}");
        }

        // The Lattice side: one ghost through the command path, the finding read once validation has settled, the ghost removed by id.
        private IEnumerator AskLattice(Placement placement, LatticeAnswer answer)
        {
            var watch = Stopwatch.StartNew();
            var draft = new GhostDraft(
                new Intent.Build(placement, Option<Finish>.None), _plan, _maker, new Lattice.Api.Visibility.Everyone(),
                Option<Lattice.Api.Label>.None, Option<Tint>.None, ValueSet<GroupName>.Empty, ValueMap<AttachmentKey, Attachment>.Empty);
            var command = _plan.TryGet(out _)
                ? (Command)new Command.Place(ValueList.From(new List<GhostDraft> { draft }))
                : new Command.CreatePlan(new PlanDraft(
                    PlanName.Create("support-parity").Match(static n => n, static r => throw new InvalidOperationException(r.ToString())),
                    _maker, new Lattice.Api.Visibility.Everyone(), ValueMap<AttachmentKey, Attachment>.Empty))
                { Ghosts = ValueList.From(new List<GhostDraft> { draft }) };
            if (world.Commands.Submit(new CommandId(Guid.NewGuid()), command, LatticeIdentity.Actor) is not Submission.Answered { Outcome: Outcome.Applied applied })
            {
                answer.Refusal = "the plan command was not applied";
                yield break;
            }

            foreach (var opened in applied.Changes.PlansOpened)
                _plan = Option.Some(opened.Id);
            var ghost = applied.Changes.Added.FirstOrDefault();
            if (ghost == null)
            {
                answer.Refusal = "the command placed no ghost";
                yield break;
            }

            var until = Time.realtimeSinceStartup + WaitLimitSeconds;
            var frames = 0;
            var findings = new List<Finding>();
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                frames++;
                var idle = world.ValidationModule is not { Busy: true } && world.Scheduler.Idle;
                if (frames >= 2 && idle && ReadFindings(ghost.Id, findings))
                    break;
            }

            answer.WaitMs = watch.ElapsedMilliseconds;
            answer.Timeout = findings.Count == 0;
            answer.Findings = findings;
            answer.Verdict = VerdictOf(findings, ghost.Id);
            world.Commands.Submit(new CommandId(Guid.NewGuid()), new Command.Remove(new Selector.Ids(ValueList.From(new List<GhostId> { ghost.Id }))), LatticeIdentity.Actor);
            answer.GhostId = ghost.Id;
        }

        private bool ReadFindings(GhostId ghost, List<Finding> into)
        {
            var check = world.Validation.Check(new Selector.Ids(ValueList.From(new List<GhostId> { ghost })));
            return check.Match(
                answer =>
                {
                    if (answer is not Answer<ValidationReport>.Ready ready)
                        return false;
                    into.Clear();
                    into.AddRange(ready.Value.Findings.Where(f => f.Ghost == ghost));
                    return into.Count > 0;
                },
                static _ => false);
        }

        private static LatticeVerdict VerdictOf(List<Finding> findings, GhostId ghost)
        {
            foreach (var finding in findings)
                switch (finding)
                {
                    case Finding.WillFail fails:
                        return new LatticeVerdict.Refuses(fails.Why.Code.Value, MessageOf(fails.Why));
                    case Finding.WaitsFor waits:
                        return new LatticeVerdict.Refuses("waits-for", $"{waits.Others.Count} other ghosts");
                }

            return new LatticeVerdict.Accepts();
        }

        private static string MessageOf(Reason reason) =>
            reason.GameMessage.TryGet(out var text) ? text
            : reason.Facts.TryGetValue("game", out var game) ? game
            : reason.Code.Value;

        // ---- Part C: controls ----

        public IEnumerator Controls(Area area)
        {
            var source = new GamePrefabSource(LogSink.To(line));
            foreach (var key in source.Structures)
            {
                if (Facts(key) is not { } piece || Prefab.Find<Structure>(key.Hash) is not { } prefab)
                    continue;
                var named = NamedControls.Contains(prefab.name);
                if (!piece.ControlFace.IsSome && !named)
                    continue;
                yield return piece.Face.IsSome
                    ? ControlsOnWalls(prefab, piece, area)
                    : ControlsOnFloor(prefab, piece, area);
            }
        }

        private IEnumerator ControlsOnWalls(Structure prefab, PieceFacts piece, Area area)
        {
            var turns = TurnsFor(piece, Vector3.forward, Vector3.right);
            if (turns.Count == 0)
                Skip($"{prefab.name} controls", "no allowed turn faces away from the host's +X face");
            var first = true;
            foreach (var host in new[] { "frame", "wall" })
                foreach (var (index, turn) in turns)
                {
                    var hostAt = area.Spot(_ordinal++, false);
                    var at = hostAt + Vector3.right;
                    var wallFound = new WallFound();
                    if (host == "wall")
                        yield return WallSetup(hostAt, piece, at, turn, wallFound);
                    var hostSetup = host == "frame" ? Frame(hostAt) : wallFound.Value;
                    if (hostSetup == null)
                    {
                        Skip($"{prefab.name} controls wall", "no wall prefab the game lets this device mount on");
                        break;
                    }

                    yield return ControlCase(prefab, piece, host, "controls-clear", index, turn, at, hostAt + Vector3.right * Cell, [hostSetup], false, null);
                    if (host == "frame" && first)
                    {
                        first = false;
                        yield return Blocked(prefab, piece, host, index, turn, at, hostAt + Vector3.right * Cell, hostSetup);
                        if (NamedControls.Contains(prefab.name))
                            yield return Neighbours(prefab, piece, index, turn, at, hostAt, hostSetup, area);
                    }
                }
        }

        private IEnumerator ControlsOnFloor(Structure prefab, PieceFacts piece, Area area)
        {
            var turns = TurnsFor(piece, Vector3.up, Vector3.up);
            if (turns.Count == 0)
                Skip($"{prefab.name} controls", "no allowed turn keeps the device upright");
            var first = true;
            foreach (var (index, turn) in turns)
            {
                var cell = area.Spot(_ordinal++, false) + Vector3.up * Cell;
                var at = Anchored(cell, piece);
                var floor = Frame(cell + Vector3.down * Cell);
                yield return ControlCase(prefab, piece, "floor", "controls-clear", index, turn, at, cell, [floor], false, null);
                if (first)
                {
                    first = false;
                    yield return Blocked(prefab, piece, "floor", index, turn, at, cell, floor);
                }
            }
        }

        private IEnumerator Blocked(Structure prefab, PieceFacts piece, string host, int index, Quaternion turn, Vector3 at, Vector3 deviceCell, Setup hostSetup)
        {
            var facing = turn * Vec(piece.ControlFace.TryGet(out var face) ? face : Direction.ZPlus);
            var ahead = deviceCell + Snapped(facing) * Cell;
            var floor = host == "floor" ? new[] { Frame(deviceCell + Vector3.down * Cell) } : [hostSetup];
            yield return ControlCase(prefab, piece, host, "controls-blocked", index, turn, at, deviceCell, [.. floor, Frame(ahead)], true, null);
        }

        private IEnumerator Neighbours(Structure prefab, PieceFacts piece, int index, Quaternion turn, Vector3 at, Vector3 hostAt, Setup hostSetup, Area area)
        {
            var steps = new (string Name, Vector3 By)[]
            {
                ("above", Vector3.up * 0.5f), ("below", Vector3.down * 0.5f), ("left", Vector3.back * 0.5f), ("right", Vector3.forward * 0.5f),
            };
            foreach (var (name, by) in steps)
            {
                var copy = new Setup(prefab.name, at + by, turn);
                yield return ControlCase(prefab, piece, "frame", $"controls-neighbour-{name}", index, turn, at, hostAt + Vector3.right * Cell, [hostSetup, copy], false, copy);
            }
        }

        private IEnumerator ControlCase(
            Structure prefab, PieceFacts piece, string host, string scenario, int index, Quaternion turn, Vector3 at, Vector3 deviceCell,
            IReadOnlyList<Setup> around, bool expectWarning, Setup? builtCopy)
        {
            var spawned = new List<Structure>();
            foreach (var setup in around)
            {
                var thing = Scene.Spawn(setup.Prefab, setup.At, setup.Turn, int.MaxValue);
                if (thing == null)
                {
                    Fault($"{prefab.name} {scenario}", $"setup structure {setup.Prefab} did not spawn");
                    Destroy(spawned);
                    yield break;
                }

                spawned.Add(thing);
            }

            yield return Frames(SettleFrames);
            var placement = new Placement(piece.Key, ToCell(at), TurnOf(turn));
            var game = AskGame(placement);
            var answer = new LatticeAnswer();
            yield return AskLattice(placement, answer);
            var builtId = builtCopy == null ? "" : spawned[spawned.Count - 1].ReferenceId.ToString(CultureInfo.InvariantCulture);
            var interact = InteractPoints(prefab.name, at, turn);
            Destroy(spawned);
            yield return Frames(2);
            if (answer.Timeout || answer.Refusal != null)
            {
                Fault($"{prefab.name} {scenario}", answer.Timeout ? $"validation not idle in {WaitLimitSeconds:0} s" : answer.Refusal!);
                yield break;
            }

            if (game is not GameVerdict.Accepts || answer.Verdict is LatticeVerdict.Refuses)
            {
                var gameText = game is GameVerdict.Refuses g ? $"game refused \"{ParityText.ForLog(g.Message)}\"" : game == null ? "no cursor" : "game accepts";
                var latticeText = answer.Verdict is LatticeVerdict.Refuses l ? $"{l.Code} \"{ParityText.ForLog(l.Message)}\"" : "ok";
                Fault($"{prefab.name} {scenario}", $"the probe's own placement is refused, so its answer says nothing about controls: {gameText}, lattice {latticeText}");
                yield break;
            }

            var (anchor, front, own, ahead) = Around(piece, placement);
            var record = new ControlRecord(prefab.name, host, scenario, index, Text(anchor), Text(front), Text(own), Text(ahead), interact,
                WarningOf(answer.Findings, builtId), expectWarning, answer.WaitMs);
            _rows.Add(record.Row());
            if (record.Agrees)
                _agree++;
            else
                _disagree++;
            line("support-parity: " + record.Line());
        }

        private static ControlWarning WarningOf(List<Finding> findings, string builtId)
        {
            foreach (var warns in findings.OfType<Finding.Warns>())
            {
                var device = warns.Why.Facts.TryGetValue("device", out var d) ? d : "";
                var blockers = warns.Why.Facts.TryGetValue("blocked-by", out var b) ? b : "";
                return new ControlWarning.Raised(warns.Why.Code.Value, MessageOf(warns.Why), blockers, builtId != "" && device == builtId ? "built" : "ghost");
            }

            return new ControlWarning.Quiet();
        }

        /// <summary>The anchor, the cell in front of the controls, and the large cells the safety check compares, as Lattice's grid reads them.</summary>
        private (Cell Anchor, Cell Front, Cell Own, Cell Ahead) Around(PieceFacts piece, Placement placement)
        {
            var local = piece.ControlFace.TryGet(out var face) ? face : Direction.ZPlus;
            var facing = _grid.Apply(placement.Turn, local);
            var front = _grid.Neighbour(placement.At, facing, piece.Grid);
            return (placement.At, front, LargeOf(placement.At, piece.Grid), LargeOf(front, piece.Grid));
        }

        private Cell LargeOf(Cell cell, GridSize grid) => _grid.Snap(_grid.CentreOf(cell, grid), GridSize.Large);

        /// <summary>The world positions of the device's interactable points, read from the game's own cursor put at the placement.</summary>
        private static string InteractPoints(string prefabName, Vector3 at, Quaternion turn)
        {
            if (GamePlacementCheck.CursorTable?.GetValue(null) is not Dictionary<string, Structure> cursors || !cursors.TryGetValue(prefabName, out var cursor) || cursor == null)
                return "none";
            var transform = cursor.ThingTransform;
            var (oldPosition, oldRotation) = (transform.position, transform.rotation);
            try
            {
                transform.SetPositionAndRotation(at, turn);
                var points = new List<string>();
                foreach (var interactable in cursor.Interactables ?? [])
                {
                    if (interactable == null || interactable.Action is InteractableType.Powered or InteractableType.Error or InteractableType.Color || ColliderField?.GetValue(interactable) is not Component collider || collider == null)
                        continue;
                    var world = collider.transform.TransformPoint(interactable.Bounds.center);
                    points.Add(string.Join(",", new[] { world.x, world.y, world.z }.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))));
                }

                return points.Count == 0 ? "none" : string.Join(";", points);
            }
            finally
            {
                transform.SetPositionAndRotation(oldPosition, oldRotation);
            }
        }

        private static readonly FieldInfo? ColliderField = typeof(Interactable).GetField("Collider", BindingFlags.Instance | BindingFlags.Public);

        /// <summary>The allowed turns whose <paramref name="local"/> axis points along <paramref name="world"/>, at most four.</summary>
        private static List<(int Index, Quaternion Turn)> TurnsFor(PieceFacts piece, Vector3 local, Vector3 world)
        {
            var found = new List<(int, Quaternion)>();
            for (var i = 0; i < 24 && found.Count < 4; i++)
            {
                var turn = Turn.Create(i).Match(static t => t, static r => throw new InvalidOperationException(r.ToString()));
                var rotation = turn.ToRotation();
                if (piece.AllowedTurns.Contains(turn) && Vector3.Dot(rotation * local, world) > 0.99f)
                    found.Add((i, rotation));
            }

            return found;
        }

        private sealed class WallFound
        {
            public Setup? Value { get; set; }
        }

        // The wall's plate faces a way that depends on its yaw and is not read from the prefab: each of four yaws is spawned,
        // the game asked about the device on it (after the same settle frames as every probe), and the first the game accepts is kept.
        private IEnumerator WallSetup(Vector3 hostAt, PieceFacts piece, Vector3 at, Quaternion turn, WallFound found)
        {
            var name = WallNames.FirstOrDefault(n => Prefab.Find<Structure>(n) != null);
            if (name == null)
                yield break;
            foreach (var yaw in new[] { 0f, 90f, 180f, 270f })
            {
                var wall = new Setup(name, hostAt, Quaternion.Euler(0f, yaw, 0f));
                if (Scene.Spawn(wall.Prefab, wall.At, wall.Turn, int.MaxValue) is not { } probe)
                    continue;
                yield return Frames(SettleFrames);
                var ok = _game.Check(new Placement(piece.Key, ToCell(at), TurnOf(turn))).Match(static _ => true, static _ => false);
                OnServer.Destroy(probe);
                yield return Frames(2);
                if (ok)
                {
                    found.Value = wall;
                    yield break;
                }
            }
        }

        // ---- shared reads ----

        private PieceFacts? Facts(PrefabKey key) => _catalogue.Piece(key).Match<PieceFacts?>(static f => f, static _ => null);

        private static bool InProbeGroups(PieceFacts piece) =>
            piece.SupportGroup.TryGet(out var group) && (group == SupportGroups.FrameBelow || group == SupportGroups.FrameOrGround);

        private static Turn TurnOf(Quaternion rotation)
        {
            for (var i = 0; i < 24; i++)
            {
                var turn = Turn.Create(i).Match(static t => t, static r => throw new InvalidOperationException(r.ToString()));
                if (Mathf.Abs(Quaternion.Dot(turn.ToRotation(), rotation)) > 0.999f)
                    return turn;
            }

            return Turn.None;
        }

        private static Cell ToCell(Vector3 metres) =>
            new(Mathf.RoundToInt(metres.x * 10f), Mathf.RoundToInt(metres.y * 10f), Mathf.RoundToInt(metres.z * 10f));

        private static Vector3 Vec(Direction direction) => direction switch
        {
            Direction.XPlus => Vector3.right,
            Direction.XMinus => Vector3.left,
            Direction.YPlus => Vector3.up,
            Direction.YMinus => Vector3.down,
            Direction.ZPlus => Vector3.forward,
            _ => Vector3.back,
        };

        private static Vector3 Snapped(Vector3 v) =>
            Mathf.Abs(v.x) >= Mathf.Abs(v.y) && Mathf.Abs(v.x) >= Mathf.Abs(v.z) ? new Vector3(Mathf.Sign(v.x), 0f, 0f)
            : Mathf.Abs(v.y) >= Mathf.Abs(v.z) ? new Vector3(0f, Mathf.Sign(v.y), 0f)
            : new Vector3(0f, 0f, Mathf.Sign(v.z));

        private static string Text(Cell cell) => $"{cell.X},{cell.Y},{cell.Z}";

        private static string Text(Vector3 v) => string.Join(",", new[] { v.x, v.y, v.z }.Select(c => c.ToString("0.##", CultureInfo.InvariantCulture)));

        /// <summary>The prefab's GridBounds local grids, in metres (the game keeps them in decimetres); none when they cannot be read.</summary>
        private static Vector3[]? FootprintOf(Structure prefab)
        {
            var bounds = prefab.GridBounds;
            var field = bounds?.GetType().GetField("_grids", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field?.GetValue(bounds) is not Array grids)
                return null;
            var offsets = new List<Vector3>(grids.Length);
            foreach (var grid in grids)
            {
                var type = grid.GetType();
                var fields = new[] { "x", "y", "z" }.Select(n => type.GetField(n)).ToArray();
                if (fields.Any(f => f == null))
                    return null;
                float Read(int axis) => Convert.ToSingle(fields[axis]!.GetValue(grid), CultureInfo.InvariantCulture) * 0.1f;
                offsets.Add(new Vector3(Read(0), Read(1), Read(2)));
            }

            return [.. offsets];
        }

        private static string RequiresFrameOf(Structure prefab)
        {
            if (prefab is not Stairs)
                return "n/a";
            var field = AccessTools.Field(typeof(Stairs), "RequiresFrame");
            var value = field != null ? field.GetValue(prefab) : AccessTools.Property(typeof(Stairs), "RequiresFrame")?.GetValue(prefab);
            return value is bool flag ? (flag ? "true" : "false") : "unreadable";
        }

        private static void Destroy(List<Structure> things)
        {
            foreach (var thing in things)
                if (thing != null)
                    OnServer.Destroy(thing);
            things.Clear();
        }

        private static IEnumerator Frames(int count)
        {
            for (var i = 0; i < count; i++)
                yield return null;
        }
    }

    /// <summary>What one Lattice ask gave back: the verdict, the findings behind it, the wait, and why it failed when it did.</summary>
    internal sealed class LatticeAnswer
    {
        public LatticeVerdict Verdict { get; set; } = new LatticeVerdict.Accepts();

        public List<Finding> Findings { get; set; } = [];

        public long WaitMs { get; set; }

        public bool Timeout { get; set; }

        public string? Refusal { get; set; }

        public GhostId GhostId { get; set; }
    }
}
