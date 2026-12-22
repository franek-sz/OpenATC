namespace OpenATC.Server.Navigation;

public enum RoutingStatus { OK, FALLBACK_PREFERRED_ROUTE }

/// <param name="CrossesRunways">Runways the route crosses or follows; each needs its own clearance.</param>
public sealed record TaxiRoute(
    RoutingStatus Status,
    IReadOnlyList<string> Taxiways,
    IReadOnlyList<string> CrossesRunways,
    double DistanceM,
    string? Reason = null)
{
    public static TaxiRoute Fallback(string reason) => new(RoutingStatus.FALLBACK_PREFERRED_ROUTE, [], [], 0, reason);
}

/// <summary>Shortest sensible path over the scenery's own taxiway network.</summary>
public sealed class TaxiRouter
{
    private const double RunwayCostFactor = 5;
    private const double UnnamedCostFactor = 1.3;
    private const double RunwayCrossingCostM = 300;
    private const double WrongWayStartCostM = 150;
    private const double StartSearchM = 150;
    private const double FarthestStartM = 400;

    private readonly record struct Edge(int To, double Cost, double LengthM, string Name, IReadOnlyList<string> Runways);

    private readonly AirportLayout _airport;
    private readonly List<Edge>?[] _edges;

    /// <summary>Nodes are the taxi points followed by the stands.</summary>
    public TaxiRouter(AirportLayout airport)
    {
        _airport = airport;
        _edges = new List<Edge>?[airport.TaxiPoints.Count + airport.Stands.Count];

        foreach (var path in airport.TaxiPaths)
        {
            if (path.Type is not (PathType.Taxi or PathType.Path or PathType.Runway or PathType.Parking)) continue;
            var end = path.Type == PathType.Parking ? airport.TaxiPoints.Count + path.End : path.End;
            if (path.Start < 0 || path.Start >= airport.TaxiPoints.Count || end < 0 || end >= _edges.Length) continue;

            LocalPoint a = Position(path.Start), b = Position(end);
            var length = a.DistanceTo(b);
            var runways = airport.Runways
                .Where(r => r.Primary.IsCrossedBy(a, b) || path.Type == PathType.Runway && r.Primary.Contains(Middle(a, b), 5))
                .Select(r => r.Name).ToList();
            var cost = length * (path.Type == PathType.Runway ? RunwayCostFactor : path.Name.Length == 0 ? UnnamedCostFactor : 1)
                + (path.Type == PathType.Runway ? 0 : runways.Count * RunwayCrossingCostM);

            (_edges[path.Start] ??= []).Add(new(end, cost, length, path.Name, runways));
            (_edges[end] ??= []).Add(new(path.Start, cost, length, path.Name, runways));
        }
    }

    public TaxiRoute ToRunway(LocalPoint from, double headingTrue, RunwayEnd runway)
    {
        // Holding points on this runway, nearest to its beginning first.
        var holds = Enumerable.Range(0, _airport.TaxiPoints.Count)
            .Where(i => _airport.TaxiPoints[i].HoldShort && _edges[i] is not null)
            .Select(i => (Node: i, Along: runway.Along(Position(i)), Across: Math.Abs(runway.Across(Position(i)))))
            .Where(h => h.Across > runway.WidthM / 2 && h.Across < 200 && h.Along > -250 && h.Along < runway.LengthM * 0.4)
            .OrderBy(h => h.Along)
            .ToList();
        if (holds.Count == 0) return TaxiRoute.Fallback($"The scenery has no holding point for runway {runway.Name}.");

        var fullLength = holds.Where(h => h.Along <= Math.Max(holds[0].Along, 0) + 250).Select(h => h.Node).ToHashSet();
        var route = Find(from, headingTrue, fullLength);
        return route.Status == RoutingStatus.OK ? route : Find(from, headingTrue, holds.Select(h => h.Node).ToHashSet());
    }

    public TaxiRoute ToStand(LocalPoint from, double headingTrue, Stand stand)
    {
        var node = _airport.TaxiPoints.Count + _airport.Stands.ToList().IndexOf(stand);
        return _edges[node] is null
            ? TaxiRoute.Fallback($"The scenery does not connect stand {stand.Name} to a taxiway.")
            : Find(from, headingTrue, [node]);
    }

