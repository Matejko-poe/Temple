using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace Temple;

// Tabs: General (overlay), Planning, Auto-Place, Prices, Runs.  [MenuTab] puts a row on its tab.
public class TempleSettings : ISettings
{
    [Menu("Enable", "Turn the whole plugin on or off")]
    public ToggleNode Enable { get; set; } = new ToggleNode(true);

    // ---- General (overlay) ----
    [Menu("Overlay On", "Master switch for everything drawn over the board (also a checkbox in the movable window)")]
    public ToggleNode ShowGuide { get; set; } = new ToggleNode(true);

    [Menu("Auto Mode", "Shows only the single next action: first the room plan, then the road (Path cards), then medallions. Clicking is done only by the buttons in the window")]
    public ToggleNode AutoMode { get; set; } = new ToggleNode(false);

    [Menu("Text Scale", "Size of the overlay text and badges")]
    public RangeNode<float> TextScale { get; set; } = new RangeNode<float>(1f, 0.5f, 3f);

    [Menu("Coordinate Grid", "x,y label on every empty cell")]
    public ToggleNode ShowGrid { get; set; } = new ToggleNode(true);

    [Menu("Walk Route", "Draws the shortest order to run through every room (numbered, blue to orange) from the Entrance, ending at Atziri when the road is built")]
    public ToggleNode ShowWalkRoute { get; set; } = new ToggleNode(true);

    [Menu("Auto-mark walk stops", "While you run the temple, the room you stand in is marked as visited when the game shows 'Room Completed' (reward and biome rooms: when you reach their centre)")]
    public ToggleNode AutoWalkMark { get; set; } = new ToggleNode(true);

    [Menu("Walk Route on the map", "Inside the temple, draws the route to the remaining rooms on the minimap and the large map. With the Radar plugin enabled the way to the next room follows the real corridors. Open the Temple Console once after a HUD reload so the plugin knows the board")]
    public ToggleNode WalkRouteOnMap { get; set; } = new ToggleNode(true);
    [Menu("Paths to monsters", "In an unfinished temple room, draws a walking path on the map to every living monster in range (red = the nearest one).")]
    public ToggleNode MonsterPaths { get; set; } = new ToggleNode(true);
    [Menu("Skip the next room", "Marks the NEXT room of the walk route as done: use it when the game did not report a finished room.")]
    public HotkeyNode SkipRoomKey { get; set; } = new HotkeyNode(System.Windows.Forms.Keys.F8);

    // ---- Planning ----
    [MenuTab("Planning")]
    [Menu("Farm Goal", "What the room planner optimises. Atziri Rush also draws the road to the Architect / Royal Access Chamber / Atziri; the other goals only plan rooms for farming the temple itself. Upkeep (risk map) switches the planner, auto-place and road off and shows the destabilisation risk instead")]
    public ListNode FarmGoal { get; set; } = new ListNode { Values = ["Atziri Rush (progress)", "Giga Temple (blueprint)", "Smithy farm (Vaal Infusers)", "Limb upgrades (Flesh Surgeon)", "Balanced temple farm", "Currency & rarity", "Monsters & XP", "Lock medallions (Legion)", "Rare monsters (Corruption)", "Profit (live prices)", "Upkeep (risk map)"], Value = "Atziri Rush (progress)" };

    [MenuTab("Planning")]
    [Menu("Atziri Rush Priority", "Road order: Royal Access Chamber, Atziri, then the Architect")]
    public ToggleNode AtziriRush { get; set; } = new ToggleNode(true);

    [MenuTab("Planning")]
    [Menu("Road To Target", "Draws the Path tiles needed to reach the target, with the door shape of each tile (Atziri Rush goal only)")]
    public ToggleNode ShowArchitectRoute { get; set; } = new ToggleNode(true);

    [MenuTab("Planning")]
    [Menu("Room Planner", "Automatic room placement plan for the chosen farm goal")]
    public ToggleNode UsePlanner { get; set; } = new ToggleNode(true);

    [MenuTab("Planning")]
    [Menu("Hug The Road (%)", "Rooms that touch a Path tile (or a planned road tile) count this many percent more in the plan. Rooms far from the road are removed more often when the temple closes, so this keeps rooms next to the road. 0 = off")]
    public RangeNode<int> RoadBonusPct { get; set; } = new RangeNode<int>(0, 0, 100);

    [MenuTab("Planning")]
    [Menu("Max Room Tier", "Highest room tier you can reach: 4 once the atlas node Transcendent Progress is taken. The planner then also boosts and upgrades rooms towards tier 4 (tier 4 values are extrapolated). Switches itself to 4 when a tier 4 room is seen")]
    public RangeNode<int> MaxRoomTier { get; set; } = new RangeNode<int>(3, 3, 4);

    [MenuTab("Planning")]
    [Menu("Medallion Hints", "Marks the lock-medallion target when you own a lock medallion")]
    public ToggleNode ShowMedallionTarget { get; set; } = new ToggleNode(true);

    /// Room weights edited by the user: goal -> room id -> weight. Edited in the Planning tab / the window, not drawn as a settings row.
    [IgnoreMenu]
    public System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, double>> WeightOverrides { get; set; } = new();

