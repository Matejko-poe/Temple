using System;
using System.Collections.Generic;
using System.Linq;

namespace Temple;

// Hand cards the giga blueprint cannot take now are not wasted: they go on cells the blueprint never uses (loot in this run, and something
// that may be lost at a close instead of the plan). A Vault may also stand on a cell the plan needs only much later: once looted it always
// vanishes at the close. No extra may make a blueprint room unplaceable. Game-free, so it can be tested outside the HUD.
public static class GigaExtras
{
    private static readonly (int x, int y)[] D = { (-1, 0), (1, 0), (0, -1), (0, 1) };
    private static string At(string[,] b, int x, int y) => x is >= 0 and < 9 && y is >= 0 and < 9 ? b[x, y] : null;

    private static HashSet<(int, int)> Open(string[,] b, string[] layout)
    {
        var set = new HashSet<(int, int)>();
        foreach (var c in GigaLayout.Cells(layout)) if (TemplePlanner.CanPlace(b, GigaLayout.Base(c.room), c.x, c.y, null)) set.Add((c.x, c.y));
        return set;
    }

    // Paths of the temporary snake stand on cells that become rooms later: a room placed beside them must not make those unplaceable either
    private static string[,] WithoutSnake(string[,] b, string[] layout)
    {
        var v = (string[,])b.Clone();
        foreach (var c in GigaLayout.Cells(layout)) if (TemplePlanner.IsPath(v[c.x, c.y])) v[c.x, c.y] = null;
        return v;
    }

    // the free cells of the plan that stay empty even with every card in hand
    private static HashSet<(int, int)> Unreachable(string[,] board, string[] layout)
    {
        var b = (string[,])board.Clone(); var left = GigaLayout.Cells(layout).Where(c => b[c.x, c.y] == null).ToList();
        for (bool progress = true; progress;)
        {
            progress = false;
            for (int i = 0; i < left.Count; i++)
            {
                var c = left[i]; if (!TemplePlanner.CanPlace(b, GigaLayout.Base(c.room), c.x, c.y, null)) continue;
                b[c.x, c.y] = GigaLayout.Base(c.room); TemplePlanner.ApplyConversions(b); left.RemoveAt(i--); progress = true;
            }
        }
        return left.Select(c => (c.x, c.y)).ToHashSet();
    }

    // A room of the plan loses its cell for good (e.g. a Synth Lab beside a Garrison that touches an Armoury). A cell that opens again
    // once its other neighbours stand does not count.
    private static bool Blocks(string[,] before, string[,] after, int x, int y)
    {
        foreach (var layout in new[] { GigaLayout.Core, GigaLayout.Full })
            foreach (var (a, b) in new[] { (before, after), (WithoutSnake(before, layout), WithoutSnake(after, layout)) })
            {
                var lost = Open(a, layout); lost.Remove((x, y)); if (lost.Count == 0) continue;
                lost.ExceptWith(Open(b, layout)); if (lost.Count == 0) continue;
                lost.IntersectWith(Unreachable(b, layout)); if (lost.Count == 0) continue;
                lost.ExceptWith(Unreachable(a, layout)); if (lost.Count > 0) return true;
            }
        return false;
    }

    // a room outside the plan (bait) that neither converts nor blocks a room of the plan
    public static bool Harmless(string[,] work, string room, int x, int y)
    {
        var after = (string[,])work.Clone(); after[x, y] = room; TemplePlanner.ApplyConversions(after);
        return !Changes(work, after, x, y) && !Blocks(work, after, x, y);
    }

    // The blueprint rooms these cards can build now, in building order. first = the game's own answer for the very first placement.
    public static List<TemplePlanner.Move> Blueprint(string[,] work, List<TemplePlanner.Card> cards, string[] layout, Func<int, int, bool> blocked, Func<TemplePlanner.Card, int, int, bool> first)
    {
        var moves = new List<TemplePlanner.Move>(); var targets = GigaLayout.Cells(layout).ToList();
        for (bool progress = true; progress && moves.Count < 8;)
        {
            progress = false;
            foreach (var t in targets)
            {
                if (work[t.x, t.y] != null || blocked(t.x, t.y)) continue;
                var card = cards.FirstOrDefault(c => c.Room == GigaLayout.Base(t.room));
                if (card == null || !TemplePlanner.CanPlace(work, card.Room, t.x, t.y, null) || card.Room == "ViperSpymaster" && TemplePlanner.SpyWasted(work)) continue;
                if (moves.Count == 0 && !first(card, t.x, t.y)) continue;
                var after = (string[,])work.Clone(); after[t.x, t.y] = card.Room; TemplePlanner.ApplyConversions(after);
                if (Blocks(work, after, t.x, t.y)) continue; // another room of the plan has to be built before this one
                Array.Copy(after, work, after.Length); cards.Remove(card);
                moves.Add(new TemplePlanner.Move { Card = card, X = t.x, Y = t.y, Delta = 1, Why = $"blueprint: {TemplePlanner.ShortName(t.room)} T{t.tier}" });
                progress = true; break;
            }
        }
        return moves;
    }

