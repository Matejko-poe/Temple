using System;
using System.Collections.Generic;
using System.Linq;

namespace Temple;

// Atziri Rush: closes the road with Path cards, rooms from the hand and "add Room" medallions together. Only a plan that
// opens the Royal Access Chamber AND Atziri's door is returned; a part of the way would only waste the medallions. Game-free, so it can be tested.
public static class RoadBridge
{
    private static readonly (int x, int y)[] D = { (-1, 0), (1, 0), (0, -1), (0, 1) };
    private static readonly (int x, int y) Door = (8, 4); // the cell in front of Atziri's Chamber
    private const int MaxNodes = 40000;
    private static bool In(int x, int y) => x is >= 0 and < 9 && y is >= 0 and < 9;

    private static (int x, int y)? Chamber(string[,] b)
    {
        foreach (var id in new[] { "AccessChamber", "Architect" }) // while the Architect stands, he is the side goal
            for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++) if (b[x, y] == id) return (x, y);
        return null;
    }

    public static bool AtziriOpen(string[,] b) => TemplePlanner.Reached(b).Contains(Door);

    // a connected Path or room beside the chamber; two standing rooms need a door between them
    public static bool ChamberOpen(string[,] b)
    {
        if (Chamber(b) is not { } c) return false;
        var net = TemplePlanner.Reached(b); var doors = TemplePlanner.Doors;
        foreach (var d in D)
        {
            var n = (x: c.x + d.x, y: c.y + d.y); if (!net.Contains(n)) continue;
            if (TemplePlanner.IsPath(b[n.x, n.y]) || b[n.x, n.y] == "Entrance") return true;
            if (doors == null || !doors.TryGetValue(n, out var there) || !doors.TryGetValue(c, out var here) || there.Contains((-d.x, -d.y)) || here.Contains(d)) return true;
        }
        return false;
    }

    private static readonly (int bit, int dx, int dy)[] Bits = { (1, 0, -1), (2, 1, 0), (4, 0, 1), (8, -1, 0) };

    // the shortest set of placements that opens both, or null. Both goals are searched together, so a card is never spent on one
    // goal in a way that leaves the other impossible, and every placement is re-checked against the board it produces.
    public static List<TemplePlanner.Move> Plan(string[,] board, List<TemplePlanner.Card> cards, Func<int, int, bool> blocked, Func<TemplePlanner.Card, int, int, bool> first)
    {
        if (Chamber(board) == null) return null;
        if (AtziriOpen(board) && ChamberOpen(board)) return null;
        // Path cards first, then hand cards, medallions last
        var usable = cards.Where(c => c.Room != "SacrificialChamber").OrderBy(c => c.Room == "Path" ? 0 : c.MedSlot < 0 ? 1 : 2).ToList();
        int nodes = 0; var stack = new List<TemplePlanner.Move>(); var used = new bool[usable.Count];

        bool Search(string[,] q, int rest, bool strict, Dictionary<string, int> failed)
        {
            if (++nodes > MaxNodes || Need(q, blocked) > rest) return false;
            var key = string.Join(",", q.Cast<string>()) + "|" + string.Join("", used.Select(u => u ? '1' : '0'));
            if (failed.TryGetValue(key, out var had) && had >= rest) return false;
            var net = TemplePlanner.Reached(q);
            var cells = net.SelectMany(n => D.Select(d => (x: n.Item1 + d.x, y: n.Item2 + d.y))).Distinct()
                .Where(c => In(c.x, c.y) && q[c.x, c.y] == null && !blocked(c.x, c.y)).OrderBy(c => Math.Abs(c.x - Door.x) + Math.Abs(c.y - Door.y)).ToList();
            foreach (var c in cells)
            {
                var tried = new HashSet<string>();
                for (int i = 0; i < usable.Count; i++)
                {
                    var card = usable[i];
                    if (used[i] || !Fits(q, card, c.x, c.y)) continue;
                    if (stack.Count == 0 && !first(card, c.x, c.y)) continue;
                    if (!tried.Add(card.Room + card.PathDoors)) continue; // an identical card was already tried here
                    var after = (string[,])q.Clone(); after[c.x, c.y] = card.Room; TemplePlanner.ApplyConversions(after);
                    var now = TemplePlanner.Reached(after); if (!now.Contains(c) || net.Any(n => !now.Contains(n))) continue; // not connected, or it cuts something off
                    bool atziri = AtziriOpen(after), chamber = ChamberOpen(after);
                    if (strict && chamber && !atziri) continue; // the chamber destabilises once accessible: open it last if possible
                    used[i] = true;
                    stack.Add(new TemplePlanner.Move { Card = card, X = c.x, Y = c.y, Delta = 1, Why = "closes the road to Atziri and the Royal Access Chamber" });
                    if (atziri && chamber || rest > 1 && Search(after, rest - 1, strict, failed)) return true;
                    stack.RemoveAt(stack.Count - 1); used[i] = false;
                }
            }
            if (nodes <= MaxNodes) failed[key] = rest;
            return false;
        }

        foreach (var strict in new[] { true, false })
        {
            nodes = 0; var failed = new Dictionary<string, int>();
            for (int len = 1; len <= Math.Min(usable.Count, 10) && nodes <= MaxNodes; len++)
                if (Search(board, len, strict, failed)) return stack;
        }
        return null;
    }

    // a Path card needs one of its own doors on a Path or the Entrance (rule from PathShape.cs); rooms follow the planner's rules
    private static bool Fits(string[,] b, TemplePlanner.Card card, int x, int y) =>
        card.Room == "Path"
            ? Bits.Any(d => (card.PathDoors & d.bit) != 0 && In(x + d.dx, y + d.dy) && TemplePlanner.IsPath(b[x + d.dx, y + d.dy]))
            : TemplePlanner.CanPlace(b, card.Room, x, y, null) && !(card.Room == "ViperSpymaster" && TemplePlanner.SpyWasted(b));

    // fewest empty cells still to fill on the way to either goal (never more than the real number), to cut hopeless branches early
    private static int Need(string[,] b, Func<int, int, bool> blocked)
    {
        var dist = new int[9, 9]; var q = new LinkedList<(int x, int y)>();
        for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++) dist[x, y] = 99;
        foreach (var n in TemplePlanner.Reached(b)) { dist[n.Item1, n.Item2] = 0; q.AddLast((n.Item1, n.Item2)); }
        while (q.Count > 0)
        {
            var c = q.First.Value; q.RemoveFirst();
            foreach (var d in D)
            {
                int x = c.x + d.x, y = c.y + d.y; if (!In(x, y) || b[x, y] == null && blocked(x, y)) continue;
                int w = b[x, y] == null ? 1 : 0, nd = dist[c.x, c.y] + w; if (nd >= dist[x, y]) continue;
                dist[x, y] = nd; if (w == 0) q.AddFirst((x, y)); else q.AddLast((x, y));
            }
        }
        int door = AtziriOpen(b) ? 0 : dist[Door.x, Door.y], side = 0;
        if (!ChamberOpen(b))
        {
            var c = Chamber(b).Value;
            side = D.Where(d => In(c.x + d.x, c.y + d.y)).Min(d => dist[c.x + d.x, c.y + d.y]);
        }
        return Math.Max(door, side);
    }
}
