using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using ExileCore2.PoEMemory;

namespace Temple;

// Guides every farm goal except Giga Temple (which has its own blueprint) from the master plan (MasterPlan.cs): where the Paths go,
// which room belongs on which cell, and which card of the hand to put where. The plan is stored per goal, so it survives reloads.
public partial class Temple
{
    private const int MasterRooms = 36;
    private readonly Dictionary<string, Dictionary<(int, int), string>> _masterByGoal = new(); private bool _masterLoaded; private string _masterKey = "", _masterSaved = "";
    private Dictionary<(int, int), string> _master = new(); private List<string> _masterKeep = new();
    private string MasterFile => Path.Combine(DirectoryFullName, "master_plan.tsv");
    private bool RoadGoal => Settings.FarmGoal.Value.StartsWith("Atziri");

    // Paths of the master plan: the Smithy comb, otherwise the straight row from the Entrance. Atziri goals use their own road instead.
    private IEnumerable<(int x, int y)> MasterPaths() => SmithyFarm ? TempleMaster.SmithyPaths : Enumerable.Range(1, 7).Select(x => (x, 4));

    // Path steps of the non-Atziri goals: every planned Path cell that is still empty, ordered so each one touches what is already there.
    private List<RouteStep> MasterPathSteps()
    {
        var steps = new List<RouteStep>(); var want = MasterPaths().Where(c => OccupantAt(c.x, c.y) == null).ToList();
        var network = new HashSet<(int, int)>(_roomIds.Where(k => k.Value is "Path" or "PoweredPath" or "Entrance").Select(k => k.Key));
        var planned = new HashSet<(int, int)>(network); planned.UnionWith(want);
        for (bool progress = true; progress;)
        {
            progress = false;
            foreach (var c in want)
            {
                if (network.Contains(c) || !Enumerable.Range(0, 4).Any(d => network.Contains((c.x + DX[d], c.y + DY[d])))) continue;
                var doors = new HashSet<string>();
                for (int d = 0; d < 4; d++) if (planned.Contains((c.x + DX[d], c.y + DY[d]))) doors.Add(NAZWA_DRZWI[d]);
                steps.Add(new RouteStep { X = c.x, Y = c.y, Target = "plan", Doors = doors, Text = DescribeCard(doors) });
                network.Add(c); progress = true;
            }
        }
        return steps;
    }

    private void UpdateMaster(string[,] board, IEnumerable<(int x, int y)> paths)
    {
        var goal = Settings.FarmGoal.Value;
        if (!_masterLoaded) { _masterLoaded = true; LoadMaster(); }
        var cells = paths.ToList();
        var key = goal + "|" + TemplePlanner.OverridesVersion + "|" + TemplePlanner.DupFactor + "|" + TemplePlanner.MaxTier + "|" + string.Join(",", cells) + "|" + string.Join(",", _roomIds.OrderBy(k => k.Key).Where(k => k.Value != "Nothing").Select(k => $"{k.Key}{k.Value}"));
        if (key == _masterKey) return; _masterKey = key;
        if (!_masterByGoal.TryGetValue(goal, out var previous)) previous = SmithyFarm ? TempleMaster.SmithyComb() : LimbFarm ? TempleMaster.LimbLayout(board) : null;
        int built = _roomIds.Values.Count(v => v != "Nothing" && !TemplePlanner.IsPath(v));
        _master = TempleMaster.Build(board, cells, previous, Math.Max(MasterRooms, built + 10)); // a big temple still gets a next stage
        _masterByGoal[goal] = _master; SaveMaster();
    }

