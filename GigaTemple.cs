using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using ExileCore2.PoEMemory;

namespace Temple;

// "Giga Temple" farm goal: build the fixed blueprint of GigaLayout.cs instead of optimising. Road first, then the Smithy / Golem Works ring,
// then the 37-room temple, then the expansion to the full layout. The planner's moves and the road are replaced; auto-place works unchanged.
public partial class Temple
{
    public const string GigaGoal = "Giga Temple (blueprint)";
    private bool Giga => Settings.FarmGoal.Value == GigaGoal;
    private string _gigaStage = "";

    private string OccupantAt(int x, int y) => _roomIds.TryGetValue((x, y), out var id) && id != null && id != "Nothing" ? id : null;
    private static bool Fits(string occupant, string target) => occupant != null && GigaLayout.Base(occupant) == GigaLayout.Base(target);
    private bool GigaDone(int x, int y, string target) => Fits(OccupantAt(x, y), target) || Fits(OccupantAt(x, y), GigaLayout.At(GigaLayout.Full, x, y).room);
    private bool GigaCoreBuilt() => GigaLayout.Cells(GigaLayout.Core).All(c => GigaDone(c.x, c.y, c.room));
    private bool GigaRingBuilt() => GigaLayout.Cells(GigaLayout.Core).Where(c => c.x == 8 || c.y == 8).All(c => GigaDone(c.x, c.y, c.room));
    private string[] GigaTargets() => GigaCoreBuilt() ? GigaLayout.Full : GigaLayout.Core;

    // The temporary Path snake, only while the ring still has holes. A cell that already holds anything counts as part of the road.
    private List<RouteStep> GigaRoad()
    {
        var steps = new List<RouteStep>();
        var snake = new List<(int x, int y)>();
        if (!GigaRingBuilt() && !GigaCoreBuilt())
        {
            // only as far as an unbuilt ring cell still needs it (unless the road also has to pull the Architect over)
            var ring = GigaLayout.Cells(GigaLayout.Core).Where(c => (c.x == 8 || c.y == 8) && !GigaDone(c.x, c.y, c.room)).ToList();
            bool arch = OccupantAt(5, 5) == "Architect";
            int last = GigaLayout.Road.Length - 1;
            if (arch) while (last >= 0 && !ring.Any(c => Math.Abs(c.x - GigaLayout.Road[last].x) + Math.Abs(c.y - GigaLayout.Road[last].y) == 1)) last--;
            snake.AddRange(GigaLayout.Road.Take(last + 1));
            if (!arch) snake.AddRange(GigaLayout.ArchitectBranch);
        }
        // the first four snake tiles, then the bait road (it has to exist early), then the rest of the snake
        var cells = snake.Take(4).Concat(GigaLayout.BaitRoad).Concat(snake.Skip(4)).ToList();
        var network = new List<(int x, int y)> { (0, 4) }; network.AddRange(cells);
        foreach (var (x, y) in cells)
        {
            if (OccupantAt(x, y) != null) continue;
            var doors = new HashSet<string>();
            for (int d = 0; d < 4; d++) if (network.Contains((x + DX[d], y + DY[d]))) doors.Add(NAZWA_DRZWI[d]);
            steps.Add(new RouteStep { X = x, Y = y, Target = "snake", Doors = doors, Text = DescribeCard(doors) });
        }
        return steps;
    }

    private void GigaPlan(string[,] board, List<TemplePlanner.Card> cards, bool hasBoost)
    {
        SolverRules.Suspended = true;
        try { GigaPlanMoves(board, cards, hasBoost); }
        finally { SolverRules.Suspended = false; }
    }

