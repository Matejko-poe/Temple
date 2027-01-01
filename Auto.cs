using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory;
using Hexa.NET.ImGui;
using RectangleF = ExileCore2.Shared.RectangleF;

namespace Temple;

// "Auto-place": executes the current recommendation with real mouse clicks, one step at a time, verifying each result.
// Order: road (Path cards) -> room plan (cards / Uromoti medallions) -> Quipolatl tier+1 -> lock medallion.
// It never presses RUN TEMPLE. Stops on: the stop key, a failed step, the console closing, the game losing focus is a pause.
public unsafe partial class Temple
{
    private enum AP { Idle, MoveSrc, DownSrc, UpSrc, Check, MoveCell, DownCell, UpCell, Wait, Cool }
    private class AutoStep { public string Kind, Name; public Vector2 Src, Cell; public int X, Y, PathTry; public RectangleF SrcR, CellR; public bool FromMed; public int CardIdx = -1; public int MedBefore; public string CellBefore; }

    private bool _autoRun; private int _autoLeft; private AP _ap = AP.Idle; private long _apAt, _apDeadline;
    private AutoStep _cur; private string _autoStatus = "idle"; private int _pathTry, _focusWaits;
    private readonly HashSet<(int, int)> _blockedCells = new(); private (int, int)? _roadBlocked;
    private readonly Random _rng = new();

    private int _probeTries;
    private string _testKind; // unused (test modes removed from the UI)

    private void StartAuto(bool single)
    {
        _testKind = null; _probeTries = 0; _rewardTries = 0;
        _autoRun = true; _autoLeft = single ? 1 : Settings.MaxAutoSteps.Value; _ap = AP.Idle; _cur = null; _pathTry = 0;
        _blockedCells.Clear(); _roadBlocked = null; _autoStatus = single ? "running 1 step" : "running";
    }

    private void StopAuto(string why)
    {
        if (_ap == AP.DownSrc || _ap == AP.DownCell) { try { Input.LeftUp(); } catch { } } // never leave the button held
        if (_autoRun) SlWrite("auto_stop", new Newtonsoft.Json.Linq.JObject { ["why"] = why, ["stepsLeft"] = _autoLeft, ["excluded"] = string.Join(" ", _blockedCells) });
        _autoRun = false; _ap = AP.Idle; _cur = null; _autoStatus = why;
    }

    private long Delay(int extra = 0) => Environment.TickCount64 + Settings.ClickDelayMs.Value + _rng.Next(0, 90) + extra;

    private Vector2 Abs(Vector2 p)
    {
        var w = GameController.Window.GetWindowRectangleTimeCache;
        return new Vector2(w.X + p.X, w.Y + p.Y);
    }

    // Energised crystals left ("<<incursion_temple_tokens>> 5/60" -> 5); -1 when unreadable. Placing a room or Path costs one.
    private static int Crystals(Element panel)
    {
        try
        {
            var t = panel.GetChildAtIndex(8).GetChildAtIndex(1).GetChildAtIndex(0).Text; // "... 5/60"
            int sp = t.LastIndexOf(' '), sl = t.LastIndexOf('/'); return int.Parse(t.Substring(sp + 1, sl - sp - 1));
        }
        catch { return -1; }
    }

    private static int MedCount(Element panel)
    {
        try
        {
            var t = panel.GetChildAtIndex(11).GetChildAtIndex(0).Text; // "Medallions (4/6)"
            int a = t.IndexOf('('), b = t.IndexOf('/'); return int.Parse(t.Substring(a + 1, b - a - 1));
        }
        catch { return -1; }
    }

