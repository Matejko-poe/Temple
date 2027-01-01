using System;
using System.Collections.Generic;
using System.Linq;

namespace Temple;

/// <summary>
/// Pure room-placement planner for the Vaal (Atziri) Temple. No game dependencies.
/// Rules come from the community planners and the game's room data. Room ids are the game's own ids
/// (see incursion2rooms.json). Tiers are re-derived from adjacency, so the game's real tier wins on the next rescan.
/// </summary>
public static class TemplePlanner
{
    public const int N = 9;

    public class Card
    {
        public string Text;        // text shown in the hand / medallion effect
        public string Room;        // game room id
        public int HandIndex = -1; // index in the hand (for highlighting)
        public int Nth;            // nth card with the same text (0-based)
        public int MedSlot = -1;   // >= 0: this is a Uromoti medallion in that slot
        public int PathDoors;      // Path cards only: door bits (see PathShape.cs)
        public string Source => MedSlot >= 0 ? "medallion" : "card";
    }

    public class Move
    {
        public Card Card; public int X, Y; public double Delta; public string Why;
    }

    // ---------- names ----------
    public static string RoomFromText(string t)
    {
        if (string.IsNullOrWhiteSpace(t)) return null;
        t = t.ToLowerInvariant();
        if (t.Contains("sacrifice room") || t == "path") return null;
        if (t.Contains("steelflesh") || t.Contains("transcendent")) return "TranscendentBarracks";
        if (t.Contains("legion")) return "ViperLegionBarracks";
        if (t.Contains("guardhouse") || t.Contains("garrison")) return "Garrison";
        if (t.Contains("commander")) return "Commander";
        if (t.Contains("depot") || t.Contains("armoury") || t.Contains("armory")) return "Armoury";
        if (t.Contains("smithy") || t.Contains("bronze")) return "Smithy";
        if (t.Contains("dynamo") || t.Contains("generator")) return "Generator";
        if (t.Contains("spymaster")) return "ViperSpymaster";
        if (t.Contains("prosthetic") || t.Contains("synthflesh")) return "SynthfleshLab";
        if (t.Contains("surgeon")) return "FleshSurgeon";
        if (t.Contains("workshop") || t.Contains("golem")) return "GolemWorks";
        if (t.Contains("souls") || t.Contains("alchemy")) return "AlchemyLab";
        if (t.Contains("thaumaturge")) return "Thaumaturge";
        if (t.Contains("crimson") || t.Contains("corruption")) return "Corruption";
        if (t.Contains("sacrificial") || t.Contains("altar of sacrifice")) return "SacrificialChamber";
        if (t.Contains("vault") && (t.Contains("sealed") || t.Contains("treasure"))) return "Vault";
        return null;
    }

    public static string ShortName(string room) => room switch
    {
        "TranscendentBarracks" => "Transc. Barracks", "ViperLegionBarracks" => "Legion Barracks", "ViperSpymaster" => "Spymaster",
        "SynthfleshLab" => "Synth Lab", "FleshSurgeon" => "Flesh Surgeon", "GolemWorks" => "Golem Works", "AlchemyLab" => "Alchemy Lab",
        "SacrificialChamber" => "Sacrificial", "Corruption" => "Corruption", _ => room
    };

