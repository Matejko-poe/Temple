using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Color = System.Drawing.Color;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.Shared.Enums;
using GameOffsets2.Native;
using Newtonsoft.Json.Linq;

namespace Temple;

// The board inside the real temple area. Rooms stand on a square lattice: centre of board cell (x,y) = (OriginX + 230*x, OriginY - 230*y) in grid units
// (2026-12-22: 6 of 6 minimap icons and 9 of 9 "Room Completed" positions fell on the right cell). This gives:
//  - the player's current cell, so the walk route starts where the player stands;
//  - automatic "visited" marks: the cell in which "Room Completed" appears;
//  - the route drawn on the in-game map, with the real walking path to the next room taken from the Radar plugin when it is enabled.
public partial class Temple
{
    private const float CellPitch = 230f;
    private float _wOriginX = 517f, _wOriginY = 1897f; private int _wIconsOk, _wIconsBad;
    private readonly Dictionary<(int, int), (string type, float x, float y)> _wIcons = new();
    private bool _inTemple, _skipWas; private uint _wHash; private (int x, int y)? _playerCell; private long _wTickAt, _wIconAt, _wDoneAt; private bool _wTextWas;

    private Vector2 CellToGrid((int x, int y) c) => new(_wOriginX + CellPitch * c.x, _wOriginY - CellPitch * c.y);
    private (int x, int y) GridToCell(Vector2 g) => ((int)MathF.Round((g.X - _wOriginX) / CellPitch), (int)MathF.Round((_wOriginY - g.Y) / CellPitch));
    private bool RoomAt((int, int) c) => _roomIds.TryGetValue(c, out var id) && id != null && id != "Nothing";

    // Called every frame, also with the console closed.
    private void WalkWorldTick(bool consoleOpen)
    {
        try
        {
            bool skip = _inTemple && Input.IsKeyDown(Settings.SkipRoomKey.Value);
            if (skip && !_skipWas) { WalkDone(); SlWrite("room_skipped", new JObject { ["walked"] = _walked.Count }); }
            _skipWas = skip;
            if (Environment.TickCount64 - _wTickAt >= 200)
            {
                _wTickAt = Environment.TickCount64;
                var area = GameController.Area?.CurrentArea; var name = area?.Name ?? "";
                _inTemple = name.Contains("Atziri's Temple", StringComparison.OrdinalIgnoreCase); // not the campaign temples
                if (!_inTemple) { _playerCell = null; _wTextWas = false; StopRadar(); return; }
                if (area.Hash != _wHash) { _wHash = area.Hash; WalkReset(); _roomFlags.Clear(); ClearMobs(); _wIcons.Clear(); _wIconsOk = _wIconsBad = 0; _wOriginX = 517f; _wOriginY = 1897f; _walkedSaved = ""; LoadWalked(); } // a new temple instance; re-entering the same one keeps the marks
                if (_roomIds.Count == 0) LoadRoomsFromHiddenConsole(); // plugin started or reloaded inside the temple: the console was never open for it
                var pl = GameController.Player; if (pl == null) return;
                var pc = GridToCell(pl.GridPos); _playerCell = RoomAt(pc) ? pc : null;
                if (Environment.TickCount64 - _wIconAt > 1500) { _wIconAt = Environment.TickCount64; CheckIcons(); }
                ReadRoomFlags();
                WatchRoomCompleted();
                MarkEnteredReward(pl.GridPos);
                MarkEmptyRoom(pl.GridPos);
                TickMonsters(pl.GridPos);
                SaveWalked();
            }
            if (_inTemple && !consoleOpen && Settings.ShowWalkRoute && Settings.WalkRouteOnMap) DrawWalkOnMap(); else StopRadar();
        }
        catch (Exception e) { _slNote = "Walk route error: " + e.Message; }
    }

    // The Temple Console element stays in the UI tree while it is closed, with the room data of the running temple.
    private void LoadRoomsFromHiddenConsole() { var e = FindHiddenConsole(); if (e != null) ReloadRoomsIfNeeded(e); }

    private ExileCore2.PoEMemory.Element FindHiddenConsole()
    {
        var ui = GameController.IngameState?.IngameUi; if (ui == null) return null;
        for (int i = 0; i < (int)ui.ChildCount; i++)
        {
            var e = ui.GetChildAtIndex(i);
            if (e == null || e.ChildCount < 10 || e.GetChildAtIndex(2)?.GetChildAtIndex(0)?.Text?.Contains("Temple Console", StringComparison.OrdinalIgnoreCase) != true) continue;
            return e;
        }
        return null;
    }

