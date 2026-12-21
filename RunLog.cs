using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ExileCore2;
using ExileCore2.PoEMemory.MemoryObjects;
using Hexa.NET.ImGui;

namespace Temple;

// Run log: START RUN stores the temple layout, the farm goal and the value of the backpack (Ninja Price); END RUN stores the backpack
// value again. The difference is the loot of the run, so after a few runs per goal the real exalted-per-hour can be compared.
// Only the backpack is counted: anything stashed or sold during the run lowers the number - stash/sell after pressing END RUN.
public partial class Temple
{
    public record RunRec(DateTime Time, string Goal, string Summary, double Minutes, double Ex);
    private readonly List<RunRec> _runs = new();
    private DateTime? _runStart; private string _runGoal = "", _runSummary = ""; private double _runStartEx; private double _runLive; private long _runLiveAt;
    private Func<Entity, double> _ninjaItem;
    private string RunsFile => Path.Combine(DirectoryFullName, "runs.tsv");

    private void LoadRuns()
    {
        try
        {
            if (!File.Exists(RunsFile)) return;
            foreach (var l in File.ReadAllLines(RunsFile))
            {
                var p = l.Split('\t'); if (p.Length < 5) continue;
                if (DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                    _runs.Add(new RunRec(t, p[1], p[2], double.Parse(p[3], CultureInfo.InvariantCulture), double.Parse(p[4], CultureInfo.InvariantCulture)));
            }
        }
        catch { }
    }

    private double BackpackEx()
    {
        _ninjaItem ??= GameController.PluginBridge.GetMethod<Func<Entity, double>>("NinjaPrice.GetValue");
        if (_ninjaItem == null) return -1;
        double sum = 0;
        var inv = GameController.IngameState?.ServerData?.PlayerInventories;
        if (inv == null || inv.Count == 0) return 0;
        foreach (var s in inv[0].Inventory.InventorySlotItems)
        {
            try { if (s.Item != null) sum += Math.Max(0, _ninjaItem(s.Item)); } catch { }
        }
        return sum;
    }

    private string TempleSummary()
    {
        var parts = new List<string>();
        foreach (var g in _roomIds.Where(k => k.Value != null && k.Value != "Nothing" && !TemplePlanner.IsPath(k.Value) && k.Value != "Entrance").GroupBy(k => k.Value).OrderBy(g => g.Key))
            parts.Add($"{TemplePlanner.ShortName(g.Key)} x{g.Count()} (T{string.Join("/", g.Select(k => _tiers.TryGetValue(k.Key, out var t) ? t : 1).OrderBy(t => t))})");
        return string.Join("; ", parts);
    }

    private void StartRun()
    {
        double ex = BackpackEx();
        if (ex < 0) { _runNote = "Ninja Price is not loaded - cannot value the backpack"; return; }
        _runStart = DateTime.Now; _runGoal = Settings.FarmGoal.Value; _runSummary = TempleSummary(); _runStartEx = ex; _runLive = 0;
        _runNote = $"Run started ({_runGoal}). Backpack {ex:0.#} ex. Press END RUN when you are done, BEFORE stashing or selling.";
    }

    private void EndRun()
    {
        if (_runStart == null) { _runNote = "No run in progress"; return; }
        double ex = BackpackEx(); if (ex < 0) { _runNote = "Ninja Price is not loaded"; return; }
        var rec = new RunRec(_runStart.Value, _runGoal, _runSummary, (DateTime.Now - _runStart.Value).TotalMinutes, ex - _runStartEx);
        _runs.Add(rec); _runStart = null;
        try { File.AppendAllText(RunsFile, string.Join("\t", rec.Time.ToString("s", CultureInfo.InvariantCulture), rec.Goal, rec.Summary, rec.Minutes.ToString("0.0", CultureInfo.InvariantCulture), rec.Ex.ToString("0.0", CultureInfo.InvariantCulture)) + "\n"); } catch { }
        _runNote = $"Run saved: {rec.Ex:+0.#;-0.#} ex in {rec.Minutes:0.0} min";
    }

    private string _runNote = "";

    // Auto run logging: entering Atziri's Temple starts a run, leaving it (portal/death) ends it while the loot is still in the backpack.
    private bool _wasInTemple, _autoStarted; private long _autoAt;
    private void AutoRunTick()
    {
        if (!Settings.AutoRun || Environment.TickCount64 - _autoAt < 1000) return;
        _autoAt = Environment.TickCount64;
        bool inTemple = false;
        try { inTemple = GameController.Area?.CurrentArea?.Name?.Contains("Temple", StringComparison.OrdinalIgnoreCase) == true; } catch { }
        if (inTemple && _runStart == null) { StartRun(); if (_runStart != null) _autoStarted = true; } // retried every second until Ninja Price is ready
        else if (!inTemple && _wasInTemple && _runStart != null && _autoStarted) { EndRun(); _autoStarted = false; }
        if (_runStart == null) _autoStarted = false;
        _wasInTemple = inTemple;
    }

    private void DrawRunStats()
    {
        var gold = new System.Numerics.Vector4(1f, 0.78f, 0.25f, 1f); var gray = new System.Numerics.Vector4(0.65f, 0.65f, 0.65f, 1f);
        if (_runStart != null)
        {
            if (Environment.TickCount64 - _runLiveAt > 2000) { _runLiveAt = Environment.TickCount64; var b = BackpackEx(); if (b >= 0) _runLive = b - _runStartEx; }
            ImGui.TextColored(gold, $"RUN IN PROGRESS: {_runGoal}, {(DateTime.Now - _runStart.Value).TotalMinutes:0.0} min, backpack change {_runLive:+0.#;-0.#} ex");
        }
        else ImGui.TextColored(gray, "No run in progress. START RUN before RUN TEMPLE, END RUN when you finish (before stashing or selling).");
        if (_runNote != "") ImGui.TextWrapped(_runNote);
        ImGui.Separator();
        ImGui.TextColored(gold, "Per goal (all saved runs)");
        foreach (var g in _runs.GroupBy(r => r.Goal))
        {
            double min = g.Sum(r => r.Minutes), ex = g.Sum(r => r.Ex);
            ImGui.Text($"{g.Key}: {g.Count()} run(s), avg {ex / g.Count():0.#} ex/run, {(min > 0 ? ex / min * 60 : 0):0.#} ex/h");
        }
        if (_runs.Count == 0) ImGui.TextColored(gray, "(no runs yet)");
        ImGui.Separator();
        ImGui.TextColored(gold, "Last runs");
        foreach (var r in Enumerable.Reverse(_runs).Take(8))
            ImGui.TextWrapped($"{r.Time:MM-dd HH:mm}  {r.Goal}  {r.Ex:+0.#;-0.#} ex / {r.Minutes:0.#} min   {r.Summary}");
    }
}
