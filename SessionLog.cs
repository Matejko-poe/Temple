using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ExileCore2.PoEMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Temple;

// Session log: everything that happens on the temple board is appended, automatically, to ONE file (logs\temple_log.jsonl, one JSON object per line):
//   session / settings   plugin build and the strategy settings in use (logged at start and whenever a setting changes)
//   console_open/closed  the Temple Console was opened or closed, with the full board
//   state                board + hand + medallions + the card selected in the game + the cells the game accepts for it (green cells)
//                        + what the plugin suggests (placements, road) - logged when something changed and stayed stable for a moment
//   change               cells that appeared or changed (a placement) with a flag whether it was one of the plugin's suggestions
//   closing              3+ cells vanished at once: the whole board before, the removed cells with their neighbourhood, the board after
// "Export log package" zips the log with the settings into one file that can be sent for analysis. No account or character data is stored.
public partial class Temple
{
    private string LogDir => Path.Combine(DirectoryFullName, "logs");
    private string LogFile => Path.Combine(LogDir, "temple_log.jsonl");
    private const long LogMaxBytes = 80L * 1024 * 1024;
    private readonly string _slId = Guid.NewGuid().ToString("N").Substring(0, 8);
    private long _slAt, _slPendAt; private bool _slPanelWas, _slSessionDone; private string _slLastKey = "", _slPendKey = "", _slSettingsKey = "", _slArea = "";
    private Dictionary<(int, int), (string id, int tier, bool pow)> _slBoard; private List<string> _slHand = new(); private List<(int x, int y, string room, string card)> _slSuggested = new();
    private int _slEvents; private string _slNote = ""; private HashSet<(int, int)> _slDoomedNow = new(), _slDoomedPrev = new(); private Dictionary<(int, int), string> _slRoomBytes = new();

