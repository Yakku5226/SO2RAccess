using Il2CppGame;
using System;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Moves the player's body capsule through the game's live collision without moving the player: does it
    /// fit through a stretch of route, does it fit where it would stand. Used by the world map walk, the F7 audit and the bakes.
    /// </summary>
    internal static class BodySweep
    {
        /// <summary>Capsule radius used for the audit sweep. Slightly under
        /// the real 0.50m body so brushing a wall is not counted — only
        /// segments the body DEFINITELY cannot pass are reported.</summary>
        private const float CapsuleRadius = 0.45f;

        /// <summary>Vertical lift of the swept capsule: steps/slopes lower
        /// than this are walkable and must not count as hits.</summary>
        private const float StepAllowance = 0.45f;

        /// <summary>Player capsule height (measured: 1.70m).</summary>
        private const float BodyHeight = 1.7f;

        /// <summary>Cap (m) of <see cref="BodyWallClearance"/>: "at least this far" is all a stand needs to know.</summary>
        public const float BodyClearanceCap = 2f;

        /// <summary>
        /// Body radius for the standing-still fit test: the game's own character
        /// capsule (bounds 1.0 m wide), not the route sweep's slightly slimmer
        /// 0.45 m. A stand where the game's body does not fit cannot be stood on;
        /// the Arlia stand at (−44.5,−414) read 0.03 m with the slim capsule and
        /// stuck the 2026-09-09 walk. The route sweep keeps its own radius.
        /// </summary>
        public const float StandBodyRadius = 0.5f;

        /// <summary>Layer of the ground and of the rocks that are part of it.</summary>
        public const int GroundLayer = 24;

        /// <summary>The 8 compass directions the clearance casts along.</summary>
        private static readonly Vector3[] BodyClearanceDirections =
        {
            new Vector3(0, 0, 1), new Vector3(0.7071f, 0, 0.7071f), new Vector3(1, 0, 0),
            new Vector3(0.7071f, 0, -0.7071f), new Vector3(0, 0, -1), new Vector3(-0.7071f, 0, -0.7071f),
            new Vector3(-1, 0, 0), new Vector3(-0.7071f, 0, 0.7071f),
        };

        /// <summary>
        /// Physics-sweeps ONE route segment with the player's body capsule.
        /// Returns true when a real collider blocks it (reported in
        /// <paramref name="blocker"/>). Hits whose collider cannot be
        /// resolved (cast started overlapping geometry — probe artifact) are
        /// NOT counted as blocked; <paramref name="hitUnresolved"/> reports
        /// them. The capsule stands on live ground probed from just above
        /// the waypoint (short ray — a long ray from high up lands on
        /// OVERHANGS above passes and sweeps inside solid rock, which is
        /// what poisoned the 2026-07-10 audits 1 and 2).
        /// </summary>
        public static bool SweepSegmentBlocked(Vector3 a, Vector3 b,
            int wallMask, out Collider blocker, out float liveY,
            out bool hitUnresolved)
        {
            blocker = null;
            hitUnresolved = false;

            var probe = new Vector3(a.x, a.y + 2f, a.z);
            liveY = GameUtility.CalcHeight(probe, out bool ok, 8f);
            if (!ok) liveY = a.y;

            Vector3 baseA = new Vector3(a.x, liveY, a.z);
            Vector3 dir = b - a;
            dir.y = 0f;
            float dist = dir.magnitude;
            if (dist < 0.01f) return false;
            dir /= dist;

            Vector3 p1 = baseA + Vector3.up *
                (StepAllowance + CapsuleRadius);
            Vector3 p2 = baseA + Vector3.up *
                (BodyHeight - CapsuleRadius);

            if (!UnityEngine.Physics.CapsuleCast(p1, p2, CapsuleRadius,
                    dir, out RaycastHit hit, dist, wallMask,
                    QueryTriggerInteraction.Ignore))
                return false;

            var col = hit.collider;
            if (col == null)
            {
                hitUnresolved = true;
                return false;
            }
            blocker = col;
            return true;
        }

        /// <summary>
        /// True when a body of this radius standing at <paramref name="from"/> can be moved flat to
        /// <paramref name="to"/> and fits there. Both on the height of <paramref name="from"/>.
        /// </summary>
        public static bool CanStep(Vector3 from, Vector3 to, float radius, int walls)
        {
            Vector3 low = Vector3.up * (StepAllowance + radius), high = Vector3.up * (BodyHeight - radius), way = to - from;
            if (UnityEngine.Physics.CheckCapsule(to + low, to + high, radius, walls, QueryTriggerInteraction.Ignore)) return false;
            // The cast answers true on empty layers too (IL2CPP); only a hit with a collider is one.
            return !UnityEngine.Physics.CapsuleCast(from + low, from + high, radius, way.normalized, out RaycastHit hit,
                       way.magnitude, walls, QueryTriggerInteraction.Ignore)
                || hit.collider == null;
        }

        /// <summary>What stops the step of <see cref="CanStep"/>.</summary>
        public static System.Collections.Generic.List<Collider> StepBlockers(Vector3 from, Vector3 to, float radius, int walls)
        {
            Vector3 low = Vector3.up * (StepAllowance + radius), high = Vector3.up * (BodyHeight - radius), way = to - from;
            var found = new System.Collections.Generic.List<Collider>();
            var standing = UnityEngine.Physics.OverlapCapsule(to + low, to + high, radius, walls, QueryTriggerInteraction.Ignore);
            for (int i = 0; standing != null && i < standing.Length; i++)
                if (standing[i] != null) found.Add(standing[i]);
            // Only the first one on the way: the game's build does not contain CapsuleCastAll.
            if (UnityEngine.Physics.CapsuleCast(from + low, from + high, radius, way.normalized, out RaycastHit hit,
                    way.magnitude, walls, QueryTriggerInteraction.Ignore) && hit.collider != null)
                found.Add(hit.collider);
            return found;
        }

        /// <summary>
        /// Horizontal distance (m) the player's body capsule can move from
        /// <paramref name="pos"/> before a wall-mask collider stops it, over
        /// the 8 compass directions, capped at <see cref="BodyClearanceCap"/>.
        /// Returns 0 with <paramref name="blocker"/> set when the capsule
        /// already overlaps a collider standing still — nobody can stand
        /// there whatever route reaches it (2026-09-13: the Arlia stand 5 m
        /// south of the town gate sat 0.2 m inside the town's own wall boxes;
        /// the game's bubble ray from that cell saw water, the player never
        /// could reach the cell). Same capsule, ground probe and mask as
        /// <see cref="SweepSegmentBlocked"/>, so the answer matches what the
        /// walk experiences.
        /// </summary>
        public static float BodyWallClearance(Vector3 pos, int wallMask, out Collider blocker)
        {
            blocker = null;
            var probe = new Vector3(pos.x, pos.y + 2f, pos.z);
            float liveY = GameUtility.CalcHeight(probe, out bool ok, 8f);
            if (!ok) liveY = pos.y;
            Vector3 p1 = new Vector3(pos.x, liveY + StepAllowance + StandBodyRadius, pos.z);
            Vector3 p2 = new Vector3(pos.x, liveY + BodyHeight - StandBodyRadius, pos.z);

            var overlaps = UnityEngine.Physics.OverlapCapsule(p1, p2, StandBodyRadius,
                wallMask, QueryTriggerInteraction.Ignore);
            if (overlaps != null)
            {
                for (int i = 0; i < overlaps.Length; i++)
                {
                    if (overlaps[i] == null) continue;
                    blocker = overlaps[i];
                    return 0f;
                }
            }

            float nearest = BodyClearanceCap;
            for (int i = 0; i < BodyClearanceDirections.Length; i++)
            {
                if (UnityEngine.Physics.CapsuleCast(p1, p2, StandBodyRadius,
                        BodyClearanceDirections[i], out RaycastHit hit, BodyClearanceCap,
                        wallMask, QueryTriggerInteraction.Ignore)
                    && hit.collider != null && hit.distance < nearest)
                {
                    nearest = hit.distance;
                    blocker = hit.collider;
                }
            }
            return nearest;
        }

        /// <summary>Sweep-mask resolution shared by the auditor and the
        /// pre-walk route validation in the planner.</summary>
        public static int ResolveBodySweepMask(FieldPlayer player,
            out string note)
        {
            int mask;
            try
            {
                mask = player.GetLayerMaskWall();
                note = $"wall mask (live): 0x{mask:X8} + L24 rocks";
            }
            catch (Exception ex)
            {
                mask = (1 << 22) | (1 << 23);
                note = $"live wall mask unreadable ({ex.Message}) — " +
                    "using L22|L23 + L24.";
            }
            return mask | (1 << GroundLayer);
        }

        /// <summary>Joins up to 6 ancestor names of a collider, nearest parent first (log evidence).</summary>
        public static string ColliderChain(Collider col)
        {
            if (col == null) return "(none)";
            var parts = new System.Collections.Generic.List<string> { col.name };
            var cur = col.transform.parent;
            for (int i = 0; i < 6 && cur != null; i++)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", parts);
        }
    }
}
