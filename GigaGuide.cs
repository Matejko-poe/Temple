using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Color = System.Drawing.Color;
using ExileCore2.PoEMemory;
using Newtonsoft.Json;

namespace Temple;

// Step-by-step guide of the Giga Temple: every step is read from the board (no stored progress), so it also survives a close that
// removes rooms - a step that is no longer complete simply becomes the current one again. Plus the "Sacrifice Room" card helper.
public partial class Temple
{
    private bool OnBaitRoad(string[,] b, int x, int y) =>
        GigaLayout.BaitRoad.Any(p => Math.Abs(p.x - x) + Math.Abs(p.y - y) == 1 && b[p.x, p.y] is "Path" or "PoweredPath");

    private List<(string title, bool done, string todo)> GigaSteps()
    {
        var ring = GigaLayout.Cells(GigaLayout.Core).Where(c => c.x == 8 || c.y == 8).ToList();
        var core = GigaLayout.Cells(GigaLayout.Core).ToList(); var full = GigaLayout.Cells(GigaLayout.Full).ToList();
        int ringBuilt = ring.Count(c => GigaDone(c.x, c.y, c.room)), coreBuilt = core.Count(c => GigaDone(c.x, c.y, c.room)), fullBuilt = full.Count(c => Fits(OccupantAt(c.x, c.y), c.room));
        int baitRoad = GigaLayout.BaitRoad.Count(p => OccupantAt(p.x, p.y) != null), bait = GigaLayout.BaitSlots.Count(p => OccupantAt(p.x, p.y) != null);
        int snake = GigaLayout.Road.Count(p => OccupantAt(p.x, p.y) != null);
        var blocked = GigaTargets() is var layout ? GigaLayout.Cells(layout).Count(c => OccupantAt(c.x, c.y) is "Path" or "PoweredPath") : 0;
        bool ringDone = ringBuilt == ring.Count, coreDone = coreBuilt == core.Count;
        return new()
        {
            ($"Start the snake road ({Math.Min(snake, 4)}/4)", snake >= 4 || ringDone, "Place Path cards on the marked cells going down from the Entrance."),
            ($"Bait road on the left ({baitRoad}/{GigaLayout.BaitRoad.Length})", baitRoad == GigaLayout.BaitRoad.Length, "Path cards on the 'bait road' cells. Do this before the temple gets big."),
            ($"Bait rooms ({bait}/{GigaLayout.BaitSlots.Length})", bait == GigaLayout.BaitSlots.Length, "Cards you cannot use in the blueprint go on the 'bait' cells. Refill after every close."),
            ($"Finish the snake and the outer ring ({ringBuilt}/{ring.Count})", ringDone, "Extend the Path snake, fill the right and bottom edge with the rooms shown there while the snake is still beside them."),
            ($"{core.Count}-room temple ({coreBuilt}/{core.Count})", coreDone, "Fill the ghost cells. Use a tier medallion on the room the plugin marks."),
            ($"Clear snake Paths from room cells ({blocked} left)", coreDone && blocked == 0, "Let closes eat them, or use a Sacrifice Room card on them."),
            ($"Expand to the full layout ({fullBuilt}/{full.Count})", fullBuilt == full.Count, "Keep bait full and use Sacrifice Room cards on rooms marked temp."),
        };
    }

    private void DrawGigaGuide()
    {
        var steps = GigaSteps(); int now = steps.FindIndex(s => !s.done);
        _hud.Add(("GIGA TEMPLE - build order", Color.FromArgb(255, 150, 210, 255)));
        for (int i = 0; i < steps.Count; i++)
            _hud.Add(($" {(steps[i].done ? "[x]" : i == now ? ">>>" : "[ ]")} {i + 1}. {steps[i].title}", steps[i].done ? Color.Gray : i == now ? Color.Gold : Color.White));
        if (now >= 0) _hud.Add(($"NOW: {steps[now].todo}", Color.Gold));
        else _hud.Add(("Layout complete. Keep the bait full before every close.", Color.LightGreen));
        foreach (var (bx, by) in _roadBlockers)
            _hud.Add(($"{TemplePlanner.ShortName(OccupantAt(bx, by))} ({bx},{by}) stands on the road, and a Path cannot go on behind a room. {(_route.Count > 0 ? "The road goes around it." : "There is no way around it.")} A Sacrifice Room card on it frees the cell.", Color.Orange));
        if (_tiers.Any(kv => kv.Value >= 3 && OccupantAt(kv.Key.Item1, kv.Key.Item2) == "SacrificialChamber"))
            _hud.Add(("A Sacrifice Room card only raises a chamber of tier I or II - a tier III chamber takes no more.", Color.Cyan));
        _hud.Add(("Close removes about 10% of the rooms, about 30% after an Architect or Atziri kill (Maxroll).", Color.Gray));
        if (_tiers.Any(kv => kv.Value >= 3 && OccupantAt(kv.Key.Item1, kv.Key.Item2) == "SacrificialChamber"))
            _hud.Add(("Sacrificial Chamber is T3: use its device in the run, the chamber turns into Path, then a new chamber gives 2 more Sacrifice cards (not verified).", Color.Cyan));
    }

