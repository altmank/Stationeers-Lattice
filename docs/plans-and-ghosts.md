# Plans and ghosts

How to make, read, edit and finish ghosts and plans. The words are in [concepts](concepts.md).

The samples here and in the other docs use a small helper that throws on a refusal. Your mod handles refusals its own
way.

```csharp
static T Must<T>(Result<T, Reason> result) where T : notnull =>
    result.Match(static value => value, static why => throw new InvalidOperationException(why.Code.Value));
```

## Make ghosts

A `GhostDraft` is a ghost before the board gives it an id, a revision, a placer, a time and a state.

```csharp
var mod = Must(ModId.Create("mymod"));
var planner = Must(Maker.Create(mod, "planner"));

GhostDraft BuildAt(PrefabKey piece, WorldPoint point, PieceGrid grid, Turn turn) => new(
    new Intent.Build(new Placement(piece, Cell.FromWorld(point, grid), turn), Option<Finish>.None),
    Option<PlanId>.None,                 // none: the default plan
    planner,
    new Visibility.Everyone(),
    Option<Label>.None,
    Option<Tint>.None,
    ValueSet<GroupName>.Empty,
    ValueMap<AttachmentKey, Attachment>.Empty);
```

Place them in the default plan or a named one with `Command.Place`, or make a plan and its ghosts in one change with
`Command.CreatePlan`:

```csharp
var create = new Command.CreatePlan(new PlanDraft(
    Must(PlanName.Create("North store")), planner, new Visibility.Everyone(), ValueMap<AttachmentKey, Attachment>.Empty))
{
    Ghosts = ValueList.From(drafts),
};

switch (lattice.Commands.Submit(CommandId.New(), create, player))
{
    case Submission.Answered { Outcome: Outcome.Applied applied }:
        var plan = applied.Changes.PlansOpened[0].Id;
        break;
    case Submission.Answered { Outcome: Outcome.Refused refused }:
        Report(refused.Why);             // each Refusal names its reason and the ghosts it concerns
        break;
    case Submission.Sent sent:
        Await(sent.Ticket);              // on a client: the outcome arrives as Events.Answered
        break;
}
```

- A ghost placed in a spot that already holds one replaces it (`RemovalCause.Replaced`).
- The submitting actor owns the new plan. `PlacedBy` on each ghost is that actor.
- A `Finish` asks for a colour, a name or a labeller setting: `Finish.Create(colour, name, setting)` refuses one that
  asks for nothing.
- `Intent.Remove`, `Intent.Swap` and `Intent.FinishOnly` point at a built structure by `StructureRef`: its reference
  id, piece and cell, so it is still found when the game gives it a new id.

## Read the board

| Read | Gives | Cost |
|---|---|---|
| `Board.Find(id)` | One ghost, or none | Constant |
| `Board.At(cell)` | The ghosts in a cell | Constant |
| `Board.On(structure)` | The ghosts that point at a built structure (remove, swap, finish, or started on it) | Constant |
| `Board.Select(selector)` | The ghosts a selector picks | Linear in the result |
| `Board.Groups` | Every group with how many ghosts the viewer may see in it (contract 0.5) | Cached per revision |
| `Board.As(actor)` | The same board as another actor may see it | Constant |
| `Plans.All`, `Plans.Find(id)` | The active plans the local side may see | Cached per revision |

`lattice.Board` is the local viewer's board: the local player, or Lattice's own actor on a dedicated server. An agent
reads through `Board.As(agent)` so the access policy filters for it. Reads on an unchanged board allocate nothing.

`lattice.World` reads the built world the same way: `Structure(id)`, `At(cell)`, `Select(structureSelector)`,
`NetworkOf(id)`, `RoomAt(cell)`.

### Runs and planned networks

Three selectors follow cable, pipe and chute pieces end to end. A run piece is a small piece with ends and no device
port. A piece of a network's own family (cable, pipe, chute) has no device ports, whatever roles its ends carry: the
game's chute junction names two inputs and an output for the way items flow through it, and is a run piece.

