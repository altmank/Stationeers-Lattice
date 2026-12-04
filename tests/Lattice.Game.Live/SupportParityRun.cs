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
    ControlWarning Warning, bool WarningExpected, long WaitMs, long FactsWaitMs)
{
    public bool Agrees => (Warning is ControlWarning.Raised) == WarningExpected;

    public string Line() =>
        $"controls {Prefab} {Host} turn {Turn} anchor {Anchor} front {Front} own {Own} ahead {Ahead} interact {Interact} warn {WarnText()} " +
        $"{(Agrees ? "agree" : "DISAGREE")} scenario {Scenario} wait {WaitMs} ms facts wait {FactsWaitMs} ms";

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
/// control side, one ghost with nothing in front of its controls, and one with a frame in front. A controls case stands on a
/// fresh spot (never a floor-phase one) and a face-mounted device where the game accepts it: a large face piece on a frame or
/// wall host, a small wall-mounted device (support group WallMount) on a frame with a wall piece on its face (only a wall
/// prefab and yaw that takes the frame cell's +X face) and on a frame alone, each at two spots whose mount face x differs in
/// parity (hosts <c>wallmount-frame-p0</c>, <c>-p2</c>, <c>wallmount-wall-p0</c>, <c>-p2</c>: face x mod 4), and anything else
/// on a frame's floor (hosts <c>floor-p0</c> and <c>floor-p2</c>: floor top y mod 4; the first turn also on a host 2 m higher); a game refusal that is a rule
/// about where the piece may exist (not a "blocked by") is a skip line, not a record. A controls-blocked placement that game
/// and Lattice both refuse with the same blocker (the blocker lies inside the device's footprint) is a skip line too. A mount the game accepts at no cell the
/// piece's snap holds is a skip line too (<c>no accepted cell: &lt;game message&gt;</c>). Disagreement is the finding
/// and is never a FAIL; FAIL is a fault of the run itself: a setup that does not spawn, a timeout, plan facts still pending,
/// or the probe's own accepted placement refused by Lattice.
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
    // The floor phase's frames stand at spots 0..FloorSpots-1; the controls section never hands those spots out.
    private const int FloorSpots = 3;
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
        private readonly HashSet<string> _ruleSkipped = [];
        private int _agree;
        private int _blockedWarned;
        private int _disagree;
        private int _skipped;
        private int _failed;

        private int Probed => _agree + _disagree;

        public IEnumerator Floor(Area area)
        {
            var built = new List<Structure>();
            for (var i = 0; i < FloorSpots; i++)
                if (Scene.Spawn(Scene.FrameName, area.Spot(i, false), Quaternion.identity, int.MaxValue) is { } frame)
                    built.Add(frame);
            yield return Frames(SettleFrames);
            say($"floor {built.Count} frames at y {area.AirY.ToString("0.##", CultureInfo.InvariantCulture)}");
            if (built.Count < FloorSpots)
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

        // The one skip for a mount the game accepted at no cell the piece's snap holds, with the game's last message.
        private void SkipNoAcceptedCell(Structure prefab, string host, string? refusal) =>
            Skip($"{prefab.name} controls {host}", $"no accepted cell: {(refusal == null ? "none offered" : ParityText.ForLog(refusal))}");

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

        // The Lattice side: one ghost through the command path, the finding read once validation has settled (and, when asked, the plan's safety warnings), the ghost removed by id.
        private IEnumerator AskLattice(Placement placement, LatticeAnswer answer, bool readSafety = false)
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
            if (readSafety && !answer.Timeout)
            {
                var safetyWatch = Stopwatch.StartNew();
                var safetyUntil = Time.realtimeSinceStartup + WaitLimitSeconds;
                var warnings = new List<SafetyWarning>();
                while (!ReadSafety(applied.Changes.Revision, ghost.Id, warnings))
                {
                    if (Time.realtimeSinceStartup >= safetyUntil)
                    {
                        answer.SafetyTimeout = true;
                        break;
                    }

                    yield return null;
                }

                answer.SafetyWaitMs = safetyWatch.ElapsedMilliseconds;
                answer.Warnings = warnings;
            }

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

        /// <summary>The plan's safety warnings that name this ghost, once the plan's facts are ready for a board at or after <paramref name="since"/>; false while they are pending.</summary>
        private bool ReadSafety(Revision since, GhostId ghost, List<SafetyWarning> into)
        {
            if (!_plan.TryGet(out var plan))
                return false;
            return world.Plans.Facts(plan).Match(
                answer =>
                {
                    if (answer is not Answer<PlanFacts>.Ready ready || ready.At.Value < since.Value)
                        return false;
                    into.Clear();
                    into.AddRange(ready.Value.Consequences.Where(w => w.Ghosts.Any(g => g == ghost)));
                    return true;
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
                yield return piece.Face.IsSome ? ControlsOnWalls(prefab, piece, area)
                    : IsWallMounted(piece) ? ControlsOnWallMount(prefab, piece, area)
                    : ControlsOnFloor(prefab, piece, area);
            }

            if (_blockedWarned == 0)
                Fault("controls", "the controls probe read no safety warning in any blocked case, so its reads are not reaching the safety check");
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
                    var hostAt = FreshSpot(area);
                    var mount = new MountFound();
                    yield return FindMount(LegacyHosts(host, hostAt), piece, turn, WallCandidates(hostAt), mount);
                    if (mount.Hosts == null)
                    {
                        if (host == "wall")
                            Skip($"{prefab.name} controls wall", "no wall prefab the game lets this device mount on");
                        else
                            NoMount(prefab, host, mount);
                        break;
                    }

                    var hostSetup = mount.Hosts;
                    var at = mount.At;
                    yield return ControlCase(prefab, piece, host, "controls-clear", index, turn, at, hostAt + Vector3.right * Cell, hostSetup, false, null);
                    if (host == "frame" && first)
                    {
                        first = false;
                        yield return Blocked(prefab, piece, host, index, turn, at, hostAt + Vector3.right * Cell, hostSetup);
                        if (NamedControls.Contains(prefab.name))
                            yield return Neighbours(prefab, piece, host, index, turn, at, hostAt + Vector3.right * Cell, hostSetup);
                    }
                }
        }

        // Shared state: a case's host, device and neighbours all lie within 4 m of its spot, and spots are 6 m apart, so no two
        // cases share a cell. A spot is reused only after its case has destroyed everything it spawned and waited for it to go
        // (ControlCase), and the floor phase's spots (the first FloorSpots) are never handed out, so no floor frame is there.

        private Vector3 FreshSpot(Area area)
        {
            int ordinal;
            do
                ordinal = _ordinal++;
            while (ordinal % Spots < FloorSpots);
            return area.Spot(ordinal, false);
        }

        // A large face piece stands on its host's face plane, a grid line on its forward's axis (Snaps.Off; Snap.cs OnFaces, which
        // cite InventoryManager.UpdatePlacement, PlacementSnap.Face). A small piece stands in the cell above its floor frame. The
        // small snap points are multiples of 0.5 m and its grid lines lie a quarter metre off them, so a face-placed small piece
        // is on a line along its forward axis and on snap on the other two. Each candidate is one Lattice's own snap rule holds
        // (SnapHolds); the game is asked of each with the host in place and the first it accepts is kept. None accepted leaves the
        // mount empty, and the caller reports the game's own refusal.
        private static List<Vector3> WallCandidates(Vector3 hostAt) => [hostAt + Vector3.right];

        private static List<Vector3> FloorCandidates(Vector3 hostAt, PieceFacts piece, Quaternion turn)
        {
            if (piece.Grid != GridSize.Small)
                return [hostAt + Vector3.up * Cell];
            var forward = Snapped(turn * Vector3.forward);
            var found = new List<Vector3>();
            foreach (var along in new[] { 0f, 0.25f, -0.25f })
                foreach (var up in new[] { 0f, 0.5f })
                {
                    var candidate = hostAt + Vector3.up * (Cell / 2f + up) + forward * along;
                    if (SnapHolds(piece, turn, candidate))
                        found.Add(candidate);
                }

            return found;
        }

        // Lattice's snap rule for a cell: on the snap on every axis, or for a face piece on a grid line along its forward's axis
        // and on snap on the other two (Snaps.Off).
        private static bool SnapHolds(PieceFacts piece, Quaternion turn, Vector3 metres)
        {
            var cell = ToCell(metres);
            if (!piece.Snap.Holds(cell))
                return false;
            if (!piece.Snap.OnFaces)
                return true;
            var forward = Snapped(turn * Vector3.forward);
            var (along, key) = Mathf.Abs(forward.x) > 0.5f ? (piece.Snap.X, cell.X) : Mathf.Abs(forward.y) > 0.5f ? (piece.Snap.Y, cell.Y) : (piece.Snap.Z, cell.Z);
            return along.Size <= 0f || (along.OnLine(key) && !along.Holds(key));
        }

        private sealed class MountFound
        {
            /// <summary>The setup structures that stood while the game accepted <see cref="At"/>; none until one is accepted.</summary>
            public IReadOnlyList<Setup>? Hosts { get; set; }

            public Vector3 At { get; set; }

            /// <summary>The game's refusal of the last candidate tried; none when the game gave no refusal text.</summary>
            public string? Refusal { get; set; }
        }

        // A mount the game accepted nowhere. A refusal that is a rule about where the piece may exist is a skip once per prefab;
        // any other outcome is a skip naming the game's message (no record either way).
        private void NoMount(Structure prefab, string host, MountFound mount)
        {
            if (mount.Refusal is { } text && !text.Contains("blocked by", StringComparison.OrdinalIgnoreCase))
            {
                if (_ruleSkipped.Add(prefab.name))
                    Skip($"{prefab.name} controls", $"game requires {ParityText.ForLog(text)}");
                return;
            }

            SkipNoAcceptedCell(prefab, host, mount.Refusal);
        }

        private static List<List<Setup>> LegacyHosts(string host, Vector3 hostAt)
        {
            if (host == "frame")
                return [[Frame(hostAt)]];
            return WallNames.FirstOrDefault(n => Prefab.Find<Structure>(n) != null) is { } name
                ? [.. new[] { 0f, 90f, 180f, 270f }.Select(yaw => new List<Setup> { new(name, hostAt, Quaternion.Euler(0f, yaw, 0f)) })]
                : [];
        }

        private IEnumerator FindMount(List<List<Setup>> hostSets, PieceFacts piece, Quaternion turn, List<Vector3> candidates, MountFound found)
        {
            foreach (var candidateHost in hostSets)
            {
                if (candidates.Count == 0)
                    yield break;
                var spawned = new List<Structure>();
                var complete = true;
                var wallRefused = false;
                foreach (var setup in candidateHost)
                {
                    if (candidateHost.Count > 1 && Array.IndexOf(WallNames, setup.Prefab) >= 0)
                    {
                        // A wall beside the frame: the game must accept the wall itself before the device is asked about.
                        yield return Frames(SettleFrames);
                        var wallVerdict = AskGame(new Placement(new PrefabKey(Animator.StringToHash(setup.Prefab)), ToCell(setup.At), TurnOf(setup.Turn)));
                        if (wallVerdict is not GameVerdict.Accepts)
                        {
                            say($"wall host {setup.Prefab} at {Text(setup.At)} yaw {setup.Turn.eulerAngles.y:0}: the game does not accept the wall beside the frame");
                            wallRefused = true;
                            break;
                        }
                    }

                    if (Scene.Spawn(setup.Prefab, setup.At, setup.Turn, int.MaxValue) is { } thing)
                        spawned.Add(thing);
                    else
                    {
                        Fault($"{setup.Prefab} host", "host structure did not spawn");
                        complete = false;
                        break;
                    }
                }

                if (wallRefused)
                {
                    Destroy(spawned);
                    yield return Frames(2);
                    continue;
                }

                if (!complete)
                {
                    Destroy(spawned);
                    continue;
                }

                yield return Frames(SettleFrames);
                Vector3? hit = null;
                foreach (var candidate in candidates)
                {
                    var verdict = AskGame(new Placement(piece.Key, ToCell(candidate), TurnOf(turn)));
                    if (verdict is GameVerdict.Accepts)
                    {
                        hit = candidate;
                        break;
                    }

                    found.Refusal = verdict is GameVerdict.Refuses refused ? refused.Message : null;
                }

                Destroy(spawned);
                yield return Frames(2);
                if (hit is { } at)
                {
                    found.Hosts = candidateHost;
                    found.At = at;
                    yield break;
                }
            }
        }

        private static bool IsWallMounted(PieceFacts piece) =>
            piece.Grid == GridSize.Small && piece.SupportGroup.TryGet(out var group) && group == SupportGroups.WallMount;

        // A small wall-mounted device on the +X face of a frame (CanMountOnWall: a blocked large cell behind the mount point, held
        // by a structure or a face piece). Two hosts: the frame with a wall piece on it (every wall prefab, every yaw, at the
        // frame centre or the +X face centre; the game must accept the wall beside the frame, and then
        // the first wall the game lets the device mount on is kept) and the frame alone. The device stands in the small cell in front of the face, its control side
        // turned to +X, away from the face; the first turn and cell the game accepts is kept. None accepted is a skip with the
        // game's own message (NoMount).
        private IEnumerator ControlsOnWallMount(Structure prefab, PieceFacts piece, Area area)
        {
            var local = Vec(piece.ControlFace.TryGet(out var face) ? face : Direction.ZPlus);
            var turns = TurnsFor(piece, local, Vector3.right);
            if (turns.Count == 0)
            {
                Skip($"{prefab.name} controls", "no allowed turn points the control side away from the host's +X face");
                yield break;
            }

            foreach (var (host, parity) in new[] { "frame", "wall" }.SelectMany(h => new[] { 0, 2 }.Select(p => (h, p))))
            {
                var hostAt = FreshSpotWithFaceParity(area, parity);
                var mount = new MountFound();
                var index = -1;
                var turn = Quaternion.identity;
                foreach (var (candidateIndex, candidateTurn) in turns)
                {
                    yield return FindMount(WallMountHosts(host, hostAt), piece, candidateTurn, WallMountCandidates(hostAt, piece, candidateTurn), mount);
                    if (mount.Hosts != null)
                    {
                        (index, turn) = (candidateIndex, candidateTurn);
                        break;
                    }
                }

                if (mount.Hosts is not { } hosts)
                {
                    if (host == "wall")
                    {
                        Skip($"{prefab.name} controls wall-mount wall", "no wall prefab and yaw that takes the frame cell's +X face and lets this device mount on");
                        yield return ReportWallHosts(prefab, piece, turns[0].Item2, hostAt, parity);
                        continue;
                    }

                    NoMount(prefab, $"wall-mount {host}", mount);
                    continue;
                }

                var deviceCell = hostAt + Vector3.right * Cell;
                say($"wall-mount {prefab.name} {host} host: {string.Join(" + ", hosts.Select(h => $"{h.Prefab} yaw {h.Turn.eulerAngles.y:0}"))}, turn {index}, at {Text(mount.At)}");
                var hostName = $"wallmount-{host}-p{parity}";
                yield return ControlCase(prefab, piece, hostName, "controls-clear", index, turn, mount.At, deviceCell, hosts, false, null);
                if (!NamedControls.Contains(prefab.name))
                    continue;
                // BRIEF GAP: a frame in the large cell in front of the controls is the cell the game requires free for a wall-mounted
                // device (InvalidBlocked), so the device would refuse its own placement; no controls-blocked case on a wall host.
                Skip($"{prefab.name} controls-blocked {hostName}", "the cell in front of a wall-mounted device's controls must be free for the game to accept it");
                yield return Neighbours(prefab, piece, hostName, index, turn, mount.At, deviceCell, hosts);
            }
        }

        // The wall hosts keep only the wall prefabs and yaws that take the frame cell's +X face, the face the device mounts on,
        // as Lattice's shape of the wall placement reads it.
        private List<List<Setup>> WallMountHosts(string host, Vector3 hostAt)
        {
            if (host == "frame")
                return [[Frame(hostAt)]];
            return
            [
                .. WallNames.Where(n => Prefab.Find<Structure>(n) != null).SelectMany(name =>
                    WallPositions(hostAt).SelectMany(at => new[] { 0f, 90f, 180f, 270f }.Select(yaw => new List<Setup> { Frame(hostAt), new(name, at, Quaternion.Euler(0f, yaw, 0f)) })))
                    .Where(hosts => WallTakesFace(hosts[1], hostAt)),
            ];
        }

        // Where a wall on the frame cell's +X face may stand: the frame cell's centre, or the face's centre (1 m along +X).
        private static Vector3[] WallPositions(Vector3 hostAt) => [hostAt, hostAt + Vector3.right];

        // One line per wall prefab and yaw: the faces of the frame cell the wall's Lattice shape takes, and the game's answer for the
        // device (first allowed turn) at each cell on the +X face with that wall and a frame standing. Says why no wall fits.
        private IEnumerator ReportWallHosts(Structure prefab, PieceFacts piece, Quaternion turn, Vector3 hostAt, int parity)
        {
            var candidates = WallMountCandidates(hostAt, piece, turn);
            foreach (var name in WallNames.Where(n => Prefab.Find<Structure>(n) != null))
                foreach (var (wallAt, yaw) in WallPositions(hostAt).SelectMany(at => new[] { 0f, 90f, 180f, 270f }.Select(y => (at, y))))
                {
                    var wall = new Setup(name, wallAt, Quaternion.Euler(0f, yaw, 0f));
                    var spawned = new List<Structure>();
                    foreach (var setup in new[] { Frame(hostAt), wall })
                        if (Scene.Spawn(setup.Prefab, setup.At, setup.Turn, int.MaxValue) is { } thing)
                            spawned.Add(thing);
                    var answer = spawned.Count < 2 ? "a setup structure did not spawn" : "no cell the snap holds";
                    if (spawned.Count == 2)
                    {
                        yield return Frames(SettleFrames);
                        foreach (var candidate in candidates)
                        {
                            var verdict = AskGame(new Placement(piece.Key, ToCell(candidate), TurnOf(turn)));
                            answer = verdict is GameVerdict.Refuses refused ? $"refuses: {ParityText.ForLog(refused.Message)}" : verdict is GameVerdict.Accepts ? "accepts" : "no answer";
                            if (verdict is GameVerdict.Accepts)
                                break;
                        }
                    }

                    Destroy(spawned);
                    yield return Frames(2);
                    var faces = Enum.GetValues(typeof(Direction)).Cast<Direction>().Where(d => WallHoldsFace(wall, hostAt, d)).ToList();
                    say($"wall-mount {prefab.name} wall p{parity} try {name} at {Text(wallAt)} yaw {yaw:0}: shape takes faces [{string.Join(",", faces)}], game on the +X face: {answer}");
                }
        }

        // The text after "blocked by" in a refusal; none when the message names no blocker.
        private static string? BlockerOf(string message)
        {
            var at = message.IndexOf("blocked by", StringComparison.OrdinalIgnoreCase);
            return at < 0 ? null : message.Substring(at + "blocked by".Length).Trim();
        }

        private bool WallHoldsFace(Setup wall, Vector3 hostAt, Direction toward)
        {
            var placement = new Placement(new PrefabKey(Animator.StringToHash(wall.Prefab)), ToCell(wall.At), TurnOf(wall.Turn));
            var face = Faces.Between(ToCell(hostAt), toward, _grid);
            return new Shapes(_catalogue, _grid).Of(placement).Match(shape => shape.Spots.Any(face.Holds), static _ => false);
        }

        private bool WallTakesFace(Setup wall, Vector3 hostAt)
        {
            var placement = new Placement(new PrefabKey(Animator.StringToHash(wall.Prefab)), ToCell(wall.At), TurnOf(wall.Turn));
            var face = Faces.Between(ToCell(hostAt), Direction.XPlus, _grid);
            return new Shapes(_catalogue, _grid).Of(placement).Match(shape => shape.Spots.Any(face.Holds), static _ => false);
        }

        // Spots alternate in the parity of their +X face (6 m apart), so the next one with the wanted parity (face x mod 4) is near.
        private Vector3 FreshSpotWithFaceParity(Area area, int parity)
        {
            Vector3 spot;
            do
                spot = FreshSpot(area);
            while (FaceParity(spot) != parity);
            return spot;
        }

        private static int FaceParity(Vector3 hostAt) => (Mathf.RoundToInt(hostAt.x + Cell / 2f) % 4 + 4) % 4;

        // The top of a frame at the point: where a small floor piece stands.
        private static int FloorParity(Vector3 hostAt) => (Mathf.RoundToInt(hostAt.y + Cell / 2f) % 4 + 4) % 4;

        // The cell on the +X face plane itself: a small FaceMount piece must stand on a large face plane (FacePlanes counts an axis
        // only when its cell is a multiple of 2 m), so reach 0 first, then the snap-held cells a half metre up, down and across.
        private static List<Vector3> WallMountCandidates(Vector3 hostAt, PieceFacts piece, Quaternion turn)
        {
            var found = new List<Vector3>();
            foreach (var up in new[] { 0f, 0.5f, -0.5f })
                foreach (var across in new[] { 0f, 0.5f, -0.5f })
                {
                    var candidate = hostAt + Vector3.right * (Cell / 2f) + Vector3.up * up + Vector3.forward * across;
                    if (SnapHolds(piece, turn, candidate))
                        found.Add(candidate);
                }

            return found;
        }

        private IEnumerator ControlsOnFloor(Structure prefab, PieceFacts piece, Area area)
        {
            var turns = TurnsFor(piece, Vector3.up, Vector3.up);
            if (turns.Count == 0)
                Skip($"{prefab.name} controls", "no allowed turn keeps the device upright");
            var first = true;
            foreach (var (index, turn) in turns)
            {
                var hostAt = FreshSpot(area);
                var cell = hostAt + Vector3.up * Cell;
                var mount = new MountFound();
                yield return FindMount(LegacyHosts("frame", hostAt), piece, turn, FloorCandidates(hostAt, piece, turn), mount);
                if (mount.Hosts is not { } floor)
                {
                    NoMount(prefab, "floor", mount);
                    continue;
                }

                var at = mount.At;
                yield return ControlCase(prefab, piece, $"floor-p{FloorParity(hostAt)}", "controls-clear", index, turn, at, cell, floor, false, null);
                if (first)
                {
                    first = false;
                    // The same case on a host 2 m higher, so the floor top has the other parity.
                    var higherAt = FreshSpot(area) + Vector3.up * Cell;
                    var higher = new MountFound();
                    yield return FindMount(LegacyHosts("frame", higherAt), piece, turn, FloorCandidates(higherAt, piece, turn), higher);
                    if (higher.Hosts is { } upper)
                        yield return ControlCase(prefab, piece, $"floor-p{FloorParity(higherAt)}", "controls-clear", index, turn, higher.At, higherAt + Vector3.up * Cell, upper, false, null);
                    else
                        NoMount(prefab, "floor-higher", higher);
                    yield return Blocked(prefab, piece, "floor", index, turn, at, cell, floor);
                    if (NamedControls.Contains(prefab.name))
                        yield return Neighbours(prefab, piece, "floor", index, turn, at, cell, floor);
                }
            }
        }

        private IEnumerator Blocked(Structure prefab, PieceFacts piece, string host, int index, Quaternion turn, Vector3 at, Vector3 deviceCell, IReadOnlyList<Setup> hostSetup)
        {
            var facing = turn * Vec(piece.ControlFace.TryGet(out var face) ? face : Direction.ZPlus);
            var ahead = deviceCell + Snapped(facing) * Cell;
            IReadOnlyList<Setup> floor = host == "floor" ? [Frame(deviceCell + Vector3.down * Cell)] : hostSetup;
            yield return ControlCase(prefab, piece, host, "controls-blocked", index, turn, at, deviceCell, [.. floor, Frame(ahead)], true, null);
        }

        private IEnumerator Neighbours(Structure prefab, PieceFacts piece, string host, int index, Quaternion turn, Vector3 at, Vector3 deviceCell, IReadOnlyList<Setup> hostSetup)
        {
            var steps = new (string Name, Vector3 By)[]
            {
                ("above", Vector3.up * 0.5f), ("below", Vector3.down * 0.5f), ("left", Vector3.back * 0.5f), ("right", Vector3.forward * 0.5f),
            };
            foreach (var (name, by) in steps)
            {
                var copy = new Setup(prefab.name, at + by, turn);
                yield return ControlCase(prefab, piece, host, $"controls-neighbour-{name}", index, turn, at, deviceCell, [.. hostSetup, copy], false, copy);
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
            yield return AskLattice(placement, answer, readSafety: true);
            var builtId = builtCopy == null ? "" : spawned[spawned.Count - 1].ReferenceId.ToString(CultureInfo.InvariantCulture);
            var interact = InteractPoints(prefab.name, at, turn);
            Destroy(spawned);
            yield return Frames(2);
            if (answer.Timeout || answer.Refusal != null)
            {
                Fault($"{prefab.name} {scenario}", answer.Timeout ? $"validation not idle in {WaitLimitSeconds:0} s" : answer.Refusal!);
                yield break;
            }

            if (answer.SafetyTimeout)
            {
                Fault($"{prefab.name} {scenario}", $"plan facts still pending after {WaitLimitSeconds:0} s");
                yield break;
            }

            if (game is not GameVerdict.Accepts || answer.Verdict is LatticeVerdict.Refuses)
            {
                if (game is GameVerdict.Refuses rule && !rule.Message.Contains("blocked by", StringComparison.OrdinalIgnoreCase))
                {
                    // A rule about where the piece may exist at all, not a controls finding: no record.
                    if (_ruleSkipped.Add(prefab.name))
                        Skip($"{prefab.name} controls", $"game requires {ParityText.ForLog(rule.Message)}");
                    yield break;
                }

                if (scenario == "controls-blocked" && game is GameVerdict.Refuses gameBlock && answer.Verdict is LatticeVerdict.Refuses latticeBlock
                    && BlockerOf(gameBlock.Message) is { } gameBlocker
                    && string.Equals(gameBlocker, BlockerOf(latticeBlock.Message), StringComparison.OrdinalIgnoreCase))
                {
                    Skip($"{prefab.name} controls-blocked {host}", $"blocker inside the device's footprint: {ParityText.ForLog(gameBlock.Message)}");
                    yield break;
                }

                var gameText = game is GameVerdict.Refuses g ? $"game refused \"{ParityText.ForLog(g.Message)}\"" : game == null ? "no cursor" : "game accepts";
                var latticeText = answer.Verdict is LatticeVerdict.Refuses l ? $"{l.Code} \"{ParityText.ForLog(l.Message)}\"" : "ok";
                Fault($"{prefab.name} {scenario}", $"the probe's own placement is refused, so its answer says nothing about controls: {gameText}, lattice {latticeText}");
                yield break;
            }

            var (anchor, front, own, ahead) = Around(piece, placement);
            var record = new ControlRecord(prefab.name, host, scenario, index, Text(anchor), Text(front), Text(own), Text(ahead), interact,
                WarningOf(answer.Warnings, builtId), expectWarning, answer.WaitMs, answer.SafetyWaitMs);
            _rows.Add(record.Row());
            if (record.Agrees)
                _agree++;
            else
                _disagree++;
            if (expectWarning && record.Warning is ControlWarning.Raised)
                _blockedWarned++;
            line("support-parity: " + record.Line());
        }

        private static ControlWarning WarningOf(List<SafetyWarning> warnings, string builtId)
        {
            foreach (var warning in warnings.Where(w => w.Why.Code == ReasonCodes.ControlsUnreachable))
            {
                var device = warning.Why.Facts.TryGetValue("device", out var d) ? d : "";
                var blockers = warning.Why.Facts.TryGetValue("blocked-by", out var b) ? b : "";
                return new ControlWarning.Raised(warning.Why.Code.Value, MessageOf(warning.Why), blockers, builtId != "" && device == builtId ? "built" : "ghost");
            }

            return new ControlWarning.Quiet();
        }

        /// <summary>The anchor, the cell in front of the controls, and the large cells the safety check compares, as Lattice's grid reads them.</summary>
        private (Cell Anchor, Cell Front, Cell Own, Cell Ahead) Around(PieceFacts piece, Placement placement)
        {
            var local = piece.ControlFace.TryGet(out var face) ? face : Direction.ZPlus;
            var facing = _grid.Apply(placement.Turn, local);
            var front = _grid.Neighbour(placement.At, facing, piece.Grid);
            return piece.Grid == GridSize.Large
                ? (placement.At, front, placement.At, front)
                : (placement.At, front, LargeAt(BodyPoint(placement, piece), facing, 0.25f), LargeAt(BodyPoint(placement, piece), facing, 0.75f));
        }

        // The point inside a small piece's body, as Lattice's safety check reads it: its anchor's centre half a small cell along
        // its turned local +Z (face-mounted) or +Y (any other piece).
        private WorldPosition BodyPoint(Placement placement, PieceFacts piece)
        {
            var body = _grid.Apply(placement.Turn, piece.Turning.Placement == PlacedBy.FaceMount ? Direction.ZPlus : Direction.YPlus);
            return Moved(_grid.CentreOf(placement.At, piece.Grid), body, 0.25f);
        }

        private Cell LargeAt(WorldPosition body, Direction facing, float metres) => _grid.Snap(Moved(body, facing, metres), GridSize.Large);

        private static WorldPosition Moved(WorldPosition from, Direction direction, float metres)
        {
            var unit = Vec(direction);
            return new WorldPosition(from.X + unit.x * metres, from.Y + unit.y * metres, from.Z + unit.z * metres);
        }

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

        public List<SafetyWarning> Warnings { get; set; } = [];

        public long SafetyWaitMs { get; set; }

        public bool SafetyTimeout { get; set; }

        public bool Timeout { get; set; }

        public string? Refusal { get; set; }

        public GhostId GhostId { get; set; }
    }
}