    private (int x, int y)? LockCell()
    {
        (int, int)? best = null; int bestScore = int.MinValue;
        foreach (var kv in _roomIds)
        {
            if (kv.Value == null || Array.IndexOf(MedallionSkip, kv.Value) >= 0) continue;
            if (Giga && GigaLayout.BaitSlots.Contains(kv.Key)) continue; // bait is meant to vanish
            if (!MedAllowed("lock", kv.Key.Item1, kv.Key.Item2)) continue; // verified: the game does not accept this cell for the lock medallion
            _tiers.TryGetValue(kv.Key, out var tier);
            int pref = Array.IndexOf(MedallionPreference, kv.Value);
            int score = tier * 100 + (pref < 0 ? 0 : 50 - pref * 5) + (SmithyFarm && kv.Value == "Smithy" && tier >= 3 ? 1000 : 0) + LimbLockScore(kv.Key, kv.Value, tier);
            if (score > bestScore) { bestScore = score; best = kv.Key; }
        }
        return best;
    }

    // What the auto mode will do next. Order matches the overlay numbering: room plan (1, 2, ...) first,
    // then the road (Path cards), then the Quipolatl tier+1, then the lock medallion.
    private AutoStep Mk(string kind, string name, RectangleF? src, RectangleF? cell, int x, int y, int med = 0, string before = null, int pathTry = 0, bool fromMed = false)
    {
        if (src == null || cell == null) return null;
        var s = src.Value; var c = cell.Value;
        return new AutoStep { Kind = kind, Name = name, SrcR = s, CellR = c, Src = new Vector2(s.X + s.Width / 2, s.Y + s.Height / 2), Cell = new Vector2(c.X + c.Width / 2, c.Y + c.Height / 2), X = x, Y = y, MedBefore = med, CellBefore = before, PathTry = pathTry, FromMed = fromMed };
    }

    // Road step: one Path card on the first cell of the route (a card the game accepted there after the Path scan)
    private AutoStep RoadStep(Element panel, Element grid, bool upkeep, bool noCrystals)
    {
        if (!upkeep && RoadWanted && !noCrystals && _testKind != "med")
        {
            ComputeRoute();
            var pathIdx = HandIndices(panel, "Path");
            if (_route.Count > 0 && pathIdx.Count > 0) pathIdx = _routeBlocked ? new List<int>() : PathCardsFor(pathIdx, (_route[0].X, _route[0].Y)); // only cards the game accepts there (after "Analyze Paths")
            if (_route.Count > 0 && pathIdx.Count > 0)
            {
                var k = _route[0];
                if (_roadBlocked == null || _roadBlocked.Value != (k.X, k.Y))
                {
                    if (_pathTry >= pathIdx.Count) { _roadBlocked = (k.X, k.Y); _pathTry = 0; _plannerHash = ""; } // plan again: rooms may close the gap instead
                    else
                    {
                        var st = Mk("path", $"A1: Path ({_pathTry + 1}/{pathIdx.Count} cards tried) -> ({k.X},{k.Y})", HandRect(panel, pathIdx[_pathTry]), CellRect(grid, k.X, k.Y), k.X, k.Y, 0, null, _pathTry);
                        if (st != null) { st.CardIdx = pathIdx[_pathTry]; return st; }
                    }
                }
            }
        }
        return null;
    }

