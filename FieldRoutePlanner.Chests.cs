using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using Flat = System.Numerics.Vector2;
using Point = System.Numerics.Vector3;

namespace SO2RAccess
{
    // Routes around treasure chests. The game's NavMesh does not know its chests, so a
    // route between closely placed ones ran straight into them (Maze of Tribulations B4,
    // 2026-12-23: 6 of 24 walks). A finished NavMesh route is bent around them here; the
    // geometry is in <see cref="ObstacleDetour"/>. When there is no way around, or the way
    // breaks a rule, the old route stays, so no target becomes unreachable.
    internal sealed partial class FieldRoutePlanner
    {
        /// <summary>How long the measured chests are kept (s). The field is rebuilt after every battle.</summary>
        private const float ChestBoxLifetime = 5f;
        /// <summary>Room wanted between body and chest (m).</summary>
        private const float ChestClearance = 0.10f;
        /// <summary>Room accepted when the comfortable width finds no way (m).</summary>
        private const float ChestTightClearance = 0.02f;
        /// <summary>The player's capsule radius (game-api.md), used when it cannot be read.</summary>
        private const float DefaultBodyRadius = 0.5f;
        /// <summary>A chest this close to the target is the target itself (m).</summary>
        private const float TargetChestRange = 0.3f;
        /// <summary>How far a point of the detour may be moved to reach the NavMesh (m).</summary>
        private const float DetourSnapRange = 0.25f;

        /// <summary>
        /// Distance at which a waypoint of a bent route counts as reached (m). The usual
        /// 0.8 m cuts the corner and scrapes the chest.
        /// </summary>
        internal const float ChestWaypointThreshold = 0.35f;

        /// <summary>True when the current route was bent around chests.</summary>
        internal bool PathBentAroundChests;

        /// <summary>True when the current route was led around floor panels (PanelPathPuzzle.Route.cs).</summary>
        internal bool PathAvoidsPanels;

        private struct ChestBox
        {
            public Vector3     Chest;
            public ObstacleBox Box;
        }

        private readonly List<ChestBox> _chestBoxes = new List<ChestBox>();
        internal float ChestBoxesReadAt = float.MinValue;

        /// <summary>
        /// The route bent around the chests in its way, or the route itself when none is in
        /// the way or no permitted way around exists.
        /// </summary>
        private Vector3[] AroundChests(Vector3[] corners, Vector3 targetPos)
        {
            if (corners == null || corners.Length < 2) return corners;
            try
            {
                var boxes = ChestBoxesExcept(targetPos);
                if (boxes.Count == 0) return corners;

                var route = new List<Point>(corners.Length);
                foreach (Vector3 c in corners) route.Add(ToPoint(c));

                float radius = PlayerBodyRadius();
                if (!ObstacleDetour.Blocked(route, boxes, radius + ChestTightClearance)) return corners;

                var watch = Stopwatch.StartNew();
                foreach (float clearance in new[] { ChestClearance, ChestTightClearance })
                {
                    var way = ObstacleDetour.Find(route, boxes, radius + clearance, DetourFloor, DetourFloorBetween);
                    if (way == null) continue;
                    var bent = new Vector3[way.Count];
                    for (int i = 0; i < bent.Length; i++) bent[i] = ToVector(way[i]);
                    if (BreaksRouteRule(bent, targetPos, out string rule))
                    {
                        DebugLogger.LogState($"NAV:CHESTWAY the way around the chests {rule}.");
                        continue;
                    }
                    DebugLogger.LogState(
                        $"NAV:CHESTWAY bent around chests: {corners.Length} to {bent.Length} waypoints, " +
                        $"{boxes.Count} chest box(es), body {radius:F2} + {clearance:F2} m, {watch.ElapsedMilliseconds} ms.");
                    PathBentAroundChests = true;
                    return bent;
                }
                DebugLogger.LogState(
                    $"NAV:CHESTWAY a chest is in the way and no way around was found; keeping the route ({watch.ElapsedMilliseconds} ms).");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:CHESTWAY error, keeping the route: {ex.Message}");
            }
            return corners;
        }

