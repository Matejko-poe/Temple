using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using ExileCore2.PoEMemory;

namespace Temple;

// Medallions are limited to 6. When all slots are full, the one that is worth the least for the current goal gets a red X, so a
// better drop can take its place. Medallions the plan uses right now are never crossed: using them frees a slot by itself.
public partial class Temple
{
    private const int MedallionLimit = 6;

    // value of keeping one medallion; "copy" = how many better or equal medallions of the same kind are already held
    private (string kind, double value) MedallionValue(string effect)
    {
        if (effect.Contains("Destabilisation", StringComparison.OrdinalIgnoreCase)) return ("lock", 80);
        if (effect.Contains("increase the Tier", StringComparison.OrdinalIgnoreCase)) return ("boost", 65);
        if (effect.Contains("reroll the Room Cards", StringComparison.OrdinalIgnoreCase))
            return ("reroll", 40);
        if (effect.StartsWith("Use to add Room:", StringComparison.OrdinalIgnoreCase))
        {
            var room = TemplePlanner.RoomFromText(effect.Substring(effect.IndexOf(':') + 1).Trim());
            if (room == null) return (effect, 45);
            if (Giga) // the blueprint decides: how many of its cells still need this room
            {
                int need = GigaLayout.Cells(GigaLayout.Full).Count(c => GigaLayout.Base(c.room) == room && !Fits(OccupantAt(c.x, c.y), c.room));
                TemplePlanner.CurrentWeights.TryGetValue(room, out var gw);
                return ("room:" + room, need > 0 ? 30 + Math.Min(need, 10) * 4 : 8 + gw * 0.1); // rooms the blueprint does not use: by general worth
            }
            return ("room:" + room, TemplePlanner.CurrentWeights.TryGetValue(room, out var w) ? 10 + w * 4 : 8);
        }
        return (effect, 45); // unknown effect: keep it over weak room medallions
    }

    private List<(int slot, string name, string effect, string kind, double value)> RankMedallions(List<(int Slot, string Name, string Effect)> meds)
    {
        var copies = new Dictionary<string, int>(); var rank = new List<(int, string, string, string, double)>();
        foreach (var m in meds.Select(m => (m, v: MedallionValue(m.Effect ?? ""))).OrderByDescending(q => q.v.value).ThenBy(q => q.m.Slot))
        {
            copies.TryGetValue(m.v.kind, out var n); copies[m.v.kind] = n + 1;
            rank.Add((m.m.Slot, m.m.Name, m.m.Effect ?? "", m.v.kind, m.v.value * Math.Pow(0.65, n))); // every further copy of a kind is worth less
        }
        return rank;
    }

    // A medallion lying on the ground: say at its label whether to take it, and which held one to give up for it.
    private long _groundAt; private readonly List<(Element label, string text, bool take)> _ground = new();
    private string _groundErr;
    private void DrawGroundMedallions()
    {
        try
        {
            if (!Settings.ShowMedallionTarget) return;
            if (Environment.TickCount64 - _groundAt > 500) { _groundAt = Environment.TickCount64; ReadGroundMedallions(); }
            foreach (var g in _ground)
            {
                if (!g.label.IsVisible) continue;
                var r = g.label.GetClientRectCache; var sz = Graphics.MeasureText(g.text);
                Graphics.DrawTextWithBackground(g.text, new Vector2(r.X + r.Width / 2 - sz.X / 2, r.Y + r.Height + 4), g.take ? Color.Black : Color.White,
                    g.take ? Color.FromArgb(240, 120, 255, 150) : Color.FromArgb(235, 180, 40, 40));
            }
        }
        catch (Exception e) { if (_groundErr != e.Message) { _groundErr = e.Message; SlWrite("ground_medallion_error", new Newtonsoft.Json.Linq.JObject { ["error"] = e.ToString() }); } }
    }

    // The closed console is only refreshed by the game when it is opened, so medallions picked up since then are remembered here.
    private readonly List<(string Name, string Effect)> _picked = new();
    private readonly Dictionary<long, (ExileCore2.PoEMemory.MemoryObjects.Entity item, Vector2 at, string name, string effect, long seen, float dist)> _lying = new(); private uint _lyingArea; private long _labelsRead;