    // ---- Auto-Place ----
    [MenuTab("Auto-Place")]
    [Menu("Stop Key", "Hold to abort the run at once. Automated input may break the game's rules - use at your own risk")]
    public HotkeyNode StopKey { get; set; } = new HotkeyNode(System.Windows.Forms.Keys.F9);

    [MenuTab("Auto-Place")]
    [Menu("Click Delay (ms)", "Base pause between mouse moves and clicks (a random 0-90 ms is added)")]
    public RangeNode<int> ClickDelayMs { get; set; } = new RangeNode<int>(250, 100, 1000);

    [MenuTab("Auto-Place")]
    [Menu("Max Steps Per Run", "The run stops after this many placements")]
    public RangeNode<int> MaxAutoSteps { get; set; } = new RangeNode<int>(20, 1, 60);

    // ---- Prices ----
    [MenuTab("Prices")]
    [Menu("Use Live Prices", "Reads prices from the Ninja Price plugin (it must be enabled in the HUD) for the 'Profit (live prices)' goal and the price table")]
    public ToggleNode UsePrices { get; set; } = new ToggleNode(true);

    [MenuTab("Prices")]
    [Menu("Price Refresh (min)", "How often prices are asked from Ninja Price (the data barely changes within an hour: 30-60 minutes is plenty)")]
    public RangeNode<int> PriceRefreshMin { get; set; } = new RangeNode<int>(30, 5, 120);

    [MenuTab("Prices")]
    [Menu("Price Influence (%)", "'Profit (live prices)' goal: how much of a room's weight comes from the price of its linked item (the rest is the Balanced weight)")]
    public RangeNode<int> PriceBlend { get; set; } = new RangeNode<int>(30, 0, 100);

    [MenuTab("Prices")]
    [Menu("Refresh Prices Now", "Asks Ninja Price again right away")]
    public ButtonNode RefreshPrices { get; set; } = new ButtonNode();

    [MenuTab("Planning")]
    [Menu("Weigh rooms by survival chance", "Multiplies every room's value by its predicted chance to survive the next close (by room type and Generator power, fitted on observed closings). Fewer rooms that are likely to vanish")]
    public ToggleNode UseSurvival { get; set; } = new ToggleNode(true);

    [MenuTab("Planning")]
    [Menu("Value of the 4th and further copies (%)", "The first three rooms of one type count in full, every further copy only this part of the one before it. Players measured about 50 since the change of 2026-12-24 (GGG has not confirmed it), 90 before it, 100 = copies never lose value")]
    public RangeNode<int> CopyValuePct { get; set; } = new RangeNode<int>(50, 10, 100);

    [MenuTab("Planning")]
    [Menu("Mixed giga layout", "Giga Temple (blueprint): on = many different rooms, made for the weaker copies. Off = RsFearless's original ring of Smithies and Golem Works")]
    public ToggleNode GigaMixed { get; set; } = new ToggleNode(true);

    [MenuTab("Planning")]
    [Menu("Valuable rooms beside the main road", "Low-value rooms (below 45% of the best weight) are never placed beside the main road to Atziri: those cells are kept for valuable rooms, the road protects them from destabilisation. Fillers go far away.")]
    public ToggleNode KeepRoadForValuable { get; set; } = new ToggleNode(false);

    [MenuTab("Planning")]
    [Menu("Mark rooms at risk (!)", "Prediction, not a guarantee: small yellow ! on rooms that are likely to be destabilised when the temple closes (not powered by a Generator) and on Path tiles that end a dead-end road. Based on observed temple closings.")]
    public ToggleNode ShowRoomRisk { get; set; } = new ToggleNode(true);

    [MenuTab("Planning")]
    [Menu("Road first: no rooms until the road is done", "Atziri goal: while the Path road to the Royal Access Chamber / Atziri is unfinished, plan and place NO rooms. Only the straightest, shortest road is built; rooms come afterwards around it.")]
    public ToggleNode RoadFirstOnly { get; set; } = new ToggleNode(true);

    // ---- Logs ----
    [MenuTab("Logs")]
    [Menu("Automatic session log", "Writes everything that happens on the temple board (board, hand, what the game and the plugin suggest, your placements, closings, your settings) to one file. Use the buttons below to export it as a zip you can send.")]
    public ToggleNode SessionLog { get; set; } = new ToggleNode(true);

    // ---- Runs ----
    [MenuTab("Runs")]
    [Menu("Auto run log", "Starts a run when you enter Atziri's Temple and saves it when you leave (portal/death), while the loot is still in the backpack")]
    public ToggleNode AutoRun { get; set; } = new ToggleNode(true);

    [MenuTab("Runs")]
    [Menu("Start Run", "Stores the temple layout, the farm goal and the backpack value (Ninja Price). Press before RUN TEMPLE")]
    public ButtonNode StartRun { get; set; } = new ButtonNode();

    [MenuTab("Runs")]
    [Menu("End Run", "Stores the backpack value again: the difference is the loot of the run. Press before stashing or selling")]
    public ButtonNode EndRun { get; set; } = new ButtonNode();
}
