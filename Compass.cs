using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Compass words for directions: camera-relative on field maps, fixed on the world map.
    /// </summary>
    internal static class Compass
    {
        /// <summary>
        /// Localization keys for the eight compass directions, indexed by the
        /// sector returned from <see cref="CompassSector"/> (0 = North).
        /// </summary>
        private static readonly string[] _compassKeys =
        {
            "nav_dir_n",  "nav_dir_ne", "nav_dir_e",  "nav_dir_se",
            "nav_dir_s",  "nav_dir_sw", "nav_dir_w",  "nav_dir_nw",
        };

        /// <summary>
        /// Computes a compass direction string (e.g. "North", "South East")
        /// from the player toward the target.
        /// When <paramref name="worldRelative"/> is false (default, used on field maps),
        /// directions are camera-relative: "North" = camera forward = stick up.
        /// When true (used on the world map), directions are world-relative:
        /// "North" = Z+, "East" = X+, matching the fixed map orientation.
        /// </summary>
        public static string GetCompassDirection(Vector3 playerPos, Vector3 targetPos,
            bool worldRelative = false) =>
            CompassName(CompassSector(playerPos, targetPos, worldRelative));

        /// <summary>The localized name of a compass sector (0 = North, 7 = North West).</summary>
        public static string CompassName(int sector) =>
            Loc.Get(_compassKeys[((sector % 8) + 8) % 8]);

        /// <summary>
        /// Maps the bearing from the player to the target onto one of eight
        /// 45-degree compass sectors: 0 = North, 1 = North East, ... 7 = North West.
        /// See <see cref="GetCompassDirection"/> for what "North" means in each frame.
        /// </summary>
        public static int CompassSector(Vector3 playerPos, Vector3 targetPos,
            bool worldRelative = false) =>
            BearingToSector(CompassBearing(playerPos, targetPos, worldRelative));

        /// <summary>The compass sector (0 = North) a bearing in degrees falls in.</summary>
        public static int BearingToSector(float bearing) =>
            ((Mathf.RoundToInt(bearing / 45f) % 8) + 8) % 8;

        /// <summary>
        /// The bearing from the player to the target in degrees, 0 = North and
        /// 90 = East, in the frame described by <see cref="GetCompassDirection"/>.
        /// Kept separate from the sector so callers that need to know HOW FAR the
        /// bearing has swung (not just which word it lands on) can measure it.
        /// </summary>
        public static float CompassBearing(Vector3 playerPos, Vector3 targetPos,
            bool worldRelative = false)
        {
            float dx = targetPos.x - playerPos.x;
            float dz = targetPos.z - playerPos.z;

            if (!worldRelative)
            {
                // Project onto camera-relative axes so "North" = camera forward = stick up.
                var cam = Camera.main;
                if (cam != null)
                {
                    Vector3 camFwd = cam.transform.forward;
                    camFwd.y = 0f;
                    camFwd.Normalize();
                    Vector3 camRight = cam.transform.right;
                    camRight.y = 0f;
                    camRight.Normalize();

                    // forward component = how far "North" (camera forward) the exit is
                    float fwd   = dx * camFwd.x   + dz * camFwd.z;
                    // right component = how far "East" (camera right) the exit is
                    float right = dx * camRight.x  + dz * camRight.z;

                    dx = right;
                    dz = fwd;
                }
            }
            // else: world-relative — use raw dx/dz where Z+ = North, X+ = East.

            // Angle in degrees: 0 = North (forward), 90 = East (right).
            float angle = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
            if (angle < 0f) angle += 360f;
            return angle;
        }
    }
}
