using System;
using System.Collections.Generic;
using System.Linq;

namespace Temple;

// The master plan: what should stand on every cell at the end, for the active farm goal. No game dependencies.
// It grows from the board as it is: planned cells are kept while they stay buildable (the plan must not flip between turns), and the
// free places are filled one room at a time with the most valuable room the rules allow - so there is always a legal build order.
// Weights of TemplePlanner decide the value; every further copy of a room type counts less, so the plan stays mixed.
public static class TempleMaster
{
    public static readonly string[] Pool =
    {
        "Garrison", "Commander", "Armoury", "Smithy", "Generator", "ViperSpymaster", "SynthfleshLab", "FleshSurgeon",
        "GolemWorks", "AlchemyLab", "Thaumaturge", "Corruption", "SacrificialChamber", "Vault",
    };

    // Smithy farm: a fixed comb - Path along the middle row, Smithies on both sides of it, Golem Works behind every Smithy, two
    // Generators (each with a Thaumaturge behind it for tier II and a longer range). Cell (x, y) -> room.
    public static readonly (int x, int y)[] SmithyPaths = { (1, 4), (2, 4), (3, 4), (4, 4), (5, 4), (6, 4), (7, 4) };
    public static Dictionary<(int, int), string> SmithyComb()
    {
        var d = new Dictionary<(int, int), string> { [(2, 3)] = "Generator", [(2, 2)] = "Thaumaturge", [(6, 5)] = "Generator", [(6, 6)] = "Thaumaturge" };
        foreach (var (row, back) in new[] { (3, 2), (5, 6) })
            for (int x = 1; x <= 7; x++)
                if (!d.ContainsKey((x, row))) { d[(x, row)] = "Smithy"; d[(x, back)] = "GolemWorks"; }
        return d;
    }

    // Limb upgrades: two Synth Labs on opposite sides of the middle row, three Flesh Surgeons around each, and one Generator (with a
    // Thaumaturge behind it) that powers both. Clusters whose Synth Lab cell is taken by another room are left out.
    public static Dictionary<(int, int), string> LimbLayout(string[,] board)
    {
        var d = new Dictionary<(int, int), string> { [(4, 3)] = "Generator", [(4, 2)] = "Thaumaturge" };
        foreach (var (x, y, back) in new[] { (2, 3, 2), (5, 5, 6) })
        {
            if (Room(board[x, y]) && board[x, y] != "SynthfleshLab") continue;
            d[(x, y)] = "SynthfleshLab"; d[(x - 1, y)] = d[(x + 1, y)] = d[(x, back)] = "FleshSurgeon";
        }
        return d;
    }

    /// Limb upgrades: "add Room" medallions, used only when they give more device uses at once. Returns the moves in order, without spare ones.
    public static List<TemplePlanner.Move> LimbMedallions(string[,] board, List<TemplePlanner.Card> medallions, ISet<(int, int)> reserved)
    {
        var none = new List<TemplePlanner.Move>(); int now = TemplePlanner.LimbUses(board); if (medallions.Count == 0 || now >= 4) return none;
        var moves = TemplePlanner.Plan(board, medallions, reserved, 6);
        if (TemplePlanner.LimbUses(TemplePlanner.Apply(board, moves)) <= now) return none;
        for (int i = moves.Count - 1; i >= 0; i--)
        {
            var fewer = moves.Where((_, k) => k != i).ToList();
            if (Legal(board, fewer, reserved) && TemplePlanner.LimbUses(TemplePlanner.Apply(board, fewer)) >= Math.Min(4, TemplePlanner.LimbUses(TemplePlanner.Apply(board, moves)))) moves = fewer;
        }
        return moves;
    }
    private static bool Legal(string[,] board, List<TemplePlanner.Move> moves, ISet<(int, int)> reserved)
    {
        var b = (string[,])board.Clone();
        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            if (!TemplePlanner.CanPlace(b, m.Card.Room, m.X, m.Y, reserved) || i == 0 && TemplePlanner.FirstMove != null && !TemplePlanner.FirstMove(m.Card, m.X, m.Y)) return false;
            b[m.X, m.Y] = m.Card.Room; TemplePlanner.ApplyConversions(b);
        }
        return true;
    }

    // keeps the plan mixed where Value() itself does not fade the copies enough
    private static double Fade(string room, int copies) => copies < 3 || TemplePlanner.DupFactor < 0.8 && !(room == "Smithy" && TemplePlanner.Goal == TemplePlanner.SmithyGoal) ? 1 : Math.Pow(0.8, copies - 2);
    private static bool Room(string id) => id != null && id != "Nothing" && !TemplePlanner.IsPath(id);

    /// board = what stands now, paths = cells that will be Path, previous = the last plan (kept where possible), target = rooms to aim for.
    /// Returns the planned cells that are still empty on the board, with the room to build there.
    public static Dictionary<(int, int), string> Build(string[,] board, IEnumerable<(int x, int y)> paths, Dictionary<(int, int), string> previous, int target)
    {
        var b = (string[,])board.Clone();
        foreach (var (x, y) in paths) if (b[x, y] == null) b[x, y] = "Path";
        var plan = new Dictionary<(int, int), string>();
        var count = new Dictionary<string, int>(); int rooms = 0;
        foreach (var r in b) if (Room(r)) { rooms++; count[r] = count.GetValueOrDefault(r) + 1; }

        void Put((int x, int y) c, string room)
        {
            b[c.x, c.y] = room; TemplePlanner.ApplyConversions(b); plan[c] = room;
            rooms++; count[room] = count.GetValueOrDefault(room) + 1;
        }

        // 1) keep what was planned, in any order the rules accept
        var keep = previous == null ? new List<KeyValuePair<(int, int), string>>() : previous.Where(k => b[k.Key.Item1, k.Key.Item2] == null && !(k.Value == "ViperSpymaster" && TemplePlanner.SpyWasted(b))).OrderBy(k => k.Key).ToList();
        for (bool progress = true; progress;)
        {
            progress = false;
            for (int i = 0; i < keep.Count; i++)
            {
                var (c, room) = (keep[i].Key, keep[i].Value);
                if (!TemplePlanner.CanPlace(b, room, c.Item1, c.Item2, null)) continue;
                Put(c, room); keep.RemoveAt(i--); progress = true;
            }
        }
        foreach (var k in keep) plan[k.Key] = k.Value; // not buildable yet (needs a neighbour that comes later): stays planned
        // 2) fill the rest greedily
        while (rooms < target)
        {
            double baseValue = TemplePlanner.Value(b), best = 1e-9; (int x, int y) cell = default; string pick = null;
            for (int x = 0; x < 9; x++)
                for (int y = 0; y < 9; y++)
                {
                    if (b[x, y] != null || plan.ContainsKey((x, y))) continue;
                    foreach (var room in Pool)
                    {
                        if (room == "ViperSpymaster" && TemplePlanner.SpyWasted(b)) continue;
                        if (!TemplePlanner.CanPlace(b, room, x, y, null)) continue;
                        var nb = (string[,])b.Clone(); nb[x, y] = room;
                        double gain = (TemplePlanner.Value(nb) - baseValue) * Fade(room, count.GetValueOrDefault(room)) - 0.01 * (x + Math.Abs(y - 4)); // near the Entrance first
                        if (gain > best) { best = gain; cell = (x, y); pick = room; }
                    }
                }
            if (pick == null) break;
            Put(cell, pick);
        }
        return plan;
    }
}
