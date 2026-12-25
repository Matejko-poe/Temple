using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using ExileCore2.PoEMemory.Components;
using ExileCore2.Shared.Enums;
using Newtonsoft.Json.Linq;
using Color = System.Drawing.Color;

namespace Temple;

// Inside the temple:
//  - "room finished" comes from the game: the minimap icon of a room carries the state room_complete, 1 once the room is done;
//  - in an unfinished room every living monster gets a walking path from the player, drawn on the map.
public partial class Temple
{
    // ---------- finished rooms ----------
    private readonly Dictionary<(int gx, int gy), bool> _roomFlags = new(); // icon position in the area -> finished; positions stay right when the board origin moves
    private readonly HashSet<(int x, int y)> _manualDone = new(); private long _flagsAt;

    private bool? FlagAt((int x, int y) c) { foreach (var f in _roomFlags) if (GridToCell(new Vector2(f.Key.gx, f.Key.gy)) == c) return f.Value; return null; }

    private void ReadRoomFlags()
    {
        if (Environment.TickCount64 - _flagsAt < 400) return; _flagsAt = Environment.TickCount64;
        foreach (var e in GameController.EntityListWrapper.OnlyValidEntities)
        {
            var path = e.Path; if (path == null || !path.Contains("/MinimapIcons/") || !path.Contains("Incursion")) continue;
            try
            {
                var st = e.GetComponent<StateMachine>()?.States?.FirstOrDefault(s => s.Name == "room_complete"); if (st == null) continue;
                var p = e.GridPos; _roomFlags[((int)p.X, (int)p.Y)] = st.Value == 1; // 4294967296 while unfinished
            }
            catch { }
        }
        if (!Settings.AutoWalkMark || !WorldMapOk) return;
        foreach (var f in _roomFlags)
        {
            var c = GridToCell(new Vector2(f.Key.gx, f.Key.gy)); if (!_roomIds.TryGetValue(c, out var id) || !WalkTarget(id)) continue;
            if (f.Value && !_walked.Contains(c)) { MarkVisited(c); SlWrite("room_visited", new JObject { ["x"] = c.x, ["y"] = c.y, ["room"] = id, ["source"] = "game flag", ["marked"] = true,
                ["stillAlive"] = _mobCell == c ? string.Join(", ", _mobs.Keys.Select(k => _mobNames.TryGetValue(k, out var n) ? n : "?").GroupBy(n => n).Select(g => $"{g.Count()}x {g.Key}")) : null }); }
            else if (!f.Value && _walked.Contains(c) && !_manualDone.Contains(c)) { _walked.Remove(c); _walkKey = ""; SlWrite("room_unmarked", new JObject { ["x"] = c.x, ["y"] = c.y, ["room"] = id }); }
        }
    }

    // ---------- monsters left in the current room ----------
    private sealed class MobPath { public Vector2 At; public MonsterRarity Rarity; public List<Vector2> Points; }
    private readonly Dictionary<uint, (Vector2 at, MonsterRarity rarity)> _mobs = new(); private readonly Dictionary<uint, string> _mobNames = new(); private (int x, int y)? _mobCell; private long _mobAt, _mobFloodAt;
    private volatile List<MobPath> _mobPaths = new(); private Task _mobTask; private int _mobLogged = -1;

    private void ClearMobs() { _mobs.Clear(); _mobNames.Clear(); _mobPaths = new(); _mobCell = null; _mobLogged = -1; }

    private void TickMonsters(Vector2 player)
    {
        if (Environment.TickCount64 - _mobAt < 200) return; _mobAt = Environment.TickCount64;
        if (!Settings.MonsterPaths || !WorldMapOk || _playerCell is not { } c || !_roomIds.TryGetValue(c, out var id) || !WalkTarget(id) || _walked.Contains(c)) { if (_mobCell != null) ClearMobs(); return; }
        if (_mobCell != c) { ClearMobs(); _mobCell = c; }
        var seen = new HashSet<uint>();
        foreach (var e in GameController.EntityListWrapper.OnlyValidEntities)
        {
            if (e.Type != EntityType.Monster || !e.IsHostile) continue;
            if (!e.IsAlive) { _mobs.Remove(e.Id); continue; }
            var at = e.GridPos; if (GridToCell(at) != c) continue;
            seen.Add(e.Id); _mobs[e.Id] = (at, e.Rarity); _mobNames[e.Id] = $"{e.Rarity} {e.Path?.Split('/')[^1]}";
        }
        // a monster that went out of range is remembered, until the player stands near the place and it is not there
        foreach (var k in _mobs.Where(m => !seen.Contains(m.Key) && Vector2.Distance(m.Value.at, player) < 70).Select(m => m.Key).ToList()) _mobs.Remove(k);
        if (_mobLogged != _mobs.Count) { _mobLogged = _mobs.Count; SlWrite("room_monsters", new JObject { ["x"] = c.x, ["y"] = c.y, ["room"] = id, ["left"] = _mobs.Count }); }
        if (_mobs.Count == 0) { _mobPaths = new(); return; }
        if (_mobTask is { IsCompleted: false } || Environment.TickCount64 - _mobFloodAt < 350) return; _mobFloodAt = Environment.TickCount64;
        var data = GameController.IngameState.Data.RawPathfindingData; if (data == null) return;
        var list = _mobs.Values.ToList(); var centre = CellToGrid(c); var cell = c;
        _mobTask = Task.Run(() =>
        {
            try { var r = FloodPaths(data, player, centre, list); if (_mobCell == cell) _mobPaths = r; } catch { }
        });
    }

