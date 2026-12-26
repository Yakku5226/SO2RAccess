using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    // Walks on and past the floor map. Every panel touched on the way uses up one of the five, and the
    // walk to the stone tablet beside it used to end on one (B10, log 2026-12-26). A finished route that
    // touches a wrong panel is led around it; when that is not possible the player is told.
    internal sealed partial class PanelPathPuzzle
    {
        /// <summary>How close to a panel's middle a walk to it ends; the panels are 2 m wide (m).</summary>
        internal const float PanelArrivalRadius = 0.45f;

        /// <summary>Distance kept from the edge of other panels (m).</summary>
        private const float PanelMargin = 0.35f;

        /// <summary>A route this close to a panel counts as touching it: a walk is never exact (m).</summary>
        private const float TouchMargin = 0.1f;

        /// <summary>Cell size of the grid laid over the floor map, and how far it reaches past it (m).</summary>
        private const float CellSize = 0.25f;
        private const float GridBorder = 3.5f;

        /// <summary>Cost of a cell on a wrong panel, and of one within the margin of it. Free floor costs 1.</summary>
        private const float OnPanelCost = 200f;
        private const float NearPanelCost = 8f;

        /// <summary>A target this close to the floor map gets a stand off the panels (m).</summary>
        private const float StandNearMap = 2f;

        /// <summary>Distances from the target tried for that stand, all within reach of a tablet (m).</summary>
        private static readonly float[] _standDistances = { 0.9f, 1.05f, 1.2f };

        /// <summary>Which grid cells have floor, kept for the visit; null = not read yet.</summary>
        private bool[,] _walkable;
        private Vector3 _gridOrigin;
        private NavMeshPath _path;

        /// <summary>How many wrong panels the last planned route touches.</summary>
        internal int LastRouteTouches { get; private set; }

        /// <summary>True when a walk's target is one of the panels.</summary>
        internal bool IsPanelTarget(Vector3 target) => HasPuzzle && PanelWithCentre(target) != null;

        private PathPanel PanelWithCentre(Vector3 p) => _panels.Find(x => HorizontalDistance(x.Centre, p) < 0.1f);

        private static bool Contains(PathPanel panel, Vector3 p, float margin)
        {
            Vector3 local = Quaternion.Euler(0f, -panel.Yaw, 0f) * (p - panel.Centre);
            return Mathf.Abs(local.x) <= panel.Size.x * 0.5f + margin && Mathf.Abs(local.z) <= panel.Size.z * 0.5f + margin;
        }

        /// <summary>
        /// Leads a finished route around the panels it should not light. Returns false, and leaves the
        /// route alone, when it touches none or when no better way exists.
        /// </summary>
        internal bool TryRouteAroundPanels(Vector3[] corners, Vector3 playerPos, Vector3 targetPos, bool isCounter,
            out Vector3[] better)
        {
            better = null;
            LastRouteTouches = 0;
            if (!HasPuzzle || corners == null || corners.Length == 0 || UsedCount >= MaxLitPanels) return false;
            var target = PanelWithCentre(targetPos);
            var wrong = _panels.FindAll(p => !p.Lit && p != target);

            var route = WithStart(corners, playerPos);
            bool changed = false;
            if (isCounter && target == null && TryStand(playerPos, targetPos, wrong, out var toStand))
            {
                route = WithStart(toStand, playerPos);
                changed = true;
            }

            int touched = Touches(route, wrong, TouchMargin);
            if (Touches(route, wrong, PanelMargin) > 0)
            {
                var around = Around(route, wrong);
                int left = around == null ? int.MaxValue : Touches(around, wrong, TouchMargin);
                if (around != null && left <= touched)
                {
                    DebugLogger.LogState($"NAV:PANEL route led around the panels: touches {left} instead of {touched}.");
                    route = around;
                    touched = left;
                    changed = true;
                }
            }
            LastRouteTouches = touched;
            if (!changed) return false;
            better = route.ToArray();
            return true;
        }

        private static List<Vector3> WithStart(Vector3[] corners, Vector3 playerPos)
        {
            var route = new List<Vector3>(corners);
            if (HorizontalDistance(route[0], playerPos) > 0.1f) route.Insert(0, playerPos);
            return route;
        }

        private static int Touches(List<Vector3> route, List<PathPanel> panels, float margin)
        {
            var points = Sampled(route);
            return panels.Count(panel => points.Exists(p => Contains(panel, p, margin)));
        }

        /// <summary>The route as points no further apart than half a grid cell.</summary>
        private static List<Vector3> Sampled(List<Vector3> route)
        {
            var points = new List<Vector3> { route[0] };
            for (int i = 1; i < route.Count; i++)
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt(HorizontalDistance(route[i - 1], route[i]) / (CellSize * 0.5f)));
                for (int s = 1; s <= steps; s++) points.Add(Vector3.Lerp(route[i - 1], route[i], (float)s / steps));
            }
            return points;
        }

        /// <summary>A place to use the tablet from that is on no panel, and the way there.</summary>
        private bool TryStand(Vector3 playerPos, Vector3 target, List<PathPanel> wrong, out Vector3[] way)
        {
            way = null;
            if (!_panels.Exists(p => Contains(p, target, StandNearMap))) return false;
            _path ??= new NavMeshPath();
            foreach (float distance in _standDistances)
            {
                float shortest = float.MaxValue;
                for (int turn = 0; turn < 360; turn += 30)
                {
                    Vector3 at = target + Quaternion.Euler(0f, turn, 0f) * Vector3.forward * distance;
                    if (!NavMesh.SamplePosition(at, out NavMeshHit hit, 0.4f, NavMesh.AllAreas)
                        || HorizontalDistance(hit.position, at) > 0.1f
                        || wrong.Exists(p => Contains(p, hit.position, PanelMargin))
                        || !_ctx.Paths.TryFindCompletePath(playerPos, hit.position, _path)) continue;
                    var corners = NavMeshPaths.CopyCorners(_path);
                    float length = HorizontalDistance(playerPos, corners[0]);
                    for (int i = 1; i < corners.Length; i++) length += HorizontalDistance(corners[i - 1], corners[i]);
                    if (length >= shortest) continue;
                    shortest = length;
                    way = corners;
                }
                if (way == null) continue;
                Vector3 stand = way[way.Length - 1];
                DebugLogger.LogState($"NAV:PANEL stand off the panels at ({stand.x:F1},{stand.z:F1}).");
                return true;
            }
            DebugLogger.LogState("NAV:PANEL no stand off the panels found.");
            return false;
        }

        /// <summary>Replaces the part of a route that lies in the grid by the cheapest way through it.</summary>
        private List<Vector3> Around(List<Vector3> route, List<PathPanel> wrong)
        {
            ReadGrid();
            int width = _walkable.GetLength(0), height = _walkable.GetLength(1);
            var points = Sampled(route);
            bool Inside(Vector3 p)
            {
                var (x, y) = CellOf(p);
                return x >= 0 && y >= 0 && x < width && y < height;
            }
            int first = points.FindIndex(Inside), last = points.FindLastIndex(Inside);
            if (first < 0) return null;

            var grid = new CostGrid(width, height);
            for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
            {
                if (!_walkable[x, y]) continue;
                Vector3 p = PointOf(x, y, 0f);
                grid[x, y] = wrong.Exists(w => Contains(w, p, 0f)) ? OnPanelCost
                    : wrong.Exists(w => Contains(w, p, PanelMargin)) ? NearPanelCost : 1f;
            }
            var a = CellOf(points[first]);
            var b = CellOf(points[last]);
            var start = grid.NearestWalkable(a.X, a.Y, 2);
            var goal = grid.NearestWalkable(b.X, b.Y, 2);
            var cells = start == null || goal == null ? null : grid.Find(start.Value, goal.Value);
            if (cells == null)
            {
                DebugLogger.LogState("NAV:PANEL no way through the grid.");
                return null;
            }

            float floor = points[first].y;
            var result = first == 0 ? new List<Vector3>() : CornersUpTo(route, points[first]);
            result.Add(points[first]);
            // The outer cells stand for the exact points added here.
            for (int i = 1; i < cells.Count - 1; i++) result.Add(PointOf(cells[i].X, cells[i].Y, floor));
            result.Add(points[last]);
            if (last < points.Count - 1) result.AddRange(CornersAfter(route, points[last]));
            return result;
        }

        /// <summary>The corners of a route before a point on it.</summary>
        private static List<Vector3> CornersUpTo(List<Vector3> route, Vector3 point) =>
            route.GetRange(0, LegOf(route, point));

        /// <summary>The corners of a route after a point on it.</summary>
        private static List<Vector3> CornersAfter(List<Vector3> route, Vector3 point)
        {
            int leg = LegOf(route, point, fromEnd: true);
            return route.GetRange(leg, route.Count - leg);
        }

        /// <summary>Index of the corner that ends the leg a point lies on.</summary>
        private static int LegOf(List<Vector3> route, Vector3 point, bool fromEnd = false)
        {
            bool On(int i) => HorizontalDistance(route[i - 1], point) + HorizontalDistance(point, route[i])
                - HorizontalDistance(route[i - 1], route[i]) < 0.01f;
            var legs = Enumerable.Range(1, route.Count - 1);
            return (fromEnd ? legs.Reverse() : legs).FirstOrDefault(On, fromEnd ? route.Count - 1 : 1);
        }

        private (int X, int Y) CellOf(Vector3 p) => (Mathf.FloorToInt((p.x - _gridOrigin.x) / CellSize),
                                                     Mathf.FloorToInt((p.z - _gridOrigin.z) / CellSize));

        private Vector3 PointOf(int x, int y, float height) =>
            new Vector3(_gridOrigin.x + (x + 0.5f) * CellSize, height, _gridOrigin.z + (y + 0.5f) * CellSize);

        /// <summary>Looks once per visit which cells around the panels have floor.</summary>
        private void ReadGrid()
        {
            if (_walkable != null) return;
            float minX = _panels.Min(p => p.Centre.x) - GridBorder, maxX = _panels.Max(p => p.Centre.x) + GridBorder;
            float minZ = _panels.Min(p => p.Centre.z) - GridBorder, maxZ = _panels.Max(p => p.Centre.z) + GridBorder;
            float floor = _panels[0].Centre.y;
            _gridOrigin = new Vector3(minX, floor, minZ);
            var cells = new bool[Mathf.CeilToInt((maxX - minX) / CellSize), Mathf.CeilToInt((maxZ - minZ) / CellSize)];
            int free = 0;
            for (int x = 0; x < cells.GetLength(0); x++)
            for (int y = 0; y < cells.GetLength(1); y++)
            {
                Vector3 at = PointOf(x, y, floor);
                cells[x, y] = NavMesh.SamplePosition(at, out NavMeshHit hit, 0.5f, NavMesh.AllAreas)
                    && HorizontalDistance(hit.position, at) < 0.05f;
                if (cells[x, y]) free++;
            }
            _walkable = cells;
            DebugLogger.LogState($"NAV:PANEL grid {cells.GetLength(0)} x {cells.GetLength(1)}, {free} cells with floor.");
        }
    }
}