    private TaxiRoute Find(LocalPoint from, double headingTrue, HashSet<int> goals)
    {
        var cost = new Dictionary<int, double>();
        var cameFrom = new Dictionary<int, (int Node, Edge Edge)>();
        var queue = new PriorityQueue<int, double>();
        foreach (var (node, startCost) in StartNodes(from, headingTrue))
        {
            cost[node] = startCost;
            queue.Enqueue(node, startCost);
        }
        if (cost.Count == 0) return TaxiRoute.Fallback("The aircraft is not near a taxiway in the scenery.");

        var done = new HashSet<int>();
        while (queue.TryDequeue(out var node, out _))
        {
            if (!done.Add(node)) continue;
            if (goals.Contains(node)) return Build(node, cameFrom, from);
            foreach (var edge in _edges[node]!)
            {
                var next = cost[node] + edge.Cost;
                if (cost.TryGetValue(edge.To, out var known) && known <= next) continue;
                cost[edge.To] = next;
                cameFrom[edge.To] = (node, edge);
                queue.Enqueue(edge.To, next);
            }
        }
        return TaxiRoute.Fallback("The scenery's taxiways do not connect the aircraft to the destination.");
    }

    private List<(int Node, double Cost)> StartNodes(LocalPoint from, double headingTrue)
    {
        for (var i = 0; i < _airport.Stands.Count; i++)
        {
            var node = _airport.TaxiPoints.Count + i;
            if (_edges[node] is not null && _airport.Stands[i].Position.DistanceTo(from) < Math.Min(20, _airport.Stands[i].RadiusM))
                return [(node, 0)];
        }

        var nearby = Enumerable.Range(0, _airport.TaxiPoints.Count)
            .Where(i => _edges[i] is not null)
            .Select(i => (Node: i, Distance: Position(i).DistanceTo(from)))
            .Where(n => n.Distance <= FarthestStartM)
            .OrderBy(n => n.Distance)
            .ToList();
        // Several starts are offered so an aircraft on a taxiway is not sent back the way it came.
        return nearby.Where((n, i) => i == 0 || n.Distance <= StartSearchM)
            .Select(n => (n.Node, n.Distance * 2 + (IsBehind(n.Node) && n.Distance > 15 ? WrongWayStartCostM : 0)))
            .ToList();

        bool IsBehind(int node)
        {
            var p = Position(node);
            var bearing = Math.Atan2(p.X - from.X, p.Y - from.Y) * 180 / Math.PI;
            return Geo.AngleBetween(bearing, headingTrue) > 100;
        }
    }

    private TaxiRoute Build(int goal, Dictionary<int, (int Node, Edge Edge)> cameFrom, LocalPoint from)
    {
        var edges = new List<Edge>();
        for (var node = goal; cameFrom.TryGetValue(node, out var step); node = step.Node) edges.Add(step.Edge);
        edges.Reverse();

        // Leaving the runway the aircraft is standing on is not a crossing.
        var startRunway = _airport.Runways.FirstOrDefault(r => r.Primary.Contains(from, 5))?.Name;
        var taxiways = edges.Select(e => e.Name).Where(n => n.Length > 0).Aggregate(new List<string>(), (names, name) =>
        {
            if (names.Count == 0 || names[^1] != name) names.Add(name);
            return names;
        });
        return taxiways.Count == 0 && edges.Sum(e => e.LengthM) > 200
            ? TaxiRoute.Fallback("The scenery has no taxiway names along this route.")
            : new(RoutingStatus.OK, taxiways,
                [.. edges.SelectMany(e => e.Runways).Distinct().Where(r => r != startRunway)],
                edges.Sum(e => e.LengthM));
    }

    private LocalPoint Position(int node) => node < _airport.TaxiPoints.Count
        ? _airport.TaxiPoints[node].Position
        : _airport.Stands[node - _airport.TaxiPoints.Count].Position;

    private static LocalPoint Middle(LocalPoint a, LocalPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
}
