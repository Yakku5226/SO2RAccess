using Il2CppGame;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    /// <summary>
    /// The walls a puzzle can open: flower barriers and colour or shortcut doors. Closed ones are cut out
    /// of the NavMesh, and every route is tested against them. The flower puzzle and the doors say which there are.
    /// </summary>
    internal sealed class PuzzleWalls
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public PuzzleWalls(NavigationContext ctx) => _ctx = ctx;

        /// <summary>One barrier or door as read this poll.</summary>
        internal sealed class PuzzleWall
        {
            public string     Name;
            public Vector3    Centre;
            public Quaternion Rotation;
            public Vector3    Size;
            public bool       HasBox;
            public bool       Closed;
            public bool       GameCleared;
        }

        /// <summary>Thinnest box carved for a barrier (its collider can be a few centimetres thick).</summary>
        internal const float BarrierMinCarveThickness = 0.6f;

        /// <summary>Wall layer of the barrier's MapCollision box (GameRenderManager Obstacle).</summary>
        internal const int BarrierWallLayer = 22;

        /// <summary>Slack around a closed barrier's box when testing a route against it.</summary>
        private const float BarrierCrossMargin = 0.3f;

        /// <summary>How far past a barrier's face its approach point lies.</summary>
        private const float BarrierApproachMargin = 1.2f;

        /// <summary>Carvers for 5 barriers + 20 bridges, with room to spare.</summary>
        private const int PuzzleCarverCap = 32;

        /// <summary>Carving takes effect a frame or more after the carvers move; islands read sooner are provisional.</summary>
        internal const float CarveSettleTime = 0.5f;

        private NavMeshCarverPool _barrierCarvers;

        internal string _carvedBarrierKey = "";

        internal float _puzzleCarveChangedAt;

        /// <summary>Every barrier of this map: the flower barriers and the colour-locked doors.</summary>
        private IEnumerable<PuzzleWall> PuzzleBarriers()
        {
            foreach (var barrier in _ctx.Nav._flowerBarriers) yield return barrier;
            foreach (var door in _ctx.Doors._colourDoors) yield return door.Wall;
        }

        /// <summary>
        /// Carves the closed barriers and every bridge span (FlowerRouting.cs
        /// routes over bridges on purpose, never by accident); only touches the
        /// carvers when the carved set changed, and then marks the island map
        /// stale.
        /// </summary>
        internal void UpdatePuzzleCarvers(FieldmapID map)
        {
            var boxes = new List<CarveBox>();
            var names = new List<string>();
            foreach (var barrier in PuzzleBarriers())
            {
                if (!barrier.Closed || !barrier.HasBox) continue;
                Vector3 size = barrier.Size;
                size.x = Mathf.Max(size.x, BarrierMinCarveThickness);
                size.z = Mathf.Max(size.z, BarrierMinCarveThickness);
                boxes.Add(new CarveBox { Centre = barrier.Centre, Rotation = barrier.Rotation, Size = size });
                names.Add(barrier.Name);
            }
            foreach (var bridge in _ctx.Nav._flowerBridges)
            {
                if (!NavigationHandler.TryBridgeCarveBox(bridge, out var box)) continue;
                boxes.Add(box);
                names.Add("bridge " + bridge.Road);
            }

            string key = map + ":" + string.Join(",", names);
            if (key == _carvedBarrierKey) return;
            _carvedBarrierKey = key;
            _puzzleCarveChangedAt = Time.unscaledTime;
            _ctx.Doors._colourCarveRebuildPending = _ctx.Doors.HasColourDoors;

            if (boxes.Count > 0 && _barrierCarvers == null)
                _barrierCarvers = new NavMeshCarverPool(PuzzleCarverCap) { CarveOnlyStationary = false };
            _barrierCarvers?.SetBoxes(boxes);
            DebugLogger.LogState($"NAV:FLOWER carving {boxes.Count} box(es) on {map}: [{string.Join(", ", names)}].");
        }

        /// <summary>True when <paramref name="p"/> is inside the closed barrier's box (plus slack).</summary>
        private static bool InsideBarrier(PuzzleWall barrier, Vector3 p)
        {
            Vector3 local = Quaternion.Inverse(barrier.Rotation) * (p - barrier.Centre);
            return Mathf.Abs(local.x) <= barrier.Size.x * 0.5f + BarrierCrossMargin
                && Mathf.Abs(local.z) <= barrier.Size.z * 0.5f + BarrierCrossMargin
                && Mathf.Abs(local.y) <= barrier.Size.y * 0.5f + NavMeshPaths.FloorChangeThreshold;
        }

        /// <summary>True when the route passes through a closed barrier or locked door; names it.</summary>
        internal bool PathCrossesClosedBarrier(Vector3[] corners, out string barrierName)
        {
            barrierName = null;
            if (corners == null) return false;
            foreach (var barrier in PuzzleBarriers())
            {
                if (!barrier.Closed || !barrier.HasBox) continue;
                if (!NavigationHandler.RouteTouches(corners, p => InsideBarrier(barrier, p))) continue;
                barrierName = barrier.Name;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Where walking to a barrier ends. Closed: the reachable side just in
        /// front of its face (nearest side first; the nearest when neither is
        /// reachable, so the row honestly says the way is blocked). Open: its middle.
        /// </summary>
        internal Vector3 BarrierTarget(PuzzleWall barrier, Vector3 playerPos)
        {
            if (!barrier.Closed || !barrier.HasBox) return NavigationHandler.SnapFlowerPoint(barrier.Centre);

            bool thinX = barrier.Size.x <= barrier.Size.z;
            Vector3 axis = barrier.Rotation * (thinX ? Vector3.right : Vector3.forward);
            axis.y = 0f;
            if (axis.sqrMagnitude < 0.0001f) axis = Vector3.right;
            axis.Normalize();
            float off = (thinX ? barrier.Size.x : barrier.Size.z) * 0.5f + BarrierApproachMargin;

            var sides = new List<Vector3>
            {
                NavigationHandler.SnapFlowerPoint(barrier.Centre + axis * off),
                NavigationHandler.SnapFlowerPoint(barrier.Centre - axis * off),
            };
            sides.Sort((a, b) => HorizontalDistance(a, playerPos).CompareTo(HorizontalDistance(b, playerPos)));
            foreach (var side in sides)
                if (_ctx.Nav.IsReachable(playerPos, side)) return side;

            // Behind other locked doors: the side with fewer of them before it,
            // so the row never names this door as an obstacle to itself.
            int first  = _ctx.Doors.LockedDoorsTo(playerPos, sides[0])?.Count ?? int.MaxValue;
            int second = _ctx.Doors.LockedDoorsTo(playerPos, sides[1])?.Count ?? int.MaxValue;
            return second < first ? sides[1] : sides[0];
        }
    }
}
