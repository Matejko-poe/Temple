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

    private static HashSet<(int, int)> Open(string[,] b)
    {
        var set = new HashSet<(int, int)>();
        foreach (var layout in new[] { GigaLayout.Core, GigaLayout.Full })
            foreach (var c in GigaLayout.Cells(layout)) if (TemplePlanner.CanPlace(b, GigaLayout.Base(c.room), c.x, c.y, null)) set.Add((c.x, c.y));
        return set;
    }

    private static bool Changes(string[,] before, string[,] after, int x, int y)
    {
        for (int i = 0; i < 9; i++) for (int j = 0; j < 9; j++) if ((i, j) != (x, y) && before[i, j] != after[i, j] && GigaLayout.At(GigaLayout.Full, i, j).room == before[i, j]) return true;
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
            var open = Open(work); (int x, int y)? best = null; int bestScore = int.MinValue;
            for (int x = 0; x < 9; x++)
                for (int y = 0; y < 9; y++)
                {
                    if (work[x, y] != null || core.Contains((x, y)) || road.Contains((x, y)) || blocked(x, y)) continue;
                    bool later = full.Contains((x, y)); if (later && card.Room != "Vault") continue;
                    if (!TemplePlanner.CanPlace(work, card.Room, x, y, null)) continue;
                    var after = (string[,])work.Clone(); after[x, y] = card.Room; TemplePlanner.ApplyConversions(after);
                    if (Changes(work, after, x, y)) continue; // e.g. a Synth Lab would turn a Legion Barracks of the plan into Transcendent Barracks
                    var still = Open(after); if (open.Any(c => c != (x, y) && !still.Contains(c))) continue; // it would block the plan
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
