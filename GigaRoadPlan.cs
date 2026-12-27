using System;
using System.Collections.Generic;
using System.Linq;

namespace Temple;

// The temporary road of the giga blueprint. A Path card only connects to another Path or to the Entrance, never through a room (exact on all recorded
// scans), so the cells of the road are kept free of rooms until the outer ring stands, and a room that is already on them gets a way around it.
// Game-free, so it can be tested outside the HUD.
public static class GigaRoadPlan
{
    private static readonly (int x, int y)[] D = { (-1, 0), (1, 0), (0, -1), (0, 1) };
    private static bool In(int x, int y) => x is >= 0 and < 9 && y is >= 0 and < 9;
    private static bool Fits(string now, string room) => now != null && room != null && GigaLayout.Base(now) == GigaLayout.Base(room);
    public static bool Done(string[,] b, int x, int y, string room) => Fits(b[x, y], room) || Fits(b[x, y], GigaLayout.At(GigaLayout.Full, x, y).room);
    private static bool IsRing(int x, int y) => x == 8 || y == 8;

    // Cells of the outer ring that are not built yet. None when only foreign rooms are left there (e.g. the Access Chamber): waiting for those would hold
    // the road cells back for ever.
    private static List<(int x, int y)> RingLeft(string[,] b)
    {
        var open = GigaLayout.Cells(GigaLayout.Core).Where(c => !Done(b, c.x, c.y, c.room)).ToList();
        var ring = open.Where(c => IsRing(c.x, c.y)).Select(c => (c.x, c.y)).ToList();
        return ring.Any(c => b[c.x, c.y] == null) ? ring : new();
    }
    private static bool Beside((int x, int y) a, (int x, int y) b) => Math.Abs(a.x - b.x) + Math.Abs(a.y - b.y) == 1;

    // the part of the snake that some unbuilt ring cell still needs
    private static List<(int x, int y)> Needed(string[,] b)
    {
        var ring = RingLeft(b); int last = GigaLayout.Road.Length - 1;
        while (last >= 0 && !ring.Any(c => Beside(c, GigaLayout.Road[last]))) last--;
        return GigaLayout.Road.Take(last + 1).ToList();
    }

    // Rooms standing on the needed part of the snake while a ring room cannot be placed without it (a looted reward room or Vault goes away by itself)
    public static List<(int x, int y)> Blockers(string[,] b)
    {
        var needed = Needed(b);
        if (!RingLeft(b).Any(c => b[c.x, c.y] == null && !TemplePlanner.CanPlace(b, GigaLayout.Base(GigaLayout.At(GigaLayout.Core, c.x, c.y).room), c.x, c.y, null))) return new();
        return needed.Where(c => b[c.x, c.y] != null && !TemplePlanner.IsPath(b[c.x, c.y]) && !Leaves(b[c.x, c.y])).ToList();
    }
    private static bool Leaves(string id) => id == "Vault" || id.EndsWith("Reward") || id.StartsWith("Biome");

    // no room may be placed here for now
    public static HashSet<(int, int)> Reserved(string[,] b) => Needed(b).Concat(Steps(b).Select(s => s.cell)).Where(c => b[c.x, c.y] == null).ToHashSet();

    // The Path tiles still to lay, in order; from = the tile each one continues.
    public static List<((int x, int y) cell, (int x, int y) from)> Steps(string[,] b)
    {
        var steps = new List<((int x, int y) cell, (int x, int y) from)>(); var net = new HashSet<(int, int)> { (0, 4) };
        void Grow() // every Path that already hangs on the network
        {
            var q = new Queue<(int x, int y)>(net.Select(n => (n.Item1, n.Item2)));
            while (q.Count > 0) { var c = q.Dequeue(); foreach (var d in D) { var n = (x: c.x + d.x, y: c.y + d.y); if (In(n.x, n.y) && TemplePlanner.IsPath(b[n.x, n.y]) && net.Add(n)) q.Enqueue(n); } }
        }
        Grow();
        var needed = Needed(b); var ring = RingLeft(b);
        // the first four snake tiles, then the bait road (it has to exist early), then the snake along the unbuilt ring, then the branch for the Architect
        Connect(needed.Take(4)); Connect(GigaLayout.BaitRoad); Connect(needed.Where(r => ring.Any(c => Beside(c, r))));
        if (needed.Count > 0 && b[5, 5] != "Architect") Connect(GigaLayout.ArchitectBranch);
        return steps;

        void Connect(IEnumerable<(int x, int y)> cells)
        {
            var wanted = cells.Where(c => b[c.x, c.y] == null).ToList();
            while (true)
            {
                wanted.RemoveAll(c => net.Contains(c)); if (wanted.Count == 0) return;
                var (cost, prev) = Ways(); var goal = wanted.OrderBy(c => cost.TryGetValue(c, out var v) ? Math.Round(v, 3) : 99).First(); // stable: ties keep the order of the snake
                if (!cost.TryGetValue(goal, out var best) || best > 7) return; // no way, or not worth the cards
                var way = new List<(int x, int y)>(); for (var c = goal; !net.Contains(c); c = prev[c]) way.Add(c); way.Reverse();
                foreach (var c in way)
                {
                    if (b[c.x, c.y] != null && !TemplePlanner.IsPath(b[c.x, c.y])) { wanted.Remove(goal); break; } // a reward room in the way: go on once it is gone
                    if (b[c.x, c.y] == null) steps.Add((c, prev[c]));
                    net.Add(c);
                }
                Grow();
            }
        }

        (Dictionary<(int x, int y), double> cost, Dictionary<(int x, int y), (int x, int y)> prev) Ways()
        {
            var cost = net.ToDictionary(n => (x: n.Item1, y: n.Item2), _ => 0.0); var prev = new Dictionary<(int x, int y), (int x, int y)>(); var closed = new HashSet<(int, int)>();
            while (true)
            {
                var open = cost.Where(k => !closed.Contains(k.Key)).OrderBy(k => k.Value).ThenBy(k => k.Key.x * 9 + k.Key.y).ToList(); if (open.Count == 0) return (cost, prev);
                var c = open[0].Key; closed.Add(c);
                foreach (var d in D)
                {
                    var n = (x: c.x + d.x, y: c.y + d.y); if (!In(n.x, n.y) || Cost(n) is not { } w) continue;
                    if (!cost.TryGetValue(n, out var old) || cost[c] + w < old - 1e-9) { cost[n] = cost[c] + w; prev[n] = c; }
                }
            }
        }

        double? Cost((int x, int y) c)
        {
            var id = b[c.x, c.y];
            if (id != null) return TemplePlanner.IsPath(id) ? 0.1 : Leaves(id) ? 2 : null;
            if (needed.Contains(c) || GigaLayout.BaitRoad.Contains(c)) return 1;
            if (GigaLayout.BaitSlots.Contains(c)) return 3;
            if (GigaLayout.At(GigaLayout.Core, c.x, c.y).room != null) return IsRing(c.x, c.y) ? 4 : 1.7; // the tile has to go again before the room can be built
            return GigaLayout.At(GigaLayout.Full, c.x, c.y).room != null ? 1.3 : 1.2;
        }
    }
}
