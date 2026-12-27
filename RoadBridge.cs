using System;
using System.Collections.Generic;
using System.Linq;

namespace Temple;

// Atziri Rush: closes the last gap of the road with rooms (hand cards and "add Room" medallions) when no Path card can go on. Only a plan that
// opens the Royal Access Chamber AND Atziri's door is returned; a part of the way would only waste the medallions. Game-free, so it can be tested.
public static class RoadBridge
{
    private static readonly (int x, int y)[] D = { (-1, 0), (1, 0), (0, -1), (0, 1) };
    private static readonly (int x, int y) Door = (8, 4); // the cell in front of Atziri's Chamber
    private const int MaxNodes = 6000;
    private static bool In(int x, int y) => x is >= 0 and < 9 && y is >= 0 and < 9;

    private static (int x, int y)? Chamber(string[,] b)
    {
        for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++) if (b[x, y] == "AccessChamber") return (x, y);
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

    // null = the gap cannot be closed with these cards
    public static List<TemplePlanner.Move> Plan(string[,] board, List<TemplePlanner.Card> cards, Func<int, int, bool> blocked, Func<TemplePlanner.Card, int, int, bool> first)
    {
        if (Chamber(board) == null) return null; // the Architect comes first
        var usable = cards.Where(c => c.Room is not ("Path" or "SacrificialChamber")).OrderBy(c => c.MedSlot).ToList(); // hand cards before medallions
        if (usable.Count == 0) return null;
        List<TemplePlanner.Move> best = null;
        foreach (var atziriFirst in new[] { true, false })
        {
            var b = (string[,])board.Clone(); var left = usable.ToList(); var moves = new List<TemplePlanner.Move>();
            if (Leg(b, left, moves, atziriFirst, blocked, first) && Leg(b, left, moves, !atziriFirst, blocked, first)
                && AtziriOpen(b) && ChamberOpen(b) && moves.Count > 0 && (best == null || moves.Count < best.Count)) best = moves;
        }
        return best;
    }

    private static bool Leg(string[,] b, List<TemplePlanner.Card> left, List<TemplePlanner.Move> moves, bool atziri, Func<int, int, bool> blocked, Func<TemplePlanner.Card, int, int, bool> first)
    {
        bool Done(string[,] q) => atziri ? AtziriOpen(q) : ChamberOpen(q);
        if (Done(b)) return true;
        var goals = new List<(int x, int y)>();
        if (atziri) goals.Add(Door); else { var c = Chamber(b).Value; goals.AddRange(D.Select(d => (c.x + d.x, c.y + d.y)).Where(n => In(n.Item1, n.Item2))); }
        goals.RemoveAll(g => b[g.x, g.y] != null); if (goals.Count == 0) return false;
        int Dist((int x, int y) c) => goals.Min(g => Math.Abs(g.x - c.x) + Math.Abs(g.y - c.y));

        int nodes = 0; List<(TemplePlanner.Card card, int x, int y, string[,] after)> found = null;
        var stack = new List<(TemplePlanner.Card card, int x, int y, string[,] after)>();
        bool Search(string[,] q, int rest, HashSet<(int, int)> from)
        {
            if (++nodes > MaxNodes) return false;
            var net = TemplePlanner.Reached(q);
            var cells = from.SelectMany(n => D.Select(d => (x: n.Item1 + d.x, y: n.Item2 + d.y))).Distinct()
                .Where(c => In(c.x, c.y) && q[c.x, c.y] == null && !blocked(c.x, c.y) && Dist(c) <= rest - 1).OrderBy(Dist).ToList();
            foreach (var c in cells)
            {
                var tried = new HashSet<string>();
                foreach (var card in left)
                {
                    if (stack.Any(s => s.card == card) || !tried.Add(card.Room)) continue;
                    if (!TemplePlanner.CanPlace(q, card.Room, c.x, c.y, null) || card.Room == "ViperSpymaster" && TemplePlanner.SpyWasted(q)) continue;
                    if (moves.Count + stack.Count == 0 && !first(card, c.x, c.y)) continue;
                    var after = (string[,])q.Clone(); after[c.x, c.y] = card.Room; TemplePlanner.ApplyConversions(after);
                    var now = TemplePlanner.Reached(after); if (!now.Contains(c) || net.Any(n => !now.Contains(n))) continue; // not connected, or it cuts something off
                    stack.Add((card, c.x, c.y, after));
                    if (Done(after)) { found = stack.ToList(); return true; }
                    if (rest > 1 && Search(after, rest - 1, now.Where(n => !net.Contains(n)).ToHashSet())) return true;
                    stack.RemoveAt(stack.Count - 1);
                }
            }
            return false;
        }

        var start = TemplePlanner.Reached(b);
        for (int len = 1; len <= Math.Min(left.Count, 8) && found == null && nodes <= MaxNodes; len++) { stack.Clear(); Search(b, len, start); }
        if (found == null) return false;
        foreach (var s in found)
        {
            moves.Add(new TemplePlanner.Move { Card = s.card, X = s.x, Y = s.y, Delta = 1, Why = $"closes the road to {(atziri ? "Atziri" : "the Royal Access Chamber")}" });
            left.Remove(s.card);
        }
        Array.Copy(found[^1].after, b, b.Length); return true;
    }
}