    // The best placements for this hand. A planned cell gets a small bonus, so cards drift towards the plan but are never held back for it
    // (simulation: reserving planned cells wasted 29-61% of the cards; a soft preference keeps the same temple value). Path cells stay free.
    private List<TemplePlanner.Move> MasterMoves(string[,] board, List<TemplePlanner.Card> cards, HashSet<(int, int)> reserved, IEnumerable<(int x, int y)> paths)
    {
        var pathCells = paths.ToList(); UpdateMaster(board, pathCells);
        var keepFree = new HashSet<(int, int)>(reserved); keepFree.UnionWith(pathCells);
        List<TemplePlanner.Move> moves;
        TemplePlanner.Preferred = _master; TemplePlanner.PlanBonus = SmithyFarm || LimbFarm ? 8 : 3;
        try { moves = TemplePlanner.Plan(board, cards.Where(c => c.MedSlot < 0).ToList(), keepFree, 8); }
        finally { TemplePlanner.Preferred = null; }
        foreach (var m in moves)
            if (_master.TryGetValue((m.X, m.Y), out var planned) && planned == m.Card.Room) m.Why = "master plan: " + m.Why;
        if (LimbFarm && moves.Count == 0) // the hand is done: now the medallions, if they give more device uses
        {
            moves = TempleMaster.LimbMedallions(board, cards.Where(c => c.MedSlot >= 0 && c.Room is ("FleshSurgeon" or "SynthfleshLab" or "Generator")).ToList(), keepFree);
            foreach (var m in moves) m.Why = "medallion for a limb upgrade: " + m.Why;
        }
        var used = moves.Select(m => m.Card).ToHashSet();
        _masterKeep = cards.Where(c => c.MedSlot < 0 && !used.Contains(c)).Select(c => c.Text).ToList();
        return moves;
    }

    private void DrawMaster(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        foreach (var p in _master)
        {
            var (x, y) = p.Key; if (OccupantAt(x, y) != null) continue;
            var el = grid.GetChildAtIndex(x * 9 + y); if (el == null) continue;
            var r = el.GetClientRectCache; var text = GigaShort(p.Value); var size = Graphics.MeasureText(text);
            Graphics.DrawTextWithBackground(text, new Vector2(r.X + r.Width / 2, r.Y + r.Height / 2) - size / 2, Color.Black, Color.FromArgb(_moves.Any(m => m.X == x && m.Y == y) ? 255 : 110, 150, 210, 255));
        }
        DrawSacrifice(grid);
        int built = _roomIds.Values.Count(v => v != "Nothing" && !TemplePlanner.IsPath(v));
        _hud.Add(($"MASTER PLAN ({Settings.FarmGoal.Value}): {built} rooms built, {_master.Keys.Count(c => OccupantAt(c.Item1, c.Item2) == null)} still to build, {_route.Count} Path to lay", Color.FromArgb(255, 150, 210, 255)));
        var now = _route.Count > 0 && !_routeBlocked && PathCardsInHand(panel) > 0 ? $"lay Path on A1 ({_route[0].X},{_route[0].Y})"
                : _moves.Count > 0 ? $"step 1: \"{_moves[0].Card.Text}\" on ({_moves[0].X},{_moves[0].Y})"
                : "nothing left for this hand - use the medallions shown, then press RUN TEMPLE";
        _hud.Add(($"NOW: {now}", Color.Gold));
        if (_masterKeep.Count > 0) _hud.Add(($"No place that improves the temple for: {string.Join(", ", _masterKeep)} - leave it.", Color.Gray));
    }

    private void LoadMaster()
    {
        try
        {
            if (!File.Exists(MasterFile)) return;
            foreach (var line in File.ReadAllLines(MasterFile))
            {
                var p = line.Split('\t'); if (p.Length < 4) continue;
                if (!_masterByGoal.TryGetValue(p[0], out var d)) _masterByGoal[p[0]] = d = new();
                d[(int.Parse(p[1], CultureInfo.InvariantCulture), int.Parse(p[2], CultureInfo.InvariantCulture))] = p[3];
            }
        }
        catch { }
    }
    private void SaveMaster()
    {
        var text = string.Join("\n", _masterByGoal.SelectMany(g => g.Value.Select(k => $"{g.Key}\t{k.Key.Item1}\t{k.Key.Item2}\t{k.Value}")));
        if (text == _masterSaved) return; _masterSaved = text;
        try { File.WriteAllText(MasterFile, text); } catch { }
    }
}
