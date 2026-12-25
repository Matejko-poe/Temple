using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using ExileCore2.PoEMemory;

namespace Temple;

// Walk route: the shortest order in which to run through every reachable room of the temple, drawn on the board. The board is a graph (a door on both
// sides of two neighbouring cells = a passage); the order is a nearest-neighbour tour improved by 2-opt, starting at the Entrance and, when the road to
// Atziri is built, ending at the Atziri door. Inside the temple the start is the cell the player stands in (WalkWorld.cs). Every room that can be reached
// counts, rewards and biomes included (looting them is what sets the 0x40 flag).
public partial class Temple
{
    private List<(int x, int y)> _walkOrder = new(); private List<List<(int x, int y)>> _walkLegs = new(); private string _walkKey = ""; private int _walkLen;
    private readonly List<(int x, int y)> _walked = new(); // rooms already visited, in the order they were done (marked by the buttons)

    private static bool WalkTarget(string id) => id != null && id != "Nothing" && id != "Path" && id != "PoweredPath" && id != "Entrance" && id != "AccessChamber" && id != "Atziri";
    private static bool OneTimeReward(string id) => id != null && (id.EndsWith("Reward") || id.StartsWith("Biome"));
    // Using the device of these rooms costs the room at the next close (Treasure Vault: opening the central vault; the others from tier III).
    // Source: honorcodes' Temple Solver; the Vault part matches our data (opened vaults vanished).
    private bool CostsRoom((int x, int y) c) => _roomIds.TryGetValue(c, out var id)
        && (id == "Vault" || (_tiers.TryGetValue(c, out var t) && t >= 3 && id is "AlchemyLab" or "Thaumaturge" or "Corruption" or "SacrificialChamber"));
    private void MarkVisited((int x, int y) c) { if (!_walked.Contains(c)) { _walked.Add(c); _walkKey = ""; } }
    private Color LegColor(int i, int alpha) { float f = _walkLegs.Count <= 1 ? 0 : i / (float)(_walkLegs.Count - 1); return Color.FromArgb(alpha, (int)(60 + 195 * f), (int)(255 - 140 * f), 255 - (int)(215 * f)); } // blue -> orange along the run

    private void ComputeWalk()
    {
        if (!_inTemple) _walked.RemoveAll(c => !_roomIds.TryGetValue(c, out var wid) || !WalkTarget(wid)); // a visited room that vanished is dropped
        var key = string.Join(",", _roomIds.OrderBy(k => k.Key).Select(k => $"{k.Key.Item1}{k.Key.Item2}{k.Value}")) + "|" + string.Join(",", _walked) + "|" + string.Join(",", _doomed.OrderBy(c => c)) + "|" + _playerCell;
        if (key == _walkKey) return; _walkKey = key; var oldOrder = _walkOrder; _walkOrder = new(); _walkLegs = new(); _walkLen = 0;
        var doors = TemplePlanner.Doors; if (doors == null) return;
        bool Has((int, int) c) => _roomIds.TryGetValue(c, out var id) && id != null && id != "Nothing";
        var adj = new Dictionary<(int, int), List<(int, int)>>();
        foreach (var c in _roomIds.Keys.Where(Has))
        {
            adj[c] = new();
            for (int d = 0; d < 4; d++)
            {
                var n = (c.Item1 + DX[d], c.Item2 + DY[d]);
                if (Has(n) && doors.TryGetValue(c, out var dc) && dc.Contains((DX[d], DY[d])) && doors.TryGetValue(n, out var dn) && dn.Contains((-DX[d], -DY[d]))) adj[c].Add(n);
            }
        }
        var start = _playerCell is { } here ? here : _walked.Count > 0 ? _walked[^1] : _roomIds.FirstOrDefault(k => k.Value == "Entrance").Key; if (!Has(start)) return; // from the player, else from the last visited room
        (Dictionary<(int, int), int> dist, Dictionary<(int, int), (int, int)> prev) Bfs((int, int) s)
        {
            var dist = new Dictionary<(int, int), int> { [s] = 0 }; var prev = new Dictionary<(int, int), (int, int)>(); var q = new Queue<(int, int)>(); q.Enqueue(s);
            while (q.Count > 0) { var c = q.Dequeue(); foreach (var n in adj[c]) if (!dist.ContainsKey(n)) { dist[n] = dist[c] + 1; prev[n] = c; q.Enqueue(n); } }
            return (dist, prev);
        }
        var fromStart = Bfs(start);
        var targets = _roomIds.Where(k => WalkTarget(k.Value) && !_walked.Contains(k.Key) && !_doomed.Contains(k.Key) && fromStart.dist.ContainsKey(k.Key)).Select(k => k.Key).OrderBy(c => c).ToList();
        if (targets.Count == 0) return;
        // the end of the run: the Atziri door cell when the road reaches it
        (int, int)? end = _roomIds.TryGetValue((8, 4), out var eid) && (eid == "Path" || eid == "PoweredPath") && fromStart.dist.ContainsKey((8, 4)) ? (8, 4) : null;
        var nodes = new List<(int, int)> { start }; nodes.AddRange(targets); if (end != null) nodes.Add(end.Value);
        var bfs = nodes.Distinct().ToDictionary(n => n, n => Bfs(n)); int Dd((int, int) a, (int, int) b) => bfs[a].dist.TryGetValue(b, out var v) ? v : 999;
        // nearest neighbour
        var order = new List<(int, int)> { start }; var left = new HashSet<(int, int)>(targets);
        while (left.Count > 0) { var cur = order[^1]; var nx = left.OrderBy(t => Dd(cur, t)).ThenBy(t => t).First(); order.Add(nx); left.Remove(nx); }
        if (end != null) order.Add(end.Value);
        // 2-opt on the open path (first node fixed, last node fixed when it is the Atziri door)
        int lastFixed = end != null ? 1 : 0; bool improved = true; int guard = 0;
        while (improved && guard++ < 200)
        {
            improved = false;
            for (int i = 1; i < order.Count - 1 - lastFixed; i++)
                for (int j = i + 1; j < order.Count - lastFixed; j++)
                {
                    int before = Dd(order[i - 1], order[i]) + (j + 1 < order.Count ? Dd(order[j], order[j + 1]) : 0);
                    int after = Dd(order[i - 1], order[j]) + (j + 1 < order.Count ? Dd(order[i], order[j + 1]) : 0);
                    if (after < before) { order.Reverse(i, j - i + 1); improved = true; }
                }
        }
        // keep the previous order while it is still as short: the route must not flip between equal choices at every step of the player
        var kept = new List<(int, int)> { start }; if (targets.Contains(start)) kept.Add(start); // an unfinished room the player stands in always comes first
        kept.AddRange(oldOrder.Skip(1).Where(c => c != start && targets.Contains(c) && c != end)); if (end != null) kept.Add(end.Value);
        int Len(List<(int, int)> o) { int l = 0; for (int i = 0; i + 1 < o.Count; i++) l += Dd(o[i], o[i + 1]); return l; }
        if (kept.Count == order.Count && Len(kept) <= Len(order)) order = kept;
        _walkOrder = order;
        for (int i = 0; i + 1 < order.Count; i++)
        {
            var leg = new List<(int, int)>(); var t = order[i + 1]; var pv = bfs[order[i]].prev;
            while (t != order[i] && pv.ContainsKey(t)) { leg.Add(t); t = pv[t]; }
            leg.Add(order[i]); leg.Reverse(); _walkLegs.Add(leg); _walkLen += Math.Max(0, leg.Count - 1);
        }
    }

