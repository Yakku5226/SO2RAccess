using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    /// <summary>
    /// Proves that the player cannot leave the spot on foot. The psynard and the bunny get to places closed in
    /// by rocks, for example the hill between Arlia and fishing spot 7. The grid shows gaps between such rocks
    /// that no body fits through, and the walk pushed at them for half a minute (2026-12-24).
    /// </summary>
    internal sealed partial class WorldmapWalker
    {
        /// <summary>
        /// Getting this far (m) from the start counts as free. The rocks east of Arlia close in 64 x 42 m
        /// (2026-12-24); beyond about 100 m the game has not loaded all walls.
        /// </summary>
        private const float PocketFreeDistance = 90f;

        /// <summary>Step (m) of the search.</summary>
        private const float PocketStep = 0.25f;

        /// <summary>Body radius (m) of the search. The player's is 0.5: only what stops a far thinner body is proof.</summary>
        private const float PocketBodyRadius = 0.3f;

        /// <summary>Most the ground may rise (m) in one step. Slopes never stop the player on the world map.</summary>
        private const float PocketClimb = 1.9f;

        /// <summary>Most the ground may drop (m) in one step.</summary>
        private const float PocketDrop = 8f;

        /// <summary>Fewer places than this mean the search itself was stuck, for example inside a wall: no proof.</summary>
        private const int PocketMinPlaces = 40;

        /// <summary>Most places to visit; one costs about 8 microseconds. Reaching it is no proof either.</summary>
        private const int PocketMaxPlaces = 40000;

        /// <summary>
        /// A goal this close (m) to a place the body reaches is not cut off: chests and enemies have bodies.
        /// </summary>
        private const float PocketGoalReach = 5f;

        /// <summary>
        /// An entrance this close (m) to a place the body reaches belongs to the area. Around many towns, Salva
        /// for example, the search calls the entrance closed in, so with one the search alone is no proof.
        /// </summary>
        private const float PocketEntranceReach = 8f;

        /// <summary>This many times stuck and a closed area prove together that the walk is hopeless.</summary>
        private const int PocketStuckProof = 2;

        /// <summary>Debug: when set, counts what stopped the steps of the search, with the last place.</summary>
        internal static Dictionary<string, (int Count, Vector3 At)> PocketStops;

        private static void NoteStop(string what, Vector3 at)
        {
            if (PocketStops == null) return;
            PocketStops.TryGetValue(what, out var before);
            PocketStops[what] = (before.Count + 1, at);
        }

        private static readonly (int X, int Z)[] PocketSteps =
            { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) };

        /// <summary>
        /// True when a body much thinner than the player's, moved through the game's live walls in all
        /// directions, neither gets away from <paramref name="start"/> nor to any of
        /// <paramref name="goals"/>. Everything uncertain answers false: a target that can be reached must never be refused.
        /// </summary>
        /// <param name="alreadyStuck">The player got stuck here for real: an entrance in the area no longer saves the walk.</param>
        internal bool IsEnclosedOnFoot(Vector3 start, IReadOnlyList<Vector3> goals, bool alreadyStuck = false)
        {
            var player = FieldManager.Instance?.GetControlPlayer();
            if (player == null) return false;
            // Without the ground layer the sweep adds: hills are no walls.
            int walls = BodySweep.ResolveBodySweepMask(player, out _) & ~(1 << BodySweep.GroundLayer);

            var gates = GatesAround(start);
            if (!WorldmapMapjumps.IsUsable(WmMapjumpCache)) return false; // gates unknown

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var seen = new HashSet<(int, int)> { (0, 0) };
            // Farthest first: in the open the search runs straight out and ends after a few hundred places.
            var open = new PriorityQueue<(int X, int Z, float Y), float>();
            open.Enqueue((0, 0, start.y), 0f);
            while (open.TryDequeue(out var place, out _))
            {
                var from = new Vector3(start.x + place.X * PocketStep, place.Y, start.z + place.Z * PocketStep);
                if (HorizontalDistance(from, start) >= PocketFreeDistance || seen.Count > PocketMaxPlaces
                    || IsNearAny(from, goals))
                {
                    DebugLogger.LogState($"NAV WM enclosed check at ({start.x:F1},{start.z:F1}): not proven after {seen.Count} places, " +
                        $"at ({from.x:F1},{from.z:F1}), {watch.ElapsedMilliseconds} ms.");
                    return false;
                }
                foreach (var (dx, dz) in PocketSteps)
                {
                    int x = place.X + dx, z = place.Z + dz;
                    if (seen.Contains((x, z))) continue;
                    var to = new Vector3(start.x + x * PocketStep, place.Y, start.z + z * PocketStep);
                    float ground = GameUtility.CalcHeight(to, out bool ok, 2f, 2f + PocketDrop);
                    if (!ok || ground - place.Y > PocketClimb || place.Y - ground > PocketDrop)
                    {
                        if (PocketStops != null) NoteStop(!ok ? "no ground" : ground > place.Y ? "climb" : "drop", to);
                        continue;
                    }
                    if (!BodySweep.CanStep(from, to, PocketBodyRadius, walls) && !OnlyGateStops(from, to, walls, gates))
                    {
                        if (PocketStops != null)
                            foreach (var blocker in BodySweep.StepBlockers(from, to, PocketBodyRadius, walls))
                                NoteStop($"L{blocker.gameObject.layer} {BodySweep.ColliderChain(blocker)}", to);
                        continue;
                    }
                    seen.Add((x, z));
                    open.Enqueue((x, z, ground), -(x * x + z * z));
                }
            }

            bool entrance = ReachesEntrance(start, seen, gates);
            bool proven = seen.Count >= PocketMinPlaces && (alreadyStuck || !entrance);
            DebugLogger.LogState($"NAV WM enclosed check at ({start.x:F1},{start.z:F1}): {seen.Count} places reached, no way out" +
                $"{(proven ? "" : ", but too few or an entrance among them: no proof")}, {watch.ElapsedMilliseconds} ms.");
            return proven;
        }

        /// <summary>True when an entrance ring lies within <see cref="PocketEntranceReach"/> of a reached place.</summary>
        private static bool ReachesEntrance(Vector3 start, HashSet<(int X, int Z)> seen, List<(FieldmapID, Vector3, List<Collider>)> gates)
        {
            foreach (var (_, _, rings) in gates)
            foreach (var ring in rings)
            {
                if (ring == null) continue;
                Vector3 min = ring.bounds.min, max = ring.bounds.max;
                foreach (var (x, z) in seen)
                {
                    float px = start.x + x * PocketStep, pz = start.z + z * PocketStep;
                    float dx = Mathf.Max(min.x - px, 0f, px - max.x), dz = Mathf.Max(min.z - pz, 0f, pz - max.z);
                    if (dx * dx + dz * dz <= PocketEntranceReach * PocketEntranceReach) return true;
                }
            }
            return false;
        }

        private static bool IsNearAny(Vector3 at, IReadOnlyList<Vector3> goals)
        {
            for (int i = 0; i < goals.Count; i++)
                if (HorizontalDistance(at, goals[i]) <= PocketGoalReach) return true;
            return false;
        }

        /// <summary>The map jumps with an entrance ring the search could come near.</summary>
        private List<(FieldmapID, Vector3, List<Collider>)> GatesAround(Vector3 start)
        {
            EnsureWmMapjumpCache("enclosed check");
            var near = new List<(FieldmapID, Vector3, List<Collider>)>();
            foreach (var jump in WmMapjumpCache)
            {
                float? distance = WorldmapMapjumps.NearestRingDistance(new[] { jump }, start, out _);
                if (distance <= PocketFreeDistance + WorldmapMapjumps.RingWedgeMeters) near.Add(jump);
            }
            return near;
        }

        /// <summary>
        /// True when only parts of a town gate stop the step: the player gets through gates the sweep calls
        /// too narrow, so they are no walls here either (<see cref="WorldmapMapjumps.IsGatePinch"/>).
        /// </summary>
        private static bool OnlyGateStops(Vector3 from, Vector3 to, int walls, List<(FieldmapID, Vector3, List<Collider>)> gates)
        {
            if (gates.Count == 0) return false;
            var blockers = BodySweep.StepBlockers(from, to, PocketBodyRadius, walls);
            foreach (var blocker in blockers)
                if (!WorldmapMapjumps.IsGatePinch(gates, to, blocker, out _)) return false;
            return blockers.Count > 0;
        }
    }
}
