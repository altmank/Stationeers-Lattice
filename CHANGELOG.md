# Changelog

## Unreleased

Fixed: runs drawn in follow-frames mode follow built frames again; before, the run stopped a few steps from its start, saying there were no frames to follow. Lattice now reads from the game which pieces allow mounting, block their cell or need a frame, and the route rules had been told none did.

Changed: the hug toggle now counts frames, not just walls, so a hugging route keeps to frames as it does to walls.

## 0.22.22

Fixed: devices standing on a floor (toilets, docks, satellite dishes and others) no longer warn that their controls are blocked by the floor under them.

Fixed: a device mounted on a wall or standing on a floor no longer wrongly warns at some positions that its controls are blocked, and the paint, terrain and vent checks now look at the spot the device is in. Lattice used to look behind the wall or under the floor at every other 2 m, so an Area Power Controller on a wall with its controls facing out was warned about.

Fixed: stairs that don't need a frame, stairwells resting on a frame under any part of them, and small direct heat exchangers can now be planned wherever the game lets you build them; Lattice used to refuse them, asking for a frame the game doesn't ask for.

Changed: a multiplayer peer sending bad messages no longer fills the log: each problem is logged once, then at most every five minutes with a count.

Changed: Lattice's warnings and errors now show as warnings and errors in the BepInEx log.

Changed: Lattice writes fewer lines to the log when it loads.

Changed: the log says once, at load, which Lattice version started and whether saving and multiplayer are on.

Changed: a cable, pipe or chute run drawn on a floor or wall (when the building tool says which) stays on it. It goes round something in its way when that adds no more than about 8 m (a little more if it saves corners), otherwise hops over it right there and comes back down; runs used to climb off the surface to save a corner and ride along a level up.

Changed: a cable, pipe or chute that turns at a point you set has a corner there instead of a 3-way joint, and a point you set in front of an existing line's open end (or on a line) is refused, because it would sit on a line; it used to join the line silently with a 3-way.

Changed: a line started at the end of an existing one can carry straight on along it; it used to climb a level and drop back, and was wrongly reported as running along the line.

Changed: when two routes are equally good, the level one is taken before one that goes up or down first, so runs no longer make vertical detours for no reason.

Changed: a run drawn on a surface to a raised port or pin rises straight up under it, or right beside it when something stands under it, instead of climbing early and riding along in the air.

## 0.22.21

Fixed: hovering a ghost that can't be built says why in plain words, not a code.

## 0.22.20

Changed: less work is done just after a world loads, so it starts a little smoother.

Fixed: a mod that doesn't load fully no longer stops Lattice from starting.

Fixed: dragging the end of a cable, pipe or chute run no longer freezes its preview.

## 0.22.19

Fixed: placing or loading a big plan stutters much less.

Fixed: saving a big plan no longer causes a hitch.

## 0.22.18

Fixed: a mod with a type that does not load no longer stops Lattice from starting.

## 0.22.17

Fixed:
- a game save that failed still recorded the plans against the old save file.
- after a load that failed, the next new world could open that save's plans.
- a new world whose plans couldn't move at its first save tries again at the next save.

## 0.22.16

Fixed: a loaded world saved under a new name kept its plans under the old name, so they were missing when the new save loaded.

## 0.22.15

Fixed:
- **Two identical run steps in one batch each get their own ghosts.** A batch with the same run twice (equal start,
  end and kit) gave the second step the first step's ghosts and report, so the preview and the placed ghosts counted
  the first run twice instead of laying the second against it. Each step is now expanded and reported on its own, in step order.
- **A run that leaves the end of a long straight turns it into a corner.** Starting or ending a run side-on at the
  open end cell of a multi-cell cable, pipe or chute straight (or a modded one) now lays a corner there, as for a
  single end piece since 0.14.1. Before, cable and pipe got a tee with an open stub there, and a chute run failed
  `no-piece`. A face that joins a neighbour is still kept, leaving mid-way along the straight is still a tee, and a
  long straight that no line ends in is left as it was.

## 0.22.14

Fixed:
- **Shorter collector pauses on big boards.** Placing a 5,000-ghost plan over a large base makes about a third less
  garbage (on a 36,000-structure base: 150 MB down to 94 MB for the first plan, 117 MB down to 78 MB for a plan over the
  standing base), so the game's collector stops the frame less often and for less time. The main thread makes 45% less
  for a new plan: a draw batch now starts with room for 16 ghosts and doubles, instead of 1,023 at once, and build
  safety no longer rebuilds each ghost's shape for each check or keeps empty cells. Validation's worker reuses its build
  order's room from run to run, and a plan with many pipe joins no longer copies its waiting list at every stage. Same
  verdicts, reasons and saved files.

## 0.22.13

