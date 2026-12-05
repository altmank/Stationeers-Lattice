using System;
using System.Collections.Generic;
using System.Text;
using Lattice.Api;
using Lattice.Core.Catalogue;
using Lattice.Core.Grid;
using Lattice.Core.Ports;
using Lattice.Core.Slices;

namespace Lattice.Core.Routes;

/// <summary>Whether a route may step into a cell travelling one way, and why not. The search's only question about the world.</summary>
internal interface IRouteCells
{
    bool Enters(Cell cell, Direction heading);

    /// <summary>Why the route may not step into the cell travelling this way; <see cref="Refusal.None"/> when it may.</summary>
    Refusal Why(Cell cell, Direction heading);
}

/// <summary>
/// What a route search found: the cells end to end and the bends among them; no route, every cell it could reach
/// taken; or the search's bound reached first.
/// </summary>
internal abstract record RouteOutcome
{
    private RouteOutcome() { }

    /// <param name="Cells">Every cell from one end to the other, in order.</param>
    /// <param name="Bends">How many times the route turns.</param>
    /// <param name="Expanded">The search states taken.</param>
    public sealed record Found(ValueList<Cell> Cells, int Bends, int Expanded) : RouteOutcome;

    /// <param name="Why"><see cref="ReasonCodes.NoRoute"/>, with the nearest cell reached in its facts.</param>
    /// <param name="Nearest">The cell reached closest to the far end (fewest cells left; then the cheapest).</param>
    /// <param name="Expanded">The search states taken.</param>
    public sealed record NoRoute(Reason Why, Cell Nearest, int Expanded) : RouteOutcome;

    /// <param name="Why"><see cref="ReasonCodes.SearchLimit"/>, with the nearest cell reached in its facts.</param>
    /// <param name="Nearest">The cell reached closest to the far end (fewest cells left; then the cheapest).</param>
    /// <param name="Expanded">The search states taken: the bound.</param>
    public sealed record SearchLimit(Reason Why, Cell Nearest, int Expanded) : RouteOutcome;
}

/// <summary>What a route search weighs besides cells and bends, and where it may end.</summary>
/// <param name="First">Which leg first among routes of equal cells and bends; none keeps the order states were reached.</param>
/// <param name="InOpenAir">Cells that cost one more cell each (beside no frame and no wall); none costs nothing more.</param>
/// <param name="Goals">The cells the route may end at, the nearest one reached first; none ends at the far end only.</param>
internal sealed record SearchOptions(Option<FirstLeg> First, Func<Cell, bool>? InOpenAir, IReadOnlyCollection<Cell>? Goals)
{
    public static SearchOptions None { get; } = new(Option<FirstLeg>.None, null, null);

    /// <summary>
    /// The surface the route is drawn on: cells off it and leaving it weigh in the route's one cost, and a route whose
    /// ends are both on its side never enters a cell behind it. None weighs no surface.
    /// </summary>
    public Option<SurfacePlane> Surface { get; init; }

    /// <summary>
    /// The way the route already heads at its first cell, when it carries on from an earlier leg: a turn there is a
    /// bend, and it never doubles back. None starts with no heading.
    /// </summary>
    public Option<Direction> Arriving { get; init; }
}