    private AutoStep NextStep(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return null;
        if (RewardHand(panel).Count > 0 || _inTemple) return RewardStep(panel); // inside the running temple only the Architect's cards can be placed (medallions need an inactive temple)
        bool upkeep = Upkeep;
        bool noCrystals = false; // cards already in hand are placed for free; crystals are only spent to refresh the temple (new cards)

        // Atziri rush: the road to Access Chamber / Atziri is the top priority, it comes before any room (rooms, the Architect and the key room are easier to reach afterwards)
        bool pathsFirst = Settings.AtziriRush || Giga || !RoadGoal;
        if (pathsFirst && Settings.UsePlanner && !upkeep) { _plannerTick = DateTime.MinValue; ComputePlanner(panel); }
        if (pathsFirst && !_bridge) { var first = RoadStep(panel, grid, upkeep, noCrystals); if (first != null) return first; }

        if (Settings.UsePlanner && !upkeep)
        {
            _plannerTick = DateTime.MinValue; ComputePlanner(panel);
            // 1) room plan (the numbered steps)
            var mv = _testKind == "path" ? null : _testKind == "med" ? _moves.FirstOrDefault(q => q.Card.MedSlot >= 0) : (_moves.Count > 0 ? _moves[0] : null);
            if (!noCrystals && mv != null)
            {
                var m = mv;
                var srcR = m.Card.MedSlot >= 0 ? SlotRect(panel, m.Card.MedSlot) : HandRect(panel, m.Card.HandIndex);
                var st = Mk("room", $"1: {m.Card.Text} -> ({m.X},{m.Y})", srcR, CellRect(grid, m.X, m.Y), m.X, m.Y, MedCount(panel), _roomIds.TryGetValue((m.X, m.Y), out var id) ? id : "Nothing", 0, m.Card.MedSlot >= 0);
                if (st != null) { if (m.Card.MedSlot < 0) st.CardIdx = m.Card.HandIndex; return st; }
            }
        }
        // 2) road (when it was not already done first, see Atziri rush)
        if (!_bridge) { var rs = RoadStep(panel, grid, upkeep, noCrystals); if (rs != null) return rs; }
        if (Settings.UsePlanner && !upkeep && _testKind != "path")
        {
            // 3) tier +1 medallion
            if (_boost != null && _boostSlot >= 0)
            {
                var b = _boost.Value;
                if (!_blockedCells.Contains((b.x, b.y)))
                {
                    var st = Mk("boost", $"T: Quipolatl -> {TemplePlanner.ShortName(b.room)} ({b.x},{b.y})", SlotRect(panel, _boostSlot), CellRect(grid, b.x, b.y), b.x, b.y, MedCount(panel), null, 0, true);
                    if (st != null) return st;
                }
            }
        }
        // 4) lock medallion
        if (_lockSlot >= 0 && Settings.ShowMedallionTarget && _testKind != "path")
        {
            var lc = LockCell();
            if (lc != null && !_blockedCells.Contains(lc.Value))
            {
                var st = Mk("lock", $"L: lock medallion -> ({lc.Value.x},{lc.Value.y})", SlotRect(panel, _lockSlot), CellRect(grid, lc.Value.x, lc.Value.y), lc.Value.x, lc.Value.y, MedCount(panel), null, 0, true);
                if (st != null) return st;
            }
        }
        return null;
    }