    // The minimap icons of the rooms carry the room type, so they tell whether the lattice origin is right for this instance; if another origin explains
    // clearly more icons, it is used instead.
    private void CheckIcons()
    {
        if (_roomIds.Count == 0) return;
        int before = _wIcons.Count;
        foreach (var e in GameController.EntityListWrapper.OnlyValidEntities)
        {
            var path = e.Path; if (path == null || !path.Contains("/MinimapIcons/")) continue;
            var m = Regex.Match(path, @"/MinimapIcons/([A-Za-z]+?)(?:Room)?(?:T\d)?MinimapIcon"); if (!m.Success) continue;
            var p = e.GridPos; _wIcons[((int)p.X, (int)p.Y)] = (m.Groups[1].Value, p.X, p.Y);
        }
        if (_wIcons.Count == 0) return;
        bool Same(string icon, string id) => id != null && (id.StartsWith(icon, StringComparison.OrdinalIgnoreCase) || icon.StartsWith(id, StringComparison.OrdinalIgnoreCase));
        int Score(float ox, float oy) => _wIcons.Values.Count(i =>
        {
            float fx = (i.x - ox) / CellPitch, fy = (oy - i.y) / CellPitch; int cx = (int)MathF.Round(fx), cy = (int)MathF.Round(fy);
            return Math.Abs(fx - cx) < 0.15f && Math.Abs(fy - cy) < 0.15f && _roomIds.TryGetValue((cx, cy), out var id) && Same(i.type, id);
        });
        int cur = Score(_wOriginX, _wOriginY), best = cur; float bx = _wOriginX, by = _wOriginY;
        if (cur < _wIcons.Count)
            foreach (var i in _wIcons.Values)
                foreach (var r in _roomIds.Where(r => Same(i.type, r.Value)))
                {
                    float ox = i.x - CellPitch * r.Key.Item1, oy = i.y + CellPitch * r.Key.Item2; int sc = Score(ox, oy);
                    // one icon is enough when the current origin explains none; among equal ones the origin closest to the current one wins (seen: exactly one row off)
                    float far = Math.Abs(ox - _wOriginX) + Math.Abs(oy - _wOriginY);
                    if (sc > best || sc == best && best > cur && far < Math.Abs(bx - _wOriginX) + Math.Abs(by - _wOriginY)) { best = sc; bx = ox; by = oy; }
                }
        bool moved = best > cur; _wOriginX = bx; _wOriginY = by; _wIconsOk = best; _wIconsBad = _wIcons.Count - best;
        if (moved || _wIcons.Count != before) SlWrite("walk_map_check", new JObject { ["icons"] = _wIcons.Count, ["match"] = best, ["originX"] = _wOriginX, ["originY"] = _wOriginY, ["moved"] = moved });
    }
    private bool WorldMapOk => _wIconsOk >= _wIconsBad; // no icons seen yet = trust the known lattice

    // "Room Completed" banner, read directly from its place in the UI (the once-a-second full scan in SessionLog.cs is the fallback).
    private void WatchRoomCompleted()
    {
        var e = GameController.IngameState?.IngameUi?.GetChildAtIndex(46); bool on = false;
        for (int i = 0; i < 4 && e != null; i++) { if (!e.IsVisibleLocal) { e = null; break; } e = e.GetChildAtIndex(0); }
        if (e != null && e.IsVisibleLocal) on = IsRoomCompleted(e.Text);
        if (on && !_wTextWas) OnRoomCompletedHere("banner");
        _wTextWas = on;
    }
    private static bool IsRoomCompleted(string t) => t != null && t.Trim().StartsWith("Room Completed", StringComparison.OrdinalIgnoreCase);

    private void OnRoomCompletedHere(string source)
    {
        if (Environment.TickCount64 - _wDoneAt < 4000) return; // the banner and the fallback scan report the same completion
        _wDoneAt = Environment.TickCount64;
        var c = GridToCell(GameController.Player.GridPos); _roomIds.TryGetValue(c, out var id);
        bool mark = Settings.AutoWalkMark && WorldMapOk && WalkTarget(id) && FlagAt(c) == null; // rooms with an icon are marked by the game's own flag
        if (mark) MarkVisited(c);
        SlWrite("room_visited", new JObject { ["x"] = c.x, ["y"] = c.y, ["room"] = id, ["source"] = source, ["marked"] = mark });
    }

    // Reward and biome rooms may not show the banner: they count as visited once the player has stood near their centre.
    private void MarkEnteredReward(Vector2 grid)
    {
        if (_playerCell is not { } c || !Settings.AutoWalkMark || !WorldMapOk || _walked.Contains(c) || FlagAt(c) != null || !_roomIds.TryGetValue(c, out var id) || !OneTimeReward(id)) return;
        if (Vector2.Distance(grid, CellToGrid(c)) > 55) return;
        MarkVisited(c); SlWrite("room_visited", new JObject { ["x"] = c.x, ["y"] = c.y, ["room"] = id, ["source"] = "entered", ["marked"] = true });
    }

