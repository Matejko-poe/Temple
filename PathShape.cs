using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using ExileCore2.PoEMemory;
using Hexa.NET.ImGui;

namespace Temple;

// The shape of a Path card, read without selecting it (found 2026-12-25). Every hand card element holds the same bytes as a room on the board:
// +0x521 = room id (1 = Path), +0x522 = door sides (bits: 1 = -y, 2 = +x, 4 = +y, 8 = -x), +0x525 = index in the hand.
// Rule, exact on all 38 recorded scans: a Path card may be placed on a free cell when one of its doors points at a Path or the Entrance next
// to it. The neighbour's own side may be closed: it opens (9 of 9 observed).
public partial class Temple
{
    private const int OffCardRoom = 0x521, OffCardDoors = 0x522;
    private static readonly (int bit, int dx, int dy, string side)[] DoorBits = { (1, 0, -1, "F"), (2, 1, 0, "R"), (4, 0, 1, "B"), (8, -1, 0, "L") }; // side = name used by the overlay (DX / DY)
    private readonly HashSet<int> _pathSeen = new(); // cards whose green cells were read from the game itself: these win over the computed ones
    private readonly Dictionary<int, int> _pathDoors = new();

    // door bits of a Path card in the hand, or -1 when the bytes do not look like a Path card (then only a scan can tell)
    private int CardDoors(Element panel, int hand)
    {
        try
        {
            var card = panel.GetChildAtIndex(9).GetChildAtIndex(2).GetChildAtIndex(hand); if (card == null || card.Address == 0) return -1;
            var b = GameController.Memory.ReadBytes(card.Address + OffCardRoom, 2);
            return b != null && b.Length == 2 && b[0] == 1 && b[1] is > 0 and < 16 ? b[1] : -1;
        }
        catch { return -1; }
    }

    private bool IsRoad(int x, int y) => (x, y) == (0, 4) || _roomIds.TryGetValue((x, y), out var id) && id is "Path" or "PoweredPath" or "Entrance";
    private bool IsFree(int x, int y) => x is >= 0 and < 9 && y is >= 0 and < 9 && !((x, y) == (0, 4)) && (!_roomIds.TryGetValue((x, y), out var id) || id is null or "Nothing");

    private bool DoorsReachRoad(int doors, int x, int y, HashSet<(int, int)> extra = null) =>
        DoorBits.Any(d => (doors & d.bit) != 0 && (IsRoad(x + d.dx, y + d.dy) || extra != null && extra.Contains((x + d.dx, y + d.dy))));

