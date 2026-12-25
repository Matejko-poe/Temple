using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using ExileCore2.PoEMemory;
using Newtonsoft.Json.Linq;

namespace Temple;

// Restricted Room Cards, offered after the Architect dies. The game picks the cells itself (always exactly three, the same ones for every card; seen after
// three kills) and only shows them once one of the cards is selected. The plugin decides which card goes where: the most valuable cards first, on the
// cell that disturbs the plan least. A looted reward room vanishes at the next close, so one on a plan cell blocks it only until then.
public partial class Temple
{
    private static readonly (string text, int value)[] RewardValue =
    {
        ("Royal Access Chamber", 100), ("Kishara's Vault", 60), ("Vault of Reverence", 55), ("Ancient Reliquary Vault", 45), ("Jiquani's Vault", 40),
        ("Extraction Chamber", 35), ("Tablet Research Vault", 30), ("Terraforming Research", 20),
    };
    private static int RewardRank(string card) => card == null ? 0 : RewardValue.FirstOrDefault(v => card.StartsWith(v.text, StringComparison.OrdinalIgnoreCase)).value;

    private HashSet<(int, int)> _rewardCells; private string _rewardKey = "", _rewardSeenKey = ""; private long _rewardSeenAt; private int _rewardTries;

    private List<(int hand, string name, int value)> RewardHand(Element panel)
    {
        var res = new List<(int, string, int)>();
        try
        {
            var list = panel.GetChildAtIndex(9).GetChildAtIndex(2);
            for (int i = 0; i < (int)list.ChildCount; i++) { var t = list.GetChildAtIndex(i).GetChildAtIndex(3)?.Text; int v = RewardRank(t); if (v > 0) res.Add((i, t, v)); }
        }
        catch { }
        return res.OrderByDescending(r => r.Item3).ThenBy(r => r.Item1).ToList();
    }

    private string BoardKey() => string.Join(",", _roomIds.Where(k => k.Value != null && k.Value != "Nothing").OrderBy(k => k.Key).Select(k => $"{k.Key.Item1}{k.Key.Item2}{k.Value}"));

    // cells of a finished plan first avoided, then the later expansion; a neighbouring Path makes the room reachable
    private int RewardCellScore((int x, int y) c)
    {
        int s = 0;
        if (Giga)
        {
            if (GigaLayout.At(GigaLayout.Core, c.x, c.y).room != null) s -= 20;
            if (GigaLayout.Road.Contains(c) || GigaLayout.BaitRoad.Contains(c)) s -= 30; // a road cell would stop the build itself
            if (GigaLayout.At(GigaLayout.Full, c.x, c.y).room != null) s -= 5;
        }
        else if (_route.Any(r => (r.X, r.Y) == c)) s -= 30;
        for (int d = 0; d < 4; d++) if (IsRoad(c.x + DX[d], c.y + DY[d])) { s += 8; break; }
        return s;
    }
    private List<(int x, int y)> RewardOrder(IEnumerable<(int, int)> cells) => cells.Select(c => (x: c.Item1, y: c.Item2)).Where(c => !_blockedCells.Contains(c)).OrderByDescending(RewardCellScore).ThenBy(c => c).ToList();

    // The other cards disappear with the last placed one, so the medallion for one more card has to be used before that.
    private bool _extraCardAsked;
    private bool HasExtraCardMedallion(Element panel) => ReadMedallions(panel).Any(m => m.Item3 != null && m.Item3.Contains("additional", StringComparison.OrdinalIgnoreCase) && m.Item3.Contains("Restricted", StringComparison.OrdinalIgnoreCase));
    private bool AskForExtraCard()
    {
        var panel = FindPanelElement(); if (_extraCardAsked || panel == null || RewardHand(panel).Count == 0 || !HasExtraCardMedallion(panel)) return false;
        _extraCardAsked = true; _autoStatus = "Use Estazunti's medallion first: one more Architect card. Press AUTO-PLACE again to go on (also without it)."; return true;
    }

