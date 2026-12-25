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
// living hostile monster in it for a few seconds, has nothing left to do. Only for rooms without a minimap icon: the others have the
// game's own flag (WalkMonsters.cs). The marks are
// written to a file, so a HUD reload inside the same temple does not lose them.
public partial class Temple
{
    private const float EmptyRadius = 75; private const int EmptyMs = 3000;
    private (int x, int y)? _emptyCell; private long _emptySince, _emptyAt; private string _walkedSaved = "";
    private string WalkedFile => Path.Combine(DirectoryFullName, "walked.tsv");

    private void MarkEmptyRoom(Vector2 grid)
    {
        if (Environment.TickCount64 - _emptyAt < 500) return; _emptyAt = Environment.TickCount64;
        if (_playerCell is not { } c || !Settings.AutoWalkMark || !WorldMapOk || _walked.Contains(c) || FlagAt(c) != null || !_roomIds.TryGetValue(c, out var id) || !WalkTarget(id)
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
        var text = _wHash + "\n" + string.Join("\n", _walked.Select(c => $"{c.x},{c.y}{(_manualDone.Contains(c) ? ",m" : "")}").Concat(_roomFlags.OrderBy(f => f.Key).Select(f => $"flag,{f.Key.gx},{f.Key.gy},{(f.Value ? 1 : 0)}")).Append(FormattableString.Invariant($"origin,{_wOriginX},{_wOriginY}")));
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
            foreach (var l in lines.Skip(1))
            {
                var p = l.Split(','); var inv = System.Globalization.CultureInfo.InvariantCulture;
                if (p[0] == "origin") { _wOriginX = float.Parse(p[1], inv); _wOriginY = float.Parse(p[2], inv); }
                else if (p[0] == "flag") _roomFlags[(int.Parse(p[1]), int.Parse(p[2]))] = p[3] == "1";
                else { var c = (int.Parse(p[0]), int.Parse(p[1])); _walked.Add(c); if (p.Length > 2) _manualDone.Add(c); }
            }
            _walkKey = "";
        }
        catch { }
    }

}