    // The game's own answer to "are all medallion slots taken": a quest flag of the character, up to date without opening the console. null = not readable.
    private bool? _medFull; private long _medFullAt; private bool _medFullLogged; private string _medFullNote = "";
    private bool? MedallionsFull()
    {
        if (Environment.TickCount64 - _medFullAt < 2000) return _medFull; _medFullAt = Environment.TickCount64;
        bool? now = null;
        try { var f = GameController.IngameState?.ServerData?.QuestFlags; if (f != null && f.TryGetValue(ExileCore2.Shared.Enums.QuestFlag.HaveMaxMedallions, out var v)) now = v; _medFullNote = f == null ? "no flags" : $"{f.Count} flags"; } catch (Exception e) { _medFullNote = e.Message; }
        if (now != _medFull || !_medFullLogged) SlWrite("medallions_full", new Newtonsoft.Json.Linq.JObject { ["note"] = _medFullNote, ["flag"] = now, ["console"] = FindHiddenConsole()?.GetChildAtIndex(11)?.GetChildAtIndex(0)?.Text, ["pickedSince"] = _picked.Count });
        _medFullLogged = true; return _medFull = now;
    }

    // Pickups survive a plugin reload.
    private bool _pickedLoaded; private string PickedFile => System.IO.Path.Combine(DirectoryFullName, "picked.tsv");
    private void SavePicked() { try { System.IO.File.WriteAllLines(PickedFile, _picked.Select(p => $"{p.Name}\t{p.Effect.Replace("\r", "").Replace("\n", "\\n")}")); } catch { } }
    private void LoadPicked()
    {
        if (_pickedLoaded) return; _pickedLoaded = true;
        try { if (System.IO.File.Exists(PickedFile)) foreach (var l in System.IO.File.ReadAllLines(PickedFile)) { var p = l.Split('\t'); if (p.Length == 2) _picked.Add((p[0], p[1].Replace("\\n", "\n"))); } } catch { }
    }

    private void TrackPickups()
    {
        LoadPicked();
        var area = GameController.Area?.CurrentArea?.Hash ?? 0;
        if (area != _lyingArea) { _lyingArea = area; _lying.Clear(); }
        var player = GameController.Player; if (player == null) return;
        foreach (var kv in _lying.ToList())
        {
            var e = kv.Value.item;
            bool gone = !e.IsValid || (e.GetComponent<ExileCore2.PoEMemory.Components.StateMachine>()?.States?.Any(q => q.Name == "taken" && (int)q.Value != 0) ?? false);
            // that state changes only now and then; the label however goes away with the medallion (missing in two readings, and you stood beside it at the last
            // one that had it: when you only walk past, the label is still listed further away)
            float away = Vector2.Distance(player.GridPos, kv.Value.at); bool byLabel = !gone && _labelsRead - kv.Value.seen >= 900 && kv.Value.dist <= 30;
            if (!gone && !byLabel) continue;
            _lying.Remove(kv.Key);
            if (byLabel || away < 60) { _picked.Add((kv.Value.name, kv.Value.effect)); SavePicked(); SlWrite("medallion_taken", new Newtonsoft.Json.Linq.JObject { ["name"] = kv.Value.name, ["effect"] = kv.Value.effect, ["by"] = byLabel ? "label" : "state", ["away"] = Math.Round(away) }); } // gone while you stood by it = you took it
        }
    }

    // held = what the console showed last + what was picked up since; over the limit, the weakest was the one given up
    private List<(int slot, string name, string effect, string kind, double value)> HeldNow(Element console)
    {
        var all = ReadMedallions(console);
        for (int i = 0; i < _picked.Count; i++) all.Add((MedallionLimit + i, _picked[i].Name, _picked[i].Effect));
        return RankMedallions(all).OrderByDescending(r => r.value).Take(MedallionLimit).ToList();
    }

    private string _groundLogged = "";
    private void ReadGroundMedallions()
    {
        MedallionsFull(); ReadGroundLabels(); TrackPickups();
        var now = string.Join(" | ", _ground.Select(g => g.text)); if (now == _groundLogged) return; _groundLogged = now;
        if (now != "") SlWrite("ground_medallion", new Newtonsoft.Json.Linq.JObject { ["advice"] = now, ["lying"] = string.Join(" | ", _lying.Values.Select(l => l.effect)), ["full"] = _medFull });
    }