    private void DrawRewardCards(Element panel)
    {
        var hand = RewardHand(panel); if (hand.Count == 0) { _rewardCells = null; _extraCardAsked = false; return; }
        if (HasExtraCardMedallion(panel)) _hud.Add(("Use Estazunti's medallion BEFORE placing the last Architect card: it allows one more.", Gold));
        var board = BoardKey(); if (_rewardCells != null && _rewardKey != board) _rewardCells = null;
        int sel = SelectedCardIndex(panel);
        if (hand.Any(h => h.hand == sel))
        {
            var key = board + sel; if (key != _rewardSeenKey) { _rewardSeenKey = key; _rewardSeenAt = Environment.TickCount64; }
            else if (Environment.TickCount64 - _rewardSeenAt > 350) { var g = FreeOnly(GreenSet(panel)); if (g.Count > 0) { if (_rewardCells == null) LogRewardCells(hand, g); _rewardCells = g; _rewardKey = board; } }
        }
        if (_rewardCells == null)
        {
            _hud.Add(("ARCHITECT CARDS: press AUTO-PLACE, or click one of them to see its 3 cells.", Gold));
            for (int i = 0; i < Math.Min(3, hand.Count); i++) if (HandRect(panel, hand[i].hand) is { } hr) SourceTag(hr, false, $"{i + 1}: take this one", Color.Black, Gold);
            return;
        }
        var cells = RewardOrder(_rewardCells); var grid = panel.GetChildAtIndex(5);
        for (int i = 0; i < Math.Min(cells.Count, hand.Count); i++)
        {
            var c = cells[i]; bool onPlan = RewardCellScore(c) < 0;
            if (HandRect(panel, hand[i].hand) is { } hr) SourceTag(hr, false, $"{i + 1}: -> ({c.x},{c.y})", Color.Black, Gold);
            if (CellRect(grid, c.x, c.y) is { } cr) Tag(Ctr(cr), $"{i + 1}: {hand[i].name}", Color.Black, Gold, 15f);
            _hud.Add(($"Architect card {i + 1}: {hand[i].name} -> ({c.x},{c.y}){(onPlan ? " - on a plan cell, loot it to free the cell" : "")}", Gold));
        }
    }

    private void LogRewardCells(List<(int hand, string name, int value)> hand, HashSet<(int, int)> cells) =>
        SlWrite("reward_cells", new JObject { ["cells"] = string.Join(" ", cells.OrderBy(c => c)), ["order"] = string.Join(" ", RewardOrder(cells)), ["cards"] = string.Join(", ", hand.Select(h => h.name)) });

    // AUTO-PLACE: the cell is chosen after the card is selected (RewardCheck), because the game shows the cells only then.
    private AutoStep RewardStep(Element panel)
    {
        if (_rewardTries >= 3) return null;
        var hand = RewardHand(panel); if (hand.Count == 0) return null;
        if (HandRect(panel, hand[0].hand) is not { } src) return null;
        var st = Mk("reward", hand[0].name, src, src, -1, -1); if (st != null) st.CardIdx = hand[0].hand;
        return st;
    }

    private bool? RewardCheck(Element panel, long age)
    {
        if (SelectedCardIndex(panel) == _cur.CardIdx && age >= 350)
        {
            var green = FreeOnly(GreenSet(panel));
            if (green.Count > 0 && _acSeen != null && _acSeen.SetEquals(green))
            {
                if (_rewardCells == null) LogRewardCells(RewardHand(panel), green);
                _rewardCells = green; _rewardKey = BoardKey();
                foreach (var c in RewardOrder(green))
                {
                    if (CellRect(panel.GetChildAtIndex(5), c.x, c.y) is not { } r) continue;
                    _cur.X = c.x; _cur.Y = c.y; _cur.CellR = r; _cur.Cell = new System.Numerics.Vector2(r.X + r.Width / 2, r.Y + r.Height / 2); _cur.CellBefore = "Nothing"; _cur.Name = $"{_cur.Name} -> ({c.x},{c.y})";
                    _rewardTries = 0; return true;
                }
            }
            _acSeen = green;
        }
        if (age < 1500) return null;
        _rewardTries++; return false; // no free cell is offered (all three used), or the card could not be selected
    }
}