Fixed:
- **Previews answer right after a big plan is placed.** A route or run preview asked just after a large plan lands no
  longer waits behind that plan's checking work: over 20,000 just-placed ghosts a short route's preview answers in 5
  frames, not 10 (as over 5,000; 3 on an empty board). A trial's questions to the game now go first, in their own share
  of a frame's checking budget (at most 0.5 ms a frame, plus any time the board's checking leaves), so a stream of
  previews, as when dragging a route, still leaves the plan's checking its time. The preview's own staged step goes
  first too. Same verdicts and reasons; the checking budget a frame is unchanged.
- `ApiVersion.ContractPatch` is 13 (no member added).

## 0.22.12

Added:
- **Alternating icons.** `IconPattern.Alternating(First, Second)` lays two tiled icons in a checkerboard, each tile in
  its own icon and paint, for example the spray can in its paint colour beside a white name tag. The tile at
  i = floor(u / size), j = floor(v / size) on the face's plane draws `First` where i + j is even and `Second` where it
  is odd; `docs/styles.md` gives u and v exactly. The tiles take `First`'s size. A half not registered draws nothing in
  its tiles and is logged once. Still one texture sample a pixel, under the same `LATTICE_ICON_PATTERN` keyword, with
  `_LatticePatternIcon2`, `_LatticePatternColor2` and `_LatticePatternAlternate`. A single tiled icon draws exactly as
  before.
- **`StyleMatch.Painted` and `StyleMatch.Named`.** A ghost whose finish sets a paint colour, and one whose finish sets a
  name. A labeller setting alone is neither. `Finishes` still matches any finish.

## 0.22.11

Added:
- **Board-wide buildable next.** `IPlans.BuildableNext(Selector which)` answers the ghosts buildable next across
  every active plan the local side may see, or only those `which` selects (`Selector.Everything` for all): each
  plan's `PlanFacts.BuildableNext`, plans in plan-id order and each plan's ghosts in its own build order. It is read
  from the plan facts Lattice already keeps, with no validation work of its own. It is `Pending` while any plan it
  needs has pending facts, and `AnswersReady` is raised as for `Facts`. A selector the board refuses is refused with
  its reason; an empty board gives an empty `Ready`. A repeat read on an unchanged board allocates nothing.
  `StubPlans` gains the member.

## 0.22.10

Added:
- **Icon patterns.** `Style.PatternIcon` takes the new `IconPattern`: `None`, or `Tiled(icon, paint)` with `Size` (one
  tile's world size, 0.5 m by default). It tiles an icon registered with `IGhostDrawing.Register(IconKey, Texture2D)`
  over the fill in world space, coloured by its paint. With `Paint.FinishColour`, each ghost shows the colour it will
  be painted. It replaces `Pattern` on that fill. An icon not registered draws no pattern and is logged once.
  `docs/styles.md` says what the registered texture needs.
- One texture sample per fill pixel, only for looks with an icon pattern: they draw from a copy of the fill material
  with the keyword `LATTICE_ICON_PATTERN`, reading `_LatticePatternIcon` and `_LatticePatternIconSize`. Every other
  look draws exactly as before. A fill override shows icon patterns only if its shader declares the keyword.
- `StyleProperty.PatternIcon` names the property in a `StyleStory`.

## 0.22.9

Added:
- **Plan colour paint.** `Paint.PlanColour(fallback)` paints with the ghost's plan's `Plan.Colour`, or the palette's
  colour for `fallback` when the plan has none, for a draft and for a structure. A recolour or a move between plans
  restyles that plan's ghosts in the next drawing burst without writing them. An unchanged board allocates nothing.
- **Moving lines.** `EdgeLook.Line` gains `Dash` (dash or dot length in metres), `Speed` (metres per second, the new
  `Speed` value; 0 is still) and `Under` (the new `UnderLine(width, paint)`, a wider unbroken line beneath). A line
  built as before draws exactly as before. The phase comes from Unity's shared shader time: no CPU work per frame.
  Motion `Reduced` and `Off` draw lines still. `docs/styles.md` gives the dash rule for other renderers.
- **The `ants` material.** `MaterialKeys.Ants`: moving dashes along a mod's own quad line mesh, cut by the same rule
  as ghost edges, with the length along the line in `TEXCOORD1.x`. `docs/styles.md` gives the vertex layout.
- `_LatticeEdge` z and w carry dash length and speed. `_LatticeEdgeUnder` and `_LatticeEdgeUnderColor` carry the
  under-line. Only a look with an under-line draws the extra pass.

## 0.22.8

Added:
- **Build modes from any seat.** `Command.SetBuildMode(builder, mode)` asks a builder for `BuildMode.On`, `Off` or
  `Batch`, from the host or a client. The builder takes requests with `IExecutorHandle.AcceptModes(access, answer)`:
  Lattice calls `answer` on the host with the verified submitting actor and the mode, and the builder decides. Its
  `Ok` answers the new `Outcome.Accepted` (no change set, no revision, nothing written); its `Error(reason)`
  answers `Outcome.Refused` with that reason as given. A builder not registered is refused `not-found`, one with no
  handler `not-supported` (the new `ReasonCodes.NotSupported`).
- **What a builder says about its mode**, on every seat: `Builder.ControlledBy` (who it says may set its mode, set by
  `AcceptModes`), `Builder.Mode` and `Builder.BatchSkipped` (set by `IExecutorHandle.SayMode`, at most 256 skipped
  ghosts), and `Builder.BatchLeft`. Synced with the builder's word, never saved. A `Builder` made as before reads
  and compares as before.
- **Batch sets, kept and saved by Lattice.** `IExecutorHandle.SetBatch(ghosts)` and `Batch`: the ghosts a batch
  builds, chosen by the builder, at most 16384. Lattice leaves out ghosts not on the board, drops each ghost in the
  change set that takes it off the board, follows a replaced ghost with the ghosts that replace it, saves the sets
  with the world, and gives a set back to the builder registering with the same id after a load. Only its size syncs
  (`BatchLeft`). A save with no sets loads as before; an older Lattice reading a newer save passes the sets over.
- `ApiVersion.ContractPatch` is 8.

Fixed:
- **A split long straight ghost leaves as `Replaced`**, by its first single, not `Removed`: its singles are placed
  over it in the same change set, as `Command.PlanSplit` says. One revert still brings the long ghost back.

## 0.22.7

Fixed:
- **A piece built in a turn that looks the same completes its ghost.** A ghost was done only when its piece stood in
  the ghost's exact turn, and several turns of a run piece join the same ends: a T junction turned end for end, a
  cross or a straight spun about its own line. A player who built one of those turned another way left the ghost stale
  as `different` for good. A built piece now matches when the turn gives the same cells and the same ends: cell,
  facing, network and role. A chute junction turned so its input and output swap is still `different`. Load and live
  matching both. Pieces with no direction still match in any turn.

## 0.22.6

Fixed:
- **Chute runs follow their flow.** Items flow along a run from its `From` to its `To`. A chute junction, and any
  modded run piece with input and output ends, is now laid so that no input faces where items leave and no output
  where they come in. Before, the junction's output faced wherever its lowest turn put it, and items could go the
  wrong way. A route's branch joins as an input and the junction's output carries on toward the main run's `To`. A run
  ending on a chute line mid way keeps the line's flow through the junction when a piece on the line gives one (a
  junction, a valve, an import or export bin). A run starting from a chute line mid way now fails `flow-blocked`: no
  junction turn gives items to it. Plain chutes, cables and pipes are laid as before.