/// <summary>
/// The cheapest route between two cells of a kit's grid, one cell step at a time along the six axis directions (A*
/// over cell and heading). With no surface, a route's cost is two counts compared in order: cells then bends by
/// default, so the shortest route wins and fewer bends break ties (fewer bends also means longer straights); bends then
/// cells under <c>FewestBends</c>. With a surface (<see cref="SearchOptions.Surface"/>), the first count is one
/// weighted number: cells, plus <see cref="OffCellWeight"/> for each cell entered off the surface, plus
/// <see cref="LeaveWeight"/> for each step from the surface to a cell off it, plus one for each bend under
/// <c>FewestBends</c>; bends are the second count. The ends are never counted as off. So a route keeps to its surface,
/// goes round a block on it while that costs no more than hopping over, and otherwise hops over right at the block.
/// A route whose ends are both on the surface's side never enters a cell behind it. A cell in open air
/// (<see cref="SearchOptions.InOpenAir"/>) counts as two cells, with a surface or without. A first leg
/// (<see cref="SearchOptions.First"/>) is a third count, compared last: the steps of the other kind of leg taken
/// after the route first left the chosen kind, so among equal routes the one that keeps to the chosen kind first wins.
/// The heuristic (cells left; bends at least needed; with a surface, the off cells and leaves at least needed, weighed
/// as above; nothing for the third count) never overestimates any count, and states are reopened when reached
/// cheaper, so the route found is the cheapest. Equal costs are taken in the order they were reached, neighbours
/// pushed along the surface first (x, then z, then y, leaving out its normal), then along its normal; with no surface
/// x, z, then y, so among equal routes the level one wins and one request always gives one route. Every cell entered
/// but an end must be inside the search box and pass <see cref="IRouteCells"/>; the first cell is where the route
/// stands. With <see cref="SearchOptions.Goals"/>, the route ends at the first goal cell it reaches (the far end is the
/// nearest goal, for the box and the facts), so it never passes through one.
/// Resumable: each <see cref="Step"/> takes up to <see cref="RouteLimits.PerStep"/> states, so the search runs inside
/// a frame's slice; <see cref="Find"/> runs it to the end. Allocates its tables once per search.
/// </summary>
internal sealed class RouteSearch : ISlicedWork
{
    /// <summary>What a cell entered off the surface adds to the cost, besides its own cell: an off cell is never traded for a bend.</summary>
    public const int OffCellWeight = 2;

    /// <summary>What a step from the surface to a cell off it adds to the cost, once per leaving: a hop over a block costs about 16 cells.</summary>
    public const int LeaveWeight = 8;

    private readonly IGrid _grid;
    private readonly GridSize _size;
    private readonly int _step;
    private readonly Cell _from;
    private readonly Cell _to;
    private readonly IRouteCells _cells;
    private readonly bool _fewestBends;
    private readonly Cell _min;
    private readonly Cell _max;
    private readonly int _bound;
    private readonly int _perStep;
    private readonly int _margin;

    private readonly Option<FirstLeg> _first;
    private readonly bool _onSurface;
    private readonly Axis _normal;
    private readonly int _facing;
    private readonly int _at;
    private readonly bool _keepsSide;
    private readonly Direction[] _order;
    private readonly Func<Cell, bool>? _inOpenAir;
    private readonly HashSet<Cell>? _goals;
    private readonly Dictionary<(Cell Cell, int Heading, bool Left), int> _index = [];
    private readonly List<State> _states = [];
    private readonly Heap _open = new();
    private int _expanded;
    private int _nearest;

    public RouteSearch(IGrid grid, GridSize size, Cell from, Cell to, IRouteCells cells, bool fewestBends, RouteLimits limits, SearchOptions? options = null)
    {
        options ??= SearchOptions.None;
        _first = options.First;
        _inOpenAir = options.InOpenAir;
        _goals = options.Goals is null ? null : new HashSet<Cell>(options.Goals);
        _grid = grid;
        _size = size;
        _step = grid.Neighbour(default, Direction.XPlus, size).X;
        _from = from;
        _to = to;
        if (options.Surface.TryGet(out var surface) && IsFacing(surface.Facing))
            (_onSurface, _normal, _facing, _at) = (true, surface.Facing.Axis, surface.Facing.Sign == AxisSign.Plus ? 1 : -1, surface.At);
        else
            _normal = Axis.Y;
        _keepsSide = _onSurface && OnSurfaceSide(from) && GoalsOnSurfaceSide();
        _order = NeighbourOrder(_normal);
        _cells = cells;
        _fewestBends = fewestBends;
        _margin = limits.Margin;
        var reach = _step * limits.Margin;
        _min = new Cell(Math.Min(from.X, to.X) - reach, Math.Min(from.Y, to.Y) - reach, Math.Min(from.Z, to.Z) - reach);
        _max = new Cell(Math.Max(from.X, to.X) + reach, Math.Max(from.Y, to.Y) + reach, Math.Max(from.Z, to.Z) + reach);
        _bound = limits.ExpansionsFor(Distance(from));
        _perStep = Math.Max(1, limits.PerStep);
        Reach(new State(from, Heading: options.Arriving.TryGet(out var arriving) ? (int)arriving : 0, Cells: 1, Bends: 0, From: -1));
        if (_goals is not null && _goals.Contains(from))
            Outcome = Option.Some<RouteOutcome>(new RouteOutcome.Found(ValueList.Of(from), 0, 0));
    }