    // ---------- Radar plugin: the real walking path to the next stop ----------
    private CancellationTokenSource _rdCts; private (int x, int y)? _rdTarget; private volatile List<Vector2i> _rdPath; private Task _rdTask; private long _rdAt;
    private void StopRadar() { if (_rdCts != null) { try { _rdCts.Cancel(); } catch { } _rdCts = null; } _rdTarget = null; _rdPath = null; _rdTask = null; }
    private void AskRadar((int x, int y) target)
    {
        // same target: keep the running request; ask again after 3 s when Radar was not ready / not there, after 10 s when it found no way (e.g. a closed door)
        if (_rdTarget == target)
        {
            if (_rdPath != null || _rdTask is { IsCompleted: false }) return;
            if (Environment.TickCount64 - _rdAt < (_rdTask is { IsCompletedSuccessfully: true } ? 10000 : 3000)) return;
        }
        StopRadar(); _rdTarget = target; _rdAt = Environment.TickCount64;
        Func<Vector2, Action<List<Vector2i>>, CancellationToken, Task> look = null;
        try { look = GameController.PluginBridge?.GetMethod<Func<Vector2, Action<List<Vector2i>>, CancellationToken, Task>>("Radar.LookForRoute"); } catch { }
        if (look == null) return; // Radar not installed or disabled: straight lines only
        var cts = _rdCts = new CancellationTokenSource(); var token = cts.Token;
        try { _rdTask = look(NearestWalkable(CellToGrid(target)), p => { if (!token.IsCancellationRequested && p is { Count: > 0 }) _rdPath = new List<Vector2i>(p); }, token); }
        catch { _rdTask = null; }
        _ = _rdTask?.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // observed here, handled by the retry above
    }

    // The exact centre of a room can be a pillar or a pit: take the closest walkable grid cell.
    private Vector2 NearestWalkable(Vector2 g)
    {
        try
        {
            var d = GameController.IngameState.Data.RawPathfindingData; int gx = (int)g.X, gy = (int)g.Y; if (d == null) return g;
            for (int r = 0; r <= 80; r++)
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx += Math.Abs(dy) == r ? 1 : Math.Max(1, 2 * r))
                    {
                        int x = gx + dx, y = gy + dy; if (y < 0 || y >= d.Length || x < 0 || x >= d[y].Length) continue;
                        if (d[y][x] >= 1) return new Vector2(x, y);
                    }
        }
        catch { }
        return g;
    }

    private void DrawWalkOnMap()
    {
        if (_roomIds.Count == 0 || !WorldMapOk) { StopRadar(); return; }
        ComputeWalk();
        if (_walkOrder.Count >= 2 && _walkOrder[1] != _playerCell) AskRadar(_walkOrder[1]); else StopRadar();
        var ui = GameController.IngameState.IngameUi;
        if (ui.Map.VisibleSubMap == VisibleSubMap.None || ui.FullscreenPanels.Any(p => p.IsVisible) || ui.LargePanels.Any(p => p.IsVisible)) return;
        using var clip = Graphics.MapSurfaceClip(VisibleSubMap.Any);
        bool large = ui.Map.VisibleSubMap == VisibleSubMap.Large;
        Vector2 M(Vector2 g) => Graphics.GridToMap(g, g, VisibleSubMap.Any);
        foreach (var w in _walked.Concat(_doomed).Distinct()) if (large && RoomAt(w)) Tag("done", M(CellToGrid(w)), Color.White, Color.FromArgb(170, 80, 80, 80));
        DrawMonsterPaths(M);
        if (_walkOrder.Count < 2) return;
        bool here = _playerCell is { } pcell && _walkOrder[1] == pcell; // the next stop is the unfinished room the player stands in
        for (int i = _walkLegs.Count - 1; i >= 0; i--)
        {
            if (here && i == 0) continue;
            var leg = _walkLegs[i]; bool next = i == 0; var path = next ? _rdPath : null;
            if (path is { Count: > 1 })
            {
                Vector2? prev = null;
                for (int k = 0; k < path.Count; k += k + 6 < path.Count || k == path.Count - 1 ? 6 : path.Count - 1 - k)
                { var p = M(new Vector2(path[k].X, path[k].Y)); if (prev is { } q) Graphics.DrawLine(q, p, 3, Color.FromArgb(240, 120, 255, 150)); prev = p; }
                continue;
            }
            for (int k = 0; k + 1 < leg.Count; k++) Graphics.DrawLine(M(CellToGrid(leg[k])), M(CellToGrid(leg[k + 1])), next ? 3 : 2, next ? Color.FromArgb(240, 120, 255, 150) : LegColor(i, large ? 150 : 90));
        }
        for (int i = _walkOrder.Count - 1; i >= 1; i--)
        {
            var c = _walkOrder[i]; if (!large && i > 1) continue; bool atz = c == (8, 4) && i == _walkOrder.Count - 1;
            _roomIds.TryGetValue(c, out var id);
            Tag(atz ? "ATZIRI" : i == 1 && here ? $"CLEAR THIS ROOM: {(_mobs.Count > 0 ? _mobs.Count + " monsters in range" : "no monsters in range")}" : i == 1 ? $"NEXT: {RoomLabel(c, id)}{(CostsRoom(c) ? " - its device costs the room" : "")}" : i.ToString(), M(CellToGrid(c)), Color.Black, i == 1 ? Color.FromArgb(235, 255, 215, 0) : Color.FromArgb(200, 120, 255, 150));
        }
        void Tag(string t, Vector2 at, Color fg, Color bg) { var sz = Graphics.MeasureText(t); Graphics.DrawTextWithBackground(t, at - sz / 2, fg, bg); }
    }
}