Added:
- `ReasonCodes.FlowBlocked` (`flow-blocked`): the kit has pieces for a cell's ways, but none passes items the way the
  run flows. Facts `kit`, `cell`, `shape`.
- `RunReport.FlowChosen` and `FlowChoice`: the cells where a run met a chute line whose flow could not be read, and the
  way Lattice chose for the line's items there.

## 0.22.5

Fixed:
- **A chute run can branch.** The game's chute junction gives its ends roles for the way items flow through it (two
  inputs into one output), and Lattice read any piece with roled ends as a device. So a chute run leaving a line mid
  way, or a chute route with a branch, failed `no-piece` where the junction fits. A piece of a network's own family
  (cable, pipe, chute) is now a run piece whatever roles its ends carry: runs and routes lay the junction for a chute
  tee, in a turn the game's builder allows, with its output wherever that turn puts it along the line. The run
  selectors walk through it, `KeepOffLines` counts it as a line and `KeepPortsFree` does not count its ends as device
  ports. The chute kit has no cross, so a chute cross still fails `no-piece`.

## 0.22.4

Added:
- **The contract's patch.** `ApiVersion.ContractPatch` is the patch a mod compiled against (a constant) and
  `ApiVersion.CurrentPatch` the running one; both are Lattice's patch number. A patch only adds members or makes
  behaviour follow the game's own rule, and each member it adds says "Added in 0.M.P": compare `CurrentPatch` before
  calling one. Before 1.0 a minor may change or remove members, named under Changed. Contract 0.22 is unchanged.

## 0.22.3

Fixed:
- **A face piece faces off its face.** The game puts a face piece on the grid line of its forward's axis, so a wall on
  a ceiling faces up or down. A face piece on a face but turned to face along it (a wall on a ceiling facing north)
  passed the snap, and the game could never build it; it now shows `off-snap`, with `axis` its forward's. Rotations
  and mirrors of face pieces keep forward and face together, as before.

## 0.22.2

Fixed:
- **Face pieces snap to faces.** A piece the game places on a face (walls, windows, floors, doors, airlocks) stands on
  a grid line on the axis square to its face and on cell centres on the other two, as the game's face cursor puts it
  and as a built one is read back. Lattice gave such pieces the large grid's centres, so a wall planned against a
  ceiling or any face failed `off-snap`; it now passes. **A face piece planned at a cell centre now shows `off-snap`**
  (`axis` names the axis square to its face): the game never places one there. Face-mounted pieces keep their grid's
  centres, as the game places them.

Added:
- `PieceSnap.OnFaces` marks a face piece's snap, and `AxisSnap.OnLine` says whether a coordinate is on a grid line.
  Contract 0.22 is unchanged.