| Selector | Picks |
|---|---|
| `Selector.RunThrough(cell)` | The planned run through the cell, between junctions: a junction stops it and is picked only when the walk starts on it. |
| `Selector.Joined(cell)` (contract 0.15) | The planned network joined to the run ghost at the cell: build and swap ghosts of run pieces joined end to end to it and through each other, by the network kinds of its ends, through junctions. |
| `Selector.Network(network)` | Ghosts on a built network: those pointing at its pieces, and build and swap ghosts joined to them. |

`Joined` widens a planned run to its whole network, which has no `NetworkRef` until a piece of it is built. It picks
the piece at the cell. It keeps to that piece's kinds, so a planned pipe crossing a planned cable in the same cells is
not picked, while a piece of another kit whose end shares a kind with the end it meets is. It stops at a device piece (not picked, nor anything past
it) and at a built piece: it reads the board's ghosts through its cell index, never the world. Removal and finish
ghosts have no shape and are never picked; a cell with only those, or with no ghost, picks nothing, as `RunThrough`
does. A cable and a pipe in the same cell both start a walk, each by its own kinds. To select built pieces, use the
`StructureSelector` cases. Cost: linear in the pieces picked.

```csharp
// The player clicked a planned cable: upgrade the whole planned network to heavy cable.
var widen = new Command.Change(new Selector.Joined(clicked), new GhostEdit.Swap(new SwapTo.SameShapeFrom(heavyCable)),
    Option.Some(lattice.Board.Revision));
```

## Edit ghosts