    // ---------- values (what we want to farm) ----------
    // Weight per tier step. Rarity/pack/effectiveness rooms and the lock-medallion source (Spymaster/Legion) rank high.
    // Farm goals. Each profile is a weight-per-tier-step table; the planner maximises the weighted tier sum of the board.
    // Numbers are judgement calls (what each room gives), not market prices.
    public static readonly string[] Goals =
    {
        "Atziri Rush (progress)", "Giga Temple (blueprint)", "Smithy farm (Vaal Infusers)", LimbGoal, "Balanced temple farm", "Currency & rarity", "Monsters & XP", "Lock medallions (Legion)", "Rare monsters (Corruption)", "Profit (live prices)", UpkeepGoal
    };
    public const string UpkeepGoal = "Upkeep (risk map)";
    public const string SmithyGoal = "Smithy farm (Vaal Infusers)";
    public const string LimbGoal = "Limb upgrades (Flesh Surgeon)";
    public static string Goal = Goals[0];
    static Dictionary<string, double> W(params (string r, double w)[] a) { var d = new Dictionary<string, double>(); foreach (var (r, w) in a) d[r] = w; return d; }
    static readonly Dictionary<string, Dictionary<string, double>> Profiles = new()
    {
        // Smithy farm: only Smithies of tier III+ pay (see TierWeight); Golem Works and a Generator get them there, the rest is filler
        [SmithyGoal] = W(("Smithy", 14), ("GolemWorks", 3), ("Generator", 4), ("Armoury", 1.5), ("Corruption", 1), ("TranscendentBarracks", 1), ("ViperLegionBarracks", 1), ("Garrison", 0.6), ("Commander", 0.6), ("AlchemyLab", 1), ("SynthfleshLab", 0.6), ("Thaumaturge", 0.6), ("ViperSpymaster", 0.6), ("FleshSurgeon", 0.6), ("Vault", 0.6), ("SacrificialChamber", 0.6)),
        // Limb upgrades: only Flesh Surgeons of tier III+ pay (TierLimb); Synth Labs and a Generator get them there, the rest is filler
        [LimbGoal] = W(("FleshSurgeon", 14), ("SynthfleshLab", 3), ("Generator", 3), ("Thaumaturge", 1), ("SacrificialChamber", 1), ("Corruption", 1), ("TranscendentBarracks", 0.6), ("ViperLegionBarracks", 1), ("Garrison", 0.6), ("Commander", 0.6), ("Armoury", 0.6), ("Smithy", 0.6), ("AlchemyLab", 1), ("GolemWorks", 0.6), ("ViperSpymaster", 0.6), ("Vault", 0.6)),
        // rooms that make Architect/Atziri fights survivable and quick: few extra monsters, no elite scaling; mostly upkeep value
        ["Atziri Rush (progress)"] = W(("Corruption", 10), ("TranscendentBarracks", 9), ("ViperLegionBarracks", 9), ("Garrison", 6), ("Commander", 6), ("Smithy", 6), ("AlchemyLab", 6), ("Armoury", 5), ("SynthfleshLab", 6), ("GolemWorks", 5), ("Thaumaturge", 4), ("ViperSpymaster", 5), ("FleshSurgeon", 3), ("Generator", 3), ("Vault", 4), ("SacrificialChamber", 3)),
        ["Balanced temple farm"] = W(("Corruption", 10), ("TranscendentBarracks", 9), ("ViperLegionBarracks", 9), ("Garrison", 6), ("Commander", 6), ("Smithy", 6), ("AlchemyLab", 6), ("Armoury", 5), ("SynthfleshLab", 6), ("GolemWorks", 5), ("Thaumaturge", 4), ("ViperSpymaster", 5), ("FleshSurgeon", 3), ("Generator", 3), ("Vault", 4), ("SacrificialChamber", 3)),
        // item rarity (Alchemy Lab, Vault), chest rarity (Smithy, Sacrificial), and the rooms that amplify them
        ["Currency & rarity"] = W(("AlchemyLab", 11), ("Vault", 8), ("Smithy", 9), ("SacrificialChamber", 7), ("Thaumaturge", 7), ("Corruption", 6), ("GolemWorks", 6), ("Generator", 4), ("Armoury", 3), ("Garrison", 3), ("Commander", 2), ("TranscendentBarracks", 3), ("ViperLegionBarracks", 3), ("ViperSpymaster", 4), ("SynthfleshLab", 1), ("FleshSurgeon", 1)),
        // pack size / XP: Garrison line, Commander, Synthflesh (XP), Flesh Surgeon
        ["Monsters & XP"] = W(("Garrison", 8), ("TranscendentBarracks", 11), ("ViperLegionBarracks", 9), ("Commander", 8), ("Armoury", 6), ("SynthfleshLab", 10), ("FleshSurgeon", 7), ("ViperSpymaster", 6), ("Generator", 4), ("GolemWorks", 3), ("Smithy", 2), ("Corruption", 5), ("AlchemyLab", 3), ("Thaumaturge", 2), ("Vault", 2), ("SacrificialChamber", 2)),
        // Legion Barracks + Spymaster: best source of Juatalotli / Advanced Medallions
        ["Lock medallions (Legion)"] = W(("ViperLegionBarracks", 13), ("ViperSpymaster", 9), ("Garrison", 7), ("Commander", 7), ("Armoury", 5), ("Smithy", 4), ("TranscendentBarracks", 3), ("Corruption", 4), ("AlchemyLab", 3), ("Generator", 3), ("GolemWorks", 3), ("Thaumaturge", 2), ("Vault", 2), ("SynthfleshLab", 1), ("FleshSurgeon", 1), ("SacrificialChamber", 2)),
        // rare monster modifiers + their loot: Corruption (altars / Architect's Orb), Thaumaturge, Sacrificial, Commander
        ["Rare monsters (Corruption)"] = W(("Corruption", 13), ("Thaumaturge", 8), ("SacrificialChamber", 8), ("Commander", 8), ("Garrison", 5), ("TranscendentBarracks", 6), ("ViperLegionBarracks", 7), ("ViperSpymaster", 5), ("Armoury", 4), ("AlchemyLab", 4), ("Smithy", 3), ("Generator", 3), ("GolemWorks", 3), ("Vault", 3), ("SynthfleshLab", 2), ("FleshSurgeon", 2)),
    };
    public static IReadOnlyDictionary<string, double> CurrentWeights => Weight;
    /// Weights of a given goal without touching the active one (settings tab shows the goal selected there, even with the console closed).
    public static IReadOnlyDictionary<string, double> WeightsFor(string goal)
    {
        var keep = Goal; Goal = goal;
        try { return new Dictionary<string, double>(Weight); } finally { Goal = keep; }
    }
    public static string GoalInfo(string g) => g switch
    {
        "Atziri Rush (progress)" => "Same room weights as Balanced. The difference: also draws and builds the road (Path tiles) to the Architect / Royal Access Chamber / Atziri. Use it to progress the atlas tree.",
        SmithyGoal => "No road. Smithies of tier III / IV give a Vaal Infuser to sell: Smithy + Golem Works beside it + power from a Generator. The console shows the whole layout: where every Path, Generator, Golem Works and Smithy goes.",
        LimbGoal => "No road. Flesh Surgeons with a Transcension Device: one limb upgrade at tier III, two at tier IV, up to 2 arms and 2 legs. A Flesh Surgeon has the tier of the Synth Lab beside it, so the plan puts several around each Synth Lab and powers it with a Generator. Dying removes every upgrade.",
        "Balanced temple farm" => "No road. Rooms only. Highest weight on Corruption, Barracks (Transcendent / Legion), then Garrison, Commander, Smithy, Alchemy Lab, Synthflesh Lab.",
        "Currency & rarity" => "No road. Item and chest rarity: Alchemy Lab, Smithy, Vault, Sacrificial Chamber, plus Thaumaturge (it levels Corruption / Alchemy Lab / Sacrificial).",
        "Monsters & XP" => "No road. Pack size and XP: Transcendent Barracks, Synthflesh Lab, Garrison, Commander, Flesh Surgeon.",
        "Lock medallions (Legion)" => "No road. Legion Barracks and Spymaster (best source of the Juatalotli lock medallion), then Garrison / Commander as the base of the chain.",
        "Rare monsters (Corruption)" => "No road. Corruption Chamber first, then Thaumaturge, Sacrificial Chamber, Commander (they raise its tier).",
        "Profit (live prices)" => "No road. Balanced weights blended with the Ninja Price value of the item a room feeds (Corruption: Architect's Orb, Alchemy Lab: Core Destabiliser, Smithy: Vaal Infusers). Other rooms keep their Balanced weight. Price is NOT drop rate.",
        "Giga Temple (blueprint)" => "Builds one fixed layout after RsFearless's giga temple: a temporary road, the outer ring along it, then a temple of about 40 rooms, then the full layout. Mixed rooms by default, his Smithy / Golem Works ring with 'Mixed giga layout' off. Room weights are not used.",
        UpkeepGoal => "Turns the planner, auto-place and the road OFF and shows the destabilisation risk map instead (a prediction from observed closings, no room weights).",
        _ => ""
    };

    /// Room -> price-driven weight (3..14) published by the price module; null until Ninja Price answered.
    public static Dictionary<string, double> LiveWeights; public static double LiveBlend = 0.5;
    static double _liveB = -1; static Dictionary<string, double> _liveBlend; static Dictionary<string, double> _liveSrc;
    /// User edits: goal -> room -> weight. Set by the plugin from its settings; bump OverridesVersion after every change.
    public static Dictionary<string, Dictionary<string, double>> Overrides = new();
    public static int OverridesVersion;
    static Dictionary<string, double> _merged, _mergedBase; static string _mergedGoal; static int _mergedVer = -1;

