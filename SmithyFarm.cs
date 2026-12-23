using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Color = System.Drawing.Color;
using ExileCore2.PoEMemory;

namespace Temple;

// "Smithy farm" goal (strategy from honorcodes' Temple Solver): Smithies of tier III / IV give a Vaal Infuser to sell. A Smithy gets
// there with Golem Works beside it (+1) and power from a Generator (+1); tier IV needs Transcendent Progress and a tier medallion.
// The room values are in Planner.cs; this file shows on the console what every Smithy still needs.
public partial class Temple
{
    private bool SmithyFarm => Settings.FarmGoal.Value == TemplePlanner.SmithyGoal;

    private void DrawSmithy(Element panel)
    {
        var grid = panel.GetChildAtIndex(5); if (grid == null) return;
        var smithies = _roomIds.Where(k => k.Value == "Smithy").Select(k => k.Key).ToList();
        int ready = 0;
        foreach (var c in smithies)
        {
            int tier = _tiers.TryGetValue(c, out var t) ? t : 1;
            if (tier >= 3) ready++;
            bool golem = Enumerable.Range(0, 4).Any(d => _roomIds.TryGetValue((c.Item1 + DX[d], c.Item2 + DY[d]), out var id) && id == "GolemWorks");
            var need = new List<string>(); if (!golem) need.Add("Golem"); if (!_powered.Contains(c)) need.Add("power");
            var el = grid.GetChildAtIndex(c.Item1 * 9 + c.Item2); if (el == null) continue;
            var r = el.GetClientRectCache; var text = tier >= 3 ? $"T{tier} infuser" : need.Count > 0 ? $"T{tier} needs {string.Join(" + ", need)}" : $"T{tier}";
            var size = Graphics.MeasureText(text);
            Graphics.DrawTextWithBackground(text, new Vector2(r.X + r.Width / 2, r.Y + r.Height / 2 + 22) - size / 2, Color.Black,
                tier >= 3 ? Color.FromArgb(235, 120, 255, 150) : Color.FromArgb(225, 255, 215, 0));
        }
        _hud.Add(($"SMITHY FARM: {ready}/{smithies.Count} Smithies give a Vaal Infuser (tier III+)", Color.FromArgb(255, 150, 210, 255)));
        if (!_roomIds.Values.Contains("Generator")) _hud.Add(("No Generator yet: build it on the cell marked for it, it powers the Smithies along the Paths.", Color.Gold));
        _hud.Add(("In the run: take the Infuser. Crafting on the forge can corrupt the item. Leave the Architect alive to lose fewer rooms.", Color.Gray));
    }
}