    private HashSet<(int, int)> CellsForDoors(int doors)
    {
        var set = new HashSet<(int, int)>();
        for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++) if (IsFree(x, y) && DoorsReachRoad(doors, x, y)) set.Add((x, y));
        return set;
    }

    // Called on every planner pass: the legal cells of all Path cards are known at once, without selecting any.
    private void LearnShapes(Element panel)
    {
        if (_roomIds.Count == 0) return;
        bool changed = false;
        if (_pathKey != _plannerBaseKey) { _pathLegal.Clear(); _pathSeen.Clear(); _pathDoors.Clear(); _pathKey = _plannerBaseKey; changed = true; }
        foreach (var h in HandIndices(panel, "Path"))
        {
            int doors = CardDoors(panel, h); if (doors < 0) continue;
            _pathDoors[h] = doors;
            if (_pathSeen.Contains(h)) continue;
            var set = CellsForDoors(doors);
            if (_pathLegal.TryGetValue(h, out var old) && old.SetEquals(set)) continue;
            _pathLegal[h] = set; changed = true;
        }
        if (changed) _routeTime = DateTime.MinValue;
    }

    // The game showed the real green cells of a card: compare them with the computed ones, so a wrong offset after a patch is noticed.
    private void CheckShape(int hand, HashSet<(int, int)> green)
    {
        if (!_pathSeen.Add(hand) || !_pathDoors.TryGetValue(hand, out var doors)) return;
        RecordCheck("path", $"Path card {hand + 1} (doors {doors})", green, CellsForDoors(doors));
    }

    // How many tiles of the road can be laid with the other Path cards when this card goes on the first one.
    private int RoadAfter(int hand, (int, int) cell)
    {
        if (_route.Count == 0 || (_route[0].X, _route[0].Y) != cell) return 0;
        var placed = new HashSet<(int, int)> { cell };
        int Next(int step, List<int> cards)
        {
            if (step >= _route.Count || cards.Count == 0) return 0;
            int best = 0; var s = _route[step];
            foreach (var c in cards)
            {
                if (!DoorsReachRoad(_pathDoors[c], s.X, s.Y, placed)) continue;
                placed.Add((s.X, s.Y)); best = Math.Max(best, 1 + Next(step + 1, cards.Where(q => q != c).ToList())); placed.Remove((s.X, s.Y));
            }
            return best;
        }
        return Next(1, _pathDoors.Keys.Where(k => k != hand).ToList());
    }

    // Tier medallion without a scan (35 scans; 3 single refusals stay unexplained): every room takes it, except one that already got it and a Vault.
    private bool BoostAllowed(int x, int y) => !_boosted.Contains((x, y)) && !(_roomIds.TryGetValue((x, y), out var id) && id == "Vault") && MedAllowed("boost", x, y);

    // Room cards: the cells come from the placement rules, not from a scan. Whenever the game shows the green cells of a selected card they are
    // compared, so a wrong rule shows up in the log (and the game's answer is used for that card).
    private void CheckRoomRules(string room, HashSet<(int, int)> green)
    {
        if (green.Count == 0 || _gameKey == _plannerBaseKey && _gameLegal.ContainsKey(room)) return;
        RecordCheck("room", room, green, CellsForRoom(room));
    }

    private HashSet<(int, int)> CellsForRoom(string room)
    {
        var board = new string[9, 9]; var calc = new HashSet<(int, int)>();
        foreach (var kv in _roomIds) if (kv.Value != "Nothing" && kv.Key.Item1 is >= 0 and < 9 && kv.Key.Item2 is >= 0 and < 9) board[kv.Key.Item1, kv.Key.Item2] = kv.Value;
        for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++) if (board[x, y] == null && TemplePlanner.CanPlace(board, room, x, y, null)) calc.Add((x, y));
        return calc;
    }

    private static int DoorCount(int doors) => DoorBits.Count(d => (doors & d.bit) != 0);
    private static HashSet<string> DoorSides(int doors) => DoorBits.Where(d => (doors & d.bit) != 0).Select(d => d.side).ToHashSet();

    // Mouse over a hand card: the cells it can go to, without clicking it.
    private void DrawHoverCells(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); var list = panel.GetChildAtIndex(9)?.GetChildAtIndex(2); if (grid == null || list == null || SelectedCardIndex(panel) >= 0) return;
        var mouse = ImGui.GetIO().MousePos;
        for (int h = 0; h < (int)list.ChildCount; h++)
        {
            if (HandRect(panel, h) is not { } r || mouse.X < r.X || mouse.X > r.X + r.Width || mouse.Y < r.Y || mouse.Y > r.Y + r.Height) continue;
            IEnumerable<(int x, int y)> cells;
            if (_pathDoors.ContainsKey(h) && _pathLegal.TryGetValue(h, out var set)) cells = set.Select(c => (c.Item1, c.Item2));
            else
            {
                var card = _handCards.FirstOrDefault(c => c.MedSlot < 0 && c.HandIndex == h); if (card == null || card.Room == "Path") return;
                var board = new string[9, 9]; foreach (var kv in _roomIds) if (kv.Value != "Nothing" && kv.Key.Item1 is >= 0 and < 9 && kv.Key.Item2 is >= 0 and < 9) board[kv.Key.Item1, kv.Key.Item2] = kv.Value;
                cells = Enumerable.Range(0, 81).Select(i => (x: i / 9, y: i % 9)).Where(c => board[c.x, c.y] == null && TemplePlanner.CanPlace(board, card.Room, c.x, c.y, null) && OracleAllows(card, c.x, c.y)).ToList();
            }
            foreach (var c in cells) if (CellRect(grid, c.x, c.y) is { } cr) DiaFill(cr, 8, Color.FromArgb(255, 90, 230, 220), 45, Color.FromArgb(255, 90, 230, 220), 3);
            return;
        }
    }
}
