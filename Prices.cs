using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore2;
using ExileCore2.PoEMemory.Models;
using Hexa.NET.ImGui;

namespace Temple;

// Live prices from the Ninja Price plugin (it publishes "NinjaPrice.GetBaseItemTypeValue" on the plugin bridge; values are in exalted).
// Used (1) to show what temple-related items are worth right now and (2) as the weights of the "Profit (live prices)" farm goal.
public partial class Temple
{
    // room -> items its upper tiers / chains feed ( names the game does not know are listed as "not found")
    // room -> tradable items its upper tiers feed. Verified against the game's item list (all_items.txt).
    // No market item exists for: medallions (temple-internal), Morphology Mechanism, Transcension Device -> those rooms keep their Balanced weight.
    private static readonly (string Room, string[] Items)[] RoomItems =
    {
        ("Corruption", new[] { "Architect's Orb" }),
        ("AlchemyLab", new[] { "Core Destabiliser" }),
        ("Smithy", new[] { "Vaal Catalysing Infuser", "Vaal Arcanist's Infuser", "Vaal Armourer's Infuser", "Vaal Blacksmith's Infuser" }),
    };
    private static readonly string[] ReferenceItems = { "Divine Orb", "Exalted Orb", "Chaos Orb" };

    public record PriceRow(string Name, double Ex, string Rooms, bool Found);
    private readonly List<PriceRow> _prices = new(); private long _priceAt; private Func<BaseItemType, double> _ninja; private string _priceNote = "";
    private Dictionary<string, BaseItemType> _baseByName; private bool _priceForce;

    // what the chosen farm goal does, and the room weights it uses right now
    private void DrawGoalHelp()
    {
        var gold = new System.Numerics.Vector4(1f, 0.78f, 0.25f, 1f); var gray = new System.Numerics.Vector4(0.65f, 0.65f, 0.65f, 1f);
        ImGui.TextColored(gold, "Farm Goal: " + Settings.FarmGoal.Value);
        ImGui.TextWrapped(TemplePlanner.GoalInfo(Settings.FarmGoal.Value));
        ImGui.TextColored(gray, "Weight = value of one tier step of that room. Board value = sum of weight x tier factor (T1 1, T2 2, T3 4; Garrison / Barracks 1, 1.5, 2 because their effect is nearly flat). The planner places cards where the board value rises most.");
        ImGui.Separator();
        if (Settings.FarmGoal.Value == TemplePlanner.UpkeepGoal) { ImGui.TextColored(gray, "This goal uses no room weights."); return; }
        var goal = Settings.FarmGoal.Value;
        var def = TemplePlanner.DefaultWeightsFor(goal);
        Settings.WeightOverrides ??= new();
        Settings.WeightOverrides.TryGetValue(goal, out var ov);
        bool changed = false;
        ImGui.TextColored(gray, "Drag a value to change a weight (right-click or double-click to type). Edited weights are saved with the settings and used by the planner at once.");
        foreach (var room in def.Keys.OrderByDescending(k => ov != null && ov.TryGetValue(k, out var o) ? o : def[k]))
        {
            double cur = ov != null && ov.TryGetValue(room, out var ov1) ? ov1 : def[room];
            float f = (float)cur; bool edited = ov != null && ov.ContainsKey(room);
            ImGui.SetNextItemWidth(180);
            if (ImGui.SliderFloat($"{TemplePlanner.ShortName(room)}##w_{room}", ref f, 0f, 20f, "%.1f"))
            {
                if (!Settings.WeightOverrides.TryGetValue(goal, out ov)) Settings.WeightOverrides[goal] = ov = new();
                ov[room] = Math.Round(f, 1); changed = true;
            }
            ImGui.SameLine();
            ImGui.TextColored(edited ? gold : gray, edited ? $"(default {def[room]:0.#})" : "(default)");
        }
        if (ImGui.Button("Reset this goal")) { Settings.WeightOverrides.Remove(goal); changed = true; }
        ImGui.SameLine();
        if (ImGui.Button("Reset all goals")) { Settings.WeightOverrides.Clear(); changed = true; }
        if (changed) { TemplePlanner.Overrides = Settings.WeightOverrides; TemplePlanner.OverridesVersion++; _plannerTick = DateTime.MinValue; }
    }