    private void ReadGroundLabels()
    {
        _ground.Clear();
        var labels = GameController.IngameState?.IngameUi?.ItemsOnGroundLabelElement?.LabelsOnGround; if (labels == null) return;
        _labelsRead = Environment.TickCount64; var me = GameController.Player?.GridPos ?? default;
        List<(int slot, string name, string effect, string kind, double value)> held = null;
        foreach (var l in labels)
        {
            if (l.ItemOnGround?.Path?.Contains("/Incursion/Objects/Medallions/") != true || l.Label == null) continue;
            var effect = l.Label.GetChildAtIndex(2)?.GetChildAtIndex(0)?.Text; if (string.IsNullOrEmpty(effect)) continue;
            var name = l.Label.GetChildAtIndex(0)?.GetChildAtIndex(0)?.Text ?? "Medallion";
            _lying[l.ItemOnGround.Address] = (l.ItemOnGround, l.ItemOnGround.GridPos, name, effect, _labelsRead, Vector2.Distance(me, l.ItemOnGround.GridPos)); // the position is kept: it cannot be read any more once the medallion is gone
            if (held == null)
            {
                var console = FindHiddenConsole(); if (console == null) return;
                held = HeldNow(console);
            }
            var (kind, value) = MedallionValue(effect);
            value *= Math.Pow(0.65, held.Count(h => h.kind == kind));
            bool? full = MedallionsFull(); int unseen = full == true ? MedallionLimit - held.Count : 0; // medallions the plugin has not seen since the console was last open
            if (full == false || full == null && held.Count < MedallionLimit) { _ground.Add((l.Label, full == false ? "TAKE (free slot)" : "TAKE if you have a free slot", true)); continue; }
            if (held.Count == 0) { _ground.Add((l.Label, "NO FREE SLOT - click Open Temple Map to compare", false)); continue; }
            var worst = held.OrderBy(h => h.value).ThenByDescending(h => h.slot).First();
            bool take = value > worst.value + 5;
            var drop = worst.effect.Replace("Use to add Room:", "add", StringComparison.OrdinalIgnoreCase);
            _ground.Add((l.Label, take ? $"NO FREE SLOT - better than yours, drop first: {(drop.Length > 40 ? drop.Substring(0, 40) : drop)}"
                : unseen > 0 ? $"NO FREE SLOT - click Open Temple Map to compare ({unseen} of yours not seen yet)" : "SKIP - no free slot, yours are better", take));
        }
    }

    private void DrawMedallionDiscard(Element panel)
    {
        if (!_pickedLoaded || _picked.Count > 0) { _pickedLoaded = true; _picked.Clear(); SavePicked(); } // the open console is up to date
        var meds = ReadMedallions(panel);
        if (meds.Count < MedallionLimit) return;
        var used = _moves.Where(m => m.Card.MedSlot >= 0).Select(m => m.Card.MedSlot).ToHashSet();
        if (_boost != null && _boostSlot >= 0) used.Add(_boostSlot);
        if (_lockSlot >= 0) used.Add(_lockSlot);

        var rank = RankMedallions(meds);
        var spare = rank.Where(r => !used.Contains(r.slot)).OrderBy(r => r.value).ThenByDescending(r => r.slot).ToList();
        if (spare.Count == 0) { _hud.Add(("Medallions 6/6: the plan uses all of them - place them to free slots.", Gold)); return; }

        var drop = spare[0];
        var rect = SlotRect(panel, drop.slot); if (rect == null) return; var r0 = rect.Value;
        var a = new Vector2(r0.X + 6, r0.Y + 6); var b = new Vector2(r0.X + r0.Width - 6, r0.Y + r0.Height - 6);
        var c = new Vector2(b.X, a.Y); var d = new Vector2(a.X, b.Y);
        _dl.AddLine(a, b, U(Color.Black, 220), 11f * _s); _dl.AddLine(c, d, U(Color.Black, 220), 11f * _s);
        _dl.AddLine(a, b, U(Red), 6f * _s); _dl.AddLine(c, d, U(Red), 6f * _s);
        SourceTag(r0, true, "X: drop this one for a better medallion", Color.White, Color.FromArgb(235, 180, 40, 40));
        var short_ = drop.effect.Replace("Use to add Room:", "add", StringComparison.OrdinalIgnoreCase);
        _hud.Add(($"Medallions 6/6 - least useful: {drop.name}, {(short_.Length > 48 ? short_.Substring(0, 48) : short_)}{(used.Count > 0 ? " (or first use a planned one)" : "")}", Gold));
    }
}
