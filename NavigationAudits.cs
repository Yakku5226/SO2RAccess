namespace SO2RAccess
{
    /// <summary>
    /// The debug audits (F11 on field maps, F7 and F11 on the world map): they compare what the navigation
    /// believes with what the player really walked and with the live collision, and write the result to the log.
    /// </summary>
    internal sealed partial class NavigationAudits
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public NavigationAudits(NavigationContext ctx) => _ctx = ctx;
    }
}