    private void TickAuto(Element panel)
    {
        if (!_autoRun) return;
        try
        {
            if (Input.IsKeyDown(Settings.StopKey.Value)) { StopAuto("stopped (stop key)"); return; }
            long now = Environment.TickCount64; if (now < _apAt) return;
            // The cursor is moved first (that is what hands the focus back from the overlay window to the game);
            // a button press waits until the game window is in front.
            if ((_ap == AP.DownSrc || _ap == AP.DownCell) && !GameController.Window.IsForeground())
            {
                _autoStatus = "waiting for the game window to take focus..."; _apAt = now + 100;
                if (++_focusWaits > 40) StopAuto("stopped: the game window did not get focus"); return;
            }
            _focusWaits = 0;
            ReloadRoomsIfNeeded(panel);
            switch (_ap)
            {
                case AP.Idle:
                    if (_autoLeft <= 0) { StopAuto("finished (step limit reached)"); return; }
                    // Path cards are read from memory. Only when that fails (offsets moved after a patch) are they scanned by clicking
                    if (RoadWanted)
                    {
                        if (_verifyRun) { _apAt = now + 200; return; }
                        ComputePlanner(panel);
                        if ((_moves.Count == 0 || Settings.AtziriRush || Giga || !RoadGoal) && !AllPathKnown(panel) && _probeTries < 2 && HandIndices(panel, "Path").Count > 0)
                        {
                            _probeTries++; _autoStatus = "re-scanning Path cards..."; StartPathProbe(); _apAt = now + 300; return;
                        }
                        if (AllPathKnown(panel)) _probeTries = 0;
                    }
                    _cur = NextStep(panel);
                    if (_cur == null) { StopAuto("done"); return; }
                    _autoLeft--; _autoStatus = "step: " + _cur.Name; _ap = AP.MoveSrc; break;
                case AP.MoveSrc:
                    if (_cur.CardIdx >= 0 && SelectedCardIndex(panel) == _cur.CardIdx) { StartAutoCheck(); _ap = AP.Check; break; } // already selected: a second click would deselect it
                    Input.SetCursorPos(Abs(_cur.Src)); _ap = AP.DownSrc; _apAt = Delay(); break;
                case AP.DownSrc: Input.LeftDown(); _ap = AP.UpSrc; _apAt = now + 40 + _rng.Next(0, 50); break;
                case AP.UpSrc: Input.LeftUp(); StartAutoCheck(); _ap = AP.Check; break;
                case AP.Check: // the game's green cells for the selected card, compared with the computed ones (AutoCheck.cs)
                    {
                        var res = AutoCheck(panel); if (res == null) { _apAt = now + 60; break; }
                        if (res == true) { _ap = AP.MoveCell; _apAt = now + 30; break; }
                        _autoStatus = $"({_cur.X},{_cur.Y}) is not green for {_cur.Name}; replanning";
                        if (_cur.Kind == "reward") { } else if (_cur.Kind == "path") _pathTry = 0 /* its real cells are known now, the list is filtered by them */; else _blockedCells.Add((_cur.X, _cur.Y));
                        _plannerHash = ""; _ap = AP.Idle; _apAt = Delay(); break; // counts as a step, so refusals cannot loop for ever
                    }
                case AP.MoveCell:
                    Input.SetCursorPos(Abs(_cur.Cell)); _ap = AP.DownCell; _apAt = Delay(); break;
                case AP.DownCell: Input.LeftDown(); _ap = AP.UpCell; _apAt = now + 40 + _rng.Next(0, 50); break;
                case AP.UpCell: Input.LeftUp(); _ap = AP.Wait; _apAt = now + 300; _apDeadline = now + 3200; break;
                case AP.Wait:
                    {
                        bool ok;
                        if (_cur.Kind == "boost" || _cur.Kind == "lock") ok = MedCount(panel) >= 0 && MedCount(panel) < _cur.MedBefore;
                        else ok = (_roomIds.TryGetValue((_cur.X, _cur.Y), out var id) ? id : "Nothing") != _cur.CellBefore && (_cur.Kind == "path" ? PathAt(_cur.X, _cur.Y) : true);
                        if (_cur.Kind == "path") ok = PathAt(_cur.X, _cur.Y);
                        if (ok) { _blockedCells.Clear(); _roadBlocked = null; _pathTry = 0; _plannerHash = ""; // the board changed: earlier refusals no longer count
                            _ap = AP.Cool; _apAt = Delay(350); break; }
                        if (now < _apDeadline) { _roomsRead = DateTime.MinValue; break; }
                        // failed
                        if (_cur.Kind == "path") { _pathTry++; _ap = AP.Idle; _autoLeft++; _apAt = Delay(); _autoStatus = $"Path card {_pathTry} did not fit, trying the next one"; break; }
                        _blockedCells.Add((_cur.X, _cur.Y)); _plannerHash = "";
_autoStatus = $"{_cur.Name} was not accepted, trying the next step"; _ap = AP.Idle; _apAt = Delay(); // the cell is excluded; counts as a step, so it cannot loop
                        break;
                    }
                case AP.Cool: _ap = AP.Idle; break;
            }
        }
        catch (Exception e) { StopAuto("error: " + e.Message); }
    }

    private bool PathAt(int x, int y) => _roomIds.TryGetValue((x, y), out var id) && (id == "Path" || id == "PoweredPath");
}
