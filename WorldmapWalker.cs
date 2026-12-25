namespace SO2RAccess
{
    /// <summary>
    /// Auto-walk on the world map: which places can be reached, the way there over the baked grid, walking it,
    /// entering a town by its trigger, stopping at a fishing spot, and going on after a battle.
    /// </summary>
    internal sealed partial class WorldmapWalker
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public WorldmapWalker(NavigationContext ctx) => _ctx = ctx;
    }
}
