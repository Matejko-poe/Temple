using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using ExileCore2.PoEMemory;
using Newtonsoft.Json.Linq;

namespace Temple;

// Trust, but verify: AUTO-PLACE keeps every card selected until the game has shown its green cells, compares them with the computed ones,
// and only then places it. The totals are kept in a file and shown in the control window.
public partial class Temple
{
    private readonly Dictionary<string, (int ok, int bad)> _checks = new(); private bool _checksLoaded; private string _lastBad = "";
    private string ChecksFile => Path.Combine(DirectoryFullName, "game_checks.tsv");

    private void LoadChecks()
    {
        if (_checksLoaded) return; _checksLoaded = true;
        try { if (File.Exists(ChecksFile)) foreach (var l in File.ReadAllLines(ChecksFile)) { var p = l.Split('\t'); if (p.Length == 3) _checks[p[0]] = (int.Parse(p[1]), int.Parse(p[2])); } } catch { }
    }

    private void RecordCheck(string kind, string name, HashSet<(int, int)> game, HashSet<(int, int)> calc)
    {
        LoadChecks(); bool ok = calc.SetEquals(game); _checks.TryGetValue(kind, out var n); _checks[kind] = ok ? (n.ok + 1, n.bad) : (n.ok, n.bad + 1);
        string gameOnly = string.Join(" ", game.Except(calc)), calcOnly = string.Join(" ", calc.Except(game));
        if (!ok) _lastBad = $"{name}:{(gameOnly == "" ? "" : " game only " + gameOnly)}{(calcOnly == "" ? "" : " computed only " + calcOnly)}";
        SlWrite("game_check", new JObject { ["kind"] = kind, ["name"] = name, ["match"] = ok, ["auto"] = _autoRun, ["game"] = game.Count, ["computed"] = calc.Count, ["gameOnly"] = gameOnly, ["computedOnly"] = calcOnly });
        try { File.WriteAllLines(ChecksFile, _checks.Select(k => $"{k.Key}\t{k.Value.ok}\t{k.Value.bad}")); } catch { }
    }

    private (string text, Color col) ChecksLine()
    {
        LoadChecks(); int ok = _checks.Values.Sum(v => v.ok), all = ok + _checks.Values.Sum(v => v.bad);
        int paths = _pathDoors.Count, seen = _pathDoors.Keys.Count(_pathSeen.Contains); // the cards in the hand right now; the totals below cover every temple so far
        string hand = paths == 0 ? "" : $"\nPath cards in hand: {seen} of {paths} compared{(seen < paths ? " (AUTO-PLACE compares each card before placing it)" : "")}";
        if (all == 0) return ("Game check: no card compared yet" + hand, Gray);
        var parts = string.Join(", ", _checks.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value.ok}/{k.Value.ok + k.Value.bad}"));
        return ($"Game check: {ok}/{all} match since the start ({parts}){hand}{(_lastBad == "" ? "" : "\nLast difference: " + _lastBad)}", ok == all ? Green : Gold);
    }

    private HashSet<(int, int)> GreenSet(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); var set = new HashSet<(int, int)>();
        for (int i = 0; i < 81; i++)
        {
            var t = grid?.GetChildAtIndex(i); if (t == null) continue;
            if (GameController.Memory.Read<byte>(t.Address + OffLegal) == 1 || GameController.Memory.Read<byte>(t.Address + OffUpg) == 1) set.Add((i / 9, i % 9));
        }
        return set;
    }
    private HashSet<(int, int)> FreeOnly(HashSet<(int, int)> s) => s.Where(c => IsFree(c.Item1, c.Item2)).ToHashSet();

    private long _acSince; private HashSet<(int, int)> _acSeen;
    private void StartAutoCheck() { _acSince = Environment.TickCount64; _acSeen = null; }

    // null = keep waiting, true = place it, false = the game does not accept the planned cell
    private bool? AutoCheck(Element panel)
    {
        long age = Environment.TickCount64 - _acSince;
        if (_cur.Kind == "reward") return RewardCheck(panel, age);
        if (_cur.CardIdx >= 0 && SelectedCardIndex(panel) != _cur.CardIdx) return age < 1500 ? null : true; // the selection did not register: the old way, the result is checked after the click
        if (age < 350) return null; // the green cells of the previous card are still there for a moment
        var green = GreenSet(panel);
        if (green.Count == 0 || _acSeen == null || !_acSeen.SetEquals(green)) { _acSeen = green; return age < 1500 ? null : true; }

        if (_cur.Kind == "path" && _cur.CardIdx >= 0)
        {
            var free = FreeOnly(green); CheckShape(_cur.CardIdx, free);
            if (_pathKey == _plannerBaseKey) { _pathLegal[_cur.CardIdx] = free; _routeTime = DateTime.MinValue; }
        }
        else if (_cur.Kind == "room")
        {
            var card = _handCards.FirstOrDefault(c => _cur.CardIdx >= 0 ? c.MedSlot < 0 && c.HandIndex == _cur.CardIdx : c.MedSlot >= 0 && SlotRect(panel, c.MedSlot) is { } r && Math.Abs(r.X - _cur.SrcR.X) < 3 && Math.Abs(r.Y - _cur.SrcR.Y) < 3);
            if (card != null && card.MedSlot < 0) { var free = FreeOnly(green); CheckRoomRules(card.Room, free); _gameLegal[card.Room] = free; _gameKey = _plannerBaseKey; }
            else if (card != null) RecordCheck("medallion room", card.Room, FreeOnly(green), CellsForRoom(card.Room));
        }
        else if (_cur.Kind == "boost")
            RecordCheck("medallion tier", "tier +1", green, _roomIds.Where(k => k.Value != null && TemplePlanner.CurrentWeights.ContainsKey(k.Value) && !_boosted.Contains(k.Key) && k.Value != "Vault").Select(k => k.Key).ToHashSet());
        return green.Contains((_cur.X, _cur.Y));
    }
}
