namespace SO2RAccess
{
    /// <summary>
    /// Mazes of warp panels (Field of Wisdom): which panels are active, the letters of the islands,
    /// what a panel is called, and routes that never step on an active panel by accident.
    /// </summary>
    internal sealed partial class WarpMaze
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public WarpMaze(NavigationContext ctx) => _ctx = ctx;
    }
}
