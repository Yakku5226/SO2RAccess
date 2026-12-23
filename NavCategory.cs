namespace SO2RAccess
{
    /// <summary>
    /// The categories of the navigation list, in the order the player steps through them.
    /// </summary>
    internal static class NavCategory
    {
        public const int CAT_NPC          = 0;
        public const int CAT_CHEST        = 1;
        public const int CAT_EXIT         = 2;
        public const int CAT_MARKER       = 3;
        public const int CAT_EVENT        = 4;
        public const int CAT_SAVE         = 5;
        public const int CAT_ENEMY        = 6;
        public const int CAT_STAIRS       = 7;
        public const int CAT_DOOR         = 8;
        public const int CAT_WARP         = 9;
        public const int CAT_INTERACTABLE = 10;
        public const int CAT_LOCATION    = 11;
        public const int CAT_COUNT       = 12;

        /// <summary>Text keys of the category names, in the order of the CAT_ constants.</summary>
        public static readonly string[] CategoryNameKeys =
            { "nav_cat_npcs", "nav_cat_chests", "nav_cat_exits", "nav_cat_markers", "nav_cat_events",
              "nav_cat_save_points", "nav_cat_enemies", "nav_cat_stairs", "nav_cat_doors",
              "nav_cat_warp_points", "nav_cat_interactables", "nav_cat_locations" };

        /// <summary>
        /// Returns true if the given category index is an exit-type target
        /// (exits, stairs, doors, warps) where a compass direction hint is useful.
        /// </summary>
        public static bool IsExitCategory(int categoryIndex) =>
            categoryIndex == CAT_EXIT     || categoryIndex == CAT_STAIRS ||
            categoryIndex == CAT_DOOR     || categoryIndex == CAT_WARP   ||
            categoryIndex == CAT_LOCATION;
    }
}
