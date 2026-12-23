using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ExileCore2.PoEMemory.Components;
using ExileCore2.Shared.Enums;
using Newtonsoft.Json.Linq;

namespace Temple;

// Finished rooms without any input. Besides the "Room Completed" banner (WalkWorld.cs): a room the player stands well inside, with no
// living hostile monster in it for a few seconds, has nothing left to do (finished earlier, or finished without a banner). The marks are
// written to a file, so a HUD reload inside the same temple does not lose them.
public partial class Temple
{
    private const float EmptyRadius = 75; private const int EmptyMs = 3000;
    private (int x, int y)? _emptyCell; private long _emptySince, _emptyAt; private string _walkedSaved = "";
    private string WalkedFile => Path.Combine(DirectoryFullName, "walked.tsv");

    private void MarkEmptyRoom(Vector2 grid)
    {
        if (Environment.TickCount64 - _emptyAt < 500) return; _emptyAt = Environment.TickCount64;
        if (_playerCell is not { } c || !Settings.AutoWalkMark || !WorldMapOk || _walked.Contains(c) || !_roomIds.TryGetValue(c, out var id) || !WalkTarget(id)
            || Vector2.Distance(grid, CellToGrid(c)) > EmptyRadius || GameController.Player?.IsAlive != true) { _emptyCell = null; return; }
        bool enemies = GameController.EntityListWrapper.OnlyValidEntities.Any(e => e.Type == EntityType.Monster && e.IsAlive && e.IsHostile && GridToCell(e.GridPos) == c);
        if (enemies) { _emptyCell = null; return; }
        if (_emptyCell != c) { _emptyCell = c; _emptySince = Environment.TickCount64; return; }
        if (Environment.TickCount64 - _emptySince < EmptyMs) return;
        MarkVisited(c); SlWrite("room_visited", new JObject { ["x"] = c.x, ["y"] = c.y, ["room"] = id, ["source"] = "empty", ["marked"] = true });
    }

    private void SaveWalked()
    {
        if (!_inTemple || _wHash == 0) return;
        var text = _wHash + "\n" + string.Join("\n", _walked.Select(c => $"{c.x},{c.y}"));
        if (text == _walkedSaved) return; _walkedSaved = text;
        try { File.WriteAllText(WalkedFile, text); } catch { }
    }

    // called right after the marks were cleared for a new area: take them back when it is the same temple as the saved one
    private void LoadWalked()
    {
        try
        {
            if (!File.Exists(WalkedFile)) return;
            var lines = File.ReadAllLines(WalkedFile); if (lines.Length == 0 || lines[0] != _wHash.ToString()) return;
            foreach (var l in lines.Skip(1)) { var p = l.Split(','); if (p.Length == 2) _walked.Add((int.Parse(p[0]), int.Parse(p[1]))); }
            _walkKey = "";
        }
        catch { }
    }

}