    /// <summary>The outcome once the search has ended; none while it runs.</summary>
    public Option<RouteOutcome> Outcome { get; private set; }

    /// <summary>The search states taken so far.</summary>
    public int Expanded => _expanded;

    /// <summary>Takes up to <see cref="RouteLimits.PerStep"/> states; done once the route is found or the search has ended without one.</summary>
    public StepOutcome Step()
    {
        for (var taken = 0; taken < _perStep && Outcome.IsNone; taken++)
            Expand();
        return Outcome.IsSome ? StepOutcome.Done : StepOutcome.More;
    }

    /// <summary>Runs the search to its end in one call.</summary>
    public RouteOutcome Find()
    {
        while (Step() == StepOutcome.More)
        {
        }

        return Outcome.TryGet(out var outcome) ? outcome : throw new InvalidOperationException("search ended without an outcome");
    }

    private void Expand()
    {
        if (!_open.TryPop(out var at))
        {
            Outcome = Option.Some(NoRoute());
            return;
        }

        var state = _states[at];
        if (state.Closed)
            return;
        _states[at] = state with { Closed = true };
        if (IsEnd(state.Cell))
        {
            var cells = Trace(at);
            Outcome = Option.Some<RouteOutcome>(new RouteOutcome.Found(cells, BendsOf(cells), _expanded));
            return;
        }

        if (_expanded >= _bound)
        {
            Outcome = Option.Some(SearchLimit());
            return;
        }

        _expanded++;
        foreach (var direction in _order)
            if (MayStep(state, direction, out var next))
                Reach(Stepped(state, at, direction, next));
    }

    /// <summary>Whether the route may step from the state's cell this way: never back, and into an end or a cell it may enter.</summary>
    private bool MayStep(State state, Direction direction, out Cell next)
    {
        next = _grid.Neighbour(state.Cell, direction, _size);
        if (state.Heading != 0 && direction == ((Direction)state.Heading).Opposite())
            return false;
        return IsEnd(next) || (Inside(next) && !Behind(next) && _cells.Enters(next, direction));
    }

    /// <summary>The state one step on from the state taken at <paramref name="at"/>, its counts carried.</summary>
    private State Stepped(State state, int at, Direction direction, Cell next)
    {
        var heading = (int)direction;
        var end = IsEnd(next);
        var off = !end && Level(next) != 0;
        var chosen = !_first.TryGet(out var first) || (direction.AxisOf() == Axis.Y) == (first == FirstLeg.Vertical);
        return new State(next, heading, state.Cells + 1, state.Bends + (state.Heading != 0 && state.Heading != heading ? 1 : 0), at)
        {
            Open = state.Open + (!end && _inOpenAir is not null && _inOpenAir(next) ? 1 : 0),
            Off = state.Off + (off ? 1 : 0),
            Leaves = state.Leaves + (off && Level(state.Cell) == 0 ? 1 : 0),
            Late = state.Late + (state.Left && chosen ? 1 : 0),
            Left = state.Left || (_first.IsSome && !chosen),
        };
    }

    private void Reach(State state)
    {
        var key = (state.Cell, state.Heading, state.Left);
        if (_index.TryGetValue(key, out var known))
        {
            var old = _states[known];
            if (Compare(state, old) >= 0)
                return;
            _states[known] = state;
            Push(known, state);
            return;
        }

        var index = _states.Count;
        _states.Add(state);
        _index[key] = index;
        if (_states.Count == 1 || Closer(state, _states[_nearest]))
            _nearest = index;
        Push(index, state);
    }

    /// <summary>The state pushed with its key plus what is at least still needed of each count.</summary>
    private void Push(int index, State state)
    {
        var (first, second, third) = Key(state);
        var (cells, bends) = Left(state.Cell, state.Heading);
        var (firstLeft, secondLeft) = _onSurface ? (WeighedLeft(state.Cell, state.Heading), bends) : _fewestBends ? (bends, cells) : (cells, bends);
        _open.Push(first + firstLeft, second + secondLeft, third, index);
    }