    private void DrawWalkRoute(Element panel)
    {
        ComputeWalk(); var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        if (_walkOrder.Count < 2) { if (_walked.Count > 0) { var cc = grid.GetChildAtIndex(_walked[^1].x * 9 + _walked[^1].y).GetClientRectCache; Graphics.DrawTextWithBackground("ALL ROOMS DONE", new Vector2(cc.X - 30, cc.Y - 36), Color.Black, Color.FromArgb(235, 120, 255, 150)); } return; }
        Vector2 Ctr((int x, int y) c) { var r = grid.GetChildAtIndex(c.x * 9 + c.y).GetClientRectCache; return new Vector2(r.X + r.Width / 2, r.Y + r.Height / 2); }
        for (int i = 0; i < _walkLegs.Count; i++)
        {
            var col = LegColor(i, 220);
            var leg = _walkLegs[i];
            for (int k = 0; k + 1 < leg.Count; k++) Graphics.DrawLine(Ctr(leg[k]) + new Vector2(3, 3), Ctr(leg[k + 1]) + new Vector2(3, 3), 4, col);
        }
        for (int i = 1; i < _walkOrder.Count; i++)
        {
            var c = Ctr(_walkOrder[i]); bool atz = i == _walkOrder.Count - 1 && _walkOrder[i] == (8, 4);
            Graphics.DrawTextWithBackground(atz ? "ATZIRI" : i.ToString(), new Vector2(c.X - 18, c.Y - 36), Color.Black, Color.FromArgb(235, 120, 255, 150));
        }
        foreach (var w in _walked.Concat(_doomed.Where(c => _roomIds.TryGetValue(c, out var did) && WalkTarget(did) && !_walked.Contains(c)))) { var c = Ctr(w); Graphics.DrawTextWithBackground("done", new Vector2(c.X - 16, c.Y - 36), Color.White, Color.FromArgb(200, 90, 90, 90)); Graphics.DrawFrame(new ExileCore2.Shared.RectangleF(c.X - 30, c.Y - 30, 60, 60), Color.FromArgb(160, 120, 120, 120), 3); }
        foreach (var d in _walkOrder.Skip(1).Where(CostsRoom).Distinct()) { var c = Ctr(d); Graphics.DrawTextWithBackground("device = room lost", new Vector2(c.X - 50, c.Y + 16), Color.White, Color.FromArgb(225, 180, 40, 40)); }
        var s = Ctr(_walkOrder[0]); Graphics.DrawTextWithBackground($"{(_playerCell != null ? "YOU" : _walked.Count > 0 ? "NOW" : "START")}  ({_walkOrder.Count - 1} stops left, {_walkLen} steps)", new Vector2(s.X - 50, s.Y - 36), Color.Black, Color.FromArgb(235, 255, 215, 0));
    }

    // Marks the next stop of the route as visited (the route is recomputed from there) / undoes the last mark / forgets all marks.
    private void WalkDone() { ComputeWalk(); if (_walkOrder.Count >= 2 && WalkTarget(_roomIds.TryGetValue(_walkOrder[1], out var id) ? id : null)) { _manualDone.Add(_walkOrder[1]); _walked.Add(_walkOrder[1]); _walkKey = ""; } }
    // Two rooms of one kind look alike on the map: say that the next one is not the one already finished.
    private string RoomLabel((int x, int y) c, string id)
    {
        var name = TemplePlanner.ShortName(id);
        return _walked.Any(w => w != c && _roomIds.TryGetValue(w, out var o) && o == id) ? $"the OTHER {name} (one is already done)" : name;
    }
    private void WalkUndo() { if (_walked.Count > 0) { _manualDone.Remove(_walked[^1]); _walked.RemoveAt(_walked.Count - 1); _walkKey = ""; } }
    private void WalkReset() { _walked.Clear(); _manualDone.Clear(); _walkKey = ""; }
}
