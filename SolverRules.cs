using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Temple;

// Placement rules known from honorcodes' Temple Solver (an MPL-2.0 project; rules re-written here) that our own data could not test.
// Each one stays on until the game contradicts it: whenever a hand card is selected, every cell where only such a rule says "no" is
// compared with the green cells (Check). Green = contradicted, and that rule switches itself off; not green = one more confirmation.
public static class SolverRules
{
    public class Rule { public string Name; public int Confirmed, Contradicted; public bool On => Contradicted == 0; }
    public static readonly Rule Alternating = new() { Name = "fourth room of an alternating Smithy/Golem or Garrison/Armoury chain" };
    public static readonly Rule SpyFromLegion = new() { Name = "Spymaster cannot grow from a Legion Barracks" };
    public static readonly Rule SpyCommanderChain = new() { Name = "no Spymaster beside a Garrison whose chain has a Commander" };
    // SpyCommanderChain is out: the game accepted a Spymaster beside such a Garrison 2 of 2 times (with a Path next to it)
    public static readonly Rule[] All = { Alternating, SpyFromLegion };

    private static Rule _only; private static bool _off; // used by Check to evaluate the rules one at a time
    // Giga Temple follows a fixed blueprint that some of these rules would forbid: it suspends them and relies on the green cells alone.
    public static bool Suspended;
    private static bool Active(Rule r) => r != SpyCommanderChain && !_off && (_only == null ? r.On && !Suspended : _only == r);

    private static readonly (int x, int y)[] D = { (-1, 0), (1, 0), (0, -1), (0, 1) };
    private static IEnumerable<(int x, int y)> Near(string[,] b, int x, int y)
    {
        foreach (var (dx, dy) in D) { int nx = x + dx, ny = y + dy; if (nx >= 0 && ny >= 0 && nx < 9 && ny < 9 && b[nx, ny] != null && b[nx, ny] != "Nothing") yield return (nx, ny); }
    }

    /// The card is refused on (x,y) whatever else supports it.
    public static bool Veto(string[,] b, string room, int x, int y)
    {
        if (Active(SpyCommanderChain) && room == "ViperSpymaster" && Near(b, x, y).Any(n => b[n.x, n.y] == "Garrison" && ChainHasCommander(b, n))) return true;
        return false;
    }

    /// This neighbour cannot be the one the card attaches to (another one still can).
    public static bool NoSupport(string[,] b, string room, int nx, int ny)
    {
        if (Active(SpyFromLegion) && room == "ViperSpymaster" && b[nx, ny] == "ViperLegionBarracks") return true;
        if (Active(Alternating))
        {
            var pair = room switch { "Smithy" => "GolemWorks", "GolemWorks" => "Smithy", "Garrison" => "Armoury", "Armoury" => "Garrison", _ => null };
            if (pair != null && b[nx, ny] == pair && Near(b, nx, ny).Any(m => b[m.x, m.y] == room && Near(b, m.x, m.y).Any(e => e != (nx, ny) && b[e.x, e.y] == pair))) return true;
        }
        return false;
    }

    private static bool ChainHasCommander(string[,] b, (int x, int y) start)
    {
        var seen = new HashSet<(int, int)> { start }; var q = new Queue<(int x, int y)>(); q.Enqueue(start);
        while (q.Count > 0)
        {
            var p = q.Dequeue(); if (b[p.x, p.y] == "Commander") return true;
            foreach (var n in Near(b, p.x, p.y)) if (!TemplePlanner.IsPath(b[n.x, n.y]) && TemplePlanner.Connects(b[p.x, p.y], b[n.x, n.y]) && seen.Add(n)) q.Enqueue(n);
        }
        return false;
    }

    /// Compares the rules with the game for one empty cell of the selected card. Returns the rule the game has just contradicted (or null).
    public static Rule Check(string[,] b, string room, int x, int y, bool green)
    {
        _off = true; bool baseline = TemplePlanner.CanPlace(b, room, x, y, null); _off = false;
        if (!baseline) return null;
        Rule broken = null;
        foreach (var r in All)
        {
            _only = r; bool allowed = TemplePlanner.CanPlace(b, room, x, y, null); _only = null;
            if (allowed) continue;
            if (!green) r.Confirmed++; else { if (r.On) broken = r; r.Contradicted++; }
        }
        return broken;
    }

    public static void Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return;
            foreach (var line in File.ReadAllLines(file))
            {
                var p = line.Split('\t'); var r = All.FirstOrDefault(q => q.Name == p[0]);
                if (r != null && p.Length >= 3) { int.TryParse(p[1], out r.Confirmed); int.TryParse(p[2], out r.Contradicted); }
            }
        }
        catch { }
    }
    public static void Save(string file)
    {
        try { File.WriteAllLines(file, All.Select(r => $"{r.Name}\t{r.Confirmed}\t{r.Contradicted}")); } catch { }
    }
}