## 0.22.1

Added:
- **Each piece's placement.** `PieceEntry.Placing` says how the game's builder places a piece, read from its prefab's
  `PlacementType`: `PiecePlacing.Grid` in a cell, `Face` on a cell face (walls, windows, floors), `FaceMount` mounted
  on a face of a structure (lights, power controls). A later minor may add cases. Contract 0.22 is unchanged: a mod
  built against 0.22 runs as before.
- The catalogue data file writes `turning=` for every piece placed off the grid, so a face piece that turns freely
  keeps its placement in the file; a file without it gives a large face piece its placement from `place=`.

## 0.22.0

Added:
- **Builders describe themselves.** A builder registers with who it builds for and what it builds
  (`ExecutorInfo.Owner`, `.Builds`), and through its handle says where it works (`Locate`, a `BuilderArea.Sphere` with a
  build reach and a source range), how it is doing (`Say`), what it can supply (`Offer`: what it reaches, and what it has
  set aside toward each plan), and its answer to each plan assigned to it (`Answer`). Lattice keeps the word, syncs it
  to every seat, drops it with the handle, and never checks it; an equal report changes nothing.
- **Every seat reads the builders.** `IExecutors.All` and `Find` give each builder with its state, worked out from its
  claims first (a working claim beats a stuck word); `AssignedTo(plan)` and `PlansOf(builder)` the assignments and
  answers (`Asked`, `Accepted`, `Refused`, `Absent`); `ProgressOf(plan, builder)` and `ProgressOf(plan)` what was built
  under each builder's claims and what it works on or waits on now; `UnclaimedIn(plan)` what no claim holds;
  `SupplyToward(plan)` what the plan's builders have set aside for it, summed. `Events.BuilderChanged` says when to read
  again. Reads are cached and a steady frame allocates nothing, with 64 builders registered.
- **Plans have builders and a colour.** `Plan.BuildBy` is the set of builders asked to build a plan (at most 64), changed
  with `PlanEdit.Assign` and `Unassign`; `Plan.Colour` is the plan's colour for any reader, set with `PlanDraft.Colour`
  and `PlanEdit.Recolour`. Both are saved and synced with the plan; a plan from an older save has none.
- **A completion names its builder.** `Completion.By` is the executor that held the ghost's claim when it completed,
  even when a player finished the piece; it is saved, so built counts survive a load, and a catch-up or a reopen gives
  every seat the same built counts.
- Contract 0.22.

Changed:
- **`PlanEdit` gains cases** (`Recolour`, `Assign`, `Unassign`), and says a later minor may add more: a consumer that
  switches on it exhaustively sees new cases.
- **`StatusChanged` is raised for every claim**, taken, released, lapsed or dropped, as well as for a changed report
  (never a renewal), on the host and on clients. It was raised only for a report, or a drop of a claim that had one, so
  a handler that counted reports by it sees more calls.

## 0.21.1

Fixed:
- **A joined player sees the host's progress after a catch-up or a reopen.** A catch-up or a reopen gives a plan its
  done count outright, and only the host took it, so a player already in the game counted from the old value until
  they joined again. The change set now carries the count, and every seat counts the same from that set on. A reopen
  inside a batch kept no done count even on the host; it now keeps it.

## 0.21.0

Added:
- **Each piece's allowed turns.** `PieceEntry.AllowedTurns` is the set of turns the game's builder can give a piece
  (`TurnSet`), read from its prefab's `RotationAxis` and `AllowedRotations`: all 24 for a piece the builder turns
  freely, fewer for one it turns about some axes only. The new reason code `ReasonCodes.TurnNotAllowed`
  (`turn-not-allowed`, facts `piece`, `cell`, `turn`) names a turn outside it.
- Contract 0.21: a mod written for 0.20 sees the same answers, except for the changes below.

Changed:
- **Turns the game will not build fail.** A ghost accepted before can now fail: a build or swap ghost in a turn its
  piece's builder cannot give fails `turn-not-allowed`. A piece with no direction (a frame) still passes in any turn.
- A transform that would land a piece in such a turn takes the allowed turn that gives the same cells and ends, or is
  refused `turn-not-allowed`; it was applied before.
- Runs and routes lay each piece in an allowed turn where one fits, and report `turn-not-allowed` at the first cell
  where none does; they laid the lowest turn before.

## 0.20.0

Changed:
- **`Step.Merge` names the kit stack it holds.** `Step.Merge(Into, Becomes, Held, OffhandTool, Extra)`: `Held` is the
  kit item and count the active hand holds for the act, as many as placing the new piece uses, even when the merge
  uses up none of it. `Extra` stays what the act uses up from that stack. Code that builds or deconstructs a
  `Step.Merge` by position takes the new member.