    // table for the settings tab and the movable window
    private void DrawPriceTable()
    {
        ImGui.TextWrapped(Settings.UsePrices ? "Ninja Price: " + (_priceNote == "" ? "waiting for the first answer..." : _priceNote) : "Live prices are switched off.");
        foreach (var r in _prices.OrderByDescending(q => q.Ex))
            ImGui.TextColored(r.Found ? (r.Ex > 0 ? new System.Numerics.Vector4(1f, 0.78f, 0.25f, 1f) : new System.Numerics.Vector4(0.6f, 0.6f, 0.6f, 1f)) : new System.Numerics.Vector4(1f, 0.55f, 0.1f, 1f), r.Found ? $"{r.Name}: {r.Ex:0.##} ex   [{r.Rooms}]" : $"{r.Name}: not found in game data   [{r.Rooms}]");
    }

    private void TickPrices()
    {
        long now = Environment.TickCount64;
        if (!Settings.UsePrices) { TemplePlanner.LiveWeights = null; return; }
        if (!_priceForce && now - _priceAt < (_prices.Count == 0 ? 5000 : Settings.PriceRefreshMin.Value * 60000L)) return;
        _priceForce = false;
        _priceAt = now;
        try
        {
            _ninja ??= GameController.PluginBridge.GetMethod<Func<BaseItemType, double>>("NinjaPrice.GetBaseItemTypeValue");
            if (_ninja == null) { _priceNote = "Ninja Price plugin is not loaded (enable it in the HUD)"; return; }
            if (_baseByName == null)
            {
                _baseByName = new Dictionary<string, BaseItemType>();
                foreach (var b in GameController.Files.BaseItemTypes.Contents.Values) if (!string.IsNullOrEmpty(b?.BaseName)) _baseByName.TryAdd(b.BaseName, b);
            }
            _prices.Clear();
            var roomsOf = new Dictionary<string, List<string>>();
            foreach (var (room, items) in RoomItems) foreach (var it in items) { if (!roomsOf.TryGetValue(it, out var l)) roomsOf[it] = l = new(); l.Add(TemplePlanner.ShortName(room)); }
            foreach (var name in roomsOf.Keys.Concat(ReferenceItems).Distinct())
            {
                double p = 0; bool found = _baseByName.TryGetValue(name, out var bit); string shown = name;
                if (found) { try { p = _ninja(bit); } catch { p = 0; } }
                _prices.Add(new PriceRow(shown, p, roomsOf.TryGetValue(name, out var rl) ? string.Join(", ", rl) : "reference", found));
            }
            // live weights: blend the Balanced table (50%) with a price-driven term (3..14) for rooms that have priced items
            var ex = new Dictionary<string, double>();
            foreach (var (room, items) in RoomItems)
            {
                double best = 0; foreach (var it in items) { var r = _prices.FirstOrDefault(q => q.Name == it); if (r != null && r.Ex > best) best = r.Ex; }
                if (best > 0) ex[room] = Math.Max(ex.TryGetValue(room, out var o) ? o : 0, best);
            }
            if (ex.Count > 0)
            {
                double max = ex.Values.Max();
                TemplePlanner.LiveBlend = Settings.PriceBlend.Value / 100.0;
                TemplePlanner.LiveWeights = ex.ToDictionary(k => k.Key, k => 3 + 11 * Math.Log(1 + k.Value) / Math.Log(1 + max)); // log scale: a 2x price is not 2x the weight
                _priceNote = $"{_prices.Count(p => p.Ex > 0)}/{_prices.Count} items priced";
            }
            else { TemplePlanner.LiveWeights = null; _priceNote = "no temple item has a price yet (names not found or no data)"; }
        }
        catch (Exception e) { _priceNote = "price error: " + e.Message; }
    }
}
