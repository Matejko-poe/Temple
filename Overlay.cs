using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using RectangleF = ExileCore2.Shared.RectangleF;
using ExileCore2.PoEMemory;
using Hexa.NET.ImGui;

namespace Temple;

// Large, high-contrast overlay drawn with ImGui draw lists + a movable control window (toggles, auto mode, next action).
public unsafe partial class Temple
{
    private ImDrawListPtr _dl; private ImFontPtr _font; private float _s = 1f;
    private readonly List<(string Text, Color Col)> _hud = new();
    private bool _autoRouteActive;

    private static readonly Color Gold = Color.FromArgb(255, 255, 214, 40), Cyan = Color.FromArgb(255, 80, 210, 255),
        Green = Color.FromArgb(255, 70, 235, 130), Dark = Color.FromArgb(235, 12, 12, 18), Red = Color.FromArgb(255, 255, 90, 80),
        Gray = Color.FromArgb(255, 190, 190, 200);

    private void BeginOverlay()
    {
        var io = ImGui.GetIO();
        _s = Math.Max(0.6f, io.DisplaySize.X / 1920f) * 0.6f * Settings.TextScale.Value;
        _dl = ImGui.GetBackgroundDrawList(); _font = ImGui.GetFont();
        _hud.Clear();
    }

    private static uint U(Color c, int a = -1) => ImGui.GetColorU32(new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, (a < 0 ? c.A : a) / 255f));
    private static Vector4 V4(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
    private static float Pulse(double speed = 220) => 0.5f + 0.5f * (float)Math.Sin(Environment.TickCount64 / speed);

    private static Vector2[] Dia(RectangleF r, float inset)
    {
        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, hw = r.Width / 2 - inset, hh = r.Height / 2 - inset * 0.85f;
        return new[] { new Vector2(cx - hw, cy), new Vector2(cx, cy - hh), new Vector2(cx + hw, cy), new Vector2(cx, cy + hh) }; // L, T, R, B
    }
    private static Vector2 Mid(Vector2 a, Vector2 b) => (a + b) * 0.5f;
    private static Vector2 Ctr(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private void DiaFill(RectangleF r, float inset, Color fill, int fillA, Color line, float thick)
    {
        var p = Dia(r, inset);
        _dl.AddQuadFilled(p[1], p[2], p[3], p[0], U(fill, fillA));
        _dl.AddQuad(p[1], p[2], p[3], p[0], U(line), thick * _s);
    }

    private void Tag(Vector2 center, string text, Color fg, Color bg, float baseSize = 18f)
    {
        float sz = baseSize * _s; var ts = ImGui.CalcTextSize(text) * (sz / ImGui.GetFontSize()); float pad = 6f * _s;
        var mn = center - ts / 2 - new Vector2(pad, pad * 0.6f); var mx = center + ts / 2 + new Vector2(pad, pad * 0.6f);
        _dl.AddRectFilled(mn, mx, U(bg), 5f * _s);
        _dl.AddRect(mn, mx, U(fg, 210), 5f * _s, 2f, ImDrawFlags.None);
        _dl.AddText(_font, sz, center - ts / 2, U(fg), text);
    }

    private void Badge(Vector2 c, string text, Color fill, float baseR = 17f)
    {
        float rad = baseR * _s; _dl.AddCircleFilled(c, rad, U(fill)); _dl.AddCircle(c, rad, U(Color.Black), 0, 2.5f);
        float sz = baseR * 1.15f * _s; var ts = ImGui.CalcTextSize(text) * (sz / ImGui.GetFontSize());
        _dl.AddText(_font, sz, c - ts / 2, U(Color.Black), text);
    }

    private void Arrow(Vector2 from, Vector2 to, Color col, float thick = 3f)
    {
        var d = to - from; float len = d.Length(); if (len < 4) return; d /= len;
        float head = 22f * _s; var tip = to; var b = tip - d * head; var n = new Vector2(-d.Y, d.X) * head * 0.55f;
        _dl.AddLine(from, b, U(Color.Black, 90), (thick + 2) * _s); _dl.AddLine(from, b, U(col, 170), thick * _s);
        _dl.AddTriangleFilled(tip, b + n, b - n, U(col, 190));
    }

    private RectangleF? HandRect(Element panel, int idx)
    {
        try { return panel.GetChildAtIndex(9).GetChildAtIndex(2).GetChildAtIndex(idx).GetClientRectCache; } catch { return null; }
    }
    private RectangleF? SlotRect(Element panel, int slot)
    {
        try { return panel.GetChildAtIndex(11).GetChildAtIndex(2).GetChildAtIndex(slot).GetClientRectCache; } catch { return null; }
    }
    private RectangleF? CellRect(Element grid, int x, int y)
    {
        try { return grid.GetChildAtIndex(x * 9 + y).GetClientRectCache; } catch { return null; }
    }

    private void FrameRect(RectangleF r, Color col, string badge)
    {
        _dl.AddRect(new Vector2(r.X + 2, r.Y + 2), new Vector2(r.X + r.Width - 2, r.Y + r.Height - 2), U(col, 220), 4f, 2.5f, ImDrawFlags.None);
        if (badge != null) Badge(new Vector2(r.X + 2, r.Y + 2), badge, col, 14f); // small corner badge: the card / medallion stays visible
    }

    // Text next to a hand card (right side) or a medallion slot (left side): what this source will be used for.
    private void SourceTag(RectangleF r, bool medallion, string text, Color fg, Color bg)
    {
        var c = Ctr(r); float sz = 15f * _s; var ts = ImGui.CalcTextSize(text) * (sz / ImGui.GetFontSize());
        float half = ts.X / 2 + 10 * _s;
        var pos = medallion ? new Vector2(r.X - half - 8 * _s, c.Y) : new Vector2(r.X + r.Width + half + 8 * _s, c.Y);
        Tag(pos, text, fg, bg, 15f);
    }

    // ---------- coordinate grid ----------
    private void DrawGrid(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                var rr = CellRect(grid, x, y); if (rr == null) continue; var r = rr.Value;
                bool occupied = _roomIds.TryGetValue((x, y), out var id) && id != "Nothing" && id != null;
                if (occupied) continue;
                bool corner = (x == 0 || x == 8) && (y == 0 || y == 8);
                var c = Ctr(r); string label = $"{x},{y}"; float sz = (corner ? 15f : 12f) * _s;
                var ts = ImGui.CalcTextSize(label) * (sz / ImGui.GetFontSize());
                _dl.AddText(_font, sz, c - ts / 2, U(corner ? Gold : Gray, corner ? 230 : 120), label);
            }
    }

    // ---------- route to Architect / Royal Access Chamber / Atziri ----------
    private static string ShortShape(HashSet<string> d)
    {
        if (d == null) return "";
        if (d.Contains("L") && d.Contains("R")) return "straight  /";
        if (d.Contains("F") && d.Contains("B")) return "straight  \\";
        return "corner";
    }

    private List<int> HandIndices(Element panel, string text)
    {
        var res = new List<int>();
        try
        {
            var list = panel.GetChildAtIndex(9).GetChildAtIndex(2);
            for (int i = 0; i < (int)list.ChildCount; i++)
                if (string.Equals(list.GetChildAtIndex(i).GetChildAtIndex(3)?.Text, text, StringComparison.OrdinalIgnoreCase)) res.Add(i);
        }
        catch { }
        return res;
    }

    private void DrawRoute(Element panel)
    {
        ComputeRoute();
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        if (_route.Count == 0) { _hud.Add(($"ROAD: {_phase}no road needed right now", Gray)); return; }
        var allPath = HandIndices(panel, "Path");
        var pathIdx = _routeBlocked ? new List<int>() : PathCardsFor(allPath, (_route[0].X, _route[0].Y)); int paths = Math.Min(pathIdx.Count, 1); bool auto = Settings.AutoMode;
        _autoRouteActive = paths > 0;
        // Live: a Path card you select in the game is answered at once - its green cells are read and the planned tile it can take is shown.
        // Cards are named A/B/C top to bottom as they sit in the hand, so several Path cards can be told apart.
        string Name(int h) => "PATH " + (char)('A' + Math.Max(0, allPath.IndexOf(h)));
        int sel = SelectedCardIndex(panel); bool selPath = allPath.Contains(sel);
        bool selKnown = selPath && PathProbeValid && _pathLegal.ContainsKey(sel);
        int focus = selKnown ? _route.FindIndex(q => _pathLegal[sel].Contains((q.X, q.Y))) : paths > 0 ? 0 : -1;
        int card = selKnown ? (focus >= 0 ? sel : -1) : paths > 0 ? pathIdx[0] : -1;
        float pu = Pulse(260);

        foreach (var tg in _targets)
        {
            var tr = CellRect(grid, tg.x, tg.y);
            if (tr == null && tg.x == AtziriX) { var b = CellRect(grid, 8, tg.y); var a = CellRect(grid, 7, tg.y); if (a != null && b != null) tr = new RectangleF(2 * b.Value.X - a.Value.X, 2 * b.Value.Y - a.Value.Y, b.Value.Width, b.Value.Height); } // marker beyond the grid
            if (tr == null) continue;
            var r = tr.Value; DiaFill(r, 1, Red, 40, Red, 4); Tag(Ctr(r) + new Vector2(0, -26 * _s), $"TARGET: {tg.name}", Red, Dark, 17f);
        }
        foreach (var h in allPath)
        {
            var hr = HandRect(panel, h); if (hr == null) continue;
            bool known = PathProbeValid && _pathLegal.ContainsKey(h);
            int at = known ? _route.FindIndex(q => _pathLegal[h].Contains((q.X, q.Y))) : -1;
            string info = !known ? "click to check" : at >= 0 ? $"fits A{at + 1}" : "not for this road";
            if (h == card) FrameRect(hr.Value, Green, "P");
            SourceTag(hr.Value, false, $"{Name(h)}: {info}", Color.Black, h == card ? Green : at >= 0 ? Gold : Gray);
        }
        var cardRect = card >= 0 ? HandRect(panel, card) : null;

        int limit = auto ? Math.Max(focus + 1, 1) : _route.Count;
        Vector2? firstC = null;
        for (int i = 0; i < Math.Min(limit, _route.Count); i++)
        {
            var k = _route[i]; var rr = CellRect(grid, k.X, k.Y); if (rr == null) continue; var r = rr.Value;
            bool now = i == focus; var c = Ctr(r); if (now) firstC = c;
            var sides = now && card >= 0 && _pathDoors.TryGetValue(card, out var cd) ? DoorSides(cd) : k.Doors; // the real shape of the card that goes here
            DiaFill(r, 3, Green, now ? (int)(70 + 70 * pu) : 28, Green, now ? 5 : 2);
            if (sides != null)
            {
                var p = Dia(r, 3); // L, T, R, B ; door midpoints: L=(L+B), R=(T+R), F=(L+T), B=(R+B)
                var mids = new Dictionary<string, Vector2> { ["L"] = Mid(p[0], p[3]), ["R"] = Mid(p[1], p[2]), ["F"] = Mid(p[0], p[1]), ["B"] = Mid(p[2], p[3]) };
                foreach (var d in sides) if (mids.TryGetValue(d, out var m))
                    { _dl.AddLine(c, m, U(Color.Black, 200), 11f * _s); _dl.AddLine(c, m, U(now ? Color.White : Gray), 6f * _s); }
            }
            Badge(c, $"A{i + 1}", now ? Green : Gray);
            if (now) Tag(c + new Vector2(0, 34 * _s), ShortShape(sides) + (_targets.Count > 1 ? " >" + k.Target : ""), Green, Dark, 16f);
        }
        if (firstC != null && cardRect != null)
        {
            var pr = cardRect.Value; if (selKnown) Tag(firstC.Value + new Vector2(0, -34 * _s), $"PUT {Name(sel)} HERE", Green, Dark, 18f); Arrow(new Vector2(pr.X + pr.Width, pr.Y + pr.Height / 2), firstC.Value, Green);
        }
        _hud.Add((Giga ? $"ROAD -> snake / bait road: {_route.Count} Path tiles to go" : !RoadGoal ? $"PATHS -> {_route.Count} planned Path tiles to go" : $"ROAD -> {string.Join(" + ", _targets.Select(q => $"{q.name} ({q.x},{q.y}): {_route.Count(r => r.Target == q.name)}"))} Path tiles to go", Green));
        if (card >= 0 && !(PathProbeValid && _pathLegal.ContainsKey(card))) _hud.Add(($"A{focus + 1} is NOT checked yet - click a PATH card (or ANALYZE PATHS) before placing.", Gold));
        else if (card >= 0) _hud.Add(($"Put {Name(card)} on A{focus + 1} ({_route[focus].X},{_route[focus].Y}), one Path at a time. A{focus + 1}: {_route[focus].Text}", Color.White));
        else if (selKnown) _hud.Add(($"{Name(sel)} does not fit any planned tile - try another Path card.", Gold));
        else if (paths == 0) _hud.Add((allPath.Count == 0 ? "No Path card in hand - use the rooms plan below." : "DO NOT place a Path now: no card in hand is accepted on the planned road. Place rooms or reroll.", allPath.Count == 0 ? Gray : Gold));
        if (allPath.Count > 1 && !PathProbeValid) _hud.Add(("Several Path cards: click one (or press ANALYZE PATHS) to see where it fits.", Gray));
    }

    // ---------- lock medallion (Juatalotli) ----------
    private void DrawMedallionTarget(Element panel)
    {
        if (_lockSlot < 0) return; // only when we actually own a lock medallion
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        (int, int)? best = null; int bestScore = int.MinValue;
        foreach (var kv in _roomIds)
        {
            if (kv.Value == null || Array.IndexOf(MedallionSkip, kv.Value) >= 0) continue;
            _tiers.TryGetValue(kv.Key, out var tier);
            int pref = Array.IndexOf(MedallionPreference, kv.Value);
            int score = tier * 100 + (pref < 0 ? 0 : 50 - pref * 5);
            if (score > bestScore) { bestScore = score; best = kv.Key; }
        }
        if (best == null) return;
        var rr = CellRect(grid, best.Value.Item1, best.Value.Item2); if (rr == null) return; var r = rr.Value;
        float pu = Pulse(300); var c = Ctr(r); var col = Color.FromArgb(255, 255, (int)(170 + 85 * pu), 60);
        DiaFill(r, 1, col, 55, col, 5);
        Tag(c + new Vector2(0, -34 * _s), $"LOCK HERE ({best.Value.Item1},{best.Value.Item2})", Color.Black, col, 18f);
        var sr = SlotRect(panel, _lockSlot);
        if (sr != null) { FrameRect(sr.Value, col, "L"); SourceTag(sr.Value, true, $"L: lock ({best.Value.Item1},{best.Value.Item2})", Color.Black, col); Arrow(new Vector2(sr.Value.X, sr.Value.Y + sr.Value.Height / 2), c, col, 3f); }
        _hud.Add(($"LOCK medallion: use on {best.Value.Item1},{best.Value.Item2} (best ordinary room) BEFORE pressing RUN TEMPLE", col));
    }

    // ---------- room plan ----------
    private void DrawPlanner(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        bool auto = Settings.AutoMode;
        float pu = Pulse(220);
        int shown = auto ? Math.Min(1, _moves.Count) : _moves.Count;
        for (int i = 0; i < shown; i++)
        {
            var m = _moves[i]; var rr = CellRect(grid, m.X, m.Y); if (rr == null) continue; var r = rr.Value; var c = Ctr(r);
            bool first = i == 0; var col = first ? Color.FromArgb(255, 255, (int)(190 + 65 * pu), 40) : Cyan;
            DiaFill(r, first ? 2 : 6, col, first ? (int)(80 + 80 * pu) : 45, col, first ? 6 : 3);
            Badge(c, (i + 1).ToString(), col);
            Tag(c + new Vector2(0, 34 * _s), TemplePlanner.ShortName(m.Card.Room) + (m.Card.MedSlot >= 0 ? " (medallion)" : ""), first ? Color.Black : Color.White, first ? col : Color.FromArgb(215, 15, 60, 110), first ? 18f : 15f);
            // matching badge on the source (hand card or medallion slot)
            RectangleF? src = m.Card.MedSlot >= 0 ? SlotRect(panel, m.Card.MedSlot) : (m.Card.HandIndex >= 0 ? HandRect(panel, m.Card.HandIndex) : null);
            if (src != null)
            {
                FrameRect(src.Value, col, (i + 1).ToString());
                SourceTag(src.Value, m.Card.MedSlot >= 0, $"{i + 1}: {TemplePlanner.ShortName(m.Card.Room)} -> ({m.X},{m.Y})", first ? Color.Black : Color.White, first ? col : Color.FromArgb(215, 15, 60, 110));
                if (first)
                {
                    bool med = m.Card.MedSlot >= 0;
                    var from = med ? new Vector2(src.Value.X, src.Value.Y + src.Value.Height / 2) : new Vector2(src.Value.X + src.Value.Width, src.Value.Y + src.Value.Height / 2);
                    Arrow(from, c, col);
                }
            }
        }

        if (_moves.Count > 0)
        {
            var f = _moves[0];
            _hud.Add(($"1) {(f.Card.MedSlot >= 0 ? "USE MEDALLION" : "PLACE CARD")}  \"{f.Card.Text}\"  ->  cell ({f.X},{f.Y})", Gold));
            _hud.Add(($"   result: {f.Why}", Color.White));
            if (!auto)
                for (int i = 1; i < _moves.Count; i++)
                    _hud.Add(($"{i + 1}) {_moves[i].Card.Text} -> ({_moves[i].X},{_moves[i].Y})  {_moves[i].Why}", Cyan));
            _hud.Add(($"plan: {_plannerInfo}. Only GREEN cells are legal - if it is not green, skip and tell me.", Gray));
        }
        else _hud.Add(($"ROOMS: {_plannerInfo}", Green));

        if (_boost != null && (!auto || _moves.Count == 0))
        {
            var b = _boost.Value; var rr = CellRect(grid, b.x, b.y);
            if (rr != null)
            {
                var r = rr.Value; var c = Ctr(r);
                DiaFill(r, 14, Cyan, 30, Cyan, 4);
                Tag(c + new Vector2(0, -34 * _s), $"TIER +1: {TemplePlanner.ShortName(b.room)}", Color.Black, Cyan, 17f);
                var sr = _boostSlot >= 0 ? SlotRect(panel, _boostSlot) : null;
                if (sr != null) { FrameRect(sr.Value, Cyan, "T"); SourceTag(sr.Value, true, $"T: tier+1 {TemplePlanner.ShortName(b.room)} ({b.x},{b.y})", Color.Black, Cyan); Arrow(new Vector2(sr.Value.X, sr.Value.Y + sr.Value.Height / 2), c, Cyan, 4f); }
            }
            _hud.Add(($"Quipolatl medallion (tier+1): use on {TemplePlanner.ShortName(b.room)} ({b.x},{b.y}) AFTER the plan, +{b.gain:0} value", Cyan));
        }
        // Puhuarte's medallion rerolls the hand: worth it when the road still needs more Path cards than we hold and nothing else is left to place
        if (_rerollSlot >= 0 && _route.Count > 0 && _moves.Count == 0)
        {
            int have = HandIndices(panel, "Path").Count;
            if (have < _route.Count)
            {
                var rs = SlotRect(panel, _rerollSlot);
                if (rs != null) { FrameRect(rs.Value, Gold, "R"); SourceTag(rs.Value, true, $"R: reroll hand ({have}/{_route.Count} Path cards)", Color.Black, Gold); }
                _hud.Add(($"Puhuarte's medallion: reroll the hand for more Path cards (road needs {_route.Count}, you hold {have}). Use it AFTER placing the useful cards - it replaces the whole hand.", Gold));
            }
        }
        if (_moves.Count == 0 && (_boost == null) && _lockSlot < 0 && _route.Count == 0)
            _hud.Add(("Nothing left to do - press RUN TEMPLE.", Green));
    }

    // ---------- auto mode: show exactly the step the executor will perform next ----------
    private AutoStep _prev; private long _prevAt; private long _scoreAt; private string _scoreLine = "";
    private void DrawAutoPreview(Element panel)
    {
        long now = Environment.TickCount64;
        if (!_autoRun && now - _prevAt > 500) { _prevAt = now; _prev = NextStep(panel); }
        var st = _autoRun ? _cur : _prev;
        if (st == null) { _hud.Add(("AUTO: nothing left to do - press RUN TEMPLE.", Green)); return; }
        float pu = Pulse(220); var col = Color.FromArgb(255, 255, (int)(190 + 65 * pu), 40);
        DiaFill(st.CellR, 2, col, (int)(80 + 80 * pu), col, 6);
        var c = Ctr(st.CellR); Badge(c, "1", col);
        Tag(c + new Vector2(0, 34 * _s), st.Name, Color.Black, col, 18f);
        FrameRect(st.SrcR, col, "1");
        SourceTag(st.SrcR, st.FromMed, st.Name, Color.Black, col);
        var sc = Ctr(st.SrcR);
        Arrow(st.FromMed ? new Vector2(st.SrcR.X, sc.Y) : new Vector2(st.SrcR.X + st.SrcR.Width, sc.Y), c, col);
        _hud.Add(($"AUTO next: {st.Name}", Gold));
        _hud.Add(("Press 'AUTO-PLACE' (all steps) or '1 step'. RUN TEMPLE is never pressed for you.", Gray));
    }

    // "ANALYZE PATHS": reads which cells the game accepts for every Path card in the hand. Flashes yellow while Path cards are in the hand
    // and their legal cells have not been analysed for the current board (the result is stale after every change).
    private void DrawPathButton(Element panel, float s)
    {
        bool need = Settings.ShowArchitectRoute && PathCardsInHand(panel) > 0 && !AllPathKnown(panel);
        if (need)
        {
            float p = 0.5f + 0.5f * (float)Math.Sin(Environment.TickCount64 / 180.0);
            ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.95f, 0.8f, 0.05f, 0.35f + 0.65f * p));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1f, 0.88f, 0.2f, 1f));
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0f, 0f, 0f, 1f));
        }
        bool click = ImGui.Button("ANALYZE PATHS");
        if (need) ImGui.PopStyleColor(3);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Checks which cells the game accepts for each Path card in your hand, so the road suggestion uses a card that really fits. Selecting a Path card yourself does the same for that card.");
        if (click) StartPathProbe();
    }

    // ---------- movable control window ----------
    private void DrawControlWindow(Element panel)
    {
        var io = ImGui.GetIO(); float s = _s;
        try
        {
            var mr = panel.GetChildAtIndex(11).GetClientRectCache;
            ImGui.SetNextWindowPos(new Vector2(Math.Min(mr.X - 120 * s, io.DisplaySize.X - 520 * s), Math.Max(10, mr.Y - 360 * s)), ImGuiCond.FirstUseEver);
        }
        catch { ImGui.SetNextWindowPos(new Vector2(io.DisplaySize.X - 520 * s, 120), ImGuiCond.FirstUseEver); }
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(0.047f, 0.047f, 0.078f, 0.84f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(1f, 0.78f, 0.25f, 0.55f));
        ImGui.PushStyleColor(ImGuiCol.TitleBg, new Vector4(0.10f, 0.08f, 0.03f, 0.9f));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, new Vector4(0.30f, 0.22f, 0.04f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, new Vector4(1f, 0.78f, 0.25f, 1f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f); ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        bool open = ImGui.Begin("Temple##th", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse);
        if (!open) { ImGui.End(); ImGui.PopStyleVar(2); ImGui.PopStyleColor(5); return; }
        _winPos = ImGui.GetWindowPos(); _winSize = ImGui.GetWindowSize();
        ImGui.PushFont(ImGui.GetFont(), 15f * s);
        bool on = Settings.ShowGuide.Value;
        if (ImGui.Checkbox("OVERLAY ON", ref on)) Settings.ShowGuide.Value = on;
        {   // farm goal selector + how the current board scores under every goal
            ImGui.SetNextItemWidth(260 * s);
            if (ImGui.BeginCombo("Farm goal", Settings.FarmGoal.Value))
            {
                foreach (var g in TemplePlanner.Goals)
                    if (ImGui.Selectable(g, g == Settings.FarmGoal.Value)) { Settings.FarmGoal.Value = g; _plannerTick = DateTime.MinValue; }
                ImGui.EndCombo();
            }
        }
        ImGui.Separator();
        // one button does everything: road, rooms, tier and lock medallions. No scan: the legal cells are computed from the board and the cards.
        if (_autoRun || _verifyRun || _preActive)
        {
            if (ImGui.Button("STOP", new Vector2(260 * s, 34 * s)))
            {
                if (_verifyRun || _preActive) { _pre.Clear(); _preActive = false; StopVerify("Scan stopped (button)", Color.Orange); }
                if (_autoRun) StopAuto("stopped (button)");
            }
        }
        else if (ImGui.Button("AUTO-PLACE", new Vector2(260 * s, 34 * s)) && !AskForExtraCard()) StartAuto(false);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 420 * s); // under the buttons, wrapped - never widens the window
        ImGui.TextColored(V4(_autoRun ? Gold : Gray), $"{_autoStatus}  [stop: {Settings.StopKey.Value}]");
        ImGui.PopTextWrapPos();
        { var (ct, cc) = ChecksLine(); ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 560 * s); ImGui.TextColored(V4(cc), ct); ImGui.PopTextWrapPos(); }
        ImGui.Separator();
        if (_vReport.Count > 0)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 560 * s);
            foreach (var (t, c) in _vReport) ImGui.TextColored(V4(Color.FromArgb(c.A, c.R, c.G, c.B)), t);
            ImGui.PopTextWrapPos(); ImGui.Separator();
        }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 560 * s);
        if (!on) ImGui.TextColored(V4(Gray), "Overlay is off.");
        else foreach (var (t, c) in _hud) ImGui.TextColored(V4(c), t);
        ImGui.PopTextWrapPos();
        ImGui.Separator();
        if (ImGui.CollapsingHeader("Options and checks"))
        {
            if (!_autoRun && !_verifyRun && !_preActive)
            {
                if (ImGui.Button("1 step")) StartAuto(true);
                ImGui.SameLine(0, 10 * s); if (ImGui.Button("SCAN ALL")) ScanAll();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Optional check: clicks every card and compares the computed cells with the green cells of the game. The plan does not need it.");
                ImGui.SameLine(0, 10 * s); DrawPathButton(panel, s);
            }
            bool auto = Settings.AutoMode.Value;
            if (ImGui.Checkbox("AUTO MODE (one step at a time)", ref auto)) Settings.AutoMode.Value = auto;
            bool rt = Settings.ShowArchitectRoute.Value; if (ImGui.Checkbox("Road", ref rt)) Settings.ShowArchitectRoute.Value = rt;
            ImGui.SameLine(0, 14 * s);
            bool pl = Settings.UsePlanner.Value; if (ImGui.Checkbox("Rooms plan", ref pl)) Settings.UsePlanner.Value = pl;
            ImGui.SameLine(0, 14 * s);
            bool md = Settings.ShowMedallionTarget.Value; if (ImGui.Checkbox("Medallions", ref md)) Settings.ShowMedallionTarget.Value = md;
            ImGui.SameLine(0, 14 * s);
            bool gr = Settings.ShowGrid.Value; if (ImGui.Checkbox("Grid", ref gr)) Settings.ShowGrid.Value = gr;
            ImGui.SameLine(0, 14 * s);
            bool wr = Settings.ShowWalkRoute.Value; if (ImGui.Checkbox("Walk", ref wr)) Settings.ShowWalkRoute.Value = wr;
            if (Settings.ShowWalkRoute.Value)
            {
                ImGui.SameLine(0, 8 * s); if (ImGui.SmallButton("done")) WalkDone();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Mark the next stop of the walk route as visited (it greys out and the route continues from there)");
                ImGui.SameLine(0, 4 * s); if (ImGui.SmallButton("undo")) WalkUndo();
                ImGui.SameLine(0, 4 * s); if (ImGui.SmallButton("reset")) WalkReset();
            }
            if (Environment.TickCount64 - _scoreAt > 700)
            {
                _scoreAt = Environment.TickCount64;
                var bd = new string[9, 9];
                foreach (var kv in _roomIds) if (kv.Key.Item1 is >= 0 and < 9 && kv.Key.Item2 is >= 0 and < 9 && kv.Value != "Nothing") bd[kv.Key.Item1, kv.Key.Item2] = kv.Value;
                _scoreLine = string.Join("  ", TemplePlanner.ScoreAll(bd).Select(sc => $"{sc.goal.Split(' ')[0]} {sc.value:0}"));
            }
            ImGui.TextColored(V4(Gray), "Board value per goal: " + _scoreLine);
            if (_runStart == null) { if (ImGui.Button("START RUN")) StartRun(); } else if (ImGui.Button($"END RUN (live {_runLive:+0.#;-0.#} ex)")) EndRun();
            if (_runStart != null && Environment.TickCount64 - _runLiveAt > 2000) { _runLiveAt = Environment.TickCount64; var bb = BackpackEx(); if (bb >= 0) _runLive = bb - _runStartEx; }
            if (_runNote != "") ImGui.TextColored(V4(Gray), _runNote);
        }
        if (ImGui.CollapsingHeader("Run log (loot per goal)")) DrawRunStats();
        ImGui.PopFont();
        ImGui.End();
        ImGui.PopStyleVar(2); ImGui.PopStyleColor(5);
    }
}