    private void SlWrite(string kind, JObject body)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > LogMaxBytes) { _slNote = "Log file is full (80 MB): export it and clear the logs"; return; }
            var o = new JObject { ["t"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"), ["sid"] = _slId, ["ev"] = kind };
            foreach (var p in body.Properties()) o[p.Name] = p.Value;
            File.AppendAllText(LogFile, o.ToString(Formatting.None) + "\n"); _slEvents++;
        }
        catch (Exception e) { _slNote = "Log write failed: " + e.Message; }
    }

    private JObject SlSettings()
    {
        var o = new JObject
        {
            ["goal"] = Settings.FarmGoal.Value, ["maxRoomTier"] = Settings.MaxRoomTier.Value, ["roadFirst"] = Settings.RoadFirstOnly.Value, ["survival"] = Settings.UseSurvival.Value, ["copyValuePct"] = Settings.CopyValuePct.Value, ["gigaMixed"] = Settings.GigaMixed.Value,
            ["roadBonusPct"] = Settings.RoadBonusPct.Value, ["keepRoadForValuable"] = Settings.KeepRoadForValuable.Value, ["atziriRush"] = Settings.AtziriRush.Value,
            ["planner"] = Settings.UsePlanner.Value, ["autoMode"] = Settings.AutoMode.Value, ["architectRoute"] = Settings.ShowArchitectRoute.Value,
            ["usePrices"] = Settings.UsePrices.Value, ["priceBlend"] = Settings.PriceBlend.Value,
            ["clickDelayMs"] = Settings.ClickDelayMs.Value, ["maxAutoSteps"] = Settings.MaxAutoSteps.Value,
        };
        try { if (Settings.WeightOverrides != null && Settings.WeightOverrides.Count > 0) o["weightOverrides"] = JObject.FromObject(Settings.WeightOverrides); } catch { }
        return o;
    }

    private JArray SlBoardJson(Dictionary<(int, int), (string id, int tier, bool pow)> b)
    {
        var a = new JArray();
        foreach (var kv in b.OrderBy(k => k.Key)) a.Add($"{kv.Key.Item1},{kv.Key.Item2},{kv.Value.id},{kv.Value.tier},{(kv.Value.pow ? 1 : 0)},{(_slDoomedNow.Contains(kv.Key) ? 1 : 0)},{(_slRoomBytes.TryGetValue(kv.Key, out var rbs) ? rbs : "")}");
        return a;
    }

    private (int path, int room) SlNeighbours(Dictionary<(int, int), (string id, int tier, bool pow)> b, (int, int) c)
    {
        int pn = 0, rn = 0;
        for (int d = 0; d < 4; d++)
            if (b.TryGetValue((c.Item1 + DX[d], c.Item2 + DY[d]), out var n)) { if (n.id == "Path" || n.id == "Entrance") pn++; else rn++; }
        return (pn, rn);
    }

    private List<string> SlReadHand(Element panel)
    {
        var res = new List<string>();
        try
        {
            var list = panel.GetChildAtIndex(9).GetChildAtIndex(2);
            for (int i = 0; i < (int)list.ChildCount; i++) { var t = list.GetChildAtIndex(i).GetChildAtIndex(3)?.Text; res.Add(string.IsNullOrEmpty(t) ? "" : t); }
        }
        catch { }
        return res;
    }

    private void SessionLogTick(Element panel)
    {
        if (!Settings.SessionLog || Environment.TickCount64 - _slAt < 350) return;
        _slAt = Environment.TickCount64;
        try
        {
            string area = ""; try { area = GameController.Area?.CurrentArea?.Name ?? ""; } catch { }
            if (area != _slArea) { if (_slArea != "" || area != "") SlWrite("area", new JObject { ["from"] = _slArea, ["to"] = area }); _slArea = area; }
            if (area != "" && area.Contains("Temple", StringComparison.OrdinalIgnoreCase)) { SlAreaEntities(area); SlScanCompleted(area); } else { _slEntStage = 0; _slUiSeen.Clear(); _roomsDone = -1; _roomsTotal = -1; }
            if (!_slSessionDone)
            {
                _slSessionDone = true;
                SlWrite("session", new JObject { ["plugin"] = GetType().Name, ["version"] = GetType().Assembly.GetName().Version?.ToString(), ["settings"] = SlSettings() });
                _slSettingsKey = SlSettings().ToString(Formatting.None);
            }
            if (panel == null)
            {
                if (_slPanelWas) { SlOnConsole(false); SlWrite("console_closed", new JObject()); _slPanelWas = false; _slBoard = null; _slLastKey = _slPendKey = ""; }
                return;
            }
            ReloadRoomsIfNeeded(panel);
            var cur = new Dictionary<(int, int), (string id, int tier, bool pow)>();
            foreach (var kv in _roomIds)
                if (kv.Value != null && kv.Value != "Nothing") cur[kv.Key] = (kv.Value, _tiers.TryGetValue(kv.Key, out var t) ? t : 0, _powered.Contains(kv.Key));
            if (cur.Count == 0) return;

            _slDoomedPrev = _slDoomedNow; _slDoomedNow = _doomed;
            var sj = SlSettings().ToString(Formatting.None);
            if (sj != _slSettingsKey) { _slSettingsKey = sj; SlWrite("settings", new JObject { ["settings"] = SlSettings() }); }

            if (!_slPanelWas)
            {
                _slPanelWas = true; _slBoard = cur;
                SlOnConsole(true); SlWrite("console_open", new JObject { ["area"] = area, ["board"] = SlBoardJson(cur), ["settings"] = SlSettings() });
            }
            else if (_slBoard != null) SlDiff(_slBoard, cur);
            _slBoard = cur;

            // state: board + hand + medallions + selection + legal cells + plugin suggestion, once it has been stable for ~0.7 s (the planner needs a moment)
            var hand = SlReadHand(panel); var meds = ReadMedallions(panel); int sel = SelectedCardIndex(panel);
            string key = string.Join(";", hand) + "|" + string.Join(";", meds.Select(m => m.Slot + m.Name)) + "|" + sel + "|" + string.Join(",", cur.OrderBy(k => k.Key).Select(k => $"{k.Key.Item1}{k.Key.Item2}{k.Value.id}{k.Value.tier}{(k.Value.pow ? 1 : 0)}"));
            if (key == _slLastKey) { _slPendKey = ""; return; }
            if (key != _slPendKey) { _slPendKey = key; _slPendAt = Environment.TickCount64; return; }
            if (Environment.TickCount64 - _slPendAt < 700) return;
            _slLastKey = key; _slPendKey = "";

            var st = new JObject { ["board"] = SlBoardJson(cur), ["hand"] = new JArray(hand), ["selected"] = sel, ["selectedCard"] = sel >= 0 && sel < hand.Count ? hand[sel] : null };
            var ma = new JArray(); foreach (var m in meds) ma.Add(new JObject { ["slot"] = m.Slot, ["name"] = m.Name, ["effect"] = m.Effect }); st["medallions"] = ma;
            if (sel >= 0)
            {
                var grid = panel.GetChildAtIndex(5); var legal = new JArray(); var upg = new JArray();
                if (grid != null)
                    for (int x = 0; x < 9; x++) for (int y = 0; y < 9; y++)
                    {
                        var tile = grid.GetChildAtIndex(x * 9 + y); if (tile == null || cur.ContainsKey((x, y))) continue;
                        if (GameController.Memory.Read<byte>(tile.Address + OffLegal) == 1) legal.Add($"{x},{y}");
                        if (GameController.Memory.Read<byte>(tile.Address + OffUpg) == 1) upg.Add($"{x},{y}");
                    }
                st["gameLegal"] = legal; if (upg.Count > 0) st["gameUpgrade"] = upg;
            }
            var sug = new JObject { ["info"] = _plannerInfo, ["maxTier"] = TemplePlanner.MaxTier };
            var mv = new JArray(); _slSuggested = new();
            foreach (var m in _moves) { mv.Add(new JObject { ["card"] = m.Card?.Text, ["room"] = m.Card?.Room, ["x"] = m.X, ["y"] = m.Y, ["gain"] = Math.Round(m.Delta, 1) }); _slSuggested.Add((m.X, m.Y, m.Card?.Room, m.Card?.Text)); }
            sug["moves"] = mv; if (_boost != null) sug["tierMedallion"] = $"{_boost.Value.x},{_boost.Value.y},{_boost.Value.room}";
            var rt = new JArray(); foreach (var r in _route) rt.Add($"{r.X},{r.Y},{r.Target}"); sug["road"] = rt;
            st["plugin"] = sug;
            var used = _slHand.Where(h => h != "").ToList(); foreach (var h in hand) used.Remove(h);
            if (_slHand.Count > 0 && used.Count > 0 && used.Count <= 3) st["handUsed"] = new JArray(used);
            _slHand = hand;
            SlWrite("state", st);
        }
        catch (Exception e) { _slNote = "Log error: " + e.Message; }
    }

    // Inside the temple (a run): the player and the entities with their grid positions, ~12 s and ~90 s after entering. This is what lets the board rooms be
    // matched to places in the real area, so the walk route can later be drawn in the world (Radar plugin: Radar.LookForRoute).
    private int _slEntStage; private long _slEntAt; private string _slEntArea = "";
    private void SlAreaEntities(string area)
    {
        if (area != _slEntArea) { _slEntArea = area; _slEntStage = 0; _slEntAt = Environment.TickCount64; }
        long age = Environment.TickCount64 - _slEntAt;
        if (!(_slEntStage == 0 && age > 12000 || _slEntStage == 1 && age > 90000)) return;
        _slEntStage++;
        var list = new JArray(); int n = 0;
        foreach (var e in GameController.EntityListWrapper.OnlyValidEntities)
        {
            if (n >= 600) break;
            try { var p = e.GridPos; list.Add(new JObject { ["path"] = e.Path, ["type"] = e.Type.ToString(), ["x"] = Math.Round(p.X, 1), ["y"] = Math.Round(p.Y, 1), ["rarity"] = e.Rarity.ToString() }); n++; } catch { }
        }
        string pl = null; try { var pp = GameController.Player.GridPos; pl = $"{pp.X:0.#},{pp.Y:0.#}"; } catch { }
        SlWrite("area_entities", new JObject { ["area"] = area, ["stage"] = _slEntStage, ["player"] = pl, ["entities"] = list });
    }

    // "Room completed": the game shows that text when a room is cleared. The visible UI is scanned once a second inside the temple; each time such a text
    // appears it is logged with its UI path (so it can be read directly later) and the player position.
    private long _slUiAt; private readonly HashSet<string> _slUiSeen = new(); private int _roomsDone = -1, _roomsTotal = -1;
    partial void SlOnRoomCompleted();
    partial void SlOnConsole(bool opened);
    private void SlScanCompleted(string area)
    {
        if (Environment.TickCount64 - _slUiAt < 1000) return; _slUiAt = Environment.TickCount64;
        var ui = GameController.IngameState?.IngameUi; if (ui == null) return;
        int budget = 1800; var found = new List<(string path, string text)>();
        void Walk(Element e, string path, int depth)
        {
            if (e == null || budget-- <= 0 || depth > 7) return;
            try
            {
                if (!e.IsVisibleLocal) return;
                var t = e.Text; if (!string.IsNullOrEmpty(t) && t.Contains("completed", StringComparison.OrdinalIgnoreCase) && t.Length < 120) found.Add((path, t));
                int n = (int)e.ChildCount; for (int i = 0; i < n && i < 60; i++) Walk(e.GetChildAtIndex(i), path + "." + i, depth + 1);
            }
            catch { }
        }
        Walk(ui, "ui", 0);
        // quest tracker "Completed Temple Rooms (11/20)": the counter goes up when a room is completed
        foreach (var f in found)
        {
            var m = System.Text.RegularExpressions.Regex.Match(f.text, @"Completed Temple Rooms\s*\((\d+)\s*/\s*(\d+)\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            int done = int.Parse(m.Groups[1].Value), total = int.Parse(m.Groups[2].Value);
            if (done != _roomsDone || total != _roomsTotal)
            {
                _roomsDone = done; _roomsTotal = total;
                string pl0 = null; try { var pp = GameController.Player.GridPos; pl0 = $"{pp.X:0.#},{pp.Y:0.#}"; } catch { }
                SlWrite("rooms_progress", new JObject { ["done"] = done, ["total"] = total, ["player"] = pl0, ["path"] = f.path });
            }
            break;
        }
        var now = new HashSet<string>(found.Select(f => f.path + "|" + f.text));
        var fresh = found.Where(f => !_slUiSeen.Contains(f.path + "|" + f.text)).ToList();
        _slUiSeen.Clear(); foreach (var k in now) _slUiSeen.Add(k);
        if (fresh.Count == 0) return;
        string pl = null; try { var pp = GameController.Player.GridPos; pl = $"{pp.X:0.#},{pp.Y:0.#}"; } catch { }
        var a = new JArray(); foreach (var f in fresh) a.Add(new JObject { ["path"] = f.path, ["text"] = f.text });
        SlWrite("room_completed", new JObject { ["area"] = area, ["texts"] = a, ["player"] = pl });
        if (fresh.Any(f => IsRoomCompleted(f.text))) OnRoomCompletedHere("scan");
        SlOnRoomCompleted();
    }

    private void SlDiff(Dictionary<(int, int), (string id, int tier, bool pow)> prev, Dictionary<(int, int), (string id, int tier, bool pow)> cur)
    {
        var removed = prev.Where(k => !cur.ContainsKey(k.Key)).Select(k => k.Key).ToList();
        if (removed.Count >= 3)
        {
            var rem = new JArray();
            foreach (var c in removed) { var (pn, rn) = SlNeighbours(prev, c); var v = prev[c]; rem.Add(new JObject { ["x"] = c.Item1, ["y"] = c.Item2, ["room"] = v.id, ["tier"] = v.tier, ["powered"] = v.pow, ["pathNb"] = pn, ["roomNb"] = rn, ["flagged"] = _slDoomedPrev.Contains(c) }); }
            WalkReset(); // a new temple: nothing visited yet
            _slDoomedNow = _slDoomedPrev; SlWrite("closing", new JObject { ["before"] = SlBoardJson(prev), ["removed"] = rem, ["after"] = SlBoardJson(cur), ["cellsBefore"] = prev.Count, ["removedCount"] = removed.Count });
            return;
        }
        var added = cur.Where(k => !prev.TryGetValue(k.Key, out var p) || p.id != k.Value.id).ToList();
        var tierCh = cur.Where(k => prev.TryGetValue(k.Key, out var p) && p.id == k.Value.id && (p.tier != k.Value.tier || p.pow != k.Value.pow)).ToList();
        if (added.Count == 0 && removed.Count == 0 && tierCh.Count == 0) return;
        var ad = new JArray();
        foreach (var kv in added)
        {
            bool suggested = _slSuggested.Any(s => s.x == kv.Key.Item1 && s.y == kv.Key.Item2 && s.room == kv.Value.id);
            ad.Add(new JObject { ["x"] = kv.Key.Item1, ["y"] = kv.Key.Item2, ["room"] = kv.Value.id, ["tier"] = kv.Value.tier, ["suggested"] = suggested, ["suggestedElsewhere"] = !suggested && _slSuggested.Any(s => s.room == kv.Value.id) });
        }
        var o = new JObject { ["added"] = ad };
        if (removed.Count > 0) o["removed"] = new JArray(removed.Select(c => $"{c.Item1},{c.Item2},{prev[c].id}"));
        if (tierCh.Count > 0) o["changed"] = new JArray(tierCh.Select(k => $"{k.Key.Item1},{k.Key.Item2},{k.Value.id},T{prev[k.Key].tier}->T{k.Value.tier},{(prev[k.Key].pow ? 1 : 0)}->{(k.Value.pow ? 1 : 0)}"));
        SlWrite("change", o);
    }

    // ---------- export ----------
    private string _slExported = "";
    private void ExportLogPackage()
    {
        try
        {
            var dir = Path.Combine(DirectoryFullName, "export"); Directory.CreateDirectory(dir);
            var zipPath = Path.Combine(dir, $"{GetType().Name}_logs_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                void AddFile(string path, string entry)
                {
                    if (!File.Exists(path)) return;
                    using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var dst = zip.CreateEntry(entry, CompressionLevel.Optimal).Open(); src.CopyTo(dst);
                }
                AddFile(LogFile, "temple_log.jsonl");
                AddFile(Path.Combine(DirectoryFullName, "runs.tsv"), "runs.tsv");
                AddFile(Path.Combine(DirectoryFullName, "closings.tsv"), "closings.tsv");
                var info = new JObject { ["plugin"] = GetType().Name, ["version"] = GetType().Assembly.GetName().Version?.ToString(), ["exported"] = DateTime.Now.ToString("s"), ["area"] = _slArea, ["settings"] = SlSettings(), ["events"] = _slEvents };
                using (var w = new StreamWriter(zip.CreateEntry("info.json").Open())) w.Write(info.ToString(Formatting.Indented));
            }
            _slExported = zipPath; _slNote = "Package saved: " + zipPath;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zipPath}\"") { UseShellExecute = true }); } catch { }
        }
        catch (Exception e) { _slNote = "Export failed: " + e.Message; }
    }

    private void OpenLogFolder()
    {
        try { Directory.CreateDirectory(LogDir); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{LogDir}\"") { UseShellExecute = true }); } catch (Exception e) { _slNote = e.Message; }
    }

    private void ClearLogs()
    {
        try { if (File.Exists(LogFile)) File.Delete(LogFile); _slEvents = 0; _slNote = "Log cleared"; } catch (Exception e) { _slNote = e.Message; }
    }

    private void DrawLogInfo()
    {
        var gold = new System.Numerics.Vector4(1f, 0.78f, 0.25f, 1f); var gray = new System.Numerics.Vector4(0.65f, 0.65f, 0.65f, 1f);
        long size = 0; try { if (File.Exists(LogFile)) size = new FileInfo(LogFile).Length; } catch { }
        Hexa.NET.ImGui.ImGui.TextColored(gold, Settings.SessionLog ? "Logging is ON (automatic)" : "Logging is OFF");
        Hexa.NET.ImGui.ImGui.TextWrapped($"File: {LogFile}");
        Hexa.NET.ImGui.ImGui.Text($"Size {size / 1024.0:0} KB, {_slEvents} event(s) this session");
        Hexa.NET.ImGui.ImGui.TextColored(gray, "Logged: board, hand, medallions, the cells the game accepts, the plugin's suggestions, your placements, every closing, and your settings. No account or character data.");
        if (Hexa.NET.ImGui.ImGui.Button("Export log package (zip)")) ExportLogPackage();
        Hexa.NET.ImGui.ImGui.SameLine(); if (Hexa.NET.ImGui.ImGui.Button("Open log folder")) OpenLogFolder();
        Hexa.NET.ImGui.ImGui.SameLine(); if (Hexa.NET.ImGui.ImGui.Button("Clear log")) ClearLogs();
        if (_slNote != "") Hexa.NET.ImGui.ImGui.TextWrapped(_slNote);
    }
}