    /// <summary>
    /// The counts a state is ranked by, in order. With a surface: the one weighted cost, then bends, then the late
    /// steps. With none: cells then bends (bends then cells under <c>FewestBends</c>), then the late steps.
    /// </summary>
    private (int First, int Second, int Third) Key(State state)
    {
        if (_onSurface)
            return (state.Cost + OffCellWeight * state.Off + LeaveWeight * state.Leaves + (_fewestBends ? state.Bends : 0), state.Bends, state.Late);
        return _fewestBends ? (state.Bends, state.Cost, state.Late) : (state.Cost, state.Bends, state.Late);
    }

    private int Compare(State a, State b)
    {
        var (a1, a2, a3) = Key(a);
        var (b1, b2, b3) = Key(b);
        return a1 != b1 ? a1.CompareTo(b1) : a2 != b2 ? a2.CompareTo(b2) : a3.CompareTo(b3);
    }

    private bool IsEnd(Cell cell) => _goals is null ? cell == _to : _goals.Contains(cell);

    /// <summary>Cells and bends at least still needed: to the far end, or to the goal that needs the fewest.</summary>
    private (int Cells, int Bends) Left(Cell cell, int heading)
    {
        if (_goals is null)
            return (Distance(cell, _to), BendsLeft(cell, heading, _to));
        var (cells, bends) = (int.MaxValue, int.MaxValue);
        foreach (var goal in _goals)
        {
            cells = Math.Min(cells, Distance(cell, goal));
            bends = Math.Min(bends, BendsLeft(cell, heading, goal));
        }

        return (cells, bends);
    }

    /// <summary>The weighted cost at least still needed under a surface: to the far end, or to the goal that needs the least.</summary>
    private int WeighedLeft(Cell cell, int heading)
    {
        if (_goals is null)
            return WeighedLeft(cell, heading, _to);
        var least = int.MaxValue;
        foreach (var goal in _goals)
            least = Math.Min(least, WeighedLeft(cell, heading, goal));
        return least;
    }

    /// <summary>Cells, bends under <c>FewestBends</c>, off cells and leaves at least still needed to the cell, each weighed as the cost weighs it.</summary>
    private int WeighedLeft(Cell cell, int heading, Cell to)
    {
        var (here, there) = (Level(cell), Level(to));
        var cells = Distance(cell, to);
        var across = cells - Math.Abs(there - here);
        return cells + (_fewestBends ? BendsLeft(cell, heading, to) : 0) + OffCellWeight * OffLeft(here, there, across)
            + LeaveWeight * LeavesLeft(here, there);
    }

    /// <summary>
    /// The fewest cells still to enter off the surface, the end not counted, from a cell <paramref name="here"/> levels
    /// off it to an end <paramref name="there"/> levels off it and <paramref name="across"/> cells away along it. Every
    /// level between the two is entered; on the same side, the route either keeps its level and changes it under the
    /// end, or comes down to the surface and climbs again.
    /// </summary>
    private static int OffLeft(int here, int there, int across)
    {
        if (here == 0)
            return Math.Max(0, Math.Abs(there) - 1);
        if (there == 0)
            return Math.Abs(here) - 1;
        var viaSurface = Math.Abs(here) - 1 + Math.Abs(there) - 1;
        if (Math.Sign(here) != Math.Sign(there))
            return viaSurface;
        var levels = Math.Abs(there - here) - 1;
        return across == 0 ? Math.Max(0, levels) : Math.Min(across + levels, viaSurface);
    }

    /// <summary>
    /// The leavings of the surface still needed: one when the end is two or more levels off it and the cell is on it or
    /// on its other side; otherwise none (an end one level off is entered as the end, not left to).
    /// </summary>
    private static int LeavesLeft(int here, int there) =>
        Math.Abs(there) >= 2 && (here == 0 || Math.Sign(here) != Math.Sign(there)) ? 1 : 0;

    /// <summary>
    /// The cell's level off the surface, in cells along its normal: 0 on it, positive on the side it faces, negative
    /// behind it. Always 0 with no surface.
    /// </summary>
    private int Level(Cell cell) => _facing * (Along(cell, _normal) - _at) / _step;

    private static int Along(Cell cell, Axis axis) => axis switch { Axis.X => cell.X, Axis.Y => cell.Y, _ => cell.Z };