    // a room of the plan becomes something else than planned (also a Garrison that should turn Transcendent later and would turn Legion now)
    private static bool Changes(string[,] before, string[,] after, int x, int y)
    {
        for (int i = 0; i < 9; i++)
            for (int j = 0; j < 9; j++)
            {
                if ((i, j) == (x, y) || before[i, j] == null || before[i, j] == after[i, j]) continue;
                var room = GigaLayout.At(GigaLayout.Full, i, j).room;
                if (room != null && GigaLayout.Base(before[i, j]) == GigaLayout.Base(room) && after[i, j] != room) return true;
            }
        return false;
    }

    public static List<TemplePlanner.Move> Plan(string[,] work, List<TemplePlanner.Card> cards, Func<int, int, bool> blocked)
    {
        var moves = new List<TemplePlanner.Move>();
        var core = GigaLayout.Cells(GigaLayout.Core).Select(c => (c.x, c.y)).ToHashSet(); var full = GigaLayout.Cells(GigaLayout.Full).Select(c => (c.x, c.y)).ToHashSet();
        var road = GigaLayout.Road.Concat(GigaLayout.ArchitectBranch).Concat(GigaLayout.BaitRoad).ToHashSet();
        // a second Spymaster is killed by the one of the blueprint, which rises a tier: only useful while that one is below T3
        bool spyBuilt = GigaLayout.Cells(GigaLayout.Core).Where(c => c.room == "ViperSpymaster").All(c => work[c.x, c.y] == "ViperSpymaster");
        int Order(string r) => r == "ViperSpymaster" ? 0 : r == "Garrison" ? 1 : r == "Vault" ? 3 : 2; // a Garrison beside a Spymaster becomes a Legion Barracks
        foreach (var card in cards.Where(c => c.MedSlot < 0 && c.Room is not ("Path" or "SacrificialChamber") && (c.Room != "ViperSpymaster" || spyBuilt)).OrderBy(c => Order(c.Room)).ToList())
        {
            if (card.Room == "ViperSpymaster" && TemplePlanner.SpyWasted(work)) continue;
            (int x, int y)? best = null; int bestScore = int.MinValue;
            for (int x = 0; x < 9; x++)
                for (int y = 0; y < 9; y++)
                {
                    if (work[x, y] != null || core.Contains((x, y)) || road.Contains((x, y)) || blocked(x, y)) continue;
                    bool later = full.Contains((x, y)); if (later && card.Room != "Vault") continue;
                    if (!TemplePlanner.CanPlace(work, card.Room, x, y, null)) continue;
                    var after = (string[,])work.Clone(); after[x, y] = card.Room; TemplePlanner.ApplyConversions(after);
                    if (Changes(work, after, x, y)) continue; // e.g. a Synth Lab would turn a Legion Barracks of the plan into Transcendent Barracks
                    if (Blocks(work, after, x, y)) continue; // it would block the plan
                    int near = 0, helps = 0;
                    foreach (var (dx, dy) in D) { var n = At(work, x + dx, y + dy); if (n == null) continue; near++; if (!TemplePlanner.IsPath(n) && TemplePlanner.Connects(card.Room, n)) helps++; }
                    int score = helps * 4 - near - (later ? 3 : 0);
                    if (score > bestScore) { bestScore = score; best = (x, y); }
                }
            if (best == null) continue;
            work[best.Value.x, best.Value.y] = card.Room; TemplePlanner.ApplyConversions(work); cards.Remove(card);
            moves.Add(new TemplePlanner.Move { Card = card, X = best.Value.x, Y = best.Value.y, Delta = 1, Why = card.Room == "Vault" ? "extra: loot it in this run, it vanishes at the close" : card.Room == "ViperSpymaster" ? "extra: the Spymaster of the blueprint kills it and rises a tier" : "extra: outside the blueprint, pays in this run and may be lost instead of the plan" });
        }
        return moves;
    }
}
