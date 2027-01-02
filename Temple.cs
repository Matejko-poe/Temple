using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using RectangleF = ExileCore2.Shared.RectangleF;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Elements;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Temple;

/// <summary>
/// Temple: room, road and medallion planner for the Vaal Temple (Atziri's Temple).
/// </summary>
public partial class Temple : BaseSettingsPlugin<TempleSettings>
{
    private string _plannerBaseKey = ""; private int _medVer;
    private int _panelIdx = -1;
    private string _status = "init";

    private SettingsMenu _menu;
    public override void DrawSettings()
    {
        _menu ??= new SettingsMenu(m => LogError(m, 10)) { Accent = new System.Numerics.Vector4(1f, 0.78f, 0.25f, 1f) };
        _menu.Tab("Prices", DrawPriceTable);
        _menu.Tab("Planning", DrawGoalHelp);
        _menu.Tab("Runs", DrawRunStats);
        _menu.Tab("Logs", DrawLogInfo);
        _menu.Draw(Settings);
    }

    public override bool Initialise()
    {
        Settings.RefreshPrices.OnPressed += () => _priceForce = true;
        Settings.StartRun.OnPressed += StartRun;
        Settings.EndRun.OnPressed += EndRun;
        LoadRuns();
        Settings.WeightOverrides ??= new(); TemplePlanner.Overrides = Settings.WeightOverrides; TemplePlanner.OverridesVersion++;
        return true;
    }

    // Panel Temple Console: getter IngameUi.TempleConsolePanel ma po patchu zly offset (Address=53),
    // wiec szukamy dziecka IngameUi z labelem "Temple Console" w Children[2].Children[0].
    private Element FindPanelElement()
    {
        var ui = GameController.IngameState?.IngameUi;
        if (ui == null) return null;

        if (_panelIdx >= 0 && IsTemplePanel(ui.GetChildAtIndex(_panelIdx)))
            return ui.GetChildAtIndex(_panelIdx);

        int n = (int)ui.ChildCount;
        for (int i = 0; i < n; i++)
        {
            var ch = ui.GetChildAtIndex(i);
            if (IsTemplePanel(ch)) { _panelIdx = i; return ch; }
        }
        _panelIdx = -1;
        return null;
    }