    /// <summary>Whether the route may not enter the cell for lying behind the surface: only when both its ends are on the surface's side.</summary>
    private bool Behind(Cell cell) => _keepsSide && Level(cell) < 0;

    private bool OnSurfaceSide(Cell cell) => Level(cell) >= 0;

    private bool GoalsOnSurfaceSide()
    {
        if (_goals is null)
            return OnSurfaceSide(_to);
        foreach (var goal in _goals)
            if (!OnSurfaceSide(goal))
                return false;
        return true;
    }

    private static bool IsFacing(SignedAxis facing) =>
        facing.Axis is Axis.X or Axis.Y or Axis.Z && facing.Sign is AxisSign.Plus or AxisSign.Minus;

    /// <summary>
    /// The order neighbours are pushed in, so full ties keep to the surface: its two axes (x, then z, then y, leaving
    /// out the normal), each plus then minus, then the normal. With no surface the normal is y: level before vertical.
    /// </summary>
    private static Direction[] NeighbourOrder(Axis normal)
    {
        var (first, second) = normal switch { Axis.X => (Axis.Z, Axis.Y), Axis.Z => (Axis.X, Axis.Y), _ => (Axis.X, Axis.Z) };
        return
        [
            DirectionMath.Along(first, 1), DirectionMath.Along(first, -1),
            DirectionMath.Along(second, 1), DirectionMath.Along(second, -1),
            DirectionMath.Along(normal, 1), DirectionMath.Along(normal, -1),
        ];
    }

    private bool Closer(State state, State best)
    {
        var (mine, theirs) = (Distance(state.Cell), Distance(best.Cell));
        return mine != theirs ? mine < theirs : Compare(state, best) < 0;
    }

    /// <summary>Cells from the cell to the nearest end along the axes.</summary>
    private int Distance(Cell cell) => Left(cell, 0).Cells;

    private int Distance(Cell cell, Cell to) => (Math.Abs(to.X - cell.X) + Math.Abs(to.Y - cell.Y) + Math.Abs(to.Z - cell.Z)) / _step;

    /// <summary>
    /// The fewest bends still needed: one fewer than the axes left to cover, plus one when the route heads along none
    /// of them the right way (it must turn before it can close in).
    /// </summary>
    private static int BendsLeft(Cell cell, int heading, Cell to)
    {
        var (dx, dy, dz) = (to.X - cell.X, to.Y - cell.Y, to.Z - cell.Z);
        var axes = (dx != 0 ? 1 : 0) + (dy != 0 ? 1 : 0) + (dz != 0 ? 1 : 0);
        if (axes == 0)
            return 0;
        if (heading == 0)
            return axes - 1;
        var unit = ((Direction)heading).Unit();
        var closing = unit.X * dx > 0 || unit.Y * dy > 0 || unit.Z * dz > 0;
        return axes - 1 + (closing ? 0 : 1);
    }

    private bool Inside(Cell cell) =>
        cell.X >= _min.X && cell.X <= _max.X && cell.Y >= _min.Y && cell.Y <= _max.Y && cell.Z >= _min.Z && cell.Z <= _max.Z;

    private ValueList<Cell> Trace(int end)
    {
        var cells = new List<Cell>(_states[end].Cells);
        for (var at = end; at >= 0; at = _states[at].From)
            cells.Add(_states[at].Cell);
        cells.Reverse();
        return ValueList.From(cells);
    }

    private static int BendsOf(ValueList<Cell> cells)
    {
        var bends = 0;
        for (var i = 2; i < cells.Count; i++)
        {
            var (a, b, c) = (cells[i - 2], cells[i - 1], cells[i]);
            if (Math.Sign(b.X - a.X) != Math.Sign(c.X - b.X) || Math.Sign(b.Y - a.Y) != Math.Sign(c.Y - b.Y)
                || Math.Sign(b.Z - a.Z) != Math.Sign(c.Z - b.Z))
                bends++;
        }

        return bends;
    }

    private RouteOutcome NoRoute()
    {
        var nearest = _states[_nearest].Cell;
        return new RouteOutcome.NoRoute(Why(ReasonCodes.NoRoute, nearest), nearest, _expanded);
    }

    private RouteOutcome SearchLimit()
    {
        var nearest = _states[_nearest].Cell;
        return new RouteOutcome.SearchLimit(Why(ReasonCodes.SearchLimit, nearest), nearest, _expanded);
    }