    static Dictionary<string, double> BaseWeight
    {
        get
        {
            if (Goal == "Profit (live prices)")
            {
                var bal = Profiles["Balanced temple farm"];
                if (LiveWeights == null) return bal;
                if (!ReferenceEquals(_liveSrc, LiveWeights) || _liveB != LiveBlend) { _liveSrc = LiveWeights; _liveB = LiveBlend; _liveBlend = bal.ToDictionary(k => k.Key, k => LiveWeights.TryGetValue(k.Key, out var lw) ? (1 - LiveBlend) * k.Value + LiveBlend * lw : k.Value); }
                return _liveBlend;
            }
            return Profiles.TryGetValue(Goal, out var d) ? d : Profiles["Balanced temple farm"];
        }
    }
    static Dictionary<string, double> Weight
    {
        get
        {
            var b = BaseWeight;
            if (!Overrides.TryGetValue(Goal, out var ov) || ov == null || ov.Count == 0) return b;
            if (_mergedGoal == Goal && _mergedVer == OverridesVersion && ReferenceEquals(_mergedBase, b)) return _merged;
            var m = new Dictionary<string, double>(b);
            foreach (var kv in ov) if (m.ContainsKey(kv.Key)) m[kv.Key] = kv.Value;
            _merged = m; _mergedBase = b; _mergedGoal = Goal; _mergedVer = OverridesVersion;
            return m;
        }
    }
    /// The weights a goal has without the user's edits (for the "default" column and the reset buttons).
    public static IReadOnlyDictionary<string, double> DefaultWeightsFor(string goal)
    {
        var keep = Goal; Goal = goal;
        try { return new Dictionary<string, double>(BaseWeight); } finally { Goal = keep; }
    }
    /// Weighted value of the board under every goal (for the comparison line in the window).
    public static List<(string goal, double value)> ScoreAll(string[,] board)
    {
        var keep = Goal; var res = new List<(string, double)>();
        foreach (var g in Goals) { if (g == UpkeepGoal || g.StartsWith("Giga")) continue; Goal = g; res.Add((g, Value(board))); }
        Goal = keep; return res;
    }
    // Tier factor per room, from the real effect ladders: most rooms are +15/30/60% (1:2:4);
    // Garrison-line packs are +10/15/20% (almost flat), so their tier-ups are worth much less.
    // Tier 4 (unlocked by the atlas node "Transcendent Progress") continues the ladder: an extrapolation, no measured data yet.
    public static int MaxTier = 3;
    static readonly double[] TierSteep = { 0, 1.0, 2.0, 4.0, 8.0 };
    static readonly double[] TierFlat = { 0, 1.0, 1.5, 2.0, 2.5 };
    static readonly double[] TierInfuser = { 0, 0.4, 1.0, 6.0, 8.0 }; // Smithy farm: the Infuser appears at tier III
    static readonly double[] TierLimb = { 0, 0.3, 1.0, 6.0, 12.0 };   // Limb upgrades: one device use at tier III, two at tier IV
    static double Mult(string room, int t) => Goal == LimbGoal && room == "FleshSurgeon" ? TierLimb[t] : Goal == SmithyGoal && room == "Smithy" ? TierInfuser[t] : (room == "Garrison" || room == "TranscendentBarracks" || room == "ViperLegionBarracks" ? TierFlat : TierSteep)[t];

