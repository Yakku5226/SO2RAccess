using System;
using System.Collections.Generic;
using System.Numerics;

namespace SO2RAccess
{
    /// <summary>A solid upright box standing on the floor, turned about the vertical axis only.</summary>
    public readonly struct ObstacleBox
    {
        /// <summary>Centre on the floor plan (x, z).</summary>
        public readonly Vector2 Centre;
        /// <summary>Unit direction of the box's own first axis on the floor plan.</summary>
        public readonly Vector2 Axis;
        /// <summary>Half the size along the first axis and along the one square to it (m).</summary>
        public readonly Vector2 Half;
        /// <summary>Lowest height of the box.</summary>
        public readonly float Bottom;
        /// <summary>Highest height of the box.</summary>
        public readonly float Top;

        /// <summary>Creates a box; <paramref name="axis"/> needs no particular length.</summary>
        public ObstacleBox(Vector2 centre, Vector2 axis, Vector2 half, float bottom, float top)
        {
            Centre = centre;
            Axis   = axis.LengthSquared() > 1e-6f ? Vector2.Normalize(axis) : Vector2.UnitX;
            Half   = half;
            Bottom = bottom;
            Top    = top;
        }

        /// <summary>
        /// How deep a floor position lies inside the box grown by <paramref name="grow"/> on
        /// every side (m). Zero or less: outside.
        /// </summary>
        public float Depth(Vector2 p, float grow)
        {
            Vector2 d = p - Centre;
            float along  = Math.Abs(Vector2.Dot(d, Axis));
            float across = Math.Abs(d.X * -Axis.Y + d.Y * Axis.X);
            return Math.Min(Half.X + grow - along, Half.Y + grow - across);
        }

        /// <summary>The corners of the box grown by <paramref name="grow"/>, at the given height.</summary>
        public IEnumerable<Vector3> Corners(float grow, float height)
        {
            Vector2 a = Axis * (Half.X + grow);
            Vector2 b = new Vector2(-Axis.Y, Axis.X) * (Half.Y + grow);
            foreach (Vector2 c in new[] { Centre + a + b, Centre + a - b, Centre - a + b, Centre - a - b })
                yield return new Vector3(c.X, height, c.Y);
        }
    }

    /// <summary>
    /// Bends a finished route around solid boxes the route planner does not know, such as
    /// treasure chests. Only the stretch near a box is replaced: the shortest way over the box
    /// corners and points of the old route. Knows nothing of the game; the caller says where
    /// there is floor. Vectors are world positions with Y up.
    /// </summary>
    public static class ObstacleDetour
    {
        /// <summary>Route kept free for leaving and rejoining before and after a box (m).</summary>
        private const float WindowMargin = 6f;
        /// <summary>Distance between the points of the old route the detour may use (m).</summary>
        private const float SampleSpacing = 1.5f;
        /// <summary>Boxes within this distance of the replaced stretch are walked around too (m).</summary>
        private const float BoxRange = 12f;
        /// <summary>Extra room at a corner, so walking past it does not scrape the box (m).</summary>
        private const float CornerSlack = 0.05f;
        /// <summary>Step of the collision test along a line (m).</summary>
        private const float TestStep = 0.1f;
        /// <summary>A box counts for floors from this far below its bottom (m).</summary>
        private const float BodyHeight = 1.5f;
        /// <summary>Upper limit of the points considered, a guard against runaway work.</summary>
        private const int MaxNodes = 220;

