namespace SO2RAccess
{
    /// <summary>
    /// The bridges of the Field of Love: which are in flower, which barriers that opens, and routes that
    /// cross as few bridges as possible, because every crossing changes the puzzle.
    /// </summary>
    internal sealed partial class FlowerPuzzle
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public FlowerPuzzle(NavigationContext ctx) => _ctx = ctx;
    }
}
