using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Distances and directions on the ground plane (XZ), height ignored. Shared by all navigation code.
    /// </summary>
    internal static class FlatGeometry
    {
        /// <summary>Distance in the XZ plane, ignoring height.</summary>
        public static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Squared distance in the XZ plane, for comparisons.</summary>
        public static float HorizontalDistanceSq(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        /// <summary>
        /// Normalized horizontal direction from one position to another, or
        /// Vector3.zero when they are effectively the same spot.
        /// </summary>
        public static Vector3 FlatDirection(Vector3 from, Vector3 to)
        {
            Vector3 d = new Vector3(to.x - from.x, 0f, to.z - from.z);
            return d.sqrMagnitude < 0.0001f ? Vector3.zero : d.normalized;
        }

        /// <summary>Horizontal distance from p to segment a–b; t is the position along it (0..1).</summary>
        public static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b, out float t)
        {
            float abx = b.x - a.x, abz = b.z - a.z;
            float apx = p.x - a.x, apz = p.z - a.z;
            float lenSq = abx * abx + abz * abz;
            t = lenSq < 1e-6f ? 0f : Mathf.Clamp01((apx * abx + apz * abz) / lenSq);
            float cx = a.x + abx * t - p.x;
            float cz = a.z + abz * t - p.z;
            return Mathf.Sqrt(cx * cx + cz * cz);
        }
    }
}