    // ---------- adjacency of connection (who may touch whom) ----------
    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["Garrison"] = new[] { "Commander", "Armoury", "SynthfleshLab", "ViperSpymaster" },
        ["Commander"] = new[] { "Garrison", "TranscendentBarracks", "ViperLegionBarracks" },
        ["Armoury"] = new[] { "Smithy", "AlchemyLab", "Garrison", "TranscendentBarracks", "ViperLegionBarracks" },
        ["Smithy"] = new[] { "GolemWorks", "Armoury" },
        ["Generator"] = new[] { "SacrificialChamber", "Thaumaturge" }, // Thaumaturge next to Generator: confirmed by the game (Verify, memory flag)
        ["ViperSpymaster"] = new[] { "Garrison", "TranscendentBarracks", "ViperLegionBarracks" },
        ["SynthfleshLab"] = new[] { "FleshSurgeon", "Garrison", "TranscendentBarracks" }, // never beside a Legion Barracks: the game rejects it
        ["FleshSurgeon"] = new[] { "SynthfleshLab" },
        ["AlchemyLab"] = new[] { "Thaumaturge", "Armoury" },
        ["Thaumaturge"] = new[] { "SacrificialChamber", "AlchemyLab", "Corruption" },
        ["GolemWorks"] = new[] { "Smithy" },
        ["Corruption"] = new[] { "SacrificialChamber", "Thaumaturge" },
        ["SacrificialChamber"] = new[] { "Generator", "Corruption", "Thaumaturge" },
        ["TranscendentBarracks"] = new[] { "Commander", "Armoury", "SynthfleshLab", "ViperSpymaster" },
        ["ViperLegionBarracks"] = new[] { "Commander", "Armoury", "ViperSpymaster" },
        ["Vault"] = new string[0],
    };

    public static bool IsPath(string id) => id == "Path" || id == "PoweredPath" || id == "Entrance";
    static bool Empty(string id) => id == null || id == "Nothing";
    static bool GarrisonLike(string id) => id == "Garrison" || id == "TranscendentBarracks" || id == "ViperLegionBarracks";
    public static bool Connects(string a, string b) => CanTouch(a, b);
    static bool CanTouch(string a, string b)
    {
        if (IsPath(b)) return a != null; // any room may sit on a path
        if (IsPath(a)) return b != null;
        return (Allowed.TryGetValue(a, out var l) && l.Contains(b)) || (Allowed.TryGetValue(b, out var l2) && l2.Contains(a));
    }

    // soft illegal combos: placing R next to T is blocked when T already has `max` neighbours of type L
    // (R, T, L, max) - from the community planner. Garrison-like T means Garrison/Barracks.
    static readonly (string R, string T, string L)[] Illegal =
    {
        ("Thaumaturge", "Corruption", "Thaumaturge"), ("Armoury", "Garrison", "Armoury"), ("Armoury", "Garrison", "SynthfleshLab"),
        ("ViperSpymaster", "Garrison", "ViperSpymaster"), ("Commander", "Garrison", "ViperSpymaster"),
        // Verify 2026-12-20: Spymaster next to a Garrison that has a Commander is ALLOWED by the game ((3,5),(4,4)), but a Commander next to a
        // Garrison/Barracks that has a Spymaster is NOT ((1,8) beside Legion Barracks (0,8) with Spymaster (0,7)): the rule is one-directional.
        ("AlchemyLab", "Armoury", "AlchemyLab"), ("SynthfleshLab", "Garrison", "SynthfleshLab"), ("SynthfleshLab", "Garrison", "Armoury"),
        // 104 boards compared with the game's green cells (2026-12-22): these two were the missing rules behind 12 of 16 wrong suggestions
        ("Smithy", "Armoury", "Smithy"), ("ViperSpymaster", "Garrison", "Commander"),
    };

    static readonly int[] DX = { -1, 1, 0, 0 }; static readonly int[] DY = { 0, 0, -1, 1 };
    static bool In(int x, int y) => x >= 0 && y >= 0 && x < N && y < N;
    static string At(string[,] b, int x, int y) => In(x, y) ? b[x, y] : null;
    static int Cnt(string[,] b, int x, int y, params string[] ids)
    {
        int n = 0;
        for (int d = 0; d < 4; d++) { var r = At(b, x + DX[d], y + DY[d]); if (r != null && ids.Contains(r)) n++; }
        return n;
    }

    // ---------- derived state ----------
    public static string[,] Clone(string[,] b) => (string[,])b.Clone();

    // A Synth Lab turns the Legion Barracks (and Garrisons) beside it into Transcendent Barracks, and those do not connect to a Spymaster. True when
    // something that hangs on the Entrance now would lose its last connection that way: the game refuses such a cell.
    static bool SynthCutsOff(string[,] b, int x, int y)
    {
        var before = Reached(b); var c = Clone(b); c[x, y] = "SynthfleshLab";
        for (int d = 0; d < 4; d++) if (GarrisonLike(At(c, x + DX[d], y + DY[d]))) c[x + DX[d], y + DY[d]] = "TranscendentBarracks";
        var after = Reached(c); return before.Any(p => !after.Contains(p));
    }

    public static HashSet<(int, int)> Reached(string[,] b)
    {
        var seen = new HashSet<(int, int)>(); var q = new Queue<(int x, int y)>();
        for (int i = 0; i < N; i++) for (int j = 0; j < N; j++) if (b[i, j] == "Entrance") { q.Enqueue((i, j)); seen.Add((i, j)); }
        while (q.Count > 0)
        {
            var (i, j) = q.Dequeue(); var r = b[i, j];
            for (int d = 0; d < 4; d++)
            {
                int nx = i + DX[d], ny = j + DY[d]; var o = At(b, nx, ny); if (Empty(o) || seen.Contains((nx, ny)) || !CanTouch(r, o)) continue;
                if (r == "ViperSpymaster" && o == "TranscendentBarracks" || o == "ViperSpymaster" && r == "TranscendentBarracks") continue;
                // two rooms that both stand already are only connected when there is a door between them
                if (Doors != null && Doors.TryGetValue((i, j), out var here) && Doors.TryGetValue((nx, ny), out var there) && !here.Contains((DX[d], DY[d])) && !there.Contains((-DX[d], -DY[d]))) continue;
                seen.Add((nx, ny)); q.Enqueue((nx, ny));
            }
        }
        return seen;
    }

    /// Garrison next to a Synth Lab -> Transcendent Barracks; next to a Spymaster -> Legion Barracks (Legion + Synth -> TB).
    public static void ApplyConversions(string[,] b)
    {
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                var r = b[x, y];
                if (r == "Garrison" || r == "ViperLegionBarracks")
                {
                    if (Cnt(b, x, y, "SynthfleshLab") > 0) b[x, y] = "TranscendentBarracks";
                    else if (r == "Garrison" && Cnt(b, x, y, "ViperSpymaster") > 0) b[x, y] = "ViperLegionBarracks";
                }
            }
    }

    static int Step(params bool[] conds) { int k = 0; foreach (var c in conds) if (c) k++; return k; }

    /// Tiers the game itself reports for rooms already on the board (authoritative; our adjacency model is only a floor).
    public static Dictionary<(int, int), int> Known;

    public static int TierOf(string[,] b, int x, int y)
    {
        int t = TierModel(b, x, y);
        if (Known != null && Known.TryGetValue((x, y), out var k)) t = Math.Max(t, k);
        return Math.Min(MaxTier, t);
    }

    // Generator range: steps along Path tiles from the generator, the room counts +1 from the Path tile it touches
    // (or 1 when it touches the generator). Range = 2 + generator tier (T1 3, T2 4, T3 5). Fits Synth Lab / Transcendent Barracks / Golem Works; Smithy stays adjacency.
    static bool Linked(int ax, int ay, int bx, int by)
    {
        if (Doors == null) return true;
        bool ka = Doors.TryGetValue((ax, ay), out var da), kb = Doors.TryGetValue((bx, by), out var db);
        if (!ka && !kb) return true; // both unknown (planned rooms/roads): assume connected
        return (ka && da.Contains((bx - ax, by - ay))) || (kb && db.Contains((ax - bx, ay - by)));
    }
    static int GensInRange(string[,] b, int x, int y)
    {
        int n = 0;
        for (int gx = 0; gx < N; gx++)
            for (int gy = 0; gy < N; gy++)
            {
                if (b[gx, gy] != "Generator") continue;
                int range = 2 + (Known != null && Known.TryGetValue((gx, gy), out var gt) ? Math.Max(1, Math.Min(MaxTier, gt)) : 1);
                if (Math.Abs(gx - x) + Math.Abs(gy - y) > range) continue; // cheap pre-check (path distance >= Manhattan distance)
                var dist = new Dictionary<(int, int), int> { [(gx, gy)] = 0 }; var q = new Queue<(int, int)>(); q.Enqueue((gx, gy)); int best = 99;
                while (q.Count > 0)
                {
                    var c = q.Dequeue(); int dc = dist[c]; if (dc + 1 > range) continue;
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = c.Item1 + DX[d], ny = c.Item2 + DY[d]; if (!In(nx, ny)) continue;
                        if (!Linked(c.Item1, c.Item2, nx, ny)) continue; // power flows through doors only (verified 40/40 on the u3 flag)
                        if (nx == x && ny == y) { best = Math.Min(best, dc + 1); continue; }
                        if (dist.ContainsKey((nx, ny)) || !(IsPath(b[nx, ny]) || RouteCells.Contains((nx, ny)))) continue;
                        dist[(nx, ny)] = dc + 1; q.Enqueue((nx, ny));
                    }
                }
                if (best <= range) n++;
            }
        return n;
    }

    // highest tier among the neighbours of one type (1 when there is none): Flesh Surgeon follows its Synth Lab, Thaumaturge its Sacrificial Chamber
    static int NeighbourTier(string[,] b, int x, int y, string id)
    {
        int best = 1;
        for (int d = 0; d < 4; d++) { int nx = x + DX[d], ny = y + DY[d]; if (At(b, nx, ny) == id) best = Math.Max(best, TierOf(b, nx, ny)); }
        return best;
    }

    static int TierModel(string[,] b, int x, int y)
    {
        var r = b[x, y];
        int t = 1;
        // Rules compared with the game's tier on 848 rooms of 71 boards (2026-12-23, medallion-raised rooms left out). Legion / Transcendent Barracks,
        // Flesh Surgeon and Smithy follow honorcodes' Temple Solver (MPL-2.0 project, rules re-written here), which fits the game better than the old model.
        bool Powered() => GensInRange(b, x, y) > 0;
        switch (r)
        {
            case "Garrison":
                { bool c = Cnt(b, x, y, "Commander") > 0, a = Cnt(b, x, y, "Armoury") > 0; t = 1 + (c ? 1 : 0) + (a ? 1 : 0); break; }
            case "ViperLegionBarracks": t = 2 + (Cnt(b, x, y, "Armoury") > 0 ? 1 : 0); break;
            case "TranscendentBarracks": t = 2 + (Powered() ? 1 : 0); break;
            case "Commander":
                { int g = Cnt(b, x, y, "Garrison", "TranscendentBarracks"); t = 1 + (g >= 2 ? 1 : 0) + (g >= 3 ? 1 : 0); break; }
            case "Armoury":
                { bool s = Cnt(b, x, y, "Smithy") > 0, a = Cnt(b, x, y, "AlchemyLab") > 0; t = 1 + (s ? 1 : 0) + (a ? 1 : 0); break; }
            case "Smithy": t = 1 + (Cnt(b, x, y, "GolemWorks") > 0 ? 1 : 0) + (Powered() ? 1 : 0); break;
            case "Generator":
                { bool a = Cnt(b, x, y, "Thaumaturge") > 0, s = Cnt(b, x, y, "SacrificialChamber") > 0; t = 1 + (a ? 1 : 0) + (s ? 1 : 0); break; }
            case "SynthfleshLab": t = 1 + Math.Min(2, Cnt(b, x, y, "FleshSurgeon") + GensInRange(b, x, y)); break;
            case "FleshSurgeon": t = NeighbourTier(b, x, y, "SynthfleshLab"); break;
            case "GolemWorks": t = 1 + (Cnt(b, x, y, "Smithy") > 0 ? 1 : 0) + (Powered() ? 1 : 0); break;
            case "AlchemyLab": t = 1 + Math.Min(2, Cnt(b, x, y, "Thaumaturge")); break;
            case "Thaumaturge": t = NeighbourTier(b, x, y, "SacrificialChamber"); break;
            case "Corruption": t = 1 + (Cnt(b, x, y, "Thaumaturge") > 0 ? 1 : 0) + (Cnt(b, x, y, "SacrificialChamber") > 0 ? 1 : 0); break;
        }
        return Math.Min(r == "FleshSurgeon" ? 4 : 3, t); // a Synth Lab raised to tier IV had a tier IV Flesh Surgeon beside it (2 of 2)
    }

    /// Stability bonus: rooms touching a Path/Entrance tile (or a planned road tile) are worth (1 + RoadBonus) times more, because rooms far from
    /// the road seem to be removed more often when the temple closes. Set from the "Hug The Road" setting.
    public static double RoadBonus = 0;
    public static HashSet<(int, int)> RouteCells = new();
    // MAIN road = shortest Path chain from the Entrance to the unconnected targets (Access Chamber / Atziri); empty = every Path counts
    public static HashSet<(int, int)> Trunk = new();
    public static bool KeepRoadForValuable = true; public static double FillerFrac = 0.45;
    public static void ComputeTrunk(string[,] b, IEnumerable<(int, int)> route, IEnumerable<(int, int)> targets)
    {
        Trunk = new(); var rc = new HashSet<(int, int)>(route); var tg = targets.ToList(); if (tg.Count == 0) return;
        (int, int)? start = null; for (int x = 0; x < N; x++) for (int y = 0; y < N; y++) if (b[x, y] == "Entrance") start = (x, y);
        if (start == null) return;
        bool Pass(int x, int y) => In(x, y) && (IsPath(b[x, y]) || rc.Contains((x, y)));
        var prev = new Dictionary<(int, int), (int, int)>(); var q = new Queue<(int, int)>(); q.Enqueue(start.Value); prev[start.Value] = start.Value;
        while (q.Count > 0) { var (cx, cy) = q.Dequeue(); for (int d = 0; d < 4; d++) { int nx = cx + DX[d], ny = cy + DY[d]; if (!Pass(nx, ny) || prev.ContainsKey((nx, ny))) continue; prev[(nx, ny)] = (cx, cy); q.Enqueue((nx, ny)); } }
        foreach (var (tx, ty) in tg)
        {
            (int, int)? best = null; int bd = int.MaxValue;
            foreach (var c in prev.Keys) if (Math.Abs(c.Item1 - tx) + Math.Abs(c.Item2 - ty) == 1) { int len = 0; var t = c; while (t != start.Value) { t = prev[t]; len++; } if (len < bd) { bd = len; best = c; } }
            if (best == null) continue; var u = best.Value; Trunk.Add(u); while (u != start.Value) { u = prev[u]; Trunk.Add(u); }
        }
    }
    static bool RoadKeptFree(string[,] b, string room, int x, int y)
    {
        if (room == "ViperSpymaster" && SpyWasted(b)) return true;
        if (!KeepRoadForValuable || IsPath(room) || !Weight.TryGetValue(room, out var w)) return false;
        double mx = Weight.Values.Max(); if (w >= FillerFrac * mx) return false;
        if (!TouchesRoad(b, x, y)) return false;
        // a low-value room does not take a cell beside the main road - unless it is worth at least 60% of the best single placement available
        var nb = Clone(b); nb[x, y] = room;
        return Value(nb) - Value(b) < 0.6 * _bestGain;
    }
    static bool TouchesRoad(string[,] c, int x, int y)
    {
        for (int d = 0; d < 4; d++)
        {
            int nx = x + DX[d], ny = y + DY[d];
            if (!In(nx, ny)) continue;
            if (Trunk.Count > 0 ? Trunk.Contains((nx, ny)) : (IsPath(c[nx, ny]) || RouteCells.Contains((nx, ny)))) return true;
        }
        return false;
    }

    // Diminishing returns of the game: the first three rooms of one type count in full, from the 4th on every further copy counts only a part of the one
    // before it, strongest first. The part was 0.9 and is about 0.5 since 2026-12-24 (undocumented). Only the temple bonus fades, the
    // monsters and the loot inside a room stay: OwnShare of its value is kept (an estimate).
    public static double DupFactor = 0.5; const double OwnShare = 0.2;
    static double Faded(string room, List<double> v)
    {
        if (v.Count <= 3 || Goal == SmithyGoal && room == "Smithy") return v.Sum(); // Smithy farm: every Smithy drops its own Infuser
        int full = Goal == LimbGoal && room == "FleshSurgeon" ? 4 : 3; // four limbs to fill
        v.Sort((a, b) => b.CompareTo(a)); double s = 0, f = 1;
        for (int i = 0; i < v.Count; i++) { if (i >= full) f *= DupFactor; s += v[i] * (OwnShare + (1 - OwnShare) * f); }
        return s;
    }

    /// Total value of a board after conversions. boost = cell that received a Quipolatl medallion (+1 tier, max 3).
    public static double Value(string[,] b, (int, int)? boost = null)
    {
        var c = Clone(b); ApplyConversions(c);
        if (boost.HasValue && Goal == LimbGoal) return WithBoost(c, boost.Value, () => Value(b)); // the Flesh Surgeons around a raised Synth Lab rise with it
        double v = 0; var spies = LivingSpies(c); var byRoom = new Dictionary<string, List<double>>();
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                var r = c[x, y];
                if (Empty(r) || !Weight.TryGetValue(r, out var w)) continue;
                int t = TierOf(c, x, y);
                if (spies.Count > 1 && spies.Contains((x, y))) { if (spies[0] != (x, y)) continue; t = Math.Max(t, Math.Min(3, t + spies.Count - 1)); }
                if (boost.HasValue && boost.Value == (x, y)) t = Math.Min(MaxTier, t + 1);
                if (!byRoom.TryGetValue(r, out var list)) byRoom[r] = list = new List<double>(4);
                list.Add(w * Mult(r, t) * (RoadBonus > 0 && !IsPath(r) && TouchesRoad(c, x, y) ? 1 + RoadBonus : 1) * (UseSurvival ? SurvivalFactor(c, r, x, y) : 1));
            }
        foreach (var kv in byRoom) v += Faded(kv.Key, kv.Value);
        if (Preferred != null) // master plan: a tie-breaker towards the planned cell, never a reason to hold a card back
            foreach (var p in Preferred)
            {
                var here = c[p.Key.Item1, p.Key.Item2];
                if (Goal != LimbGoal) { if (here == p.Value) v += PlanBonus; }
                else if (LimbCore(p.Value)) v += here == p.Value ? PlanBonus : Empty(here) ? 0 : -1.5 * PlanBonus; // filler stays off the cells of the core rooms
            }
        return Goal == SmithyGoal ? v + SmithyPotential(c) : Goal == LimbGoal ? v + LimbPotential(c) : v;
    }

    static double WithBoost(string[,] c, (int x, int y) cell, Func<double> f)
    {
        var keep = Known; int t = Math.Min(MaxTier, TierOf(c, cell.x, cell.y) + 1);
        Known = keep == null ? new() : new Dictionary<(int, int), int>(keep); Known[cell] = t;
        try { return f(); } finally { Known = keep; }
    }

    /// How many limbs the Transcension Devices of this board can change: one per Flesh Surgeon of tier III, two at tier IV.
    public static int LimbUses(string[,] b, (int, int)? boost = null)
    {
        var c = Clone(b); ApplyConversions(c);
        if (boost.HasValue) return (int)WithBoost(c, boost.Value, () => LimbUses(b));
        int n = 0;
        for (int x = 0; x < N; x++) for (int y = 0; y < N; y++) if (c[x, y] == "FleshSurgeon") n += Math.Max(0, TierOf(c, x, y) - 2);
        return n;
    }

    static bool LimbCore(string room) => room is "FleshSurgeon" or "SynthfleshLab" or "Generator";

    // Limb upgrades: a Synth Lab is worth more while Flesh Surgeons can still be added around it and a Path (power) touches it.
    static double LimbPotential(string[,] b)
    {
        double v = 0;
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                if (b[x, y] != "SynthfleshLab") continue;
                int free = 0; bool path = false;
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + DX[d], ny = y + DY[d]; if (!In(nx, ny)) continue;
                    if (Empty(b[nx, ny])) free++; else if (IsPath(b[nx, ny])) path = true;
                }
                v += 3 * Math.Min(3, free) + (path ? 3 : 0);
            }
        return v * PotentialScale;
    }

    // Smithy farm: a Smithy (or Golem Works) that can still be completed is worth more than a boxed-in one. A Smithy gets credit for a
    // Golem Works neighbour it can still receive and for a Path beside it (the way a Generator's power arrives).
    public static double PotentialScale = 1;
    public static Dictionary<(int, int), string> Preferred; public static double PlanBonus = 3;
    static double SmithyPotential(string[,] b)
    {
        double v = 0;
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                if (b[x, y] != "Smithy") continue;
                bool golem = Cnt(b, x, y, "GolemWorks") > 0, path = false, free = false;
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + DX[d], ny = y + DY[d]; if (!In(nx, ny)) continue;
                    if (IsPath(b[nx, ny]) || b[nx, ny] == "Generator") path = true;
                    if (Empty(b[nx, ny])) free = true;
                }
                if (!golem && free) v += 3;
                if (path) v += 4; else if (free) v += 1.5;
            }
        return v * PotentialScale;
    }

    // ---------- destabilisation model ----------
    // Fitted on 13 closings (468 cells, 2026-12-20/21): road adjacency and connectivity did NOT protect a cell; the type of the room,
    // whether a Generator powers it, and (for Path tiles) whether the tile is a dead end did. (gone, seen) per room type for unpowered rooms:
    public static bool UseSurvival = true;
    static readonly Dictionary<string, (int gone, int n)> RemovalStats = new()
    {
        ["TranscendentBarracks"] = (5, 10), ["AlchemyLab"] = (2, 2), ["Thaumaturge"] = (4, 8), ["SynthfleshLab"] = (3, 7),
        ["FleshSurgeon"] = (3, 7), ["Armoury"] = (4, 10), ["Corruption"] = (6, 16), ["GolemWorks"] = (2, 5), ["Commander"] = (6, 18),
        ["ViperLegionBarracks"] = (5, 15), ["Smithy"] = (4, 17), ["ViperSpymaster"] = (1, 11), // Spymasters killed by another Spymaster are not in here, see SpyKilled
        ["Garrison"] = (0, 3), ["SacrificialChamber"] = (1, 3),
    };
    /// Predicted chance (0..1) that this room is removed by the next close. Unpowered rooms: per-type rate shrunk towards the 38% average;
    /// rooms powered by a Generator ~29%; a Generator itself ~39%; reward rooms ~4% while not looted
    /// (looted ones carry flag 0x40 and always vanish; the old Vault statistic was made of looted Vaults and was dropped).
    public static HashSet<(int, int)> Doomed = new(); // one-time rooms already looted in this run (flag 0x40): 20 of 20 vanished at the next close, the Architect 2 of 4
    /// Share of its value a room keeps in the plan. The temple closes AFTER the run, so a new room always pays in the coming run and, if it survives,
    /// again later: 1 - p/2. A room that is already looted has nothing left to give.
    static double SurvivalFactor(string[,] b, string room, int x, int y)
    {
        double p = RemovalChance(b, room, x, y);
        return Doomed.Contains((x, y)) ? 1 - p : 1 - p / 2;
    }
    // Two Spymasters on one board: when the run starts one kills the other and rises one tier (a T3 stays T3). Seen in 5 of 5 recorded pairs, the dead
    // one was always a T1. It gives nothing, vanishes at the close without counting as a destabilised room, and a Legion Barracks that depended on it
    // turns back into a Garrison (2 of 2). So a second Spymaster is only worth a card while the first one can still rise.
    static List<(int x, int y)> LivingSpies(string[,] b)
    {
        var s = new List<(int x, int y)>();
        for (int x = 0; x < N; x++) for (int y = 0; y < N; y++) if (b[x, y] == "ViperSpymaster" && !Doomed.Contains((x, y))) s.Add((x, y));
        return s.Count < 2 ? s : s.OrderByDescending(c => TierOf(b, c.x, c.y)).ToList(); // the first one survives
    }
    public static bool SpyWasted(string[,] b) { var s = LivingSpies(b); return s.Count > 0 && TierOf(b, s[0].x, s[0].y) + s.Count - 1 >= 3; }
    // chance to be killed by another Spymaster; with equal tiers it is not known which one dies
    static double SpyKilled(string[,] b, int x, int y)
    {
        var s = LivingSpies(b); if (s.Count < 2 || !s.Contains((x, y))) return 0;
        int own = TierOf(b, x, y), other = s.Where(c => c != (x, y)).Max(c => TierOf(b, c.x, c.y)); return other > own ? 0.97 : other == own ? 0.5 : 0;
    }

    public static double RemovalChance(string[,] b, string room, int x, int y)
    {
        if (Doomed.Contains((x, y))) return 0.97;
        if (room == "ViperSpymaster" && SpyKilled(b, x, y) is > 0 and var killed) return killed;
        if (room == "Generator") return 0.39;
        if (room.EndsWith("Reward") || room.StartsWith("Biome")) return 0.04; // 3 of 99 when not looted
        bool powered = room is "SynthfleshLab" or "GolemWorks" or "TranscendentBarracks" ? GensInRange(b, x, y) > 0 : room == "Smithy" && Cnt(b, x, y, "Generator") > 0;
        if (powered) return 0.29;
        return RemovalStats.TryGetValue(room, out var st) ? (st.gone + 0.38 * 6) / (st.n + 6) : 0.38;
    }

    // ---------- legality ----------
    // door sides of rooms read from the game (dx,dy the room opens towards); null/missing = unknown (e.g. a planned room)
    public static Dictionary<(int, int), HashSet<(int, int)>> Doors;
    // game oracle for the FIRST move only (later moves change the board, so only the rules apply): (card, x, y) -> accepted by the game?
    public static Func<Card, int, int, bool> FirstMove; public static bool DoorRule2 = false; // tested 2026-12-20: too strict (29 vs 9 mismatches on 932 verified cells)

    public static bool CanPlace(string[,] b, string room, int x, int y, ISet<(int, int)> reserved)
    {
        if (!In(x, y) || !Empty(b[x, y])) return false;
        if (reserved != null && reserved.Contains((x, y))) return false;
        if (room == "SacrificialChamber")
            for (int i = 0; i < N; i++) for (int j = 0; j < N; j++) if (b[i, j] == "SacrificialChamber") return false;
        if (SolverRules.Veto(b, room, x, y)) return false;
        bool valid = false;
        for (int d = 0; d < 4; d++)
        {
            int nx = x + DX[d], ny = y + DY[d];
            var nr = At(b, nx, ny);
            if (Empty(nr) || nr == "Architect" || nr == "Atziri" || nr == "AccessChamber") continue;
            // hard veto: a Synth Lab is refused even with a Path beside it when a neighbour is a Garrison with an Armoury, or a Legion Barracks holding a
            // Spymaster when the change to Transcendent Barracks would cut a room off
            if (room == "SynthfleshLab" && nr == "Garrison" && Cnt(b, nx, ny, "Armoury") >= 1) return false;
            if (room == "SynthfleshLab" && nr == "ViperLegionBarracks" && Cnt(b, nx, ny, "ViperSpymaster") >= 1) { if (SynthCutsOff(b, x, y)) return false; valid = true; continue; }
            if (!CanTouch(room, nr) || SolverRules.NoSupport(b, room, nx, ny)) continue;
            if (room == "ViperSpymaster" && nr == "TranscendentBarracks") continue; // the two work together, but a Spymaster cannot be attached there (refused 3 of 3)
            // Generator only attaches through an OPEN DOOR of the neighbour (verified: game rejects Path-adjacent cells whose Path has no door facing them)
            if (room == "Generator" && Doors != null && Doors.TryGetValue((nx, ny), out var dr) && dr.Count > 0 && !dr.Contains((-DX[d], -DY[d]))) continue;
            // other rooms: a ROOM neighbour (not a Path) must have a door facing the cell (the game rejects such cells)
            if (DoorRule2 && room != "Generator" && !IsPath(nr) && Doors != null && Doors.TryGetValue((nx, ny), out var dr2) && dr2.Count > 0 && !dr2.Contains((-DX[d], -DY[d]))) continue;
            // soft block: this neighbour already has too many of the limited type
            bool blocked = false;
            foreach (var (R, T, L) in Illegal)
            {
                if (R != room) continue;
                bool tMatch = T == "Garrison" ? GarrisonLike(nr) : nr == T;
                if (tMatch && Cnt(b, nx, ny, L) >= 1) blocked = true;
            }
            if (!blocked) valid = true;
        }
        return valid;
    }

    static string Why(string[,] before, string[,] after, int px, int py)
    {
        var a = Clone(before); ApplyConversions(a); var c = Clone(after); ApplyConversions(c);
        var parts = new List<string>();
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                var rb = a[x, y]; var ra = c[x, y];
                if (Empty(ra) || !Weight.ContainsKey(ra)) continue;
                int tb = Empty(rb) ? 0 : TierOf(a, x, y), ta = TierOf(c, x, y);
                if (rb != ra && !Empty(rb)) parts.Add($"{ShortName(rb)}({x},{y}) becomes {ShortName(ra)}");
                else if (ta > tb && !(x == px && y == py)) parts.Add($"{ShortName(ra)}({x},{y}) T{tb}->T{ta}");
            }
        var self = c[px, py];
        var head = $"{ShortName(self)} T{TierOf(c, px, py)}";
        return parts.Count == 0 ? head : head + "; " + string.Join(", ", parts.Take(3));
    }

    // ---------- search ----------
    static IEnumerable<(int x, int y)> Candidates(string[,] b, ISet<(int, int)> reserved)
    {
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                if (!Empty(b[x, y]) || (reserved != null && reserved.Contains((x, y)))) continue;
                bool near = false;
                for (int d = 0; d < 4 && !near; d++) near = !Empty(At(b, x + DX[d], y + DY[d]));
                if (near) yield return (x, y);
            }
    }

    static (double gain, List<Move> seq) Greedy(string[,] b, List<Card> cards, ISet<(int, int)> reserved, int maxSteps)
    {
        var board = Clone(b); var left = new List<Card>(cards); var seq = new List<Move>();
        double baseV = Value(board), startV = baseV;
        for (int s = 0; s < maxSteps && left.Count > 0; s++)
        {
            Move best = null; double bestV = baseV; string[,] bestB = null;
            foreach (var cd in left)
                foreach (var (x, y) in Candidates(board, reserved))
                {
                    if (!CanPlace(board, cd.Room, x, y, reserved) || RoadKeptFree(board, cd.Room, x, y)) continue;
                    var nb = Clone(board); nb[x, y] = cd.Room;
                    double v = Value(nb);
                    if (v > bestV + 1e-9) { bestV = v; bestB = nb; best = new Move { Card = cd, X = x, Y = y, Delta = v - baseV }; }
                }
            if (best == null) break;
            best.Why = Why(board, bestB, best.X, best.Y);
            seq.Add(best); left.Remove(best.Card); board = bestB; baseV = bestV;
        }
        return (baseV - startV, seq);
    }

    /// Best ordered sequence of placements for the given cards. The first move is chosen by full greedy roll-out.
    static double _bestGain;
    public static List<Move> Plan(string[,] board, List<Card> cards, ISet<(int, int)> reserved, int maxSteps = 8)
    {
        _bestGain = 0;
        if (KeepRoadForValuable && Trunk.Count > 0)
        {
            double v0 = Value(board);
            foreach (var cd in cards.GroupBy(c => c.Room).Select(g => g.First()))
                foreach (var (x, y) in Candidates(board, reserved))
                {
                    if (!CanPlace(board, cd.Room, x, y, reserved)) continue;
                    var nb = Clone(board); nb[x, y] = cd.Room; _bestGain = Math.Max(_bestGain, Value(nb) - v0);
                }
        }
        var a = PlanGreedy(board, cards, reserved, maxSteps);
        List<Move> b = null; try { b = PlanBeam(board, cards, reserved, maxSteps, 25); } catch { }
        if (b == null || b.Count == 0) return a;
        double va = Value(Apply(board, a)), vb = Value(Apply(board, b));
        return vb > va + 1e-9 ? b : a; // simulation (2026-12-20): greedy is within ~1% on average but loses 10-17% on ~15% of hands; beam search closes that
    }

    static List<Move> PlanBeam(string[,] board, List<Card> cards, ISet<(int, int)> reserved, int maxSteps, int width)
    {
        var cur = new List<(double v, string[,] bd, List<Card> left, List<Move> seq)> { (Value(board), board, cards.ToList(), new List<Move>()) };
        (double v, List<Move> seq) best = (Value(board), new List<Move>());
        for (int s = 0; s < maxSteps; s++)
        {
            var nxt = new List<(double v, string[,] bd, List<Card> left, List<Move> seq)>();
            foreach (var (pv, bd, left, seq) in cur)
                foreach (var cd in left.GroupBy(c => c.Room).Select(g => g.First()))
                    foreach (var (x, y) in Candidates(bd, reserved))
                    {
                        if (!CanPlace(bd, cd.Room, x, y, reserved) || RoadKeptFree(bd, cd.Room, x, y)) continue;
                        if (s == 0 && FirstMove != null && !FirstMove(cd, x, y)) continue;
                        var nb = Clone(bd); nb[x, y] = cd.Room; double v = Value(nb);
                        var l = left.ToList(); l.Remove(cd);
                        var sq = new List<Move>(seq) { new Move { Card = cd, X = x, Y = y, Delta = v - pv, Why = Why(bd, nb, x, y) } };
                        nxt.Add((v, nb, l, sq));
                    }
            if (nxt.Count == 0) break;
            foreach (var n in nxt) if (n.v > best.v) best = (n.v, n.seq);
            cur = nxt.OrderByDescending(n => n.v).Take(width).ToList();
        }
        return best.seq;
    }

    static List<Move> PlanGreedy(string[,] board, List<Card> cards, ISet<(int, int)> reserved, int maxSteps)
    {
        var baseV = Value(board);
        List<Move> best = null; double bestTotal = 0;
        foreach (var cd in cards.GroupBy(c => c.Room).Select(g => g.First()))
            foreach (var (x, y) in Candidates(board, reserved))
            {
                if (!CanPlace(board, cd.Room, x, y, reserved) || RoadKeptFree(board, cd.Room, x, y)) continue;
                if (FirstMove != null && !FirstMove(cd, x, y)) continue;
                var nb = Clone(board); nb[x, y] = cd.Room;
                double v = Value(nb);
                var rest = cards.Where(c => c != cd).ToList();
                var (g, seq) = Greedy(nb, rest, reserved, maxSteps - 1);
                double total = (v - baseV) + g;
                if (best == null || total > bestTotal + 1e-9)
                {
                    bestTotal = total;
                    var first = new Move { Card = cd, X = x, Y = y, Delta = v - baseV, Why = Why(board, nb, x, y) };
                    best = new List<Move> { first }; best.AddRange(seq);
                }
            }
        return best ?? new List<Move>();
    }

    /// Best cell for a Quipolatl (+1 tier) medallion on the board as it will look after `plan` is applied.
    public static (int x, int y, double gain, string room)? BestTierBoost(string[,] board, Func<int, int, bool> allowed = null)
    {
        double baseV = Value(board); (int, int, double, string)? best = null;
        var c = Clone(board); ApplyConversions(c);
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                if (Empty(c[x, y]) || !Weight.ContainsKey(c[x, y]) || TierOf(c, x, y) >= MaxTier) continue;
                if (allowed != null && !allowed(x, y)) continue;
                if (Goal == LimbGoal && LimbUses(board, (x, y)) <= LimbUses(board)) continue; // the medallion waits for a cell where it gives a device use
                double g = Value(board, (x, y)) - baseV;
                if (g > 0 && (best == null || g > best.Value.Item3)) best = (x, y, g, c[x, y]);
            }
        return best;
    }

    public static string[,] Apply(string[,] board, IEnumerable<Move> moves)
    {
        var b = Clone(board);
        foreach (var m in moves) b[m.X, m.Y] = m.Card.Room;
        return b;
    }
}
