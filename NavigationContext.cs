using Il2CppGame;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    /// <summary>
    /// The state the parts of the field navigation share: the current map, the navigation
    /// list, the current route and the target of a running walk. There is one instance,
    /// created by <see cref="NavigationHandler"/>; everything only one part needs stays in that part.
    /// </summary>
    internal sealed class NavigationContext
    {
        // CURRENT MAP

        /// <summary>
        /// True when the current field is a world map (Expel/Nede overworld).
        /// Set at the start of ScanAndOpenList, persists during auto-walk,
        /// cleared when auto-walk ends or the nav list closes.
        /// </summary>
        public bool IsWorldmap { get; set; }

        /// <summary>The map the player is on; INVALID until the first check. Compared to notice a change of map.</summary>
        public FieldmapID FieldmapID { get; set; } = FieldmapID.INVALID;

        /// <summary>The breadcrumbs of this map: where the player really walked. Routes over them are reliable.</summary>
        public TraversalGraph Traversal { get; set; } = new TraversalGraph();

        /// <summary>Debug-only world map walk record for the F11 wall audit (see <see cref="WorldmapTrail"/>).</summary>
        public WorldmapTrail WorldmapTrail { get; } = new WorldmapTrail();

        // NAVIGATION LIST

        /// <summary>The items of each category, indexed by the CAT_ constants of <see cref="NavCategory"/>.</summary>
        public List<NavItem>[] Categories { get; }

        /// <summary>The selected category.</summary>
        public int CategoryIndex { get; set; }

        /// <summary>The selected item within the selected category.</summary>
        public int ItemIndex { get; set; }

        /// <summary>True while a built list is in use.</summary>
        public bool IsListOpen { get; set; }

        /// <summary>
        /// Set when the list is known to be out of date on the same map (the
        /// player was teleported by a warp panel): the next EnsureListReady
        /// rebuilds at once, fully logged.
        /// </summary>
        public bool ListForceRebuild { get; set; }

        /// <summary>
        /// Numbering group → item identity (see <see cref="NavItem.Identity"/>) → stable
        /// number. Cleared when entering a new map; numbers stay fixed for as long as
        /// that map is loaded, battles included.
        /// </summary>
        public Dictionary<string, Dictionary<string, int>> StableNumbers { get; } = new();

        /// <summary>The map the list was built for.</summary>
        public FieldmapID ListBuiltMapID { get; set; } = FieldmapID.INVALID;

        /// <summary>When the list was built (Time.time); negative infinity = rebuild at the next key.</summary>
        public float ListBuiltTime { get; set; }

        /// <summary>On the world map: the way of travel the list was built for.</summary>
        public WorldmapTravelMode ListBuiltTravelMode { get; set; } = WorldmapTravelMode.Foot;

        /// <summary>Map exits the scene had when the list was built, -1 before the first build.</summary>
        public int ListExitCount { get; set; } = -1;

        // CURRENT ROUTE

        /// <summary>Reusable NavMeshPath object — allocated once, reused for every path calculation.</summary>
        public NavMeshPath NavPath { get; } = new NavMeshPath();

        /// <summary>Waypoint positions from the last NavMesh path calculation.</summary>
        public Vector3[] PathCorners { get; set; }

        /// <summary>Index of the current waypoint being walked toward in PathCorners.</summary>
        public int PathCornerIndex { get; set; }

        /// <summary>Timer for periodic path recalculation when following moving NPCs.</summary>
        public float PathRecalcTimer { get; set; }

        /// <summary>
        /// Where the target stood when the stored path was computed. A moving
        /// target (NPC) is re-routed only when it has moved away from THIS, not
        /// when the path merely ends short of it (partial paths always do).
        /// </summary>
        public Vector3 PathTargetAtCalc { get; set; }

        /// <summary>
        /// True when the stored path is a PARTIAL NavMesh path — it ends where the
        /// mesh runs out, not at the target. Guidance uses this to prefer a
        /// floor-grid route over a route that stops at the foot of a cliff.
        /// </summary>
        public bool LastPathWasPartial { get; set; }

        /// <summary>True when the stored path is a recorded breadcrumb route, not a NavMesh path.</summary>
        public bool LastPathFromTraversal { get; set; }

        /// <summary>The stored path ends with a scanned stretch nobody has walked yet.</summary>
        public bool LastPathUnverified { get; set; }

        /// <summary>The stored path is a recorded route whose last leg drops over a ledge.</summary>
        public bool LastPathEndsOverLedge { get; set; }

        /// <summary>
        /// Set true when the last path was rejected because it would carry the
        /// player through a map exit. Lets callers announce a clear message.
        /// </summary>
        public bool LastPathBlockedByExit { get; set; }

        /// <summary>The last path calculation failed because every route steps on an active warp panel.</summary>
        public bool LastPathBlockedByWarp { get; set; }

        /// <summary>The last path calculation failed because the route runs through a closed barrier.</summary>
        public bool LastPathBlockedByBarrier { get; set; }

        // WALK TARGET

        /// <summary>True while the mod walks the player to a target.</summary>
        public bool IsAutoWalking { get; set; }

        /// <summary>Where the walk goes; follows <see cref="AutoWalkTransform"/> when there is one.</summary>
        public Vector3 AutoWalkTarget { get; set; }

        /// <summary>The spoken name of the walk's target.</summary>
        public string AutoWalkLabel { get; set; }

        /// <summary>
        /// Live transform of the current auto-walk target.
        /// Null for exits and when the target has no live reference.
        /// Updated each frame so the player follows a wandering NPC.
        /// </summary>
        public Transform AutoWalkTransform { get; set; }

        /// <summary>
        /// Category index of the current auto-walk target.
        /// Used to add compass direction hints for exit-type targets on arrival.
        /// </summary>
        public int AutoWalkCategoryIndex { get; set; }

        /// <summary>
        /// True when walking to a counter NPC (shop, inn, guild) via a partial path.
        /// Arrival is detected at the last waypoint rather than proximity to the NPC.
        /// </summary>
        public bool AutoWalkIsCounter { get; set; }

        /// <summary>
        /// True when the walk's target is on a different floor (significant Y difference).
        /// When the partial path ends, the player is told the target is above or below them
        /// instead of falsely announcing arrival.
        /// </summary>
        public bool AutoWalkDifferentFloor { get; set; }

        /// <summary>
        /// Optional position to face on arrival (e.g. water center for fishing spots).
        /// </summary>
        public Vector3? AutoWalkFacePosition { get; set; }

        /// <summary>
        /// True while walking to a fishing spot: arrival is confirmed by the game's
        /// fishing bubble (world map: after creeping onto the baked stand), never
        /// by distance alone.
        /// </summary>
        public bool AutoWalkIsFishing { get; set; }

        /// <summary>True when the walk leads to the parked psynard: it ends at the game's "Get on" prompt.</summary>
        public bool AutoWalkIsPsynard { get; set; }

        /// <summary>How the target of the current auto-walk is used, when it is a crossing.</summary>
        public CrossingKind AutoWalkCrossing { get; set; }

        /// <summary>
        /// True when the current auto-walk target is itself a map exit, so the
        /// hard exit barrier is allowed (the player WANTS to walk through it).
        /// </summary>
        public bool AutoWalkAllowExit { get; set; }

        // THE PARTS. They work together through this object and do not hold each other.

        /// <summary>The class Main talks to; it still holds the field walk and everything not split off.</summary>
        public NavigationHandler Nav { get; }

        /// <summary>The debug audits (F11 on field maps, F7 and F11 on the world map): they compare what the navigation</summary>
        public NavigationAudits Audits { get; set; }

        /// <summary>Questions to the game's NavMesh</summary>
        public NavMeshPaths Paths { get; set; }

        /// <summary>Fills the navigation list</summary>
        public NavigationListBuilder Builder { get; set; }

        /// <summary>Mazes of warp panels (Field of Wisdom)</summary>
        public WarpMaze Warps { get; set; }

        /// <summary>The colour rooms of the Maze of Tribulations</summary>
        public RoomPuzzle Rooms { get; set; }

        /// <summary>The floor map of the Maze of Tribulations B10</summary>
        public PanelPathPuzzle Panels { get; set; }

        /// <summary>The walls a puzzle can open</summary>
        public PuzzleWalls Walls { get; set; }

        /// <summary>Doors that need a colour, a switch or a lever (Phynal, Maze of Tribulations)</summary>
        public DoorNetwork Doors { get; set; }

        /// <summary>The bridges of the Field of Love</summary>
        public FlowerPuzzle Flowers { get; set; }

        /// <summary>Finds the way on field maps</summary>
        public FieldRoutePlanner Planner { get; set; }

        /// <summary>Flying on the Psynard</summary>
        public PsynardFlight Flight { get; set; }

        /// <summary>Turn-by-turn directions</summary>
        public SpokenGuidance Guide { get; set; }

        /// <summary>Auto-walk on the world map</summary>
        public WorldmapWalker Worldmap { get; set; }

        /// <summary>Walks the player along a route on field maps, frame by frame</summary>
        public FieldWalker Walker { get; set; }

        /// <summary>Starts with an empty list and no map.</summary>
        public NavigationContext(NavigationHandler nav)
        {
            Nav = nav;
            Categories = new List<NavItem>[CAT_COUNT];
            for (int i = 0; i < CAT_COUNT; i++) Categories[i] = new List<NavItem>();
        }
    }
}
