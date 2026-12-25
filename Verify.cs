using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using ExileCore2;
using ExileCore2.PoEMemory;
using Hexa.NET.ImGui;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Temple;

// "Verify legality": for a few cards in the hand it selects the card, hides every overlay, takes a screenshot of the game
// window and reads which empty cells the game paints green. That is compared with what the planner thinks is legal.
// (The green highlight is not stored anywhere we could find - tile memory, panel and its objects do not change
// when a card is selected - so the picture is the only source.)
public unsafe partial class Temple
{
    private enum VP { Idle, Hide, MoveCard, Settle, DownCard, UpCard, WaitSel, MoveBoard, Shot, Unselect, UnDown, UnUp }
    private bool _verifyRun, _hideOverlay; private VP _vp; private long _vpAt, _vDeadline;
    private List<TemplePlanner.Card> _vCards = new(); private int _vIdx;
    private readonly List<(string Text, System.Drawing.Color Col)> _vReport = new();
    private Vector2 _winPos, _winSize, _clickAt;

    // "Analyze Paths": selects every Path card in the hand one by one and reads the cells the game marks legal for it.
    // The legal set depends on the card's shape, so it is how the shape is learned.
    // Which cells the game marks legal for each Path card in the hand (hand index -> cells). The shape of a Path card is not
    // stored anywhere readable, but its legal set is: use it to choose the card that fits the next road tile.
    private readonly Dictionary<int, HashSet<(int, int)>> _pathLegal = new(); private string _pathKey = "";
    private bool PathProbeValid => _pathLegal.Count > 0 && _pathKey == _plannerBaseKey;
    private List<int> PathCardsFor(List<int> idx, (int, int) cell) =>
        PathProbeValid ? idx.Where(i => !_pathLegal.TryGetValue(i, out var s) || s.Contains(cell)).OrderByDescending(i => _pathLegal.ContainsKey(i))
            .ThenByDescending(i => RoadAfter(i, cell)).ThenBy(i => _pathDoors.TryGetValue(i, out var d) ? DoorCount(d) : 9).ToList() : idx; // the card that lets the others continue the road; then the least flexible one
    private bool AllPathKnown(Element panel) => PathProbeValid && HandIndices(panel, "Path").All(_pathLegal.ContainsKey);


