using System.Collections.Generic;

namespace Temple;

// "Giga temple" blueprint by RsFearless (stream of 2026-12-22, built in the sulozor.github.io planner, whose cell numbers are the game's).
// Rows are y = 0..8, columns x = 0..8. Letter = room, digit = tier:
// G Garrison, L Legion Barracks, C Commander, A Armoury, P Spymaster, S Smithy, W Golem Works, N Generator, H Alchemy Lab,
// T Thaumaturge, K Corruption, X Sacrificial Chamber, B Transcendent Barracks, Y Synthflesh Lab, F Flesh Surgeon, R Architect, E Entrance, = Path, . free.
// The mixed variant keeps his cells and build order but not his Smithy / Golem Works ring: since 2026-12-24 further copies of a room count much less.
// It was searched offline with the planner's own rules and value; the ring variant stays selectable in the settings.
public static class GigaLayout
{
    public static bool Mixed = true; // setting "Mixed giga layout"
    public static string[] Core => Mixed ? MixedCore : RingCore;
    public static string[] Full => Mixed ? MixedFull : RingFull;

    // 39 rooms
    static readonly string[] MixedCore =
    {
        ".. .. .. .. .. .. .. .. ..",
        ".. .. .. L3 P1 L3 A2 S2 W2",
        ".. .. .. A2 L3 .. .. .. S2",
        ".. .. .. H2 T1 .. .. .. A3",
        "E. .. .. K3 X1 .. .. .. H2",
        "C1 .. .. T1 .. R1 T1 .. T1",
        "G3 .. B2 Y2 F2 .. K2 .. H3",
        "A2 .. .. .. Y2 B2 T1 .. T1",
        "S2 W2 S2 W2 S2 A3 H3 T1 H3",
    };

    // 58 rooms + Architect
    static readonly string[] MixedFull =
    {
        ".. .. .. .. .. C2 G3 C3 G3",
        ".. .. .. L3 P2 L3 A3 S3 W3",
        ".. .. .. A3 L3 C3 G3 W3 S3",
        ".. .. .. H3 T2 G3 C3 F3 A3",
        "E. =. .. K3 X2 .. B3 Y3 H3",
        "C3 G3 .. T2 .. R1 T2 N3 T2",
        "G3 C3 B3 Y3 F3 .. K3 A3 H3",
        "A3 .. Y3 F3 Y3 B3 T2 K3 T2",
        "S3 W3 S3 W3 S3 A3 H3 T2 H3",
    };

    // 37 rooms: the first temple worth running (his frame at 8:30)
    static readonly string[] RingCore =
    {
        ".. .. .. .. .. .. .. .. ..",
        ".. .. .. .. P1 L3 A2 S2 W1",
        ".. .. .. A2 L3 .. .. .. S2",
        ".. .. .. H2 T2 .. .. .. W1",
        "E. .. .. K3 X1 .. .. .. S2",
        "T1 .. .. T1 .. R1 G2 .. W1",
        "H2 .. .. H2 A2 .. C2 .. S2",
        "A3 .. .. .. G3 C2 G2 .. W1",
        "S2 W1 S2 W1 S2 W1 S2 W1 S2",
    };

    // the finished layout (52 rooms + Architect)
    static readonly string[] RingFull =
    {
        ".. .. .. .. .. A2 H1 A3 S2",
        ".. .. .. .. P1 L3 .. .. W2",
        ".. .. .. A2 L3 G3 C2 G3 S3",
        ".. .. .. H2 T2 A2 H2 C3 W2",
        "E. =. .. K3 X1 .. T1 G3 S3",
        ".. N2 .. T1 .. R1 K2 C3 W2",
        "H2 T1 A2 H2 .. .. .. G3 S3",
        "A3 .. G3 C2 G3 C3 G3 C3 W2",
        "S3 W1 S2 W1 S3 W2 S3 W2 S3",
    };

    // the temporary Path "snake" built first (frame at 4:50): the outer ring is placed along it
    public static readonly (int x, int y)[] Road =
    {
        (1, 4), (1, 5), (1, 6), (1, 7), (2, 7), (3, 7), (4, 7), (5, 7), (6, 7), (7, 7), (7, 6), (7, 5), (7, 4), (7, 3), (7, 2), (7, 1), (6, 1), (5, 1), (4, 1),
    };
    // extra Path branch that pulls the Architect to the middle (5,5), only needed while it stands somewhere else
    public static readonly (int x, int y)[] ArchitectBranch = { (6, 3), (5, 3), (4, 3) };

    // Bait: a side road on the left of the Entrance, outside both blueprints, with rooms hanging at its ends. Chain ends vanish more often
    // at a close, so these soak up part of the destabilisation. Slots are listed best first (true dead ends before the one touching the snake).
    public static readonly (int x, int y)[] BaitRoad = { (0, 3), (0, 2), (1, 2), (1, 1) };
    public static readonly (int x, int y)[] BaitSlots = { (1, 0), (0, 1), (2, 1), (1, 3) };

    public static (string room, int tier) At(string[] layout, int x, int y)
    {
        var c = layout[y].Substring(x * 3, 2);
        string room = c[0] switch
        {
            'G' => "Garrison", 'L' => "ViperLegionBarracks", 'C' => "Commander", 'A' => "Armoury", 'P' => "ViperSpymaster", 'S' => "Smithy", 'W' => "GolemWorks",
            'N' => "Generator", 'H' => "AlchemyLab", 'T' => "Thaumaturge", 'K' => "Corruption", 'X' => "SacrificialChamber", 'B' => "TranscendentBarracks", 'Y' => "SynthfleshLab", 'F' => "FleshSurgeon", 'R' => "Architect", _ => null
        };
        return (room, room == null ? 0 : c[1] - '0');
    }

    // Legion / Transcendent Barracks are upgraded Garrisons: the card that builds them is the Garrison
    public static string Base(string room) => room is "ViperLegionBarracks" or "TranscendentBarracks" ? "Garrison" : room;

    // Building order: the outer ring first, then the rest from the Entrance side outwards
    public static IEnumerable<(int x, int y, string room, int tier)> Cells(string[] layout)
    {
        var all = new List<(int x, int y, string room, int tier)>();
        for (int x = 0; x < 9; x++)
            for (int y = 0; y < 9; y++)
            {
                var (room, tier) = At(layout, x, y);
                if (room != null && room != "Architect") all.Add((x, y, room, tier));
            }
        all.Sort((a, b) =>
        {
            int ra = a.x == 8 || a.y == 8 ? 0 : 1, rb = b.x == 8 || b.y == 8 ? 0 : 1;
            return ra != rb ? ra - rb : (a.x + System.Math.Abs(a.y - 4)).CompareTo(b.x + System.Math.Abs(b.y - 4));
        });
        return all;
    }
}
