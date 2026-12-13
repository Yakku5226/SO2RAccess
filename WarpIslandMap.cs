using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace SO2RAccess
{
    /// <summary>
    /// The walkable islands of a warp-panel maze (Field of Wisdom) and their
    /// spoken letters. An island is all floor the player can walk between
    /// without warping, whatever the panels' current colour.
    ///
    /// Built once per map from a 1 m grid of NavMesh samples, while no active
    /// panel is carved out of the NavMesh yet. Afterwards every lookup reads the
    /// stored grid, so the panel carving can never change an island or a letter.
    /// Letters run outwards from a fixed entrance point (A = the island there)
    /// and are therefore the same on every visit.
    /// </summary>
    public sealed class WarpIslandMap
    {
        /// <summary>Returned by <see cref="IslandAt"/> when the island is unknown.</summary>
        public const int Unknown = -1;

        /// <summary>Grid spacing (m). Corridors are 4 m wide, the gaps between islands 4 m.</summary>
        private const float CellSize = 1f;

        /// <summary>The grid reaches this far beyond the outermost panel (m).</summary>
        private const float BoundsMargin = 14f;

        /// <summary>A sample counts when the NavMesh is at most this far from the cell centre (m, horizontal).</summary>
        private const float SampleReach = 0.5f;

        /// <summary>NavMesh samples further than this above or below the panels are another level (m).</summary>
        private const float LevelTolerance = 1.5f;

        /// <summary>An object belongs to floor at most this far from it (m); switches stand beside the floor.</summary>
        private const float LookupRadius = 5f;

        /// <summary>A position this close to a cell is standing on that island's floor (m).</summary>
        private const float OnFloorDistance = 1f;

        /// <summary>
        /// An object beside the floor is only assigned when the next island is at
        /// least this much further away (m); otherwise the island is unknown
        /// rather than guessed.
        /// </summary>
        private const float AmbiguityMargin = 1f;

        private struct Cell
        {
            public Vector3 Point;
            public int     Island;
        }

        private readonly Dictionary<(int, int), Cell> _cells = new Dictionary<(int, int), Cell>();

        /// <summary>How many islands carry a letter.</summary>
        public int Count { get; private set; }

        private WarpIslandMap() { }

        /// <summary>
        /// Samples the floor around the panels and letters the islands that hold
        /// at least one panel. Must run while no panel is carved. Returns null,
        /// with the reason logged, when the result cannot be trusted.
        /// </summary>
        /// <param name="panels">Centres of all warp panels of the map, both colours.</param>
        /// <param name="entrance">The point the letters start from.</param>
        public static WarpIslandMap Build(IReadOnlyList<Vector3> panels, Vector3 entrance)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var map = new WarpIslandMap();
            var points = SampleFloor(panels);
            if (points.Count == 0)
            {
                DebugLogger.LogState("NAV:ISLAND no NavMesh floor found around the panels — no island labels.");
                return null;
            }

            var areas = JoinConnectedAreas(FloodAreas(points), points);
            map.AssignLetters(areas, points, panels, entrance);

            var homeless = panels.Where(p => map.IslandAt(p) == Unknown).ToList();
            if (map.Count < 2 || homeless.Count > 0)
            {
                DebugLogger.LogState(
                    $"NAV:ISLAND rejected: {map.Count} island(s), {homeless.Count} of {panels.Count} panels on no island " +
                    $"[{string.Join(" ", homeless.Select(p => $"({p.x:F0},{p.z:F0})"))}] — no island labels.");
                return null;
            }

            DebugLogger.LogState(
                $"NAV:ISLAND map built: {map.Count} islands from {points.Count} floor cells in {timer.ElapsedMilliseconds} ms.");
            return map;
        }

        /// <summary>Letters for speech: A to Z, then AA, AB and so on.</summary>
        public static string Letter(int island)
        {
            string letters = "";
            for (int n = island; n >= 0; n = n / 26 - 1)
                letters = (char)('A' + n % 26) + letters;
            return letters;
        }

        /// <summary>
        /// The island at or right beside a position, <see cref="Unknown"/> when
        /// there is no floor nearby or two islands are about equally close.
        /// </summary>
        public int IslandAt(Vector3 position)
        {
            int cx = Mathf.RoundToInt(position.x / CellSize);
            int cz = Mathf.RoundToInt(position.z / CellSize);
            int reach = Mathf.CeilToInt(LookupRadius / CellSize);

            var nearest = new Dictionary<int, float>();
            for (int x = cx - reach; x <= cx + reach; x++)
                for (int z = cz - reach; z <= cz + reach; z++)
                {
                    if (!_cells.TryGetValue((x, z), out var cell)) continue;
                    float d = FlatDistance(cell.Point, position);
                    if (d > LookupRadius) continue;
                    if (!nearest.TryGetValue(cell.Island, out float known) || d < known)
                        nearest[cell.Island] = d;
                }
            if (nearest.Count == 0) return Unknown;

            var order = nearest.OrderBy(pair => pair.Value).ToList();
            bool clear = order.Count == 1
                || order[0].Value <= OnFloorDistance
                || order[1].Value - order[0].Value >= AmbiguityMargin;
            if (clear) return order[0].Key;

            DebugLogger.LogState(
                $"NAV:ISLAND ({position.x:F1},{position.z:F1}) is ambiguous: " +
                $"{LetterOrNone(order[0].Key)} at {order[0].Value:F1} m, {LetterOrNone(order[1].Key)} at {order[1].Value:F1} m.");
            return Unknown;
        }

        private static string LetterOrNone(int island) => island < 0 ? "unlettered floor" : Letter(island);

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>One NavMesh point per 1 m cell that has floor on the panels' level.</summary>
        private static Dictionary<(int, int), Vector3> SampleFloor(IReadOnlyList<Vector3> panels)
        {
            var points = new Dictionary<(int, int), Vector3>();
            if (panels.Count == 0) return points;

            float level = panels[0].y;
            int minX = Mathf.FloorToInt((panels.Min(p => p.x) - BoundsMargin) / CellSize);
            int maxX = Mathf.CeilToInt((panels.Max(p => p.x) + BoundsMargin) / CellSize);
            int minZ = Mathf.FloorToInt((panels.Min(p => p.z) - BoundsMargin) / CellSize);
            int maxZ = Mathf.CeilToInt((panels.Max(p => p.z) + BoundsMargin) / CellSize);

            for (int x = minX; x <= maxX; x++)
                for (int z = minZ; z <= maxZ; z++)
                {
                    var centre = new Vector3(x * CellSize, level, z * CellSize);
                    if (NavMesh.SamplePosition(centre, out NavMeshHit hit, LevelTolerance, NavMesh.AllAreas)
                        && FlatDistance(hit.position, centre) <= SampleReach)
                        points[(x, z)] = hit.position;
                }
            return points;
        }

        /// <summary>
        /// Groups neighbouring cells with a free straight line on the NavMesh
        /// between them.
        /// </summary>
        private static List<List<(int, int)>> FloodAreas(Dictionary<(int, int), Vector3> points)
        {
            var areas = new List<List<(int, int)>>();
            var seen = new HashSet<(int, int)>();
            foreach (var start in points.Keys)
            {
                if (!seen.Add(start)) continue;
                var area = new List<(int, int)>();
                var queue = new Queue<(int, int)>();
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var (x, z) = queue.Dequeue();
                    area.Add((x, z));
                    foreach (var next in new[] { (x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1) })
                    {
                        if (seen.Contains(next) || !points.TryGetValue(next, out Vector3 to)) continue;
                        if (NavMesh.Raycast(points[(x, z)], to, out _, NavMesh.AllAreas)) continue;
                        seen.Add(next);
                        queue.Enqueue(next);
                    }
                }
                areas.Add(area);
            }
            return areas;
        }

        /// <summary>
        /// Merges areas the grid split (a passage narrower than a cell) but a
        /// complete NavMesh path connects.
        /// </summary>
        private static List<List<(int, int)>> JoinConnectedAreas(
            List<List<(int, int)>> areas, Dictionary<(int, int), Vector3> points)
        {
            var joined = new List<List<(int, int)>>();
            var path = new NavMeshPath();
            foreach (var area in areas.OrderByDescending(a => a.Count))
            {
                var home = joined.Find(other =>
                {
                    NavMesh.CalculatePath(points[other[0]], points[area[0]], NavMesh.AllAreas, path);
                    return path.status == NavMeshPathStatus.PathComplete;
                });
                if (home != null) home.AddRange(area);
                else joined.Add(area);
            }
            return joined;
        }

        /// <summary>
        /// Letters the areas holding a panel, nearest to the entrance first. The
        /// rest keeps <see cref="Unknown"/>: floor no panel leads to.
        /// </summary>
        private void AssignLetters(List<List<(int, int)>> areas, Dictionary<(int, int), Vector3> points,
            IReadOnlyList<Vector3> panels, Vector3 entrance)
        {
            var panelCells = new HashSet<(int, int)>(panels.Select(p =>
                (Mathf.RoundToInt(p.x / CellSize), Mathf.RoundToInt(p.z / CellSize))));

            // Corner cell as the tie-break, so equal distances cannot swap letters.
            var lettered = areas.Where(area => area.Any(panelCells.Contains))
                .OrderBy(area => Mathf.RoundToInt(10f * area.Min(c => FlatDistance(points[c], entrance))))
                .ThenBy(area => area.Min())
                .ToList();
            Count = lettered.Count;

            foreach (var area in areas)
            {
                int island = lettered.IndexOf(area);
                foreach (var key in area)
                    _cells[key] = new Cell { Point = points[key], Island = island };

                string extent = $"{area.Count} cells, x {area.Min(c => c.Item1)}..{area.Max(c => c.Item1)}, " +
                                $"z {area.Min(c => c.Item2)}..{area.Max(c => c.Item2)}";
                int panelCount = area.Count(panelCells.Contains);
                DebugLogger.LogState($"NAV:ISLAND {LetterOrNone(island)}: {extent}, {panelCount} panel(s).");
            }
        }
    }
}
