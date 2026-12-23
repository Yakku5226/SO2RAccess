namespace SO2RAccess
{
    /// <summary>
    /// Doors that need a colour, a switch or a lever (Phynal, Maze of Tribulations): which are shut, which
    /// rooms they join, and which of them stand between the player and a target.
    /// </summary>
    internal sealed partial class DoorNetwork
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public DoorNetwork(NavigationContext ctx) => _ctx = ctx;
    }
}