    private Reason Why(ReasonCode code, Cell nearest)
    {
        var stopped = Stopped(nearest);
        return Reason.Of(code, RouteCodes.Routes, ValueMap
            .Of("from", Written(_from))
            .With("to", Written(_to))
            .With("nearest", Written(nearest))
            .With("cells-left", Distance(nearest).ToString(System.Globalization.CultureInfo.InvariantCulture))
            .With("expanded", _expanded.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .With("bound", _bound.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .With("margin", _margin.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .With("stopped", stopped));
    }

    /// <summary>
    /// Why the route went no further from the nearest cell: for each neighbour it never reached that it could not
    /// enter, <c>&lt;direction&gt;:&lt;cause&gt;</c>, comma-separated, in direction order. At most six cells asked, each
    /// judged already.
    /// </summary>
    private string Stopped(Cell nearest)
    {
        var text = new StringBuilder();
        for (var direction = Direction.XPlus; direction <= Direction.ZMinus; direction++)
        {
            var next = _grid.Neighbour(nearest, direction, _size);
            if (IsEnd(next) || Reached(next))
                continue;
            var cause = !Inside(next) ? "outside-box" : Behind(next) ? Refusal.BehindSurface.Word() : _cells.Why(next, direction).Word();
            if (cause is null)
                continue;
            if (text.Length > 0)
                text.Append(',');
            text.Append(CatalogueText.Direction(direction)).Append(':').Append(cause);
        }

        return text.ToString();
    }

    private bool Reached(Cell cell)
    {
        for (var heading = 0; heading <= (int)Direction.ZMinus; heading++)
            if (_index.ContainsKey((cell, heading, false)) || _index.ContainsKey((cell, heading, true)))
                return true;
        return false;
    }

    private static string Written(Cell cell) => $"{cell.X},{cell.Y},{cell.Z}";

    /// <summary>
    /// A reached state: its cell, the way it was entered (0 at the first cell), its counts so far, the state before it;
    /// the open-air cells among them, the cells entered off the surface and the steps leaving it (ends not counted), the
    /// steps taken on the later kind of leg, and whether it has left the first kind.
    /// </summary>
    private readonly record struct State(Cell Cell, int Heading, int Cells, int Bends, int From)
    {
        public bool Closed { get; init; }

        public int Open { get; init; }

        public int Off { get; init; }

        public int Leaves { get; init; }

        public int Late { get; init; }

        public bool Left { get; init; }

        /// <summary>The cells as the search weighs them: each open-air cell counts twice.</summary>
        public int Cost => Cells + Open;
    }

    /// <summary>A binary min-heap on three counts, then the order pushed.</summary>
    private sealed class Heap
    {
        private readonly List<(int First, int Second, int Third, long Order, int Index)> _items = new(256);
        private long _pushed;

        public void Push(int first, int second, int third, int index)
        {
            _items.Add((first, second, third, _pushed++, index));
            var at = _items.Count - 1;
            while (at > 0)
            {
                var parent = (at - 1) / 2;
                if (!Less(at, parent))
                    break;
                (_items[at], _items[parent]) = (_items[parent], _items[at]);
                at = parent;
            }
        }

        public bool TryPop(out int index)
        {
            if (_items.Count == 0)
            {
                index = -1;
                return false;
            }

            index = _items[0].Index;
            var last = _items.Count - 1;
            _items[0] = _items[last];
            _items.RemoveAt(last);
            var at = 0;
            while (true)
            {
                var (left, right, smallest) = (2 * at + 1, 2 * at + 2, at);
                if (left < _items.Count && Less(left, smallest))
                    smallest = left;
                if (right < _items.Count && Less(right, smallest))
                    smallest = right;
                if (smallest == at)
                    break;
                (_items[at], _items[smallest]) = (_items[smallest], _items[at]);
                at = smallest;
            }

            return true;
        }

        private bool Less(int a, int b)
        {
            var (x, y) = (_items[a], _items[b]);
            return x.First != y.First ? x.First < y.First
                : x.Second != y.Second ? x.Second < y.Second
                : x.Third != y.Third ? x.Third < y.Third
                : x.Order < y.Order;
        }
    }
}