        /// <summary>
        /// True when the straight line runs through a box grown by <paramref name="grow"/>.
        /// Only the two ends of the whole route may stand inside a grown box: a walk can
        /// begin or end right beside one. From there the line may lead along or away from
        /// the box, just not deeper into it.
        /// </summary>
        private static bool Blocked(Vector3 from, Vector3 to, IReadOnlyList<ObstacleBox> boxes, float grow,
            Vector3 routeStart, Vector3 routeEnd)
        {
            Vector2 a = Flat(from), b = Flat(to);
            float length = Vector2.Distance(a, b);
            int steps = Math.Max(1, (int)Math.Ceiling(length / TestStep));
            foreach (var box in boxes)
            {
                if (Math.Max(from.Y, to.Y) < box.Bottom - BodyHeight || Math.Min(from.Y, to.Y) > box.Top) continue;
                float reach = box.Half.Length() + grow;
                if (DistanceToSegment(box.Centre, a, b) > reach) continue;

                float allowed = 0f;
                if (from == routeStart || to == routeStart) allowed = Math.Max(allowed, box.Depth(Flat(routeStart), grow));
                if (from == routeEnd || to == routeEnd) allowed = Math.Max(allowed, box.Depth(Flat(routeEnd), grow));
                allowed += 0.01f;
                for (int i = 0; i <= steps; i++)
                    if (box.Depth(Vector2.Lerp(a, b, (float)i / steps), grow) > allowed) return true;
            }
            return false;
        }

        /// <summary>True when any part of the route runs through a box.</summary>
        public static bool Blocked(IReadOnlyList<Vector3> route, IReadOnlyList<ObstacleBox> boxes, float grow)
        {
            for (int i = 0; i + 1 < route.Count; i++)
                if (Blocked(route[i], route[i + 1], boxes, grow, route[0], route[route.Count - 1])) return true;
            return false;
        }

        /// <summary>
        /// Returns the route bent around the boxes, or null when no box is in the way or
        /// there is no way around.
        /// </summary>
        /// <param name="route">The planned route, first point = where the walk starts.</param>
        /// <param name="boxes">Solid boxes; leave out the one the route leads to.</param>
        /// <param name="grow">Room the body needs beside a box (m).</param>
        /// <param name="toFloor">Moves a point onto walkable floor, null when there is none.</param>
        /// <param name="floorBetween">True when two points are joined by unbroken floor.</param>
        public static List<Vector3> Find(IReadOnlyList<Vector3> route, IReadOnlyList<ObstacleBox> boxes, float grow,
            Func<Vector3, Vector3?> toFloor, Func<Vector3, Vector3, bool> floorBetween)
        {
            if (route == null || route.Count < 2 || boxes.Count == 0 || !Blocked(route, boxes, grow)) return null;

            // The old route as closely spaced points, and the stretch that has to go.
            var points = Resample(route);
            Vector3 start = route[0], end = route[route.Count - 1];
            int first = -1, last = -1;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                if (!Blocked(points[i], points[i + 1], boxes, grow, start, end)) continue;
                if (first < 0) first = i;
                last = i + 1;
            }
            // Short pieces can hide a graze the long line shows: then all of it is open to change.
            if (first < 0) { first = 0; last = points.Count - 1; }
            first = Walk(points, first, -1);
            last  = Walk(points, last, +1);

            var nodes = new List<Vector3> { points[first] };
            for (int i = first + 1; i < last; i++)
                if (Outside(points[i], boxes, grow)) nodes.Add(points[i]);
            nodes.Add(points[last]);
            int goal = nodes.Count - 1;

            foreach (var box in boxes)
            {
                float range = BoxRange + box.Half.Length();
                Vector3 near = Nearest(points, first, last, box.Centre);
                if (Vector2.Distance(Flat(near), box.Centre) > range) continue;
                if (near.Y < box.Bottom - BodyHeight || near.Y > box.Top) continue;
                foreach (Vector3 corner in box.Corners(grow + CornerSlack, near.Y))
                {
                    if (nodes.Count >= MaxNodes) break;
                    Vector3? floor = toFloor(corner);
                    if (floor.HasValue && Outside(floor.Value, boxes, grow)) nodes.Add(floor.Value);
                }
            }

            var way = ShortestWay(nodes, goal, (a, b) => !Blocked(a, b, boxes, grow, start, end) && floorBetween(a, b));
            if (way == null) return null;

