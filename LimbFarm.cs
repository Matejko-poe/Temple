using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Components;
using ExileCore2.Shared.Enums;

namespace Temple;

// "Limb upgrades" goal: a Flesh Surgeon of tier III has a Transcension Device that changes one limb of the character, tier IV two.
// Its tier is the tier of the Synth Lab beside it, so Synth Labs are what has to grow: Flesh Surgeons around them and power.
// The room values are in Planner.cs, the layout in MasterPlan.cs; this file shows on the console what is still missing.
public partial class Temple
{
    private bool LimbFarm => Settings.FarmGoal.Value == TemplePlanner.LimbGoal;

    private int Around((int x, int y) c, string room) => Enumerable.Range(0, 4).Count(d => _roomIds.TryGetValue((c.x + DX[d], c.y + DY[d]), out var id) && id == room);

    // lock medallion: a ready Synth Lab carries all the Flesh Surgeons around it, so it comes first
    private int LimbLockScore((int x, int y) c, string room, int tier) => !LimbFarm || tier < 3 ? 0
        : room == "SynthfleshLab" && Around(c, "FleshSurgeon") > 0 ? 1000 + 200 * Around(c, "FleshSurgeon") : room == "FleshSurgeon" ? 1000 : 0;

    private void DrawLimb(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        int uses = 0, surgeons = 0;
        foreach (var kv in _roomIds.Where(k => k.Value is "FleshSurgeon" or "SynthfleshLab").ToList())
        {
            var c = kv.Key; int tier = _tiers.TryGetValue(c, out var t) ? t : 1; string text; bool ready = tier >= 3;
            if (kv.Value == "FleshSurgeon")
            {
                surgeons++; int n = Math.Max(0, tier - 2); uses += n;
                text = n > 0 ? $"T{tier}: {n} limb{(n > 1 ? "s" : "")}" : Around(c, "SynthfleshLab") == 0 ? $"T{tier} needs Synth Lab" : $"T{tier} waits for Synth Lab";
            }
            else text = ready ? $"T{tier} ready" : $"T{tier} needs {(Around(c, "FleshSurgeon") == 0 ? "Surgeon" : _powered.Contains(c) ? "Surgeon" : "power or Surgeon")}";
            var el = grid.GetChildAtIndex(c.Item1 * 9 + c.Item2); if (el == null) continue;
            var r = el.GetClientRectCache; var size = Graphics.MeasureText(text);
            Graphics.DrawTextWithBackground(text, new Vector2(r.X + r.Width / 2, r.Y + r.Height / 2 + 22) - size / 2, Color.Black,
                ready ? Color.FromArgb(235, 120, 255, 150) : Color.FromArgb(225, 255, 215, 0));
        }
        _hud.Add(($"LIMB UPGRADES: {uses} device use{(uses == 1 ? "" : "s")} in this temple ({surgeons} Flesh Surgeon{(surgeons == 1 ? "" : "s")}); a character has 4 limbs", Color.FromArgb(255, 150, 210, 255)));
        if (uses >= 4) _hud.Add(("Enough for all 4 limbs: run the temple and use every Transcension Device.", Color.FromArgb(255, 120, 255, 150)));
        _hud.Add((HasLimb() ? "You have limb upgrades now: dying removes all of them." : "Dying removes every limb upgrade: use the devices after the dangerous rooms.", HasLimb() ? Color.Gold : Color.Gray));
    }

    private bool _limb; private long _limbAt;
    private bool HasLimb()
    {
        if (Environment.TickCount64 - _limbAt < 2000) return _limb; _limbAt = Environment.TickCount64;
        try { var s = GameController.Player?.GetComponent<Stats>()?.StatDictionary; _limb = s != null && s.TryGetValue(GameStat.HasIncursionLimb, out var v) && v > 0; } catch { _limb = false; }
        return _limb;
    }
}