    // ---- "Sacrifice Room" card: the game destroys a room at the end of a chain. Which cells it accepts is read from the game itself
    // while the card is selected; the plugin only points at a target, it never clicks it. ----
    private int _sacrificeIdx = -1; private HashSet<(int, int)> _sacrificeLegal = new(); private string _sacrificeKey = "";

    private void LearnSacrifice(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); var set = new HashSet<(int, int)>();
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                var tile = grid.GetChildAtIndex(x * 9 + y); if (tile == null) continue;
                if (GameController.Memory.Read<byte>(tile.Address + OffLegal) == 1 || GameController.Memory.Read<byte>(tile.Address + OffUpg) == 1) set.Add((x, y));
            }
        if (_sacrificeKey == _plannerBaseKey && set.SetEquals(_sacrificeLegal)) return;
        _sacrificeKey = _plannerBaseKey; _sacrificeLegal = set;
    }

    // lower = better to destroy; null = keep it
    private int? SacrificeRank(int x, int y)
    {
        var now = OccupantAt(x, y); if (now is null or "Entrance" or "Architect" or "AccessChamber" or "Atziri" or "DeadSpymaster" || now.Contains("Reward") || now.StartsWith("Biome") || now.StartsWith("Socket")
            || Giga && GigaLayout.BaitSlots.Contains((x, y))) return null;
        if (!Giga)
        {
            if (now is "Path" or "PoweredPath") return null;
            var weight = TemplePlanner.CurrentWeights.TryGetValue(now, out var w) ? w : 1;
            return (int)(weight * 10 * (_tiers.TryGetValue((x, y), out var tier) ? tier : 1));
        }
        if (_roadBlockers.Contains((x, y))) return 0; // it cuts the road
        var (room, _) = GigaLayout.At(GigaTargets(), x, y); var (later, _) = GigaLayout.At(GigaLayout.Full, x, y);
        if (now is "Path" or "PoweredPath") return room != null && GigaCoreBuilt() ? 0 : null;
        if (Fits(now, room) || Fits(now, later)) return null;
        return room != null ? 1 : 2; // a wrong room on a blueprint cell, then a wrong room elsewhere
    }

    private void DrawSacrifice(Element grid)
    {
        if (_sacrificeIdx < 0) return;
        var color = Color.FromArgb(255, 255, 110, 110);
        if (_sacrificeKey != _plannerBaseKey) { _hud.Add(("SACRIFICE card in hand: click it once, the plugin reads which rooms the game allows.", color)); return; }
        if (_sacrificeLegal.Count == 0) { _hud.Add(("SACRIFICE: the plugin reads no highlighted room. Pick a 'temp' room yourself.", color)); return; }
        var best = _sacrificeLegal.Select(c => (c, rank: SacrificeRank(c.Item1, c.Item2))).Where(t => t.rank != null).OrderBy(t => t.rank).FirstOrDefault();
        if (best.rank == null) { _hud.Add(("SACRIFICE: every allowed room belongs to the blueprint or is bait - keep the card.", color)); return; }
        var (x, y) = best.c;
        var el = grid.GetChildAtIndex(x * 9 + y);
        if (el != null) { var r = el.GetClientRectCache; Graphics.DrawFrame(r, color, 4); Graphics.DrawTextWithBackground("SACRIFICE", new System.Numerics.Vector2(r.X + 4, r.Y + 4), Color.White, Color.FromArgb(230, 180, 30, 30)); }
        _hud.Add(($"SACRIFICE: use the card on ({x},{y}) {OccupantAt(x, y)} - {(Giga ? "not part of the blueprint" : "the least needed room")}.", color));
    }
}