    private static bool IsTemplePanel(Element e)
    {
        try
        {
            if (e == null || !e.IsVisibleLocal || e.ChildCount < 10) return false;
            var t = e.GetChildAtIndex(2)?.GetChildAtIndex(0)?.Text;
            return t != null && t.Contains("Temple Console", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public override void Render()
    {
        if (!Settings.Enable) return;
        var panel = FindPanelElement();
        AutoRunTick();
        _status = panel == null ? "Temple Console closed" : $"Temple Console: IngameUi.Children[{_panelIdx}]";



        TickPrices(); // also with the console closed, so the Prices tab always has data
        if (panel != null)
        {
            BeginOverlay();
            TickAuto(panel);
            TickVerify(panel);
            TickPreflight();
            if (!_verifyRun) LearnSelection(panel);
            if (Settings.ShowGuide && !_hideOverlay) DrawGuide(panel);
            if (!(_verifyRun && _clickAt.X >= _winPos.X - 4 && _clickAt.X <= _winPos.X + _winSize.X + 4 && _clickAt.Y >= _winPos.Y - 4 && _clickAt.Y <= _winPos.Y + _winSize.Y + 4))
                DrawControlWindow(panel);
        }
        if (panel == null) DrawGroundMedallions();
        SessionLogTick(panel);
        WalkWorldTick(panel != null);
    }

    private Dictionary<(int, int), string> _roomIds = new(); private Dictionary<(int, int), int> _tiers = new(); private DateTime _roomsRead = DateTime.MinValue;

    private HashSet<(int, int)> _powered = new(), _doomed = new();
    // Room struct byte +1, bit 0x40: set by the game on rooms that will vanish at the next close (seen 12 times, 1 miss; it shows up after a temple run,
    // minutes before the close). About 40% of the rooms that vanish carry it - mostly rewards, biomes, vaults, Architect - so it is a sure loss, not the full list.
    private const int OffRoomFlags = 1, DoomedBit = 0x40, BoostedBit = 0x10; // 0x40 = one-time room already looted; 0x10 = already raised by a tier medallion (the game refuses a second one: 35 of 35, and accepted 185 of 185 rooms without the flag)
    private HashSet<(int, int)> _boosted = new();
    private void ReloadRoomsIfNeeded(Element panel)
    {
        if ((DateTime.Now - _roomsRead).TotalMilliseconds < 400) return;
        _roomsRead = DateTime.Now;
        try
        {
            var dict = panel.AsObject<TempleConsolePanel>().TempleRoomData;
            var m = new Dictionary<(int, int), string>(); var tierMap = new Dictionary<(int, int), int>();
            var doors = new Dictionary<(int, int), HashSet<(int, int)>>(); var pw = new HashSet<(int, int)>(); var dm = new HashSet<(int, int)>(); var bs = new HashSet<(int, int)>(); var rbd = new Dictionary<(int, int), string>();
            if (dict != null) foreach (var kv in dict)
            {
                m[(kv.Key.X, kv.Key.Y)] = kv.Value.RoomType?.Id ?? "Nothing"; tierMap[(kv.Key.X, kv.Key.Y)] = (int)kv.Value.Unknown1; if (kv.Value.Unknown3 != 0) pw.Add((kv.Key.X, kv.Key.Y));
                try { if (kv.Value.RoomType?.Id != "Nothing") rbd[(kv.Key.X, kv.Key.Y)] = Convert.ToHexString(GameController.Memory.ReadBytes(kv.Value.Address, 8)); } catch { } // first room bytes, logged to look for state flags (e.g. visited)
                try { int fl = kv.Value.RoomType?.Id == "Nothing" ? 0 : GameController.Memory.Read<byte>(kv.Value.Address + OffRoomFlags); if ((fl & DoomedBit) != 0) dm.Add((kv.Key.X, kv.Key.Y)); if ((fl & BoostedBit) != 0) bs.Add((kv.Key.X, kv.Key.Y)); } catch { }
                // Door sides (verified against the game's legal cells, 2026-12-20): Forward=+x, Right=+y, Backward=-x, Left=-y
                var cs = kv.Value.Connections.ToString(); var dd = new HashSet<(int, int)>();
                if (cs.Contains("Forward")) dd.Add((1, 0)); if (cs.Contains("Right")) dd.Add((0, 1)); if (cs.Contains("Backward")) dd.Add((-1, 0)); if (cs.Contains("Left")) dd.Add((0, -1));
                if (m[(kv.Key.X, kv.Key.Y)] != "Nothing") doors[(kv.Key.X, kv.Key.Y)] = dd; // empty cells stay unknown, as the planner expects
            }
            _roomIds = m; _tiers = tierMap; _powered = pw; _doomed = dm; _boosted = bs; _slRoomBytes = rbd; TemplePlanner.Doomed = dm; TemplePlanner.Doors = doors;
        }
        catch { }
    }

    private static void Diamond(RectangleF r, float inset, Color col, int w, ExileCore2.Graphics g)
    {
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        float hw = r.Width / 2 - inset, hh = r.Height / 2 - inset * 0.85f;
        var L = new Vector2(cx - hw, cy); var T = new Vector2(cx, cy - hh); var R = new Vector2(cx + hw, cy); var B = new Vector2(cx, cy + hh);
        g.DrawLine(L, T, w, col); g.DrawLine(T, R, w, col); g.DrawLine(R, B, w, col); g.DrawLine(B, L, w, col);
    }

    private void DrawGuide(Element panel)
    {
        ReloadRoomsIfNeeded(panel);
        bool upkeep = Upkeep;
        TemplePlanner.Goal = Settings.FarmGoal.Value;
        if (Settings.UsePlanner && !upkeep) ComputePlanner(panel);
        if (Settings.ShowRoomRisk) DrawRoomRisk(panel);
        if (Settings.ShowWalkRoute) DrawWalkRoute(panel);
        if (_roomsTotal > 0 && Settings.ShowWalkRoute) Graphics.DrawTextWithBackground($"Temple rooms completed: {_roomsDone}/{_roomsTotal}", new Vector2(panel.GetClientRectCache.X + 12, panel.GetClientRectCache.Y + 8), Color.Black, Color.FromArgb(235, 120, 255, 150));
        if (Giga) DrawGiga(panel);
        if (SmithyFarm) DrawSmithy(panel);
        if (LimbFarm) DrawLimb(panel);
        if (!Giga && !upkeep && Settings.UsePlanner) DrawMaster(panel);
        if (Settings.AutoMode && !upkeep) { DrawAutoPreview(panel); return; }
        if (Settings.ShowGrid && !Settings.AutoMode) DrawGrid(panel);
        _autoRouteActive = false;
        if (upkeep) DrawRisk(panel);
        else if (RoadWanted) { DrawRoute(panel); DrawRoadRisk(panel); }
        bool quiet = Settings.AutoMode && _autoRouteActive; // auto mode: finish the road first, nothing else on screen
        if (Settings.ShowMedallionTarget && !quiet) DrawMedallionTarget(panel);
        if (Settings.ShowMedallionTarget) DrawMedallionDiscard(panel);
        DrawHoverCells(panel); DrawRewardCards(panel);
        // Atziri Rush: the route is the main task, room plan steps are secondary (shown dim, no pulsing banner)
        if (Settings.UsePlanner && !upkeep) { if (!quiet) DrawPlanner(panel); return; }
    }

    // Coordinate grid: "x,y" on every cell; board corners get a larger label

    // ---------- Mode "Rooms & upkeep": mapa ryzyka destabilizacji ----------
    // Rooms/Paths that can be removed without disconnecting the rest are "removable" (red); bridges are green. Number = tier.
    private HashSet<(int, int)> _removable = new(); private DateTime _riskTime = DateTime.MinValue;

    private void ComputeRisk()
    {
        if ((DateTime.Now - _riskTime).TotalMilliseconds < 600) return;
        _riskTime = DateTime.Now;
        var occupied = new HashSet<(int, int)>();
        (int, int)? entrance = null;
        foreach (var kv in _roomIds)
            if (kv.Value != null && kv.Value != "Nothing") { occupied.Add(kv.Key); if (kv.Value == "Entrance") entrance = kv.Key; }
        var result = new HashSet<(int, int)>();
        if (entrance != null)
        {
            int Reachable((int, int)? skipped)
            {
                var seen = new HashSet<(int, int)> { entrance.Value }; var q = new Queue<(int, int)>(); q.Enqueue(entrance.Value);
                while (q.Count > 0)
                {
                    var c = q.Dequeue();
                    for (int d = 0; d < 4; d++)
                    {
                        var n = (c.Item1 + DX[d], c.Item2 + DY[d]);
                        if (!occupied.Contains(n) || seen.Contains(n) || (skipped != null && n == skipped.Value)) continue;
                        seen.Add(n); q.Enqueue(n);
                    }
                }
                return seen.Count;
            }
            int baseline = Reachable(null);
            foreach (var c in occupied)
            {
                if (c == entrance.Value) continue;
                if (Reachable(c) == baseline - 1) result.Add(c); // nothing gets cut off -> removable
            }
        }
        _removable = result;
    }

    private void DrawRisk(Element panel)
    {
        ComputeRisk();
        var grid = panel.GetChildAtIndex(5);
        if (grid == null) return;
        int riskRooms = 0;
        foreach (var kv in _roomIds)
        {
            if (kv.Value == null || kv.Value == "Nothing" || kv.Value == "Entrance") continue;
            var el = grid.GetChildAtIndex(kv.Key.Item1 * 9 + kv.Key.Item2);
            if (el == null) continue;
            var r = el.GetClientRectCache;
            bool removable = _removable.Contains(kv.Key);
            bool isPath = kv.Value == "Path";
            _tiers.TryGetValue(kv.Key, out var tier);
            if (!isPath && removable) riskRooms++;
            var col2 = removable ? Color.FromArgb(isPath ? 120 : 230, 255, 70, 60) : Color.FromArgb(isPath ? 90 : 220, 80, 230, 120);
            Diamond(r, 3, col2, isPath ? 1 : 3, Graphics);
            if (!isPath)
            {
                var c = new Vector2(r.X + r.Width / 2, r.Y + r.Height / 2);
                Graphics.DrawTextWithBackground($"{(removable ? "RISK" : "bridge")} T{tier}", new Vector2(c.X - 26, c.Y - 26), Color.White, removable ? Color.FromArgb(200, 140, 20, 20) : Color.FromArgb(200, 10, 90, 40));
            }
        }
        var pos2 = new Vector2(1010, 1740);
        Graphics.DrawTextWithBackground($"ROOMS & UPKEEP: rooms exposed to removal: {riskRooms}. Red = predicted to be removable on close, green = bridge", pos2, Color.Orange, Color.FromArgb(220, 0, 0, 0));
    }


    // Small yellow "!" on rooms that are likely to be destabilised when the temple closes: rooms not powered by a Generator and
    // Path tiles that are dead ends. The straight Entrance -> Atziri row is labelled ROAD.
    private void DrawRoomRisk(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        bool Path(string id) => id == "Path" || id == "PoweredPath" || id == "Entrance";
        bool Special(string id) => id == null || id == "Nothing" || Path(id) || id == "Architect" || id == "AccessChamber" || id == "Atziri" || id.EndsWith("Reward") || id.StartsWith("Biome") || id.StartsWith("Socket");
        // Fitted on two closings (22:03 and 23:46): every room removed was NOT powered by a Generator, no powered room was ever removed, and
        // neither road nor powered neighbours protected a room. Path tiles that were dead ends (one Path neighbour) were removed 3/3 times.
        if (RoadGoal && RoadWanted && Settings.AtziriRush)
            for (int sx = 1; sx <= 8; sx++) // rooms standing on the straight Entrance -> Atziri row: when they disappear this row becomes the road
                if (_roomIds.TryGetValue((sx, 4), out var rid) && rid != null && rid != "Nothing" && !Path(rid) && grid.GetChildAtIndex(sx * 9 + 4) is { } rel)
                {
                    var rr = rel.GetClientRectCache;
                    Graphics.DrawTextWithBackground("ROAD", new Vector2(rr.X + rr.Width / 2 - 20, rr.Y + rr.Height - 30), Color.Black, Color.FromArgb(255, 0, 230, 255));
                }
        foreach (var kv in _roomIds)
        {
            var c = kv.Key; var id = kv.Value; if (id == null || id == "Nothing" || id == "Entrance" || c.Item1 < 0 || c.Item1 > 8 || c.Item2 < 0 || c.Item2 > 8) continue;
            if (_doomed.Contains(c) && grid.GetChildAtIndex(c.Item1 * 9 + c.Item2) is { } del)
            {
                var dr = del.GetClientRectCache;
                Graphics.DrawTextWithBackground(id == "ViperSpymaster" ? "KILLED - VANISHES" : "LOOTED - VANISHES", new Vector2(dr.X + dr.Width / 2 - 60, dr.Y + dr.Height / 2 - 10), Color.White, Color.FromArgb(235, 220, 0, 0));
                continue;
            }
            bool risky;
            if (Path(id))
            {
                int pn = 0;
                for (int d = 0; d < 4; d++) if (_roomIds.TryGetValue((c.Item1 + DX[d], c.Item2 + DY[d]), out var nid) && Path(nid)) pn++;
                risky = pn <= 1;
            }
            else if (id == "ViperSpymaster") // alone it is rarely lost (1 of 11); with a second one on the board the weaker one is killed in the next run
                risky = _roomIds.Any(o => o.Value == id && o.Key != c && !_doomed.Contains(o.Key) && _tiers.GetValueOrDefault(o.Key, 1) >= _tiers.GetValueOrDefault(c, 1));
            else risky = !Special(id) && !_powered.Contains(c);
            if (!risky) continue;
            var el = grid.GetChildAtIndex(c.Item1 * 9 + c.Item2); if (el == null) continue;
            var r = el.GetClientRectCache;
            Graphics.DrawTextWithBackground("!", new Vector2(r.X + r.Width / 2 + 24, r.Y + 6), Color.Black, Color.FromArgb(255, 255, 235, 0));
        }
    }

    private void DrawRoadRisk(Element panel)
    {
        ComputeRisk();
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        int tips = 0, bait = 0;
        foreach (var c in _removable)
        {
            if (!_roomIds.TryGetValue(c, out var id) || id == null || id == "Nothing" || id == "Entrance") continue;
            if (id == "Path" || id == "PoweredPath")
            {
                tips++;
                var el = grid.GetChildAtIndex(c.Item1 * 9 + c.Item2); if (el == null) continue;
                var r = el.GetClientRectCache;
                Diamond(r, 2, Color.FromArgb(255, 255, 140, 0), 3, Graphics);
                Graphics.DrawTextWithBackground("ROAD END", new Vector2(r.X + r.Width / 2 - 28, r.Y + r.Height / 2 - 8), Color.White, Color.FromArgb(210, 150, 70, 0));
            }
            else if (!(id == "Architect" || id == "AccessChamber" || id == "Atziri" || id.EndsWith("Reward"))) bait++;
        }
        int total = tips + bait;
        if (total == 0) return;
        string txt = $"ROAD PROTECTION: {tips} road end(s) can be removed on close, {bait} other room(s) could take the hit instead ({100.0 * tips / total:0}% of removable cells are road). " +
                     (bait < 2 ? "Place a cheap room on a free cell next to the road (bait). " : "") + "Finish the road in ONE turn before closing. (prediction)";
        Graphics.DrawTextWithBackground(txt, new Vector2(1010, 1712), Color.Orange, Color.FromArgb(220, 0, 0, 0));
    }

    // ---------- Mode "route to Architect" ----------
    // Computes the shortest route of new Path tiles from the existing Path network to a cell next to the Architect.
    // Cost: 1 per tile + 0.3 per turn (corners need rarer cards). Does not read the plan file.
    private class RouteStep { public int X, Y; public string Text, Target; public HashSet<string> Doors; }
    private List<RouteStep> _route = new(); private DateTime _routeTime = DateTime.MinValue;
    private (int x, int y) _target = (7, 1); private string _targetName = "", _phase = "";
    private static readonly int[] DX = { -1, 1, 0, 0 }; // L, R, F, B
    private static readonly int[] DY = { 0, 0, -1, 1 };
    private static readonly string[] NAZWA_DRZWI = { "L", "R", "F", "B" };

    // the road to the Architect / Atziri only belongs to the Atziri goal; other goals farm the temple itself
    private bool Upkeep => Settings.FarmGoal.Value == TemplePlanner.UpkeepGoal;
    // every goal lays Paths: Atziri its road, Giga its snake, the others the Paths of the master plan
    private bool RoadWanted => !Upkeep && (!RoadGoal && !Giga || Settings.ShowArchitectRoute);

    private const int AtziriX = 9, AtziriY = 4; // Atziri's Chamber marker (outside the 9x9 grid)
    private List<(int x, int y, string name)> _targets = new();

    // Roads to EVERY unconnected target at once (Royal Access Chamber, Atziri's Chamber, Architect). Earlier routes count as
    // existing network for later ones, so shared stretches are not planned twice; steps are ordered so each tile touches the network.
    private void ComputeRoute()
    {
        if ((DateTime.Now - _routeTime).TotalMilliseconds < 600) return;
        _routeTime = DateTime.Now;
        var result = new List<RouteStep>(); _targets = new(); _targetName = ""; _phase = "";
        if (Giga) { _route = OrderRoute(GigaRoad()); return; }
        if (!RoadGoal) { _route = OrderRoute(MasterPathSteps()); return; }
        try
        {
            var occ = new Dictionary<(int, int), string>();
            foreach (var kv in _roomIds) if (kv.Value != null && kv.Value != "Nothing") occ[kv.Key] = kv.Value;
            // A target is "connected" when a Path/Entrance touches it.
            var priority = Settings.AtziriRush ? new[] { "AccessChamber", "Atziri", "Architect" } : new[] { "Architect" };
            // Atziri rush with the Royal Access Chamber already on the board: skip the Architect, go straight to the chamber and Atziri
            if (Settings.AtziriRush && _roomIds.Values.Any(r => r == "AccessChamber")) priority = new[] { "AccessChamber", "Atziri" };
            foreach (var targetId in priority)
                foreach (var kv in _roomIds)
                {
                    if (kv.Value != targetId) continue;
                    bool connected = false;
                    for (int d = 0; d < 4; d++)
                        if (occ.TryGetValue((kv.Key.Item1 + DX[d], kv.Key.Item2 + DY[d]), out var sas) && (sas == "Path" || sas == "Entrance")) connected = true;
                    if (!connected && targetId is "AccessChamber" or "Architect" && Settings.AtziriRush && RoadBridge.ChamberOpen(BoardNow())) connected = true; // reached through rooms
                    if (!connected) _targets.Add((kv.Key.Item1, kv.Key.Item2, targetId)); else _phase += $"{targetId} connected; ";
                }
            // Atziri's Chamber is not in TempleRoomData: it is a fixed marker one column beyond the grid at (9,4), next to cell (8,4)
            // (found 2026-12-20 from the hover rect; tooltip "Complete the Royal Access Chamber to unlock"). Its door cell is (8,4).
            if (Settings.AtziriRush && !_roomIds.ContainsValue("Atziri"))
            {
                bool conn = occ.TryGetValue((8, 4), out var e84) && (e84 == "Path" || e84 == "Entrance" || e84 == "AccessChamber" || !string.IsNullOrEmpty(e84) && RoadBridge.AtziriOpen(BoardNow())); // a room on the door cell counts when it is connected
                if (!conn) _targets.Add((AtziriX, AtziriY, "Atziri")); else _phase += "Atziri connected; ";
            }
            // Order: Atziri's road FIRST, the Royal Access Chamber LAST - the chamber destabilises (disappears) once it becomes accessible,
            // so it may only be connected after the road to Atziri exists (otherwise the Architect has to be done again).
            _targets = _targets.OrderBy(q => q.name == "Atziri" ? 0 : q.name == "AccessChamber" ? 2 : 1).ToList();
            if (_targets.Count > 0) { _target = (_targets[0].x, _targets[0].y); _targetName = _targets[0].name; }
            bool firstTarget = true;
            foreach (var tg in _targets)
            {
                // an earlier road may already touch this target (e.g. the Atziri road passes the Royal Access Chamber): it is connected by that road, no extra road
                bool touched = false;
                for (int d = 0; d < 4; d++)
                    if (occ.TryGetValue((tg.x + DX[d], tg.y + DY[d]), out var nb) && (nb == "Path" || nb == "Entrance") && result.Any(r0 => r0.X == tg.x + DX[d] && r0.Y == tg.y + DY[d])) touched = true;
                if (touched) { _phase += $"{tg.name} is reached by the road above; "; continue; }
                var steps = RouteTo(tg, occ);
                // After "Analyze Paths" the first tile must be a cell the game accepts for one of the cards in hand: start the road
                // at the legal cell that leaves the shortest road to the target (the planner alone cannot see door shapes).
                if (firstTarget && PathProbeValid) { var alt = RouteViaLegal(tg, occ); if (alt != null) steps = alt; }
                firstTarget = false;
                foreach (var st in steps) { st.Target = tg.name; result.Add(st); occ[(st.X, st.Y)] = "Path"; }
            }
        }
        catch (Exception e) { _status = "route: " + e.Message; }
        _route = OrderRoute(result);
    }

    // A1 must be a cell that really takes a Path: one the game showed green for a card in hand (when analysed), and otherwise at least
    // one touching an existing Path or the Entrance - a room in between breaks the plan's chain. When every card is analysed and none
    // fits the road, say so instead of pointing at a cell the game refuses.
    private bool _routeBlocked;
    private List<RouteStep> OrderRoute(List<RouteStep> steps)
    {
        _routeBlocked = false;
        if (steps.Count == 0) return steps;
        var legal = PathProbeValid ? _pathLegal.Values.SelectMany(v => v).ToHashSet() : new HashSet<(int, int)>();
        var network = _roomIds.Where(k => k.Value is "Path" or "PoweredPath" or "Entrance").Select(k => k.Key).ToHashSet(); network.Add((0, 4));
        var rest = steps.ToList(); var ordered = new List<RouteStep>();
        bool Touches(RouteStep s) => Enumerable.Range(0, 4).Any(d => network.Contains((s.X + DX[d], s.Y + DY[d])));
        while (rest.Count > 0)
        {
            var next = ordered.Count == 0 ? rest.FirstOrDefault(s => legal.Contains((s.X, s.Y))) : null;
            next ??= rest.FirstOrDefault(Touches) ?? rest[0];
            rest.Remove(next); ordered.Add(next); network.Add((next.X, next.Y));
        }
        var panel = FindPanelElement();
        _routeBlocked = panel != null && PathCardsInHand(panel) > 0 && !legal.Contains((ordered[0].X, ordered[0].Y))
            && (AllPathKnown(panel) || !Enumerable.Range(0, 4).Any(d => _roomIds.TryGetValue((ordered[0].X + DX[d], ordered[0].Y + DY[d]), out var n) && n is "Path" or "PoweredPath" or "Entrance"));
        return ordered;
    }

    private List<RouteStep> RouteViaLegal((int x, int y, string name) tg, Dictionary<(int, int), string> occ)
    {
        List<RouteStep> best = null; int bestLen = int.MaxValue;
        foreach (var cell in _pathLegal.Values.SelectMany(v => v).Where(c => !occ.ContainsKey(c)).Distinct())
        {
            var occ2 = new Dictionary<(int, int), string>(occ) { [cell] = "Path" };
            List<RouteStep> rest;
            if (Math.Abs(cell.Item1 - tg.x) + Math.Abs(cell.Item2 - tg.y) == 1) rest = new();
            else { rest = RouteTo(tg, occ2, cell); if (rest.Count == 0) continue; }
            if (1 + rest.Count >= bestLen) continue;
            bestLen = 1 + rest.Count;
            var cards = _pathLegal.Where(kv => kv.Value.Contains(cell)).Select(kv => "#" + (kv.Key + 1));
            var first = new RouteStep { X = cell.Item1, Y = cell.Item2, Text = "Path card " + string.Join(" or ", cards) + " (game-legal cell)", Doors = null };
            best = new List<RouteStep> { first }; best.AddRange(rest);
        }
        return best;
    }

    private List<RouteStep> RouteTo((int x, int y, string name) tg, Dictionary<(int, int), string> occ, (int, int)? onlyStart = null)
    {
        var result = new List<RouteStep>();
        bool Occupied(int x, int y) => occ.TryGetValue((x, y), out var id) && id != null && id != "Nothing";
        bool NextToTarget(int x, int y) => Math.Abs(x - tg.x) + Math.Abs(y - tg.y) == 1;
        var cost = new Dictionary<(int, int, int), double>();
        var cameFrom = new Dictionary<(int, int, int), (int, int, int)>();
        var open = new List<(double c, (int, int, int) st)>();
        foreach (var kv in occ)
            if (onlyStart != null ? kv.Key == onlyStart.Value : (kv.Value == "Path" || kv.Value == "Entrance")) // the Atziri road must NOT start from / touch the Royal Access Chamber: connecting it makes it destabilise (tooltip)
            { var st = (kv.Key.Item1, kv.Key.Item2, 4); cost[st] = 0; open.Add((0, st)); }
        (int, int, int)? finish = null;
        while (open.Count > 0)
        {
            int best = 0;
            for (int i = 1; i < open.Count; i++) if (open[i].c < open[best].c) best = i;
            var (c, cur) = open[best]; open.RemoveAt(best);
            if (c > cost[cur]) continue;
            if (!Occupied(cur.Item1, cur.Item2) && NextToTarget(cur.Item1, cur.Item2)) { finish = cur; break; }
            for (int d = 0; d < 4; d++)
            {
                int nx = cur.Item1 + DX[d], ny = cur.Item2 + DY[d];
                if (nx < 0 || ny < 0 || nx > 8 || ny > 8 || Occupied(nx, ny)) continue;
                double nc = c + 1 + ((cur.Item3 != 4 && cur.Item3 != d) ? 0.3 : 0);
                if (tg.name != "AccessChamber" && NextToRac(occ, nx, ny)) nc += 6; // a Path beside the Royal Access Chamber would open it too early
                var ns = (nx, ny, d);
                if (!cost.TryGetValue(ns, out var old) || nc < old) { cost[ns] = nc; cameFrom[ns] = cur; open.Add((nc, ns)); }
            }
        }
        if (finish == null) return result;
        var steps = new List<(int x, int y, int d)>();
        var t = finish.Value;
        while (cameFrom.ContainsKey(t)) { steps.Add((t.Item1, t.Item2, t.Item3)); t = cameFrom[t]; }
        steps.Reverse(); // steps[i].d = direction of entering this cell
        for (int i = 0; i < steps.Count; i++)
        {
            var doors = new HashSet<string>();
            int entry = steps[i].d;                       // we came from the direction opposite to entry
            doors.Add(NAZWA_DRZWI[entry ^ 1]);            // L<->R, F<->B
            if (i + 1 < steps.Count) doors.Add(NAZWA_DRZWI[steps[i + 1].d]);
            else for (int d = 0; d < 4; d++) if (steps[i].x + DX[d] == tg.x && steps[i].y + DY[d] == tg.y) doors.Add(NAZWA_DRZWI[d]);
            result.Add(new RouteStep { X = steps[i].x, Y = steps[i].y, Text = DescribeCard(doors), Doors = doors });
        }
        return result;
    }

    private static bool NextToRac(Dictionary<(int, int), string> occ, int x, int y)
    {
        for (int d = 0; d < 4; d++) if (occ.TryGetValue((x + DX[d], y + DY[d]), out var id) && id == "AccessChamber") return true;
        return false;
    }

    private static string DescribeCard(HashSet<string> d)
    {
        if (d.Contains("L") && d.Contains("R")) return "STRAIGHT HORIZONTAL (lines going up-right)";
        if (d.Contains("F") && d.Contains("B")) return "STRAIGHT VERTICAL (lines going down-right)";
        string corner = d.Contains("R") && d.Contains("B") ? "┌" : d.Contains("L") && d.Contains("B") ? "┐" : d.Contains("R") && d.Contains("F") ? "└" : "┘";
        return $"CORNER {corner} (or cross)";
    }

    // Marks the room that should receive the destabilisation-lock medallion (Juatalotli's Medallion).
    // Observed in game: the lock cannot be used on special rooms (Access Chamber, Atziri, reward vaults, Architect),
    // so we pick the highest-tier ordinary room, preferring rooms that are hard to rebuild.
    private static readonly string[] MedallionSkip = { "Path", "PoweredPath", "Entrance", "Nothing", "Architect", "AccessChamber", "Atziri",
        "CurrencyReward", "LineageSupportReward", "SocketableReward", "TabletReward", "UniqueReward", "UnsocketingReward", "DeadSpymaster" };
    private static readonly string[] MedallionPreference = { "Corruption", "TranscendentBarracks", "SynthfleshLab", "GolemWorks", "Smithy", "AlchemyLab", "Thaumaturge", "Commander", "Armoury", "Garrison" };



    // ---------- Room planner (rules in Planner.cs) ----------
    private List<TemplePlanner.Move> _moves = new(); private string _plannerHash = ""; private string _plannerInfo = ""; private bool _bridge; // _moves is a plan that closes the whole road
    private int _rerollSlot = -1;
    private (int x, int y, double gain, string room)? _boost; private int _boostSlot = -1, _lockSlot = -1; private string _medNote = "";
    private List<TemplePlanner.Card> _handCards = new();

    private DateTime _plannerTick = DateTime.MinValue;
    private void ComputePlanner(Element panel)
    {
        if ((DateTime.Now - _plannerTick).TotalMilliseconds < 400) return;
        _plannerTick = DateTime.Now;
        var board = new string[9, 9];
        foreach (var kv in _roomIds) if (kv.Key.Item1 is >= 0 and < 9 && kv.Key.Item2 is >= 0 and < 9 && kv.Value != "Nothing") board[kv.Key.Item1, kv.Key.Item2] = kv.Value;

        var cards = new List<TemplePlanner.Card>(); var seen = new Dictionary<string, int>(); var hand = "";
        _sacrificeIdx = -1;
        try
        {
            var list = panel.GetChildAtIndex(9).GetChildAtIndex(2);
            for (int i = 0; i < (int)list.ChildCount; i++)
            {
                var t = list.GetChildAtIndex(i).GetChildAtIndex(3)?.Text; if (string.IsNullOrEmpty(t)) continue;
                hand += t + ";";
                seen.TryGetValue(t, out var nth); seen[t] = nth + 1;
                if (t.Contains("Sacrifice Room", StringComparison.OrdinalIgnoreCase)) _sacrificeIdx = i;
                var room = TemplePlanner.RoomFromText(t); if (room == null) continue;
                cards.Add(new TemplePlanner.Card { Text = t, Room = room, HandIndex = i, Nth = nth });
            }
        }
        catch { }
        var meds = ReadMedallions(panel); _boostSlot = -1; _lockSlot = -1; _rerollSlot = -1; bool hasBoost = false;
        foreach (var m in meds)
        {
            hand += $"|M{m.Slot}:{m.Effect}";
            var e = m.Effect ?? "";
            if (e.StartsWith("Use to add Room:", StringComparison.OrdinalIgnoreCase))
            {
                var name = e.Substring(e.IndexOf(':') + 1).Trim(); var room = TemplePlanner.RoomFromText(name);
                if (room != null) cards.Add(new TemplePlanner.Card { Text = $"{m.Name}: {name}", Room = room, MedSlot = m.Slot });
            }
            else if (e.Contains("increase the Tier", StringComparison.OrdinalIgnoreCase)) { hasBoost = true; if (_boostSlot < 0) _boostSlot = m.Slot; }
            else if (e.Contains("Destabilisation", StringComparison.OrdinalIgnoreCase)) _lockSlot = m.Slot;
            else if (e.Contains("reroll the Room Cards", StringComparison.OrdinalIgnoreCase) && !e.Contains("Restricted Room", StringComparison.OrdinalIgnoreCase) || e.Contains("reroll the Room Cards", StringComparison.OrdinalIgnoreCase) && e.Contains("available", StringComparison.OrdinalIgnoreCase)) { if (_rerollSlot < 0) _rerollSlot = m.Slot; } // Puhuarte: new hand (more Path cards)
        }
        TemplePlanner.MaxTier = _tiers.Values.Any(v => v >= 4) ? 4 : Settings.MaxRoomTier.Value;
        TemplePlanner.UseSurvival = Settings.UseSurvival; TemplePlanner.DupFactor = Settings.CopyValuePct.Value / 100.0; GigaLayout.Mixed = Settings.GigaMixed;
        TemplePlanner.RoadBonus = Settings.RoadBonusPct.Value / 100.0;
        TemplePlanner.FirstMove = OracleAllows;
        _plannerBaseKey = Settings.FarmGoal.Value + "|t" + TemplePlanner.MaxTier + "|" + Settings.RoadBonusPct.Value + (Settings.KeepRoadForValuable ? "k" : "") + (Settings.RoadFirstOnly ? "r" : "") + (Settings.UseSurvival ? "s" : "") + "c" + Settings.CopyValuePct.Value + (Settings.GigaMixed ? "m" : "") + "|" + TemplePlanner.OverridesVersion + "|d" + _doomed.Count + "|b" + string.Join(";", _boosted.OrderBy(c => c)) + "|" + hand + "#" + string.Join(",", _roomIds.OrderBy(k => k.Key).Select(k => $"{k.Key}{k.Value}"));
        LearnShapes(panel);
        var key = _plannerBaseKey + "|m" + _medVer;
        if (key == _plannerHash) return;
        _plannerHash = key; _handCards = cards; _bridge = false;
        TemplePlanner.Known = _tiers.Where(kv => board[kv.Key.Item1, kv.Key.Item2] != null && !TemplePlanner.IsPath(board[kv.Key.Item1, kv.Key.Item2]))
            .ToDictionary(kv => kv.Key, kv => kv.Value); // game-reported tiers win over the adjacency model

        if (RoadWanted) ComputeRoute(); else _route.Clear(); // route cells stay free only for the Atziri goal
        var reserved = new HashSet<(int, int)>(_route.Select(r => (r.X, r.Y)));
        TemplePlanner.RouteCells = new HashSet<(int, int)>(reserved);
        TemplePlanner.KeepRoadForValuable = Settings.KeepRoadForValuable;
        if (Giga) { TemplePlanner.Trunk = new(); GigaPlan(board, cards, hasBoost); _medNote = ""; return; }
        if (!RoadGoal)
        {
            TemplePlanner.Trunk = new(); _moves = MasterMoves(board, cards, new HashSet<(int, int)>(_blockedCells), MasterPaths());
            _boost = hasBoost ? TemplePlanner.BestTierBoost(TemplePlanner.Apply(board, _moves), BoostAllowed) : null;
            _plannerInfo = $"master plan: {_moves.Count} placeable now"; _medNote = ""; return;
        }
        if (RoadWanted)
        {
            // Once Atziri is connected, the Entrance -> Atziri road IS the stable trunk (it should not destabilise): keep it as the trunk
            // even when no target is left, so rooms are built around it and not around side branches.
            var tg = _targets.Select(q => (q.x, q.y)).ToList();
            if (Settings.AtziriRush && !tg.Contains((AtziriX, AtziriY)) && TemplePlanner.IsPath(board[8, 4]) ) tg.Add((AtziriX, AtziriY));
            TemplePlanner.ComputeTrunk(board, reserved, tg);
        }
        else TemplePlanner.Trunk = new();
        // The ideal Atziri road is the STRAIGHT row from the Entrance (0,4) to the Atziri door (8,4): keep every free cell of it for Path, never for a room
        if (RoadWanted && Settings.AtziriRush)
            for (int sx = 1; sx <= 8; sx++) if (!_roomIds.TryGetValue((sx, 4), out var sid) || sid == null || sid == "Nothing") reserved.Add((sx, 4));
        foreach (var bc in _blockedCells) reserved.Add(bc); // cells the game refused during auto-place
        // keep the Architect/Atziri/Access chamber neighbourhood free: a route may still be needed there
        bool roadFirst = Settings.RoadFirstOnly && RoadWanted && _route.Any(r => r.Target == "Atziri") && RoadCanProgress(panel); // no Path card in hand = the road cannot progress now, so rooms may be placed (the route cells stay reserved) // only the Atziri road blocks rooms; the Access Chamber / Architect roads wait until the rooms are set // build the simplest road first, rooms only after it is finished
        // Can this hand close the whole road (Path cards, rooms and "add Room" medallions together)? Then that plan goes before everything else.
        if (RoadWanted && Settings.AtziriRush && _targets.Count > 0)
        {
            var all = cards.Concat(_pathDoors.OrderBy(p => p.Key).Select(p => new TemplePlanner.Card { Text = "Path", Room = "Path", HandIndex = p.Key, PathDoors = p.Value })).ToList();
            if (RoadBridge.Plan(board, all, (x, y) => _blockedCells.Contains((x, y)) || OccupantAt(x, y) != null, OracleAllows) is { } bridge)
            {
                _moves = bridge; _bridge = true; _boost = null; _medNote = "";
                _plannerInfo = $"{bridge.Count} placement(s) close the road to the Royal Access Chamber and Atziri"; return;
            }
        }
        _moves = roadFirst ? new() : MasterMoves(board, cards, reserved, _route.Select(r => (r.X, r.Y)));
        var after = TemplePlanner.Apply(board, _moves);
        _boost = hasBoost ? TemplePlanner.BestTierBoost(after, BoostAllowed) : null;
        _plannerInfo = roadFirst ? $"road first: {_route.Count(r => r.Target == "Atziri")} Path tile(s) to Atziri left, rooms wait" : _moves.Count == 0 ? "no placement improves the temple with this hand" : $"{_moves.Count} placements, +{_moves.Sum(m => m.Delta):0} value";
        _medNote = "";
    }



    // The road blocks the rooms only while a Path card can actually be placed on its first cell: a card in hand that the game does not accept there
    // (after a Path scan), or a first cell the game refused, must not leave auto-place with nothing to do.
    private bool RoadCanProgress(Element panel)
    {
        if (PathCardsInHand(panel) == 0 || _route.Count == 0) return false;
        var k = _route[0];
        if (_roadBlocked != null && _roadBlocked.Value == (k.X, k.Y)) return false;
        return PathCardsFor(HandIndices(panel, "Path"), (k.X, k.Y)).Count > 0;
    }

    private static int PathCardsInHand(Element panel)
    {
        try
        {
            var list = panel.GetChildAtIndex(9).GetChildAtIndex(2);
            int n = 0;
            for (int i = 0; i < (int)list.ChildCount; i++)
                if (string.Equals(list.GetChildAtIndex(i).GetChildAtIndex(3)?.Text, "Path", StringComparison.OrdinalIgnoreCase)) n++;
            return n;
        }
        catch { return 0; }
    }


    // Medallions: the slot elements carry no data, but each slot's Tooltip element (created while the Temple Console is
    // open) holds the text: Tooltip.Children[0].Children[0] = name, Tooltip.Children[1].Children[0] = effect line.
    private List<(int Slot, string Name, string Effect)> ReadMedallions(Element panel)
    {
        var res = new List<(int, string, string)>();
        var list = panel?.GetChildAtIndex(11)?.GetChildAtIndex(2);
        if (list == null) return res;
        for (int i = 0; i < 6; i++)
        {
            try
            {
                var tip = list.GetChildAtIndex(i)?.Tooltip;
                if (tip == null || tip.Address == 0) continue;
                var name = tip.GetChildAtIndex(0)?.GetChildAtIndex(0)?.Text;
                var effect = tip.GetChildAtIndex(1)?.GetChildAtIndex(0)?.Text;
                if (!string.IsNullOrEmpty(name)) res.Add((i, name, effect ?? ""));
            }
            catch { }
        }
        return res;
    }
}