    private int _clickTry;
    private int GreenCells(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); int n = 0;
        for (int i = 0; i < 81; i++) { var t = grid.GetChildAtIndex(i); if (t != null && GameController.Memory.Read<byte>(t.Address + OffLegal) == 1) n++; }
        return n;
    }

    private void StartPathProbe()
    {
        _clickTry = 0; _pathLegal.Clear();
        var panel = FindPanelElement(); ClearReport();
        var idx = panel == null ? new List<int>() : HandIndices(panel, "Path");
        if (idx.Count == 0) { _vReport.Add(("No Path cards in hand", System.Drawing.Color.Orange)); return; }
        _vCards = idx.Select(i => new TemplePlanner.Card { Text = "Path", Room = "Path", HandIndex = i }).ToList();
        _vIdx = 0; _verifyRun = true; _vp = VP.Hide; _vpAt = Environment.TickCount64 + 150; _hideOverlay = true;
        _vReport.Add(($"Analyzing {idx.Count} Path card(s) - do not touch the mouse.", System.Drawing.Color.Gold));
    }

    // "Verify medallions": selects each medallion (tier boost, lock, add-room) and reads which cells the game accepts as its target.
    // The suggestions (boost cell, lock cell) are then restricted to those cells until the hand/board changes.
    private readonly Dictionary<string, HashSet<(int, int)>> _medLegal = new(); private string _medKey = "";
    private bool MedValid(string kind) => _medLegal.ContainsKey(kind) && _medKey == _plannerBaseKey;
    private bool MedAllowed(string kind, int x, int y) => !MedValid(kind) || _medLegal[kind].Contains((x, y));

    private void StartMedVerify()
    {
        var panel = FindPanelElement(); ClearReport(); _medLegal.Clear(); var list = new List<TemplePlanner.Card>();
        if (panel == null) return;
        foreach (var m in ReadMedallions(panel))
        {
            var e = m.Effect ?? "";
            string kind = e.StartsWith("Use to add Room:", StringComparison.OrdinalIgnoreCase) ? "room:" + m.Slot
                        : e.Contains("increase the Tier", StringComparison.OrdinalIgnoreCase) ? "boost"
                        : e.Contains("Destabilisation", StringComparison.OrdinalIgnoreCase) ? "lock" : null;
            if (kind == null || list.Any(c => c.Room == kind)) continue; // one medallion per kind is enough (3 Quipolatl behave the same)
            list.Add(new TemplePlanner.Card { Text = m.Name + ": " + (e.Length > 40 ? e.Substring(0, 40) : e), Room = kind, MedSlot = m.Slot, HandIndex = -1 });
        }
        if (list.Count == 0) { _vReport.Add(("Verify medallions: no usable medallion found", System.Drawing.Color.Orange)); return; }
        _vCards = list; _vIdx = 0; _verifyRun = true; _vp = VP.Hide; _vpAt = Environment.TickCount64 + 150; _hideOverlay = true;
        _vReport.Add(($"Verify medallions: checking {list.Count} kind(s) - do not touch the mouse.", System.Drawing.Color.Gold));
    }



    private void CompareMed(Element panel, TemplePlanner.Card card)
    {
        var grid = panel.GetChildAtIndex(5); var set = new HashSet<(int, int)>(); var names = new List<string>();
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                var tile = grid.GetChildAtIndex(x * 9 + y); if (tile == null) continue;
                bool g = GameController.Memory.Read<byte>(tile.Address + OffLegal) == 1, u = GameController.Memory.Read<byte>(tile.Address + OffUpg) == 1;
                if (!g && !u) continue;
                set.Add((x, y)); _roomIds.TryGetValue((x, y), out var id);
                names.Add($"({x},{y}){(string.IsNullOrEmpty(id) || id == "Nothing" ? "" : " " + TemplePlanner.ShortName(id))}");
            }
        if (set.Count == 0) { _vReport.Add(($"{card.Text}: no valid target right now", System.Drawing.Color.Orange)); return; }
        _medLegal[card.Room] = set; _medKey = _plannerBaseKey; _medVer++;
        _vReport.Add(($"{card.Text}: {set.Count} valid target(s): {string.Join(" ", names.Take(14))}", System.Drawing.Color.LightGreen));
    }

    // ---- game-legal oracle: cells the game itself accepted for a card type (valid while the board+hand are unchanged) ----
    private readonly Dictionary<string, HashSet<(int, int)>> _gameLegal = new(); private string _gameKey = "";
    // Passive learning: whenever a hand card is selected in the game (by you or by auto-place), the green cells the game shows for it are stored, so the
    // planner's first move is checked against the game without a scan.
    private int _learnSel = -2; private string _learnKey = "", _roomSeenKey = ""; private long _learnAt, _roomSeenAt; private HashSet<(int, int)> _roomSeen;
    private void LearnSelection(Element panel)
    {
        if (Environment.TickCount64 - _learnAt < 100) return; _learnAt = Environment.TickCount64;
        try
        {
            int sel = SelectedCardIndex(panel);
            if (sel < 0) { _learnSel = -2; return; }
            if (sel == _sacrificeIdx) { LearnSacrifice(panel); return; }
            if (HandIndices(panel, "Path").Contains(sel)) { LearnPath(panel, sel); return; }
            var card = _handCards.FirstOrDefault(c => c.MedSlot < 0 && c.HandIndex == sel); if (card == null || card.Room == "Path") return;
            var key = _plannerBaseKey + "|" + sel; if (key == _learnKey) return; // the hand, board and selection are unchanged
            if (key != _roomSeenKey) { _roomSeenKey = key; _roomSeenAt = Environment.TickCount64; _roomSeen = null; return; } // the previous card's green cells are still shown for a moment
            if (Environment.TickCount64 - _roomSeenAt < 300) return;
            var grid = panel.GetChildAtIndex(5); var gs = new HashSet<(int, int)>();
            for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++)
            {
                if (_roomIds.TryGetValue((x, y), out var rid) && rid != null && rid != "Nothing") continue;
                var tile = grid.GetChildAtIndex(x * 9 + y); if (tile == null) continue;
                if (GameController.Memory.Read<byte>(tile.Address + OffLegal) == 1 || GameController.Memory.Read<byte>(tile.Address + OffUpg) == 1) gs.Add((x, y));
            }
            if (_roomSeen == null || !_roomSeen.SetEquals(gs)) { _roomSeen = gs; return; } // two equal readings
            CheckRoomRules(card.Room, gs);
            _learnKey = key; _gameLegal[card.Room] = gs; _gameKey = _plannerBaseKey; _medVer++;
            CheckSolverRules(card.Room, gs);
        }
        catch { }
    }

    // Right after a click the game still shows the green cells of the previously selected card: wait, then accept only two equal readings.
    private int _seenPath = -1; private string _seenPathKey = ""; private long _seenPathAt; private HashSet<(int, int)> _seenGreen;
    private void LearnPath(Element panel, int sel)
    {
        var key = _plannerBaseKey + "|" + sel;
        if (key != _seenPathKey || sel != _seenPath) { _seenPathKey = key; _seenPath = sel; _seenPathAt = Environment.TickCount64; _seenGreen = null; return; }
        if (Environment.TickCount64 - _seenPathAt < 300) return;
        var grid = panel.GetChildAtIndex(5); var set = new HashSet<(int, int)>();
        for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++)
        {
            var tile = grid.GetChildAtIndex(x * 9 + y); if (tile != null && GameController.Memory.Read<byte>(tile.Address + OffLegal) == 1) set.Add((x, y));
        }
        if (_seenGreen == null || !_seenGreen.SetEquals(set)) { _seenGreen = set; return; }
        if (set.Count == 0) return;
        if (_pathKey != _plannerBaseKey) { _pathLegal.Clear(); _pathKey = _plannerBaseKey; }
        CheckShape(sel, set);
        _pathLegal[sel] = set; _routeTime = DateTime.MinValue;
    }

    // the green cells of a selected card test the not yet proven rules (SolverRules): a green cell a rule forbids switches that rule off
    private bool _rulesLoaded;
    private string RuleFile => Path.Combine(DirectoryFullName, "rule_check.tsv");
    private void CheckSolverRules(string room, HashSet<(int, int)> green)
    {
        if (!_rulesLoaded) { _rulesLoaded = true; SolverRules.Load(RuleFile); }
        var board = new string[9, 9];
        foreach (var kv in _roomIds) if (kv.Value != "Nothing" && kv.Key.Item1 is >= 0 and < 9 && kv.Key.Item2 is >= 0 and < 9) board[kv.Key.Item1, kv.Key.Item2] = kv.Value;
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                if (board[x, y] != null) continue;
                var broken = SolverRules.Check(board, room, x, y, green.Contains((x, y)));
                if (broken != null) SlWrite("rule_contradicted", new JObject { ["rule"] = broken.Name, ["room"] = room, ["x"] = x, ["y"] = y });
            }
        SolverRules.Save(RuleFile); _plannerHash = "";
    }

    private bool OracleAllows(TemplePlanner.Card c, int x, int y)
    {
        if (c.MedSlot >= 0) return MedAllowed("room:" + c.MedSlot, x, y);
        if (_gameKey != _plannerBaseKey || !_gameLegal.TryGetValue(c.Room, out var s)) return true;
        return s.Contains((x, y));
    }


    // ---- queue of scan phases (SCAN ALL, an optional check) ----
    private readonly Queue<Action> _pre = new(); private readonly List<string> _preLog = new(); private bool _preActive;
    // one button: verifies hand cards, Path cards and medallions with the game's green cells
    private int _preLogged;
    // during SCAN ALL the report accumulates (cards, Path cards, medallions); a single scan starts a fresh one
    private void ClearReport() { if (!_preActive) _vReport.Clear(); }
    private void ScanAll()
    {
        _pre.Clear(); _preLog.Clear(); _preLogged = 0; _vReport.Clear(); _preActive = true;
        _pre.Enqueue(StartVerify); _pre.Enqueue(StartPathProbe); _pre.Enqueue(StartMedVerify);
        _pre.Enqueue(() => { _vReport.Add(("Scan finished: cards, Path cards and medallions verified.", System.Drawing.Color.LightGreen)); });
    }
    private void TickPreflight()
    {
        if (!_preActive || _verifyRun || _autoRun) return;
        for (; _preLogged < _vReport.Count; _preLogged++) _preLog.Add(_vReport[_preLogged].Text);
        if (_pre.Count == 0) { _preActive = false; return; }
        if (_vReport.Count > 0) _vReport.Add(("----", System.Drawing.Color.Gray)); // results of earlier phases stay visible during SCAN ALL
        _pre.Dequeue()();
    }

    private void StartVerify()
    {
        var cards = _handCards.Where(c => c.MedSlot < 0 && c.HandIndex >= 0).GroupBy(c => c.Room).Select(g => g.First()).ToList();
        ClearReport();
        if (cards.Count == 0) { _vReport.Add(("Verify: no room cards in hand (Path cards are skipped)", System.Drawing.Color.Orange)); return; }
        _vCards = cards; _vIdx = 0; _verifyRun = true; _vp = VP.Hide; _vpAt = Environment.TickCount64 + 150; _hideOverlay = true;
        _vReport.Add(($"Verify: checking {cards.Count} card type(s) - do not touch the mouse. Overlay is hidden for the screenshots.", System.Drawing.Color.Gold));
    }

    private void FinishVerify()
    {
        _verifyRun = false; _hideOverlay = false; _vp = VP.Idle;
        _vReport.Add(("Verify finished.", System.Drawing.Color.Gold));
    }

    private void StopVerify(string why, System.Drawing.Color col)
    {
        if (_vp is VP.DownCard or VP.UnUp) { try { Input.LeftUp(); } catch { } }
        _verifyRun = false; _hideOverlay = false; _vp = VP.Idle; _clickTry = 0; _vReport.Add((why, col));
    }

    // panel.Address is an address in the GAME process: it must be read through the HUD memory reader, never dereferenced here.
    private int SelectedCardIndex(Element panel) { try { return GameController.Memory.Read<int>(panel.Address + OffSelCard); } catch { return -2; } }

    private void TickVerify(Element panel)
    {
        if (!_verifyRun) return;
        try
        {
            long now = Environment.TickCount64; if (now < _vpAt) return;
            if (Input.IsKeyDown(Settings.StopKey.Value)) { StopVerify("Verify stopped (stop key)", System.Drawing.Color.Orange); return; }
            var card = _vCards[_vIdx];
            switch (_vp)
            {
                case VP.Hide: _vp = VP.MoveCard; break;
                case VP.MoveCard:
                    {
                        if (card.MedSlot < 0 && SelectedCardIndex(panel) == card.HandIndex) { _vp = VP.Shot; _vpAt = now + 200; break; } // already selected: a second click would deselect it
                        var r = card.MedSlot >= 0 ? SlotRect(panel, card.MedSlot) : HandRect(panel, card.HandIndex); if (r == null) { StopVerify("Verify: card not found in hand", System.Drawing.Color.Red); return; }
                        var at = new Vector2(r.Value.X + r.Value.Width / 2, r.Value.Y + r.Value.Height / 2);
                        _clickAt = at; Input.SetCursorPos(Abs(at + new Vector2(_clickTry * 9 - 12, 6))); // approach from the side: the game must see the mouse move onto the card
                        _vp = VP.Settle; _vpAt = now + 120; break;
                    }
                case VP.Settle: Input.SetCursorPos(Abs(_clickAt)); _vp = VP.DownCard; _vpAt = Delay(150); break;
                case VP.DownCard:
                    if (!GameController.Window.IsForeground()) { _vpAt = now + 100; if (++_focusWaits > 40) StopVerify("Verify: game window did not get focus", System.Drawing.Color.Red); return; }
                    _focusWaits = 0; Input.LeftDown(); _vp = VP.UpCard; _vpAt = now + 50 + _rng.Next(0, 40); break;
                case VP.UpCard: Input.LeftUp(); _vp = VP.WaitSel; _vpAt = now + 400; _vDeadline = now + 2500; break;
                case VP.WaitSel:
                    if (card.MedSlot >= 0) { _vp = VP.Shot; _vpAt = now + 500; break; } // medallions: no known selection index, just wait and read the flags
                    if (SelectedCardIndex(panel) == card.HandIndex) { _vp = VP.Shot; _vpAt = now + 400; break; }
                    if (now > _vDeadline)
                    {
                        int green = GreenCells(panel);
                        var w = GameController.Window.GetWindowRectangleTimeCache;
                        if (green > 0) { _vp = VP.Shot; break; } // the card is selected, only the selection index does not say so
                        if (++_clickTry < 3) { _vp = VP.MoveCard; _vpAt = now + 200; break; }
                    }
                    if (now > _vDeadline) { StopVerify($"Verify: selecting '{card.Text}' did not register (selected index {SelectedCardIndex(panel)}, wanted {card.HandIndex})", System.Drawing.Color.Red); return; }
                    _vpAt = now + 100; break;
                case VP.MoveBoard:
                    {
                        // the green highlight may only be drawn while the cursor is over the board: park it on the far corner cell (8,8)
                        var cr = CellRect(panel.GetChildAtIndex(5), 8, 8); if (cr == null) { StopVerify("Verify: board not found", System.Drawing.Color.Red); return; }
                        Input.SetCursorPos(Abs(new Vector2(cr.Value.X + cr.Value.Width / 2, cr.Value.Y + cr.Value.Height / 2)));
                        _vp = VP.Shot; _vpAt = now + 700; break;
                    }
                case VP.Shot:
                    _clickTry = 0;
                    if (card.MedSlot >= 0) CompareMed(panel, card); else CompareGreen(panel, card);
                    if (_vIdx + 1 >= _vCards.Count) { _vp = VP.Unselect; _vpAt = Delay(); }
                    else { _vIdx++; _vp = VP.MoveCard; _vpAt = Delay(); }
                    break;
                case VP.Unselect: // a second click releases the last card / medallion, so nothing stays selected after the scan
                    {
                        var r = card.MedSlot >= 0 ? SlotRect(panel, card.MedSlot) : HandRect(panel, card.HandIndex);
                        if (r == null || card.MedSlot < 0 && SelectedCardIndex(panel) != card.HandIndex && GreenCells(panel) == 0) { FinishVerify(); break; }
                        _clickAt = new Vector2(r.Value.X + r.Value.Width / 2, r.Value.Y + r.Value.Height / 2);
                        Input.SetCursorPos(Abs(_clickAt)); _vp = VP.UnDown; _vpAt = Delay(150); break;
                    }
                case VP.UnDown:
                    if (!GameController.Window.IsForeground()) { _vpAt = now + 100; if (++_focusWaits > 40) FinishVerify(); return; }
                    _focusWaits = 0; Input.LeftDown(); _vp = VP.UnUp; _vpAt = now + 50 + _rng.Next(0, 40); break;
                case VP.UnUp: Input.LeftUp(); FinishVerify(); break;
            }
        }
        catch (Exception e) { StopVerify("Verify error: " + e.Message, System.Drawing.Color.Red); }
    }

    // Legal cells live in the tile element memory: byte +0x504 = 1 -> the game highlights the cell for the selected card,
    // byte +0x505 = 1 -> the "upgrade" variant of the highlight. (found by diffing tiles with different cards selected)
    private const int OffLegal = 0x504, OffUpg = 0x505, OffSelCard = 0x474; // tile legal / upgrade flags and the selected-card index of the current game build

    private void CompareGreen(Element panel, TemplePlanner.Card card)
    {
        var grid = panel.GetChildAtIndex(5);
        var board = new string[9, 9];
        foreach (var kv in _roomIds) if (kv.Key.Item1 is >= 0 and < 9 && kv.Key.Item2 is >= 0 and < 9 && kv.Value != "Nothing") board[kv.Key.Item1, kv.Key.Item2] = kv.Value;
        var dump = new JArray(); var gameOnly = new List<string>(); var planOnly = new List<string>(); var upg = new List<string>(); int both = 0, gameN = 0, planN = 0;
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                var tile = grid.GetChildAtIndex(x * 9 + y); if (tile == null) continue;
                bool occupied = board[x, y] != null;
                bool green = GameController.Memory.Read<byte>(tile.Address + OffLegal) == 1;
                bool up = GameController.Memory.Read<byte>(tile.Address + OffUpg) == 1;
                if (occupied && !green && !up) { dump.Add(new JObject { ["x"] = x, ["y"] = y, ["occupied"] = true, ["room"] = board[x, y] }); continue; }
                bool plan = !occupied && TemplePlanner.CanPlace(board, card.Room, x, y, null);
                if (green) gameN++; if (plan) planN++;
                if (green && plan) both++; else if (green) gameOnly.Add($"({x},{y})" + (occupied ? "[room]" : "")); else if (plan) planOnly.Add($"({x},{y})");
                if (up) upg.Add($"({x},{y})");
                dump.Add(new JObject { ["x"] = x, ["y"] = y, ["occupied"] = occupied, ["room"] = board[x, y], ["legal"] = green, ["upg"] = up, ["planner"] = plan });
            }
        if (card.Room != "Path")
        {
            var gs = new HashSet<(int, int)>();
            foreach (JObject o in dump) if ((bool?)o["occupied"] == false && ((bool?)o["legal"] == true || (bool?)o["upg"] == true)) gs.Add(((int)o["x"], (int)o["y"]));
            CheckRoomRules(card.Room, gs);
            _gameLegal[card.Room] = gs; _gameKey = _plannerBaseKey; _medVer++; // the planner replans: its first move must be a cell the game accepts
        }
        if (card.Room == "Path")
        {
            var set = new HashSet<(int, int)>();
            foreach (JObject o in dump) if ((bool?)o["legal"] == true) set.Add(((int)o["x"], (int)o["y"]));
            CheckShape(card.HandIndex, set);
            _pathLegal[card.HandIndex] = set; _pathKey = _plannerBaseKey;
        }
        // Path legality depends on the card's shape, which only the game knows: list its cells, there is nothing to compare
        if (card.Room == "Path") { _vReport.Add(($"Path card #{card.HandIndex + 1}: the game accepts {gameN} cell(s)", System.Drawing.Color.LightGreen)); return; }
        string name = TemplePlanner.ShortName(card.Room);
        _vReport.Add(($"{name}: {gameN} valid cell(s)", gameN > 0 ? System.Drawing.Color.LightGreen : System.Drawing.Color.Orange));
    }
}