    private void GigaPlanMoves(string[,] board, List<TemplePlanner.Card> cards, bool hasBoost)
    {
        var layout = GigaTargets(); var targets = GigaLayout.Cells(layout).ToList();
        var work = (string[,])board.Clone(); var left = cards.OrderBy(c => c.MedSlot).ToList(); // hand cards before medallions
        _moves = new();
        for (bool progress = true; progress && _moves.Count < 8;)
        {
            progress = false;
            foreach (var t in targets)
            {
                if (work[t.x, t.y] != null || OccupantAt(t.x, t.y) != null || _blockedCells.Contains((t.x, t.y))) continue;
                var card = left.FirstOrDefault(c => c.Room == GigaLayout.Base(t.room));
                if (card == null || !TemplePlanner.CanPlace(work, card.Room, t.x, t.y, null) || card.Room == "ViperSpymaster" && TemplePlanner.SpyWasted(work)) continue;
                if (_moves.Count == 0 && !OracleAllows(card, t.x, t.y)) continue;
                work[t.x, t.y] = card.Room; TemplePlanner.ApplyConversions(work); left.Remove(card);
                _moves.Add(new TemplePlanner.Move { Card = card, X = t.x, Y = t.y, Delta = 1, Why = $"blueprint: {TemplePlanner.ShortName(t.room)} T{t.tier}" });
                progress = true; break;
            }
        }
        // leftover hand cards become bait: nothing in the blueprint can take them now, so they go to the dead ends on the left
        foreach (var (x, y) in GigaLayout.BaitSlots)
        {
            if (work[x, y] != null || OccupantAt(x, y) != null || _blockedCells.Contains((x, y)) || !OnBaitRoad(work, x, y)) continue;
            var card = left.FirstOrDefault(c => c.MedSlot < 0 && c.Room is not ("SacrificialChamber" or "ViperSpymaster" or "Path")
                                                && TemplePlanner.CanPlace(work, c.Room, x, y, null) && (_moves.Count > 0 || OracleAllows(c, x, y)));
            if (card == null) continue;
            work[x, y] = card.Room; left.Remove(card);
            _moves.Add(new TemplePlanner.Move { Card = card, X = x, Y = y, Delta = 1, Why = "bait: meant to be lost at a close" });
        }
        // what is still left: cells outside the blueprint (GigaExtras.cs)
        _moves.AddRange(GigaExtras.Plan(work, left, (x, y) => _blockedCells.Contains((x, y)) || OccupantAt(x, y) != null));
        // tier medallion: the placed room furthest below its blueprint tier
        _boost = null;
        if (hasBoost)
        {
            var best = targets.Where(t => Fits(OccupantAt(t.x, t.y), t.room) && BoostAllowed(t.x, t.y)
                                          && _tiers.TryGetValue((t.x, t.y), out var have) && have < t.tier)
                              .OrderByDescending(t => t.tier - _tiers[(t.x, t.y)]).ThenByDescending(t => t.tier).FirstOrDefault();
            if (best.room != null) _boost = (best.x, best.y, 1, best.room);
        }
        int built = targets.Count(t => GigaDone(t.x, t.y, t.room));
        _gigaStage = GigaSteps().FirstOrDefault(s => !s.done).title ?? "complete";
        _plannerInfo = $"Giga Temple {_gigaStage}: {built}/{targets.Count} rooms, {_moves.Count} placeable now";
    }

    // Ghost layout on the console: what belongs on every free cell, what is below its tier, what is only temporary.
    private void DrawGiga(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        var layout = GigaTargets(); bool core = layout == GigaLayout.Core;
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                var (room, tier) = GigaLayout.At(layout, x, y); var now = OccupantAt(x, y);
                if (now == "Entrance") continue;
                var el = grid.GetChildAtIndex(x * 9 + y); if (el == null) continue;
                var r = el.GetClientRectCache; var at = new Vector2(r.X + r.Width / 2, r.Y + r.Height / 2);
                if (now is "Path" or "PoweredPath")
                {
                    if (room != null) Tag($"path, later {GigaShort(room)}", at + new Vector2(0, 22), Color.White, Color.FromArgb(200, 120, 120, 120));
                    continue;
                }
                if (GigaLayout.BaitSlots.Contains((x, y))) { Tag("bait", at, now == null ? Color.Black : Color.White, Color.FromArgb(now == null ? 130 : 210, 190, 130, 255)); continue; }
                if (now == null && GigaLayout.BaitRoad.Contains((x, y))) { Tag("bait road", at, Color.Black, Color.FromArgb(130, 190, 130, 255)); continue; }
                if (now == null) { if (room != null) Tag($"{GigaShort(room)} {tier}", at, Color.Black, Color.FromArgb(_moves.Any(m => m.X == x && m.Y == y) ? 255 : 120, 150, 210, 255)); }
                else if (Fits(now, room)) { if (_tiers.TryGetValue((x, y), out var have) && have < tier) Tag($"T{have}>{tier}", at + new Vector2(0, 22), Color.Black, Color.FromArgb(220, 255, 215, 0)); }
                else if (now != "Architect" && !(core && Fits(now, GigaLayout.At(GigaLayout.Full, x, y).room))) Tag("temp", at + new Vector2(0, 22), Color.White, Color.FromArgb(200, 200, 110, 0));
            }
        DrawSacrifice(grid);
        DrawGigaGuide();
        void Tag(string t, Vector2 at, Color fg, Color bg) { var sz = Graphics.MeasureText(t); Graphics.DrawTextWithBackground(t, at - sz / 2, fg, bg); }
    }

    private static string GigaShort(string room) => room switch
    {
        "ViperLegionBarracks" => "Legion", "ViperSpymaster" => "Spy", "GolemWorks" => "Golem", "AlchemyLab" => "Alch", "Thaumaturge" => "Thaum",
        "SacrificialChamber" => "Sacrif", "Corruption" => "Corrupt", "Commander" => "Comm", "Generator" => "Gen", _ => room
    };
}
