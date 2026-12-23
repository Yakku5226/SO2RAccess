using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// The stick and button input the mod feeds the game while it walks or flies the player. Written by the
    /// walk and the flight, read by the hooks in NavigationHandler.Patches.cs (static, because hooks are).
    /// </summary>
    internal static class InjectedInput
    {
        /// <summary>
        /// True while auto-walk input injection is active. Static for Harmony postfix access.
        /// Set true at auto-walk start, false at cancel/arrival.
        /// </summary>
        public static bool IsWalking;

        /// <summary>
        /// Synthetic left stick direction injected into GetLeftStick() during auto-walk.
        /// Camera-relative Vector2: X = right/left, Y = forward/back.
        /// Magnitude 1.0 = full run speed.
        /// </summary>
        public static Vector2 Stick;

        /// <summary>
        /// Synthetic camera stick X injected into GetFieldCameraRightStick() during auto-walk.
        /// Positive = rotate camera right, negative = rotate camera left.
        /// Keeps the camera facing the walking direction so the player stays oriented.
        /// </summary>
        public static float CameraX;

        /// <summary>True while a mounted flight is being driven; set for the input patches.</summary>
        public static bool IsFlying;
        /// <summary>True while the flight wants the boost button held (input prefix answers it).</summary>
        public static bool FlyBoost;
    }
}
