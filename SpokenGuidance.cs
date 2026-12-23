namespace SO2RAccess
{
    /// <summary>
    /// Turn-by-turn directions: the player walks, the mod says where to turn, notices when the player leaves
    /// the route, and takes the guidance up again after a battle.
    /// </summary>
    internal sealed partial class SpokenGuidance
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public SpokenGuidance(NavigationContext ctx) => _ctx = ctx;
    }
}
