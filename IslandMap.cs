using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// The walkable islands of a warp maze (Field of Wisdom labyrinth: floor
    /// tiles with gaps, joined only by warp panels). A blind player cannot see
    /// that a switch or panel stands on another island, so every listed thing
    /// says which island it is on (user request 2026-12-01).
    ///
    /// Islands are found from the map's points of interest: two points share
    /// an island when the caller's <c>connected</c> test says so (a complete
    /// NavMesh path that does not pass a map exit). The game's NavMesh
    /// triangulation API is stripped from this build, so connectivity between
    /// points is the only way to read the islands. Numbers are stable for the
    /// map: islands are ordered in rows of <see cref="RowHeight"/> m from +z to
    /// −z, west (−x) to east within a row — independent of where the player
    /// stands, so "island 7" is the same island on every visit.
    /// </summary>
    internal sealed class IslandMap
    {
        /// <summary>Height of one numbering row (m): the maze's panel grid is 8 m.</summary>
        private const float RowHeight = 8f;

        /// <summary>How close (m, horizontal) a position must be to a computed point to share its island.</summary>
        private const float MatchRadius = 1.5f;

        /// <summary>Representative NavMesh point of each island; index = island number − 1.</summary>
        private readonly List<Vector3> _reps = new List<Vector3>();

        /// <summary>Every computed point and its island number.</summary>
        private readonly List<(Vector3 Pos, int Island)> _points = new List<(Vector3, int)>();

        /// <summary>Number of islands found.</summary>
        public int Count => _reps.Count;

        /// <summary>Points left out because no NavMesh was near them (they get no island, so no label).</summary>
        public int Skipped { get; private set; }

        /// <summary>
        /// Groups <paramref name="points"/> into islands. Each point has the
        /// position it is looked up by (<c>Lookup</c>, where the list row
        /// stands) and the position its island is judged at (<c>Place</c>; the
        /// same for most things, but an exit is judged at the spot in front of
        /// it, because its trigger sits in the doorway between two islands).
        /// <paramref name="snap"/> puts a place on the NavMesh (null = no NavMesh
        /// near it, point left out); <paramref name="connected"/> tells whether
        /// two snapped places share an island. Each point is tested against the
        /// island of the previous point first (neighbours are usually on the
        /// same island), then against every island found so far.
        /// Exits (<c>IsExit</c>) get an island but do not count towards its
        /// number (unless the island has nothing else): the game spawns exit
        /// triggers a moment after the map loads, so the islands may be computed
        /// first without them and again with them, and "island 8" must stay
        /// island 8.
        /// </summary>
        public static IslandMap Compute(List<(Vector3 Lookup, Vector3 Place, bool IsExit)> points,
            Func<Vector3, Vector3?> snap, Func<Vector3, Vector3, bool> connected)
        {
            var reps = new List<Vector3>();
            var members = new List<List<Vector3>>();
            var exitMembers = new List<List<Vector3>>();
            var assigned = new List<(Vector3 Pos, int Index)>();
            int last = -1, skipped = 0;

            foreach (var point in points.OrderBy(p => p.Place.x).ThenBy(p => p.Place.z))
            {
                Vector3 p = point.Lookup;
                Vector3? s = snap(point.Place);
                if (s == null)
                {
                    skipped++;
                    continue;
                }

                int found = -1;
                if (last >= 0 && connected(reps[last], s.Value)) found = last;
                for (int i = 0; found < 0 && i < reps.Count; i++)
                    if (i != last && connected(reps[i], s.Value)) found = i;
                if (found < 0)
                {
                    reps.Add(s.Value);
                    members.Add(new List<Vector3>());
                    exitMembers.Add(new List<Vector3>());
                    found = reps.Count - 1;
                }
                (point.IsExit ? exitMembers : members)[found].Add(p);
                assigned.Add((p, found));
                last = found;
            }

            // Stable reading order, independent of the order points were found
            // in and of whether the exits were there yet.
            var centres = Enumerable.Range(0, reps.Count)
                .Select(i => Centroid(members[i].Count > 0 ? members[i] : exitMembers[i]))
                .ToList();
            var order = Enumerable.Range(0, reps.Count)
                .OrderBy(i => -Mathf.Round(centres[i].z / RowHeight))
                .ThenBy(i => centres[i].x)
                .ToList();
            var number = new int[reps.Count];
            for (int k = 0; k < order.Count; k++) number[order[k]] = k + 1;

            var map = new IslandMap { Skipped = skipped };
            foreach (int i in order) map._reps.Add(reps[i]);
            foreach (var a in assigned) map._points.Add((a.Pos, number[a.Index]));
            return map;
        }

        /// <summary>
        /// The island of a position that was one of the computed points (or
        /// within <see cref="MatchRadius"/> of one); 0 when it was not — no path
        /// test is made, so this is cheap enough for every list row.
        /// </summary>
        public int IslandAt(Vector3 position)
        {
            int island = 0;
            float best = MatchRadius;
            foreach (var point in _points)
            {
                float dx = point.Pos.x - position.x, dz = point.Pos.z - position.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d >= best) continue;
                best = d;
                island = point.Island;
            }
            return island;
        }

        /// <summary>
        /// The island of any position (the player): a computed point near it,
        /// else a path test against each island, <paramref name="hint"/> first
        /// (the island the player was on last time). 0 when none connects.
        /// </summary>
        public int IslandOf(Vector3 position, Func<Vector3, Vector3?> snap,
            Func<Vector3, Vector3, bool> connected, int hint)
        {
            Vector3? s = snap(position);
            if (s == null) return IslandAt(position);
            if (hint >= 1 && hint <= _reps.Count && connected(_reps[hint - 1], s.Value)) return hint;
            for (int i = 0; i < _reps.Count; i++)
                if (i + 1 != hint && connected(_reps[i], s.Value)) return i + 1;
            return IslandAt(position);
        }

        private static Vector3 Centroid(List<Vector3> points)
        {
            Vector3 sum = Vector3.zero;
            foreach (var p in points) sum += p;
            return sum / points.Count;
        }
    }
}