- **Paint, name and setting steps name what the act holds.** `Step.Paint(On, Colour, Can, ActsPerCan)`: the colour's
  spray can in the active hand, used up a share per act, a full can painting `ActsPerCan` times as the game spends
  it. `Step.Rename(On, To, Labeller)` and `Step.SetValue(On, To, Labeller)`: the labeller in the active hand, switched
  on and charged, nothing used up. A paint step for a colour with no can, or a name or setting step with no labeller
  in the catalogue, refuses the ghost's steps with `no-tool` (`way` `paint` or `label`).
- Contract 0.20: `Step.Merge`, `Step.Paint`, `Step.Rename` and `Step.SetValue` take the members above, so a mod that
  builds or deconstructs them by position is rebuilt against 0.20; every other answer is as in 0.19.

Added:
- `Bill.Held`: per item, the most one merge holds in hand and gets back. Have `Needed` plus `Held` of each item.
- Bills count spray cans in `Needed` (whole cans for the paint acts) and the labeller in `Tools`.
- The catalogue reads the game's spray cans (each one's colour, and how many acts a full can gives) and labellers,
  modded ones included.

Fixed:
- **The game's catalogue is read before the world starts, and only on the main thread.** A piece's facts were read
  from its prefab the first time anything asked, and Lattice's validation worker asks too, so in a big base two
  threads could fill the catalogue at once, or the worker could call the game. The structure prefabs are now read a
  slice a frame from the time the game has loaded them (2 ms a frame, before the first world; the game reads them all
  in about 127 ms), kept for every world of the session, and each world's catalogue is completed and frozen at start,
  before the worker can ask it: from then on no thread writes it or calls the game. The answers are the same.
- **A builder holds the kit for a merge.** A merge that costs nothing more (a 3-way cable becoming a 4-way) named no
  kit at all, so a builder that gathers what the steps name had none in hand and the act failed every time. Every
  merge now names its kit stack, for every merging cable and pipe kit, and the bill counts it as held.
- **A builder has the spray can and the labeller a finish needs.** Paint, name and setting steps named no item, so a
  builder gathering what the steps and bill name had no can or labeller. They now name them, and the bill counts them.

## 0.19.1

Fixed:
- **A joining player sees the host's progress.** A client's board came without each plan's done count, so a player
  who joined after work was built saw fewer done ghosts in `PlanFacts.Progress`, and a plan built to the end not as
  complete. The join now carries each plan's done count, the default plan included, so every seat gives the same
  facts and states from the first frame; ghosts done after the join count once, as before.
- **A small preview no longer waits behind a big plan.** Every planned build ghost asked two of Lattice's own
  validation rules on the main thread (the snap rule, and the swap face rule, which only ever answers swaps), a few
  dozen a frame, and a preview was not answered until all of them were: after a 5,000-ghost plan a run's preview
  waited hundreds of frames. The snap rule now runs as each ghost is judged on Lattice's worker, and the face rule is
  asked about swaps only, with the same verdicts and reasons. A preview's validation is judged on its own ghosts and
  the ghosts whose changes they read, its questions answered ahead of the board's, so it no longer waits for an
  unrelated plan's checks (a mod's main-thread rule over every ghost, the game's placement check). A run's preview
  over 5,000 unrelated planned ghosts answers in as many frames as over an empty board, settled or right after the
  plan is placed.
