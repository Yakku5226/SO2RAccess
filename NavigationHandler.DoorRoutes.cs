using Il2CppGame;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Colour-locked doors — which doors block the way

        // Phynal 6F (user request 2026-12-22): 19 locked doors, some asking for
        // two or four colours, and "no path" on nearly every row says nothing
        // about what to do. The locked doors are carved out of the NavMesh, which
        // cuts the floor into rooms; the doors connect them. The way to a room is
        // the one through the fewest locked doors, then the fewest different
        // colours, then the shortest. Doors that are open now are not named.

        /// <summary>One way through the rooms: where it stands, what it cost, the doors it passed.</summary>
        private sealed class DoorRoute
        {
            public int     Room;
            public Vector3 At;
            public float   Length;
            /// <summary>Bit per colour slot needed so far.</summary>
            public int     Colours;
            public List<ColourDoor> Doors;

            /// <summary>Negative when this way is better than the other.</summary>
            public int CompareTo(DoorRoute other)
            {
                int byDoors = Doors.Count.CompareTo(other.Doors.Count);
                if (byDoors != 0) return byDoors;
                int byColours = BitCount(Colours).CompareTo(BitCount(other.Colours));
                return byColours != 0 ? byColours : Length.CompareTo(other.Length);
            }
        }

        /// <summary>A locked door with the room on each side of it.</summary>
        private sealed class DoorLink
        {
            public ColourDoor Door;
            public Vector3 A, B;
            public int RoomA, RoomB;
        }

        private readonly List<Vector3> _doorRoomReps = new List<Vector3>();
        private readonly List<DoorLink> _doorLinks = new List<DoorLink>();
        private readonly Dictionary<string, int> _doorRoomOfPoint = new Dictionary<string, int>();
        private Dictionary<int, DoorRoute> _doorRoutes = new Dictionary<int, DoorRoute>();
        private int _doorRoutesFrom = -1;
        private string _doorRoomsKey;
        private FieldmapID _doorRoomsMap = FieldmapID.INVALID;
        private float _doorRoomsBuiltAt = -1f;
        private NavMeshPath _doorRoomPath;

        private static int BitCount(int bits)
        {
            int count = 0;
            for (; bits != 0; bits &= bits - 1) count++;
            return count;
        }

        /// <summary>
        /// Rebuilds the rooms when the set of locked doors changed. Rooms read
        /// before the carving settled are provisional and rebuilt afterwards.
        /// </summary>
        private bool EnsureDoorRooms()
        {
            if (!AnyColourDoorLocked) return false;
            float now = Time.unscaledTime;
            bool settled = _doorRoomsBuiltAt >= _ctx.Walls._puzzleCarveChangedAt + PuzzleWalls.CarveSettleTime;
            if (_doorRoomsMap == _colourDoorMap && _doorRoomsKey == _ctx.Walls._carvedBarrierKey
                && (settled || now - _doorRoomsBuiltAt < IslandRebuildInterval))
                return true;

            if (_doorRoomPath == null) _doorRoomPath = new NavMeshPath();
            _doorRoomReps.Clear();
            _doorLinks.Clear();
            _doorRoomOfPoint.Clear();
            _doorRoutes.Clear();
            _doorRoutesFrom = -1;
            var summary = new List<string>();
            foreach (var door in _colourDoors)
            {
                if (!door.Wall.Closed || !_colourDoorSides.TryGetValue(door.Key, out var sides)) continue;
                var link = new DoorLink { Door = door, A = sides.A, B = sides.B };
                link.RoomA = DoorRoomAt(sides.A, addNew: true);
                link.RoomB = DoorRoomAt(sides.B, addNew: true);
                _doorLinks.Add(link);
                summary.Add($"({door.Position.x:F0},{door.Position.z:F0}):{link.RoomA}-{link.RoomB}");
            }
            _doorRoomsMap = _colourDoorMap;
            _doorRoomsKey = _ctx.Walls._carvedBarrierKey;
            _doorRoomsBuiltAt = now;
            DebugLogger.LogState(
                $"NAV:DOORROUTE rooms {(now >= _ctx.Walls._puzzleCarveChangedAt + PuzzleWalls.CarveSettleTime ? "settled" : "provisional")}: " +
                $"{_doorRoomReps.Count} room(s), door:room-room [{string.Join(" ", summary)}].");
            return true;
        }

        /// <summary>The room a NavMesh point lies in, -1 when it is in none (unless added as a new one).</summary>
        private int DoorRoomAt(Vector3 point, bool addNew = false)
        {
            for (int room = 0; room < _doorRoomReps.Count; room++)
            {
                NavMesh.CalculatePath(_doorRoomReps[room], point, NavMesh.AllAreas, _doorRoomPath);
                if (_doorRoomPath.status == NavMeshPathStatus.PathComplete) return room;
            }
            if (!addNew) return -1;
            _doorRoomReps.Add(point);
            return _doorRoomReps.Count - 1;
        }

        /// <summary>The room of any place on the map; the player's place is probed like a route start.</summary>
        private int DoorRoomOf(Vector3 position, bool isPlayer)
        {
            string key = NavigationListBuilder.PositionKey(position);
            if (_doorRoomOfPoint.TryGetValue(key, out int known)) return known;
            int found = _ctx.Paths.SampleNavMeshFloorAware(position, out NavMeshHit hit) ? DoorRoomAt(hit.position) : -1;
            for (int room = 0; isPlayer && found < 0 && room < _doorRoomReps.Count; room++)
                if (_ctx.Paths.TryFindCompletePath(position, _doorRoomReps[room], _doorRoomPath)) found = room;
            _doorRoomOfPoint[key] = found;
            return found;
        }

        /// <summary>
        /// The best way from one room to every other. The colours are part of
        /// the search state, because a longer way so far can need fewer colours
        /// in the end. At most rooms x 16 states, so a plain list will do.
        /// </summary>
        private Dictionary<int, DoorRoute> FindDoorRoutes(int from, Vector3 start)
        {
            var best = new Dictionary<int, DoorRoute>();
            var done = new HashSet<long>();
            var open = new List<DoorRoute> { new DoorRoute { Room = from, At = start, Doors = new List<ColourDoor>() } };
            while (open.Count > 0)
            {
                int next = 0;
                for (int i = 1; i < open.Count; i++)
                    if (open[i].CompareTo(open[next]) < 0) next = i;
                var route = open[next];
                open.RemoveAt(next);
                if (!done.Add(((long)route.Room << 32) | (uint)route.Colours)) continue;
                if (!best.ContainsKey(route.Room)) best[route.Room] = route;

                foreach (var link in _doorLinks)
                {
                    if (link.RoomA == link.RoomB) continue;
                    bool enterA = link.RoomA == route.Room;
                    if (!enterA && link.RoomB != route.Room) continue;
                    int colours = route.Colours | link.Door.ColourBits;
                    int room = enterA ? link.RoomB : link.RoomA;
                    if (done.Contains(((long)room << 32) | (uint)colours)) continue;
                    open.Add(new DoorRoute
                    {
                        Room    = room,
                        At      = enterA ? link.B : link.A,
                        Length  = route.Length + HorizontalDistance(route.At, enterA ? link.A : link.B)
                                  + HorizontalDistance(link.A, link.B),
                        Colours = colours,
                        Doors   = new List<ColourDoor>(route.Doors) { link.Door },
                    });
                }
            }
            return best;
        }

        /// <summary>
        /// The locked doors between the player and a place, in walking order.
        /// Null when no chain of doors leads there (or this map has none locked).
        /// </summary>
        internal List<ColourDoor> LockedDoorsTo(Vector3 playerPos, Vector3 targetPos)
        {
            if (!EnsureDoorRooms()) return null;
            int from = DoorRoomOf(playerPos, isPlayer: true);
            int to = DoorRoomOf(targetPos, isPlayer: false);
            if (from < 0 || to < 0) return null;
            if (_doorRoutesFrom != from)
            {
                _doorRoutes = FindDoorRoutes(from, playerPos);
                _doorRoutesFrom = from;
            }
            return _doorRoutes.TryGetValue(to, out var route) ? route.Doors : null;
        }

        /// <summary>
        /// True when a recorded route only comes near a target that the room map
        /// puts behind locked doors. A route snaps to the nearest breadcrumb
        /// within 6 m and adds a straight line to the target; on Phynal 6F
        /// (2026-12-22) that line ran 3.4 m through the barrier around chest 1,
        /// so the chest was listed as reachable. A target that was really walked
        /// up to has a breadcrumb within <see cref="MaxProvenGap"/> and no wall
        /// after it, and stays reachable whatever the room map says.
        /// </summary>
        private bool BreadcrumbsEndBehindLockedDoor(Vector3[] route, Vector3 playerPos, Vector3 targetPos)
        {
            if (!HasColourDoors || route.Length < 2) return false;
            Vector3 last = route[route.Length - 2];
            float gap = HorizontalDistance(last, targetPos);
            if (gap <= MaxProvenGap && !WallBetween(last, targetPos)) return false;
            var doors = LockedDoorsTo(playerPos, targetPos);
            if (doors == null || doors.Count == 0) return false;
            DebugLogger.LogState(
                $"NAV:DOORROUTE breadcrumb route refused: last breadcrumb {gap:F1} m from the target, " +
                $"which is behind {doors.Count} locked door(s).");
            return true;
        }

        /// <summary>True when a wall or gap lies on the straight line between two nearby floor points.</summary>
        internal static bool WallBetween(Vector3 from, Vector3 to)
        {
            float length = HorizontalDistance(from, to);
            if (length <= WallProbe.WallAuditSlack) return false;
            var probe = WallProbe.ProbeDirection(from, to - from, length);
            return probe.HasObstacle && probe.Distance < length - WallProbe.WallAuditSlack;
        }

        /// <summary>
        /// "Unopened chest 1, path blocked by green, then red and blue doors":
        /// the label of something behind locked doors, or null when no chain of
        /// locked doors explains why it cannot be reached. Neighbouring doors of
        /// the same colour are named once.
        /// </summary>
        internal string BlockedByDoorsLabel(string label, Vector3 playerPos, Vector3 targetPos)
        {
            var doors = LockedDoorsTo(playerPos, targetPos);
            if (doors == null || doors.Count == 0) return null;

            string way = null, last = null;
            foreach (var door in doors)
            {
                string name = ColourNames(door) ?? Loc.Get("nav_barrier_closed");
                if (name == last) continue;
                way = way == null ? name : Loc.Get("nav_doors_then", way, name);
                last = name;
            }
            DebugLogger.LogState(
                $"NAV:DOORROUTE '{label}' behind {doors.Count} door(s): " +
                string.Join(" -> ", doors.ConvertAll(d => $"({d.Position.x:F0},{d.Position.z:F0}) {ColourNames(d) ?? "-"}")));
            return Loc.Get(doors.Count == 1 ? "nav_label_blocked_door" : "nav_label_blocked_doors", label, way);
        }

        /// <summary>The colours a door asks for: "red", "red and green", "red, blue and yellow"; null when unknown.</summary>
        private static string ColourNames(ColourDoor door)
        {
            if (door.ColourKeys.Count == 0) return null;
            var names = door.ColourKeys.ConvertAll(key => Loc.Get(key));
            if (names.Count == 1) return names[0];
            string first = string.Join(", ", names.GetRange(0, names.Count - 1));
            return Loc.Get("nav_colour_and", first, names[names.Count - 1]);
        }

        #endregion
    }
}