    // One flood from the player over the walkable grid around the room gives the shortest way to every monster at once.
    private static List<MobPath> FloodPaths(int[][] data, Vector2 player, Vector2 centre, List<(Vector2 at, MonsterRarity rarity)> mobs)
    {
        const int Half = 150, W = 2 * Half + 1; int ox = (int)centre.X - Half, oy = (int)centre.Y - Half;
        bool Walk(int x, int y) { int gx = x + ox, gy = y + oy; return x >= 0 && y >= 0 && x < W && y < W && gy >= 0 && gy < data.Length && gx >= 0 && gx < data[gy].Length && data[gy][gx] >= 1; }
        var dist = new int[W * W]; Array.Fill(dist, int.MaxValue); var prev = new int[W * W]; Array.Fill(prev, -1);
        var q = new PriorityQueue<int, int>(); int px = (int)player.X - ox, py = (int)player.Y - oy;
        if (px >= 0 && py >= 0 && px < W && py < W) { dist[py * W + px] = 0; q.Enqueue(py * W + px, 0); }
        while (q.TryDequeue(out var n, out var d))
        {
            if (d > dist[n]) continue; int x = n % W, y = n / W;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            {
                if ((dx | dy) == 0 || !Walk(x + dx, y + dy) || dx != 0 && dy != 0 && (!Walk(x + dx, y) || !Walk(x, y + dy))) continue;
                int m = (y + dy) * W + x + dx, nd = d + (dx != 0 && dy != 0 ? 14 : 10); if (nd >= dist[m]) continue;
                dist[m] = nd; prev[m] = n; q.Enqueue(m, nd);
            }
        }
        var res = new List<(int len, MobPath path)>();
        foreach (var (at, rarity) in mobs)
        {
            int mx = (int)at.X - ox, my = (int)at.Y - oy, best = -1; // a monster may stand on a blocked cell: the closest reached cell next to it counts
            for (int r = 0; r <= 8 && best < 0; r++) for (int y = my - r; y <= my + r; y++) for (int x = mx - r; x <= mx + r; x++)
                if (Math.Max(Math.Abs(x - mx), Math.Abs(y - my)) == r && x >= 0 && y >= 0 && x < W && y < W && dist[y * W + x] != int.MaxValue && (best < 0 || dist[y * W + x] < dist[best])) best = y * W + x;
            var pts = new List<Vector2> { at };
            if (best >= 0) for (int n = best, i = 0; n >= 0; n = prev[n], i++) if (i % 5 == 0 || prev[n] < 0) pts.Add(new Vector2(n % W + ox, n / W + oy));
            if (best < 0) pts.Add(player); // no way found: a straight line still shows the direction
            res.Add((best < 0 ? int.MaxValue : dist[best], new MobPath { At = at, Rarity = rarity, Points = pts }));
        }
        return res.OrderBy(r => r.len).Select(r => r.path).ToList(); // nearest first
    }

    private void DrawMonsterPaths(Func<Vector2, Vector2> map)
    {
        var paths = _mobPaths;
        for (int i = Math.Min(paths.Count, 15) - 1; i >= 0; i--)
        {
            var col = i == 0 ? Color.FromArgb(240, 255, 80, 80) : Color.FromArgb(120, 255, 130, 90);
            for (int k = 0; k + 1 < paths[i].Points.Count; k++) Graphics.DrawLine(map(paths[i].Points[k]), map(paths[i].Points[k + 1]), i == 0 ? 3 : 1.5f, col);
        }
        foreach (var p in paths)
        {
            var c = p.Rarity switch { MonsterRarity.Unique => Color.Orange, MonsterRarity.Rare => Color.Yellow, MonsterRarity.Magic => Color.DeepSkyBlue, _ => Color.White };
            Graphics.DrawCircleFilled(map(p.At), p.Rarity is MonsterRarity.Unique or MonsterRarity.Rare ? 6 : 4, c, 10);
        }
    }
}