- **A route goes around planned devices.** The route search read a planned piece only in its own cell, so it walked
  through the other cells of a planned device (a stacker's upper cell, where its chute ports are) and the laid run
  was then refused there. A planned piece now counts in every cell it will fill, as a built one does, for the route
  search and for a drawn run's cell rules alike: a route between two planned stackers goes around both, as it does
  between built ones, and a cable, pipe or chute route goes around a planned device in its way.

## 0.19.0

Added:
- **A cell's world point.** `Cell.ToWorld()` gives the point in metres a piece placed at the cell stands at, the
  inverse of `Cell.FromWorld` for a snapped point.
- **A turn's rotation.** `Turn.ToRotation()` in `Lattice.Api.Unity` gives the Unity rotation the game gives a piece
  placed with the turn.
- **Builder reason codes.** `needs-items`, `out-of-reach`, `no-power` and `blocked`, with `Reason.NeedsItems`,
  `Reason.OutOfReach`, `Reason.NoPower`, `Reason.Blocked` and `Reason.BlockedByPlayer` to make them, so every builder
  says why it waits in the same words.
- **Item names.** `IPieceCatalogue.ItemName(item)` gives any item's display name in the player's language: kits, tools,
  ingots and everything a bill names.
- Contract 0.19, which only adds: a mod written for 0.18 sees the same answers.

## 0.18.0

Added:
- **Each piece's snap.** `PieceEntry.Snap` holds how the game snaps a piece on each world axis, read from its prefab:
  the grid's own for most pieces, and for the gas and liquid rocket engines and the umbilicals x and z on frame
  centres only.
  `PieceSnap.Holds(cell)` tells a planner whether the game will build the piece there.
- **Off-snap ghosts fail.** A ghost placed off its piece's snap fails `off-snap` and is never built there; it stays
  where it was placed. A run, route or transform that would put a piece off its snap says so with the same code.
- **The cells a piece fills.** `IPieceCatalogue.CellsAt(placement)` gives the cells a piece fills at a cell and turn,
  so a planner sees how far a piece such as the small insulated in-line tank hangs below its cell.
- The catalogue reads each prefab's own grid offset, where it assumed the small grid's for every small piece.
- Contract 0.18, which only adds: a mod written for 0.17 sees the same answers, except that a ghost off its piece's
  snap now fails `off-snap`, and a run, route or transform that would put a piece off its snap says so.

## 0.17.1

Fixed:
- **A drawn run through a built device fails there.** A run judged built pieces only through the game's placement
  check, so where that check accepts everything (a `Lattice.Testing` world), a cable run straight through a built
  battery fit. A run now judges the built pieces in its cells by the small-cell clash rule, as it judges ghosts. The
  first cell that clashes is the run's `FirstFailure`, `cannot-share` or `ends-collide`, naming the built piece in
  `with` and its id in `structure`. Routes already went round them; a run ending on a device's port still joins it.
- `Lattice.Testing`: `TestPiece.WithCollision` and the consumer guide give the game's collision bits. A test device
  with only the devices bit (4) lets a cable through its cell; the game's small devices are 23.

## 0.17.0

Added:
- **Reasons print their facts.** `Reason.ToString()` gives one line, for example
  `invalid-value from lattice.sync: problem=not-the-host-board revision=12`, with the facts sorted by key and escaped
  as the written forms escape them, and the game's message last. Before, a logged reason showed only how many facts it
  had.
- `ReasonCodes.OutcomeLost` (`outcome-lost`): a client's command whose outcome the host no longer has after a resync
  (fact `command`).

Fixed:
- **A client resyncs after a change set it cannot take.** One refused change set left a client's board behind the
  host's for the rest of the session: it refused every later set, so pieces built on the host kept their ghosts on
  the client. Now the client logs the drop once, with its facts, and asks the host for the whole board again.
  Commands still waiting get their answers after the new board, an applied one with its full change set, so every
  ticket gets exactly one `Answered`.
- **One event handler that throws no longer skips the others.** A throwing `Changed` handler skipped every handler
  after it for that change set, sync's included, so the change never reached the clients. Each handler now runs on
  its own; one that throws is logged with its exception and skipped.
- A change set that removes a ghost and adds it again under the same id now reaches a client with both changes.
- A host-only module on a client is off with the reason `host-only` and logs `host-only; off on a client`, instead
  of reading as a missing module. A drawing module on a dedicated server logs `drawing-only; off in batch mode`.
- Contract 0.17, which only adds: a mod written for 0.16 sees the same answers, except that a host-only module's
  commands on a client are refused `host-only` instead of `module-missing`.

## 0.16.0

- **A batch's preview carries its run reports.** A planner that sends a run with another step in one `Command.Batch`
  (a run and a paint step, say) got no `Preview.Run`, so it had no counts, no mark for the first failing or
  rule-breaking cell, and no cells. Now `Preview.Run` is the report of the batch's first run or route step, and the
  new `Preview.Runs` holds one report per run or route step in step order, nested batches flattened. Each is the
  report that step gives as the batch lays it, against the earlier steps' ghosts, with its costs for its own pieces.
- Contract 0.16, which only adds: a mod written for 0.15 sees the same answers for everything but a batch, whose
  `Run` was none before.

## 0.15.0

- **A planned network from one of its pieces.** `Selector.Joined(cell)` picks the build and swap ghosts of cable, pipe
  and chute pieces joined end to end to the planned run piece at the cell, through junctions, by that piece's network
  kinds. It stops at devices and at built pieces, and reads ghosts only. A planner can widen a planned run to its whole
  network before any of it is built, where `Selector.Network` needs a built piece and `Selector.RunThrough` stops at
  junctions. Written form `s.joined`; Lattice 0.14 refuses a command holding it as an unknown kind.
- Contract 0.15, which only adds: a mod written for 0.14 sees the same answers.

## 0.14.1

- **A run that leaves a line's end turns it.** Starting or ending a run on the last piece of a cable, pipe or chute
  line and leaving it side-on now makes that piece a corner. Before, the line's open end was kept, so cable and pipe
  got a tee with an open stub, and a chute run failed `no-piece` there because chutes have no tee. A face that joins
  a neighbour is never dropped: leaving mid-line is still a tee.
- No API change.

## 0.14.0

- **Routes can keep off lines.** With `RouteToggles.KeepOffLines`, a route joins existing cables, pipes and chutes
  only at its ends: it never runs along or across a line between them, so its start no longer slides along a line
  beside it. A route that cannot keep off answers `no-route` with the new cause `along-line` in `stopped`.
- **Drawn runs can be judged.** `RunRequest.Rules` judges a drawn run's cells by a route's rules (doors and windows
  clear, ports free, no unsafe joins, keep off lines), its two ends exempt. The run is still laid as drawn; the first
  cell that breaks a rule is the new `RunReport.FirstBreak`, reason `rule-broken` with facts `cell` and `rule`, beside
  `FirstFailure`, which keeps meaning that the run cannot be laid there.
- Contract 0.14, which only adds: a mod written for 0.13 sees the same answers.

## 0.13.1

- **Lattice enabled twice runs once.** With two copies in the mod list (the Workshop item and a local copy), both
  started Lattice: two plugins, and the second one's log wrongly said sync was off. Now the first copy to start runs
  Lattice, and any later copy does nothing and logs one line naming both copies, their versions and which one runs.
  Keep one copy of Lattice enabled.

## 0.13.0

- **Planned pieces swap in place.** `GhostEdit.Swap`, sent with `Command.Change`, changes the piece of planned
  ghosts as `PlanSwap` changes built ones: a planned cable run dragged with heavy cable becomes heavy cable, each ghost
  keeping its id, plan, label, tint, groups, attachments and maker. What it waits for, its bill, steps and looks follow
  the new piece. Ghosts that cannot swap are left as they are; the edit is refused only when none could.
- **One drag over built and planned pieces** is a `Batch` of a `PlanSwap` and a `Change` with `GhostEdit.Swap`: one
  change set, one undo.
- **Changed: `PlanSwap` keeps a structure's existing swap ghost.** A picked structure that already had a planned swap
  got a new swap ghost in its place, with a new id, in the command's plan, with its label, tint, groups and attachments
  lost. Now that ghost is changed in place and stays in its plan; send `MoveToPlan` to move it.
- Undoing a change that changed a ghost's piece puts its shape back too.
- `GhostEdit` says that a later minor may add cases; an edit Lattice does not know is refused `unknown-kind`, as before.
- Contract 0.13, which only adds: a mod written for 0.12 sees the same answers, but for the `PlanSwap` change above.

## 0.12.1

- **A route that finds no route says why it stopped.** The new fact `stopped` names, for each side of the nearest cell
  the route could not enter, what kept it out: what stands there, no frame, a door or window, a free port, another
  network, an earlier leg, or the edge of the search box. It is set for routes and for each leg of a pinned route.

## 0.12.0

- **Runs and routes can end on a built device's port.** Name the port with `PortEnd.OnStructure`, as a ghost's port
  is named. The run reports the piece that joins it, and it is refused before anything is laid when the device has
  moved or turned, the kit cannot join the port, or the device is gone. A device taken down while the route is being
  found refuses the route, so nothing is laid to nothing.
- **Pin a route through cells.** `RouteRequest.Via` lists cells the route passes through, in order. Each leg is found
  in turn, never crosses an earlier one, and the whole route is laid as one run. A leg with no route says which leg.
- **One highlight over ghosts and built structures.** `HighlightTargets.PickedAndBuilt` lights the ghosts a selector
  picks and the built structures a structure selector picks with one call, one handle and one timer: a whole network
  is `new PickedAndBuilt(new Selector.Network(n), new StructureSelector.Network(n))`. A refusal of either selector
  refuses the highlight.
- A highlight target case this Lattice does not know is refused `unknown-kind`; it lit nothing before.
- Contract 0.12, which only adds: a mod written for 0.11 sees the same answers.

## 0.11.0

- **See-through strength now reaches the full look.** Above 0.5, faces seen square-on show more strongly, and at 1
  the hidden part shows like the visible ghost; 0.5 and below are unchanged.
- **`SeeThroughLook.Through.Opacity`** sets the hidden part's own opacity, in place of the fill's, so x-ray can be
  stronger than the visible ghost and a look with no fill can show through.
- The see-through material's `_LatticeSeeThrough` carries a third value, the share of the strength a face seen
  square-on shows, for override shaders.

## 0.10.5

- **A device on a planned wall or frame waits for it.** A wall-mounted piece planned on the face of a frame or wall
  ghost now waits for that ghost instead of failing; on a built frame it passes. One placed on no face is refused by
  Lattice itself, with the game's own reason, without asking the game.
- Support checks around small pieces reach the large cells next to them, so support from a neighbouring large cell
  is seen.
- The in-game test harness gains its render, look and timing modes, with scenes for ports, flow and waits.

## 0.10.4

- **Ports, open ends, flow arrows and waits links are drawn.** The style properties `Ports`, `OpenEnds`, `FlowArrows`
  and `WaitsLinks` were resolved but not drawn; now they are. Ports show as a bar from the cell out to its face, open
  ends (ports nothing joins) as a block, flow as arrows into a device's inputs and out of its outputs and along its
  runs, and waits as a link to each ghost a ghost waits for. They draw in the look's own colours and allocate nothing
  in a steady frame.
- **Hiding ghosts beyond the clip works in game.** A look set to hide what lies past the clip plane now does so; two
  values reached the shaders the wrong way and were ignored.
- **Templates of active plans on clients** are documented and tested: a client builds them from its own board, the
  same as the host's.

## 0.10.3

- **Box selections are fast on large bases.** Selecting built structures or ghosts in a box looks only at the part of
  the base the box covers. On a 36,000-structure base a 10 m box answers in 0.1-0.3 ms instead of 5 ms, and a 20 m
  box in 0.6 ms instead of 34 ms. The answers are the same as before.

## 0.10.2

- **Test fakes that keep compiling.** `Lattice.Testing.Stubs` has a base stub for every contract interface, every
  member virtual. A mod's fake that inherits one keeps compiling when a later minor adds a member. A minor adds to
  Lattice's interfaces for callers; it promises nothing to code that implements them, so fake them through the stubs.
- **The finished-plans list follows the access policy.** With a policy installed, `Plans.Finished` lists only the
  plans the viewer may see.

## 0.10.1

- **Clients see who works on which ghost.** Executors still run on the host; a client now reads their claims and
  status through the same `IExecutors`, raises the same `StatusChanged` and `Blocked` events, and shows status
  looks, a message after the host. A claim's lease is shown on the client's own game clock; the host alone decides
  when it lapses. A client that joins gets every live claim with the board. Host and clients must run the same
  Lattice version, as before: the game refuses a join between two versions.

## 0.10.0

- **Templates can be saved and shared.** A template has a public written form: write one to text and read it back on
  any seat or world. A damaged or unknown form is refused, saying which line and why.
- **Place a template into a plan you already have.** The placement is one change in that plan and undoes like any
  other.
- **Access policies see the plan.** A request to change a plan's ghosts, reopening a finished plan included, carries
  the plan's record, so a mod's policy can apply that plan's own access setting.
- **Finished plans are the host's.** The docs now say so: a client lists none, and its requests to repair, take down
  or reopen one are applied by the host.
- Contract 0.10, which only adds: a mod written for 0.9 sees the same answers.

## 0.9.0

- **Route choices.** A route can go up or down first, or across first, and can keep to frames and walls instead of
  open air. A route can carry branches that join it with tees. Runs and routes can lay single pieces only, or match
  the grade of what they join.
- **Split a long straight on purpose.** A new command replans a long straight as single pieces, for when one piece
  must be swapped or removed on its own.
- **A face piece's plane.** The catalogue answers which way a placed wall, window or floor faces, so a planner can lay
  a line or a rectangle of them in that plane.
- Contract 0.9, which only adds: a mod written for 0.8 sees the same answers.

## 0.8.1

- **A refused move, turn or mirror names exactly the ghosts in the way.** A mirror whose selection holds pieces with
  no mirror image is still refused as a whole, and now each problem comes as its own refusal listing exactly its
  ghosts, so a mod can resubmit without them in one round trip.

## 0.8.0

- **Every placed piece's ports.** The catalogue answers the ports of any piece at a cell and turn: a ghost, a draft, a
  preview's ghost or a built structure. Each port has the game's own index, its networks, its role, the cell it
  leaves from and the cell a joining piece takes. A tool that plans pipe or cable runs between ghosts no longer needs
  a real build to find them. Contract 0.8, which only adds.
- **Runs and routes can end at a ghost's port.** The run's last piece joins that port, and the run's report says
  which port ends joined. A port that does not match the run's network is refused with its own reason.
- **A batch's steps see the earlier steps of the same batch.** A trunk and its branches in one batch now meet in tees,
  as one change that undoes together; before, a branch replaced the trunk's pieces where they met. Batches whose
  steps do not touch are unchanged.
- The window family's description now says what decides it: a see-through face that seals air once built.

## 0.7.1

- **Validation stops asking the game about ghosts that are already gone.** A ghost built, removed or finished while
  its placement check waited is passed over, and asked again if it comes back. On a large base a plan's completion
  settles in 6 frames instead of 17, with no frame over 3 ms.

## 0.7.0

- **Windows are their own family, under walls.** A see-through face that seals air once built (the game's windows,
  the shuttered window included) is in the new `window` family, which sits under `wall`: a style rule for walls
  still covers windows, and a rule for windows alone is now possible. Floor gratings stay walls. Contract 0.7, which
  only adds: a mod written for 0.6 sees the same answers.
- **Match a face by how it lies.** A style rule can match face pieces laid flat (floors and ceilings) or upright,
  whatever their family.
- **The catalogue answers a piece's family chain** (a window: window, then wall) and a family's parent.
- Public docs for mod authors: what Lattice does, how to build on it, and a guide per feature.

## 0.6.0

- **First release of Lattice, the ghost core library other mods build on.** It holds planned structures (ghosts) and
  answers everything about them: whether they can be built, in what order, the steps and materials each needs, and
  what a change would look like before it is made. It does nothing on its own: install it when a mod you use asks
  for it.
- **Plans are saved with the world.** They are kept in a `lattice` folder beside the game's saves, never inside a
  save, and each save loads the plans as they were when it was written.
- **Multiplayer.** The host and every player need Lattice at the same version. The host decides; players see the
  host's plans as they change.
- **Ghosts are drawn in game**, with a styling system other mods can extend with looks of their own.