| Command | Does |
|---|---|
| `Change(which, edit, unchangedSince)` | One `GhostEdit` on every ghost a selector picks: `SetLabel`, `SetTint`, `JoinGroup`, `LeaveGroup`, `SetFinish`, `SetVisibility`, `Attach`, `Detach`, and from contract 0.13 `Swap` ([below](#swapping-planned-pieces)). |
| `Move(to, unchangedSince)` | Moves build ghosts to new placements, keeping their ids, all at once. |
| `MoveToPlan(which, plan)` | Moves ghosts into another plan. |
| `Remove(which)` | Removes ghosts from the board. |
| `Revert(changeSet)` | Undoes one of the actor's own change sets; refused if another actor changed those ghosts since. It undoes plan changes, never built work. |
| `Batch(steps)` | Several commands, applied all or none as one change set, each on the board as the earlier ones leave it. A run, route or template in a batch is laid against the earlier steps' ghosts too (from contract 0.8): a trunk and its branches in one batch join with tees. |

```csharp
var phase = Must(GroupName.Create("Phase 1"));
var label = new Command.Change(
    new Selector.Group(phase),
    new GhostEdit.SetLabel(Option.Some(Must(Label.Create("phase 1")))),
    Option.Some(lattice.Board.Revision));   // refused changed-since if any of them changed after this read
```

Keep the `ChangeSet.Id` of each applied change on an undo stack. `Command.Revert` with it is your undo.

### Swapping planned pieces

`GhostEdit.Swap(to)` (contract 0.13) changes the piece of build and swap ghosts in place, as `PlanSwap` changes a
built structure's: `SwapTo.Exactly(piece)` if it fits, or `SwapTo.SameShapeFrom(kit)` for the kit's piece of the same
shape. A planned cable run dragged with heavy cable becomes heavy cable.

- Each changed ghost keeps its id, plan, label, tint, groups, attachments, finish, maker and placer, and a swap ghost
  keeps the structure it swaps. What follows from the piece is worked out again: support and build order (so what it
  waits for), its bill and steps, network effects and looks. A setting the new piece cannot take is a validation
  finding, not a refusal.
- A ghost it cannot change is left as it is: a removal or finish ghost, a part-built ghost (`Started`), one already
  that piece in that turn, one with nothing of that shape, and a swap ghost that would become its own old structure. A
  drag over mixed ghosts swaps what can swap. The change set's changed ghosts are the ones that swapped; a preview shows
  them before you send.
- Unlike the other edits, it is refused only when ghosts were picked and none could swap: with the first ghost's reason
  (`no-piece`, `unknown-piece`, or the catalogue's reason for an unknown kit) and fact `picked`. A selector that picks
  nothing changes nothing: it is applied as an empty change set, as is a swap where every ghost already is that piece.
  `unchangedSince` guards every ghost picked, those left as they are too. A new piece that cannot share a small cell
  with a ghost there refuses the command, naming both. With swaps off it is refused `module-missing` (`module=swaps`);
  a kind of `SwapTo` this version does not know is refused `unknown-kind`.
- One change set; `Revert` puts every piece back. To cancel a planned swap, remove its ghost.

To swap built and planned pieces in one drag, send both as one batch: one change set, one undo.

```csharp
var to = new SwapTo.SameShapeFrom(heavyCable);
var drag = new Command.Batch(ValueList.From(new Command[]
{
    new Command.PlanSwap(new StructureSelector.Box(corner, opposite), to, Option<PlanId>.None, madeBy),
    new Command.Change(new Selector.Box(corner, opposite), new GhostEdit.Swap(to), Option.Some(seen)),
}));
```

`PlanSwap` leaves a built structure's existing swap ghost in place and changes it (from Lattice 0.13), so the
`Change` step finds it already that piece and leaves it. A run selector follows one kind: `StructureSelector.RunThrough`
follows built pieces and `Selector.RunThrough` planned ones, so over a run of both, pick each part with its own
selector, or use a box.

## Commands Lattice expands

These are worked out by a module into primitive commands. With the module off they are refused `module-missing`.

| Command | Module | Makes |
|---|---|---|
| `MarkRemoval(structures, into, madeBy)` | `selectors` | A remove ghost per structure. |
| `PlanFinish(structures, finish, into, madeBy)` | `selectors` | A finish ghost per structure. |
| `PlanSwap(structures, to, into, madeBy)` | `swaps` | "Swap all": a swap ghost per structure. `SwapTo.Exactly(piece)`, or `SwapTo.SameShapeFrom(kit)` for the piece of the same shape that kit places (every cable shape to its heavy cable shape). A structure that already has a swap ghost you may see keeps it, changed in place as `GhostEdit.Swap` changes it, in its own plan (from Lattice 0.13; send `MoveToPlan` to move it into `into`). |
| `PlanRun(RunRequest)` | `runs` | A drawn run of cable, pipe or chute from a kit, from one cell through bend cells to another. `FromPort` and `ToPort` name an end as a ghost's port (contract 0.8) or a built structure's (contract 0.12): the end piece joins that port. `Lay` chooses the pieces (contract 0.9, [below](#choosing-the-pieces)). |
| `PlanRoute(RouteRequest)` | `routes` | A run found between two ends, under `RouteToggles`: on frames only, fewest bends, doors and windows clear, ports free, no bridging; and from contract 0.9 which leg first and hugging frames and walls ([below](#route-choices)). `SearchBound` caps the search. `FromPort` and `ToPort` as for a run; with ports free, a named port's own cell stays open to the route. `Branches` and `Lay` from contract 0.9; `Via`, cells the route passes through, from contract 0.12 ([below](#pinned-points)). |
| `PlanSplit(which, into, madeBy)` | `runs` | Long straights planned as single pieces (contract 0.9, [below](#splitting-long-straights)). |
| `Transform`, `PlaceTemplate`, `PlaceTemplateIn` | `transforms`, `templates` | See [transforms and templates](transforms-and-templates.md). `PlaceTemplate` makes a new plan; `PlaceTemplateIn` (contract 0.10) places into a plan that is already there, and reverts like a place. |
| `Repair`, `TakeDown`, `Reopen` | `finished-plans` | See [finished plans](#finished-plans) below. |

Preview a run or route before you submit it: the preview carries a `RunReport` with its cells, the pieces placed, the
first cell that fails and its cost against single pieces. See [previews and analysis](previews-and-analysis.md).

A port end is a ghost's port (`PortEnd.OnGhost(ghost, index)`, contract 0.8) or a built structure's
(`PortEnd.OnStructure(structure, index)`, contract 0.12). It is checked when the command expands on the host and again
when the run is laid, against the board as the sender sees it and the world as it stands:

| Refused | When |
|---|---|
| `not-found` | The ghost is not on the board, or the sender may not see it (the answer is the same, so it tells nothing about hidden ghosts). The structure no longer stands: it is found by its reference id, else by its piece and cell. With `problem=port`, the piece has no port at that index. |
| `invalid-value`, `problem=no-new-piece` | The ghost removes or finishes a structure: it has no new piece, so no port of its own. Name the standing structure's port instead. |
| `changed-since` | `From` or `To` is not the port's `Joins` cell now: the ghost or structure moved, turned or changed piece since you read its ports. Facts `expected` and `now`. Read `PortsAt` again. |
| `port-mismatch` | The kit's run pieces share no network kind with the port: a pipe kit to a power port, gas to liquid. |
| `invalid-value`, `problem=same-port` | Both ends name one port. |

Every refusal names `port`, and `ghost` or `structure` (its reference id). A run that simply ends in a built port's
`Joins` cell joins it too; naming the port adds the refusals above, and the `RunReport.PortEnds` entry that says which
piece joins it, so a tool can tell "joined" from "ended beside it".

A structure taken down between the request and the laying refuses the command `not-found`; a run is never laid to
nothing. A built structure with a planned removal or swap is joined as it stands: to join what replaces it, name the
swap ghost's port.

The port end is a planning input, not a link: the run's ghosts are plain build ghosts. Move or turn a device with its
runs by transforming them together; moving the device alone leaves the run's end open, and removing it leaves the
run.

To list what one built structure can become in place, ask `lattice.Swaps.OptionsFor(structure)`. Each `SwapOption`
is a placement in the structure's cell, and for a face piece with a rating, the load across that face now.

### Route choices

Contract 0.9 adds two route toggles. Both are `init` members of `RouteToggles`, off by default, so a request built as
in 0.8 searches as it did.

| Toggle | Does |
|---|---|
| `First` | `FirstLeg.Vertical` takes the up or down leg first, `FirstLeg.Level` the across leg first, among routes of equal length and bends. It only breaks ties: it never makes a route longer or adds a bend, under `FewestBends` too. None keeps the search's own order. |
| `HugFramesAndWalls` | A cell no large cell with a frame or a face piece (wall, window, floor) holds costs one more cell, so the route follows structure. A soft preference: the route gets at most one cell longer for each open cell it avoids. `OnFrames` still refuses open cells. |

`RouteRequest.Branches` lists extra starts (`RouteBranch(from, port)`), at most 16. Each is routed, in order, to the
nearest cell of the run so far (the main route and the branches before it) and joins there with a T. A branch stops at
the first run cell it reaches, so no loop is made. The main route and every branch are laid as one change set.

| Refused | When |
|---|---|
| `no-route`, `search-limit` | A branch has no route: fact `branch` is its index, with the nearest cell, as for a main route. Nothing is laid. |
| `too-large`, fact `branches` | More than 16 branches. |
| As for `FromPort` | A branch's `Port` is checked as a route's `FromPort` is, with fact `branch`. |

With `KeepPortsFree`, a branch's own port cell stays open to it. With `NoBridging`, the branches count as the same run:
the networks at every branch's start are the route's own, never a bridge.

### Pinned points

`RouteRequest.Via` (contract 0.12) lists cells the route passes through, in order, at most 16. Unlike a run's `Via`,
they are not bends: the route may run straight through one.

- The route is searched leg by leg: from `From` to the first via cell, from each to the next, and from the last to
  `To`. Each leg is the cheapest between its two cells under the toggles. A leg's two cells are entered as ends are, and
  with `OnFrames` a pin just off the frames is still reached. From Lattice 0.22.22 each via cell is judged by the
  toggles' cell rules before any search (not collisions or frames): a pin that breaks one is refused, never routed
  round. A later leg carries on with the heading the earlier one arrived with, so a turn at a pin is one bend.
- A leg never enters an earlier leg's cells, `To` (but the last leg) or another leg's via cell, so the route never
  crosses itself. The legs are greedy: an earlier leg is not searched again to make room for a later one, so a pin can
  be boxed in. That answers `no-route` with fact `leg`.
- The legs are laid as one run, so a via cell gets one piece (a straight or an elbow) and long straights run through
  it. `FromPort` joins the first leg, `ToPort` the last. Branches route to the nearest cell of any leg.
- `SearchBound` is for each search: each leg and each branch. `RoutePlan` bends and expansions are totals.

| Refused | When |
|---|---|
| `too-large`, facts `via` and `most` | More than 16 via cells. |
| `invalid-value`, `problem=off-grid`, fact `via` | A via cell off the kit's grid; `via` is its index. |
| `invalid-value`, `problem=via-repeats`, fact `via` | A via cell equal to `From`, `To` or an earlier via cell. |
| `rule-broken`, facts `cell`, `rule`, `via` | From 0.22.22: a via cell breaks one of the toggles' cell rules, such as `along-line` for a pin a line's open end points into. |
| `no-route`, `search-limit`, fact `leg` | A leg found no route: 0 from `From`, the last from the last via cell to `To`. `from`, `to`, `nearest` and `cells-left` are that leg's. A request without via cells has no `leg`. |

A route or leg that finds no route says where it stopped and why. `nearest` is the reached cell closest to the far
end: the cell to mark. `stopped` (from Lattice 0.12.1) lists, for each neighbour of `nearest` the route never reached
and could not enter, `<direction>:<cause>` in direction order, such as `x+:opening,z-:outside-box`; it is empty when
there is none. The causes are `collides`, `off-frame`, `opening`, `port`, `join`, `crosses` (an earlier leg, or an end
or via cell not this leg's), `along-line` (from contract 0.14, with `KeepOffLines`), `behind-surface` (from 0.22.22,
behind the request's `Surface`) and `outside-box`; a later version may add more. `outside-box` means a bigger margin may
help; the others mean moving an end or relaxing that toggle.

### Drawing on a surface

`RouteRequest.Surface` (Lattice 0.22.22) is the floor, ceiling or wall a route is drawn on: `SurfacePlane(Facing, At)`,
`Facing` the way out of the surface toward the run (`SignedAxis.YPlus` for a floor) and `At` the cells' coordinate on
that axis, usually the start's. With it the route's cost is one weighted number: each cell, two more for each cell off
the surface, eight more each time it leaves the surface, and one more for each bend under `FewestBends` (open-air cells
under `HugFramesAndWalls` still count one more). So the route keeps to the surface, goes round a block on it while that
adds no more than about 16 cells (8 m; a little more under `FewestBends` when going round saves bends), and otherwise hops over right at the block; a raised end or pin is reached by
rising under it, or beside it when the cell under it is blocked. A route whose ends are both on the surface's side never
enters a cell behind it; a route to an end behind it may still pass through. Among equal routes, steps along the surface
come first; with no surface, level steps come before vertical ones. A facing that is no direction, or an `At` off the
kit's grid (it is never rounded to a row), is refused `invalid-value`, `problem=surface`.

### Keeping off lines

`RouteToggles.KeepOffLines` (contract 0.14, off by default) makes a route join existing lines only at its ends. A line
is a run piece (a cable, pipe or chute: two or more ends, none of them a device port), built or planned, of any kit
that shares a network kind with the route's kit. The route never enters a cell that holds a line piece or that a line
piece's end points into, other than its own ends and a branch's goal; from 0.22.22 a line's end in the route's own end
does not refuse the cell straight on from it, and a via cell that breaks the rule is refused, not exempt.

- **An end on a line, or at a line's open end, joins it there**, as without the toggle. The route never steps from
  that end back along the line, so its start does not slide along an existing line; from 0.22.22 it may carry straight
  on from the line's end.
- **A line across the way is gone round**, over or under, not crossed: two pieces of one kit in a cell always join.
  With the toggle off, the route runs along and across lines of its kit at no extra cost, as before.
- **A via cell on a line, or one a line's open end points into, is refused** `rule-broken`, `rule=along-line`, fact
  `via` (from 0.22.22; before, it merged with the line there). Turn the toggle off to join a line at a pin.
- **Device ports are not lines**: a cell a port faces is `KeepPortsFree`'s to judge.
- With `NoBridging` on as well, a cell on another network's line answers `join`; a line of the ends' own networks
  answers `along-line`.

A route that cannot keep off is refused `no-route`, cause `along-line` in `stopped` on the sides that hold a line.
Turn the toggle off to run along lines, or end the route elsewhere.

### Judging a drawn run

`RunRequest.Rules` (contract 0.14) judges a drawn run's cells by a route's cell rules: `KeepDoorsAndWindowsClear`,
`KeepPortsFree`, `NoBridging` and `KeepOffLines`. The toggles that shape a search (`OnFrames`, `FewestBends`,
`First`, `HugFramesAndWalls`) do nothing on a run. None, the default, judges nothing.

- `From` and `To` are exempt, as a route's ends are. A run's `Via` cells are bends, not pins, so they are judged.
- A break never stops the run: it is laid as drawn, in the preview and when submitted. Refusing to place a run that
  breaks a rule is the caller's choice, made on the report.
- The first cell, in run order, that breaks a rule is the report's `FirstBreak`: `rule-broken`, facts `cell`
  (`x,y,z`) and `rule` (`opening`, `port`, `join` or `along-line`, the words of `stopped`; a later version may add
  more). It sits beside `FirstFailure`, which still means only that the run cannot be laid there; a run can have both.
  Mark `FirstBreak` when there is one, else `FirstFailure`, or each in its own colour.
- A route's own report never has a break: its cells keep its rules by construction.
- Rules are checked once, when the run is laid; validation does not check them again later.

```csharp
var drag = new RunRequest(kit, from, ValueList<Cell>.Empty, to, Option<PlanId>.None, maker)
{
    Rules = Option.Some(new RouteToggles(false, false, true, true, true) { KeepOffLines = true }),
};
if (lattice.Preview.Of(new Command.PlanRun(drag), actor) is Answer<Result<Preview, ValueList<Refusal>>>.Ready ready
    && ready.Value.TryGet(out var preview) && preview.Run.TryGet(out var report))
    Mark(report.FirstBreak.IsSome ? report.FirstBreak : report.FirstFailure);
```

Judging costs one look at each drawn cell and its six neighbours, well under laying the run.

### Choosing the pieces

`LayOptions(SinglePiecesOnly, MatchGrade)` (contract 0.9) is `Lay` on both `RunRequest` and `RouteRequest`, so a run
bar's piece toggles mean the same for a drawn run and a found one. `LayOptions.Default` is what a 0.8 request does.

- **`SinglePiecesOnly`:** never a long straight; every cell gets its own piece.
- **`MatchGrade`:** the run is laid with the kit of the run it joins (a heavy cable off a heavy main), when that kit
  lays the same network kinds on the same grid, read from the catalogue's ends. A gas pipe never becomes a liquid pipe,
  and a modded grade works like the game's. The from end decides first: a piece of that kit in the from cell, or a
  neighbour's end pointing into it. Then the to end. The `RunReport` names the kit in `LaidWith` when it is not the
  request's.

Where a run meets a one-cell piece of its kit, built or planned, that piece becomes the shape that leaves the cell both
its own ways and the run's: a straight crossed becomes a cross, a straight left side-on mid-line a tee. From Lattice
0.14.1, a run that leaves a line's end turns it: the end's open face, which no neighbour's end points into and the run
does not lay, is dropped, so the end becomes a corner rather than a tee with an open stub. A face that joins
something is kept, and a piece that joins nothing at all is merged as before. A chute's tee is the chute junction,
laid as the run flows ([below](#chute-flow)).

### Chute flow

Items flow along a run from its `From` to its `To`; to send them the other way, swap the ends. Plain chutes
(straights, corners, windows, long straights) pass items on whichever way they came, so only pieces with input and
output ends care: the chute junction (two inputs into one output) and any modded piece with roled ends. Lattice lays
each such piece so that no input faces the way items leave and no output faces the way they come in. Cables and pipes
have no flow.

- **A route's branch** flows into the main run: at the join, the junction's output carries on toward the main run's
  `To` and the branch is an input.
- **A run ending on a chute line mid way** is the junction's input, and the line's flow goes on through it. The line
  keeps its own flow where a piece on it gives one: walking along the line from the join, the first input or output end
  facing back (a junction, a valve, an import or export bin's chute end, at most 64 pieces away). Where nothing does,
  Lattice chooses, and `RunReport.FlowChosen` (from 0.22.6) names the cell and the way the line's items leave it, so
  the player can see it and draw differently.
- **A run starting from a chute line mid way** fails `flow-blocked` (from 0.22.6) at that cell, with facts `kit`,
  `cell` and `shape`: the junction's output always sits opposite an input, so no turn of it gives items to the new run
  and keeps the line's flow. The kit's flip-flop splitter and overflow can, but each picks by its own state where the
  line's items go, so Lattice never chooses one for a run; place it as a ghost and run from its output.

### Splitting long straights

`PlanSplit(which, into, madeBy)` (contract 0.9) plans the long straights among its targets as single pieces, with the
same splitting rule a run uses when it joins one.

- `SplitTargets.Ghosts(selector)`: a ghost long straight is replaced at once by single-piece ghosts, which keep its
  plan, visibility, groups, label, tint, data and finish. One `Revert` brings the long ghost back.
- `SplitTargets.Structures(selector)`: a built long straight gets a removal ghost and a build ghost for each of its
  cells, in `into`, as a run joining it plans it. One a ghost already removes or swaps is left alone.
- Pieces that are not long straights are left alone. When no target is one, the command is refused `invalid-value`
  with `problem=nothing-to-split`.

## The life of a ghost

1. **Planned.** Nothing of it is built.
2. **Started.** A part-built structure of its piece stands in its spot. `GhostState.Started` names it.
3. **Done.** The world matches it. The ghost leaves the board with `RemovalCause.Done`, and `Events.Completed` is
   raised with a `Completion`.

At any point it can turn **stale**: something different stands in its spot, or what it points at changed. The reason
is on `GhostState.Stale`. It can also leave with `RemovalCause.TargetGone` when the structure it points at is
destroyed.

Matching built pieces to ghosts runs on the host (module `matching`). It works the same for a player's hands, a
builder mod or an agent: nobody reports "done". The world decides.

The piece built must be the ghost's, in its cell, in a turn that shows the same: its exact turn, or another turn
that gives the same cells and the same ends (cell, facing, network and role). A T junction turned end for end, or a
cross or straight spun about its own line, completes the ghost; a chute junction turned so its input and output swap
does not. A piece with no direction (a frame) matches in any turn.

## Plan facts and state

```csharp
if (Must(lattice.Plans.Facts(plan)) is Answer<PlanFacts>.Ready { Value: var facts })
{
    var next = facts.BuildableNext;     // ghosts whose support exists and that nothing blocks
    var left = facts.Progress.Remaining;
    var cost = facts.Cost;              // materials and tools still needed
}
```

`ValidAlone`, `ValidInWorld`, `BuildableNext`, `Progress`, `Consequences` (safety warnings) and `Cost` are worked
out in the background for every plan. `Plans.State(plan)` derives `Empty`, `HasErrors`, `Valid`, `InProgress` or
`Complete` from them, and `Events.PlanStateChanged` tells you when it moves.

## Finished plans

- `Command.FinishPlan(plan)` takes a plan off the active list. Its file stays as a record.
- `lattice.Plans.Finished` lists finished plans from an index, without opening their files: name, owner, when, how
  many pieces, and the box around them.
- `Command.Repair(plan, madeBy)` makes ghosts for whatever the plan built that has gone or changed since.
- `Command.TakeDown(plan, madeBy)` makes remove ghosts for everything it built that still stands.
- `Command.Reopen(plan)` makes it active again, history intact.
- `lattice.Plans.AsTemplate(plan, name)` gives what a plan holds as a template to place again.
- Finished plans live on the host. On a client, `Plans.Finished` is empty and `AsTemplate` of a finished plan is
  refused `module-missing`; `AsTemplate` of an active plan answers there from the client's board, as on the host. A client can still submit `Repair`, `TakeDown` and `Reopen` for a finished plan id it
  learned from `ChangeSet.PlansFinished`; the host works them out. See [multiplayer](multiplayer.md#what-runs-where).

## Limits

- A host can set a cap on ghosts per plan with `Registries.LimitPlanSize(max)`. Commands past it are refused.
- The host checks commands from clients against fixed limits. See [multiplayer](multiplayer.md).