            var result = new List<Vector3>();
            for (int i = 0; i < first; i++) result.Add(points[i]);
            result.AddRange(way);
            for (int i = last + 1; i < points.Count; i++) result.Add(points[i]);
            return DropStraightPoints(result);
        }

        /// <summary>A* over the nodes from the first one to <paramref name="goal"/>; lines are tested only when useful.</summary>
        private static List<Vector3> ShortestWay(List<Vector3> nodes, int goal, Func<Vector3, Vector3, bool> open)
        {
            int n = nodes.Count;
            var cost = new float[n];
            var from = new int[n];
            var done = new bool[n];
            for (int i = 0; i < n; i++) { cost[i] = float.MaxValue; from[i] = -1; }
            cost[0] = 0f;

            while (true)
            {
                int best = -1;
                float bestTotal = float.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    if (done[i] || cost[i] == float.MaxValue) continue;
                    float total = cost[i] + Vector3.Distance(nodes[i], nodes[goal]);
                    if (total < bestTotal) { bestTotal = total; best = i; }
                }
                if (best < 0) return null;
                if (best == goal) break;
                done[best] = true;
                for (int i = 0; i < n; i++)
                {
                    if (done[i]) continue;
                    float c = cost[best] + Vector3.Distance(nodes[best], nodes[i]);
                    if (c >= cost[i] || !open(nodes[best], nodes[i])) continue;
                    cost[i] = c;
                    from[i] = best;
                }
            }

            var way = new List<Vector3>();
            for (int i = goal; i >= 0; i = from[i]) way.Add(nodes[i]);
            way.Reverse();
            return way;
        }

        /// <summary>The index about <see cref="WindowMargin"/> further along the points.</summary>
        private static int Walk(List<Vector3> points, int index, int step)
        {
            float walked = 0f;
            while (index + step >= 0 && index + step < points.Count && walked < WindowMargin)
            {
                walked += Vector3.Distance(points[index], points[index + step]);
                index += step;
            }
            return index;
        }

        private static List<Vector3> Resample(IReadOnlyList<Vector3> route)
        {
            var points = new List<Vector3> { route[0] };
            for (int i = 0; i + 1 < route.Count; i++)
            {
                int pieces = Math.Max(1, (int)Math.Ceiling(Vector3.Distance(route[i], route[i + 1]) / SampleSpacing));
                for (int p = 1; p <= pieces; p++)
                    points.Add(p == pieces ? route[i + 1] : Vector3.Lerp(route[i], route[i + 1], (float)p / pieces));
            }
            return points;
        }

        /// <summary>Removes the points that lie on the straight line between their neighbours.</summary>
        private static List<Vector3> DropStraightPoints(List<Vector3> points)
        {
            var kept = new List<Vector3> { points[0] };
            for (int i = 1; i + 1 < points.Count; i++)
            {
                Vector3 before = Vector3.Normalize(points[i] - kept[kept.Count - 1]);
                Vector3 after  = Vector3.Normalize(points[i + 1] - points[i]);
                if (!(Vector3.Distance(before, after) < 0.001f)) kept.Add(points[i]);
            }
            kept.Add(points[points.Count - 1]);
            return kept;
        }

        private static bool Outside(Vector3 p, IReadOnlyList<ObstacleBox> boxes, float grow)
        {
            foreach (var box in boxes)
                if (p.Y >= box.Bottom - BodyHeight && p.Y <= box.Top && box.Depth(Flat(p), grow) > 0f) return false;
            return true;
        }

        private static Vector3 Nearest(List<Vector3> points, int first, int last, Vector2 to)
        {
            Vector3 best = points[first];
            for (int i = first + 1; i <= last; i++)
                if (Vector2.DistanceSquared(Flat(points[i]), to) < Vector2.DistanceSquared(Flat(best), to)) best = points[i];
            return best;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float len2 = ab.LengthSquared();
            float t = len2 < 1e-8f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f);
            return Vector2.Distance(p, a + ab * t);
        }

        private static Vector2 Flat(Vector3 v) => new Vector2(v.X, v.Z);
    }
}