        /// <summary>The checks every route has to pass, applied to the bent one before it replaces a good route.</summary>
        private bool BreaksRouteRule(Vector3[] corners, Vector3 targetPos, out string rule)
        {
            rule = null;
            if (!_ctx.AutoWalkAllowExit && PathCrossesMapExit(corners)) rule = "would cross a map exit";
            else if (_ctx.Warps.PathCrossesActiveWarp(corners, targetPos, out _)) rule = "would step on an active warp panel";
            else if (_ctx.Walls.PathCrossesClosedBarrier(corners, out string barrier)) rule = $"would run through barrier '{barrier}'";
            else if (NavMeshPaths.NavMeshPathCrossesWall(corners, out string blocker)) rule = $"crosses {blocker}";
            return rule != null;
        }

        /// <summary>The solid boxes of all chests on the map, without the chest the route leads to.</summary>
        private List<ObstacleBox> ChestBoxesExcept(Vector3 targetPos)
        {
            if (Time.unscaledTime - ChestBoxesReadAt > ChestBoxLifetime) ReadChestBoxes();
            var boxes = new List<ObstacleBox>(_chestBoxes.Count);
            foreach (var entry in _chestBoxes)
                if (Vector3.Distance(entry.Chest, targetPos) > TargetChestRange) boxes.Add(entry.Box);
            return boxes;
        }

        private void ReadChestBoxes()
        {
            ChestBoxesReadAt = Time.unscaledTime;
            _chestBoxes.Clear();
            var chests = UnityEngine.Object.FindObjectsOfType<FieldTreasureBox>();
            if (chests == null) return;
            foreach (var chest in chests)
            {
                if (chest == null) continue;
                var colliders = chest.GetComponentsInChildren<Collider>();
                if (colliders == null) continue;
                foreach (var collider in colliders)
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;
                    _chestBoxes.Add(new ChestBox { Chest = chest.transform.position, Box = BoxOf(collider) });
                }
            }
            if (_chestBoxes.Count > 0)
            {
                var half = _chestBoxes[0].Box.Half;
                DebugLogger.LogState(
                    $"NAV:CHESTWAY {_chestBoxes.Count} chest box(es) measured, the first {half.X * 2f:F2} x {half.Y * 2f:F2} m.");
            }
        }

        /// <summary>The upright box around a collider: its own turned box, else its bounds.</summary>
        private static ObstacleBox BoxOf(Collider collider)
        {
            Bounds bounds = collider.bounds;
            var box = collider.TryCast<BoxCollider>();
            if (box != null)
            {
                Transform t = box.transform;
                Vector3 scale = t.lossyScale, size = box.size, right = t.right;
                // Only for a box standing upright; a tipped one is covered by its bounds.
                if (Mathf.Abs(t.up.y) > 0.99f)
                {
                    return new ObstacleBox(
                        new Flat(bounds.center.x, bounds.center.z), new Flat(right.x, right.z),
                        new Flat(Mathf.Abs(size.x * scale.x), Mathf.Abs(size.z * scale.z)) * 0.5f,
                        bounds.min.y, bounds.max.y);
                }
            }
            return new ObstacleBox(new Flat(bounds.center.x, bounds.center.z), Flat.UnitX,
                new Flat(bounds.extents.x, bounds.extents.z), bounds.min.y, bounds.max.y);
        }

        private static float PlayerBodyRadius()
        {
            var capsule = FieldManager.Instance?.GetControlPlayer()?.capsuleCollider;
            if (capsule == null) return DefaultBodyRadius;
            Vector3 scale = capsule.transform.lossyScale;
            float radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            return radius > 0f ? radius : DefaultBodyRadius;
        }

        private static Point? DetourFloor(Point p) =>
            NavMesh.SamplePosition(ToVector(p), out NavMeshHit hit, DetourSnapRange, NavMesh.AllAreas)
                ? ToPoint(hit.position) : (Point?)null;

        private static bool DetourFloorBetween(Point a, Point b) =>
            !NavMesh.Raycast(ToVector(a), ToVector(b), out _, NavMesh.AllAreas);

        private static Point ToPoint(Vector3 v) => new Point(v.x, v.y, v.z);
        private static Vector3 ToVector(Point p) => new Vector3(p.X, p.Y, p.Z);
    }
}
