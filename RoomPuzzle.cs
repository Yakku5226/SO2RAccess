using Il2CppCommon;
using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.Compass;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    /// <summary>
    /// The colour rooms of the Maze of Tribulations: which rooms are red, what a step changed,
    /// what the rooms are called, and routes that enter no other room on the way.
    /// </summary>
    internal sealed class RoomPuzzle
    {
        private readonly NavigationContext _ctx;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public RoomPuzzle(NavigationContext ctx) => _ctx = ctx;

        #region Room puzzle — every room once (Maze of Tribulations B3)

        // The floor pattern in the first room has one panel per room of the map.
        // Entering a room turns its panel from yellow to red, entering it again
        // turns it back; all red opens the door. The rooms are listed by where they
        // lie from the player's room, and every change is spoken.
        //
        // Fairness: rooms, their places and the panel colours are in plain view.
        // The way through is the puzzle and is never spoken.

        /// <summary>One room, joined to its panel by the game's gimmick ID.</summary>
        private sealed class PuzzleRoom
        {
            public int     Id;
            /// <summary>Spoken number: row by row from the North West.</summary>
            public int     Number;
            public Vector3 Centre;
            public Vector3 Size;
            public float   Yaw;
            /// <summary>Place in the grid, counted along world x and z.</summary>
            public int     Col, Row;
            public bool    Red;
            /// <summary>Where a walk to the room ends; null until found on the NavMesh.</summary>
            public Vector3? Target;
        }

        /// <summary>How often the panels are read (s).</summary>
        private const float RoomPollInterval = 0.25f;

        /// <summary>Room centres closer than this along one axis are in the same row or column (m).</summary>
        private const float RoomLineGap = 10f;

        /// <summary>How far from a room's centre the walk may end (m).</summary>
        private const float RoomTargetSnap = 6f;

        /// <summary>Sideways offsets tried for the crossing into the next room (m).</summary>
        private static readonly float[] _roomCrossingOffsets = { 0f, 5f, -5f, 10f, -10f };

        private readonly List<PuzzleRoom> _puzzleRooms = new List<PuzzleRoom>();
        private FieldmapID _roomMap = FieldmapID.INVALID;
        private float _roomNextPoll;
        /// <summary>The rooms form a full grid, so "2 North" is a number of rooms.</summary>
        private bool _roomGrid;
        /// <summary>The panel bits at the last read; null before the first on this map.</summary>
        private bool[] _roomBits;
        /// <summary>Gimmick ID of the room whose panel is bit 0.</summary>
        private int _roomBitBase;
        private NavMeshPath _roomPath;

        /// <summary>Called every frame the player is in control on a field map.</summary>
        internal void TrackRoomPuzzle(FieldManager fm)
        {
            float now = Time.unscaledTime;
            if (now < _roomNextPoll) return;
            _roomNextPoll = now + RoomPollInterval;
            RefreshRoomPuzzle(fm);
        }

        /// <summary>Loads the rooms on a new map, then reads the panels and speaks what changed.</summary>
        internal void RefreshRoomPuzzle(FieldManager fm)
        {
            try
            {
                FieldmapID map = fm.currentFieldmapID;
                if (map != _roomMap)
                {
                    _puzzleRooms.Clear();
                    _roomBits = null;
                    _roomMap = map;
                    if (!fm.IsWorldmap()) LoadPuzzleRooms(map);
                }
                if (_puzzleRooms.Count > 0) ReadRoomPanels(fm);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ROOM read failed: {ex.Message}");
            }
        }

        private void LoadPuzzleRooms(FieldmapID map)
        {
            var table = ParameterManager.Instance?.GetGimmick13ColParameterList(map);
            if (table == null || table.Count == 0) return;

            for (int i = 0; i < table.Count; i++)
            {
                var row = table[i];
                if (row == null) continue;
                DebugLogger.LogState($"NAV:ROOM table id={row.GimmickID} panel='{row.PanelName}' " +
                    $"pos={row.ColPosition} size={row.ColSize} yaw={row.ColDirection:F0}");
                if (_puzzleRooms.Exists(r => r.Id == row.GimmickID)) continue; // a second box of the same room
                _puzzleRooms.Add(new PuzzleRoom
                {
                    Id = row.GimmickID, Centre = row.ColPosition, Size = row.ColSize, Yaw = row.ColDirection,
                });
            }

            int cols = AssignLines(r => r.Centre.x, (r, n) => r.Col = n);
            int rows = AssignLines(r => r.Centre.z, (r, n) => r.Row = n);
            _roomGrid = cols * rows == _puzzleRooms.Count
                && _puzzleRooms.Select(r => (r.Col, r.Row)).Distinct().Count() == _puzzleRooms.Count;
            NumberPuzzleRooms();
            _roomBitBase = _puzzleRooms.Min(r => r.Id);
            DebugLogger.LogState($"NAV:ROOM {map}: {_puzzleRooms.Count} rooms, {cols} x {rows}, full grid={_roomGrid}, " +
                $"first ID {_roomBitBase}.");
        }

        /// <summary>Sorts the rooms into lines along one axis; returns how many there are.</summary>
        private int AssignLines(Func<PuzzleRoom, float> position, Action<PuzzleRoom, int> assign)
        {
            int line = 0;
            float last = float.NaN;
            foreach (var room in _puzzleRooms.OrderBy(position))
            {
                if (!float.IsNaN(last) && position(room) - last > RoomLineGap) line++;
                last = position(room);
                assign(room, line);
            }
            return line + 1;
        }

        private void NumberPuzzleRooms()
        {
            RoomAxes(out Vector3 north, out Vector3 east);
            float Along(PuzzleRoom r, Vector3 axis) =>
                _roomGrid ? r.Col * axis.x + r.Row * axis.z : Vector3.Dot(r.Centre, axis);
            int number = 0;
            foreach (var room in _puzzleRooms
                .OrderByDescending(r => Mathf.Round(Along(r, north))).ThenBy(r => Along(r, east)))
                room.Number = ++number;
        }

        /// <summary>
        /// The world directions of the spoken North and East: the camera's, like all
        /// field directions, but turned to the nearest wall of the square rooms.
        /// </summary>
        internal static void RoomAxes(out Vector3 north, out Vector3 east)
        {
            var cam = Camera.main;
            float yaw = cam == null ? 0f : Mathf.Round(cam.transform.eulerAngles.y / 90f) * 90f;
            north = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            east  = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
        }

        #region Panels

        private void ReadRoomPanels(FieldManager fm)
        {
            var controller = fm.FieldGimmickManager?.fieldGimmick13Controller;
            var flag = controller?.passingFlag;
            if (flag == null) return;

            var bits = new bool[Mathf.Min((int)flag.flagCount, 64)];
            for (int i = 0; i < bits.Length; i++) bits[i] = flag.GetBit((uint)i);

            var old = _roomBits;
            bool first = old == null || old.Length != bits.Length;
            var changed = first ? new List<int>() : Enumerable.Range(0, bits.Length).Where(i => bits[i] != old[i]).ToList();
            if (!first && changed.Count == 0) return;
            _roomBits = bits;

            // The room just entered tells which bit is whose, as long as the player
            // really stands in it.
            int entered = controller.prevGimmickID;
            int offset = changed.Count == 1 ? entered - changed[0] : _roomBitBase;
            if (offset != _roomBitBase && (offset == 0 || offset == _puzzleRooms.Min(r => r.Id))
                && FieldState.TryGetControlPosition(out Vector3 player) && RoomAt(player)?.Id == entered)
            {
                DebugLogger.LogState($"NAV:ROOM bit 0 is room ID {offset}, not {_roomBitBase}.");
                _roomBitBase = offset;
            }
            foreach (var room in _puzzleRooms)
            {
                int bit = room.Id - _roomBitBase;
                room.Red = bit >= 0 && bit < bits.Length && bits[bit];
            }
            DebugLogger.LogState($"NAV:ROOM panels {string.Concat(bits.Select(b => b ? '1' : '0'))}, " +
                $"changed [{string.Join(",", changed)}], entered ID {entered}, first read={first}.");
            if (first || changed.Count > 1) LogRoomObjects(fm);
            if (!first) AnnounceRoomChange(changed);
        }

        private void AnnounceRoomChange(List<int> changed)
        {
            int red = _puzzleRooms.Count(r => r.Red);
            var room = changed.Count == 1 ? _puzzleRooms.Find(r => r.Id - _roomBitBase == changed[0]) : null;
            if (room == null)
            {
                ScreenReader.Say(Loc.Get("room_reset", red, _puzzleRooms.Count), interrupt: false);
                return;
            }

            var parts = new List<string>
            {
                Loc.Get(room.Red ? "room_turned_red" : "room_turned_yellow", RoomName(room), red, _puzzleRooms.Count),
            };
            // The colours of the rooms next door, so the next step can be chosen
            // without opening the list.
            if (_roomGrid && red < _puzzleRooms.Count)
            {
                RoomAxes(out Vector3 north, out Vector3 east);
                var yellow = new[] { (north, "nav_dir_n"), (east, "nav_dir_e"), (-north, "nav_dir_s"), (-east, "nav_dir_w") }
                    .Where(d => _puzzleRooms.Exists(r => !r.Red
                        && r.Col == room.Col + Mathf.RoundToInt(d.Item1.x)
                        && r.Row == room.Row + Mathf.RoundToInt(d.Item1.z)))
                    .Select(d => Loc.Get(d.Item2)).ToList();
                parts.Add(yellow.Count == 0
                    ? Loc.Get("room_next_none")
                    : Loc.Get("room_next_yellow", string.Join(", ", yellow)));
            }
            ScreenReader.Say(string.Join(" ", parts), interrupt: false);
        }

        /// <summary>Debug log only: the live room objects and the colours of their panels.</summary>
        private static void LogRoomObjects(FieldManager fm)
        {
            if (!DebugLogger.Enabled) return;
            var list = fm.FieldGimmickManager?.FieldGimmickList;
            for (int i = 0; list != null && i < list.Count; i++)
            {
                var room = list[i]?.TryCast<FieldGimmick13>();
                if (room == null) continue;
                var materials = new List<string>();
                var panel = room.PanelObject;
                if (panel != null) WarpMaze.AddMaterials(panel.gameObject, materials);
                DebugLogger.LogState($"NAV:ROOM live id={room.GimmickID} pos={room.transform.position} " +
                    $"panel={(panel == null ? "none" : panel.transform.position.ToString())} {string.Join(" ", materials)}");
            }
        }

        #endregion

        #region List

        private static string RoomName(PuzzleRoom room) => Loc.Get("room_n", room.Number);

        /// <summary>Adds the rooms to Interactables. Must run after <see cref="NavigationListBuilder.BuildGimmicks"/>, which clears it.</summary>
        internal void BuildPuzzleRooms(Vector3 playerPos)
        {
            if (_puzzleRooms.Count == 0) return;
            var here = RoomAt(playerPos) ?? NearestRoom(playerPos);
            var items = new List<NavItem>();
            foreach (var room in _puzzleRooms)
            {
                Vector3 target = RoomTarget(room);
                var label = new List<string>
                {
                    RoomName(room),
                    room == here ? Loc.Get("room_here") : RoomWay(here, room),
                    Loc.Get(room.Red ? "room_red" : "room_yellow"),
                };
                if (IsNextDoor(here, room) && !TryCleanRoomRoute(playerPos, room, out _, out _))
                    label.Add(Loc.Get("room_not_direct"));
                items.Add(new NavItem
                {
                    Kind         = InteractableKind.FloorPanel,
                    Label        = string.Join(", ", label),
                    ArrivalLabel = RoomName(room),
                    Position     = target,
                    Distance     = Vector3.Distance(playerPos, target),
                    Identity     = "room:" + room.Id,
                });
                DebugLogger.LogState($"NAV:ROOM id {room.Id} col {room.Col} row {room.Row} target {target}: {items[items.Count - 1].Label}");
            }
            _ctx.Builder.SortAndFilterUnreachable(items, playerPos, keepUnreachable: true);
            _ctx.Categories[CAT_INTERACTABLE].AddRange(items);
        }

        /// <summary>The way in rooms: "North", or "2 North, 1 East".</summary>
        private string RoomWay(PuzzleRoom from, PuzzleRoom to)
        {
            if (!_roomGrid) return GetCompassDirection(from.Centre, to.Centre);
            RoomAxes(out Vector3 northAxis, out Vector3 eastAxis);
            var steps = new Vector3(to.Col - from.Col, 0f, to.Row - from.Row);
            int north = Mathf.RoundToInt(Vector3.Dot(steps, northAxis));
            int east  = Mathf.RoundToInt(Vector3.Dot(steps, eastAxis));
            string northWord = Loc.Get(north > 0 ? "nav_dir_n" : "nav_dir_s");
            string eastWord  = Loc.Get(east > 0 ? "nav_dir_e" : "nav_dir_w");
            if (Mathf.Abs(north) + Mathf.Abs(east) == 1) return north != 0 ? northWord : eastWord;

            var parts = new List<string>();
            if (north != 0) parts.Add(Loc.Get("room_steps", Mathf.Abs(north), northWord));
            if (east != 0)  parts.Add(Loc.Get("room_steps", Mathf.Abs(east), eastWord));
            return string.Join(", ", parts);
        }

        private bool IsNextDoor(PuzzleRoom a, PuzzleRoom b) =>
            _roomGrid && Mathf.Abs(a.Col - b.Col) + Mathf.Abs(a.Row - b.Row) == 1;

        #endregion

        #region Routes

        /// <summary>The room whose box holds a point, or null.</summary>
        private PuzzleRoom RoomAt(Vector3 p) => _puzzleRooms.Find(r =>
        {
            Vector3 local = Quaternion.Euler(0f, -r.Yaw, 0f) * (p - r.Centre);
            return Mathf.Abs(local.x) <= r.Size.x * 0.5f && Mathf.Abs(local.z) <= r.Size.z * 0.5f;
        });

        private PuzzleRoom NearestRoom(Vector3 p) =>
            _puzzleRooms.OrderBy(r => HorizontalDistance(p, r.Centre)).First();

        /// <summary>The walkable spot nearest a room's centre, inside the room.</summary>
        private Vector3 RoomTarget(PuzzleRoom room)
        {
            if (room.Target.HasValue) return room.Target.Value;
            if (!NavMesh.SamplePosition(room.Centre, out NavMeshHit hit, RoomTargetSnap, NavMesh.AllAreas)
                || RoomAt(hit.position) != room)
                return room.Centre;
            room.Target = hit.position;
            return hit.position;
        }

        /// <summary>
        /// Route to a chosen room next door that touches no third room, for when the
        /// shortest one would cut through it and change its panel. False when the
        /// normal route is fine or there is no better one.
        /// </summary>
        internal bool TryRoomRoute(Vector3 playerPos, Vector3 targetPos, out Vector3[] corners)
        {
            corners = null;
            if (_puzzleRooms.Count == 0) return false;
            var room = _puzzleRooms.Find(r => r.Target.HasValue && HorizontalDistance(r.Target.Value, targetPos) < 0.1f);
            if (room == null || !IsNextDoor(RoomAt(playerPos) ?? NearestRoom(playerPos), room)) return false;
            return TryCleanRoomRoute(playerPos, room, out corners, out bool detour) && detour;
        }

        /// <summary>
        /// Looks for a route that stays in the player's room and the target room:
        /// the shortest one first, then through a point on the border between them.
        /// </summary>
        private bool TryCleanRoomRoute(Vector3 playerPos, PuzzleRoom to, out Vector3[] corners, out bool detour)
        {
            detour = false;
            var from = RoomAt(playerPos) ?? NearestRoom(playerPos);
            Vector3 target = RoomTarget(to);
            if (TryRoomLeg(playerPos, target, from, to, out corners)) return true;

            detour = true;
            Vector3 border = (from.Centre + to.Centre) * 0.5f;
            Vector3 across = Vector3.Cross(Vector3.up, (to.Centre - from.Centre).normalized);
            foreach (float offset in _roomCrossingOffsets)
            {
                if (!NavMesh.SamplePosition(border + across * offset, out NavMeshHit hit, 3f, NavMesh.AllAreas)) continue;
                if (!TryRoomLeg(playerPos, hit.position, from, to, out var first)
                    || !TryRoomLeg(hit.position, target, from, to, out var second)) continue;
                corners = first.Concat(second.Skip(1)).ToArray();
                return true;
            }
            return false;
        }

        /// <summary>A complete NavMesh path that enters no room but the two given.</summary>
        private bool TryRoomLeg(Vector3 start, Vector3 end, PuzzleRoom from, PuzzleRoom to, out Vector3[] corners)
        {
            corners = null;
            _roomPath ??= new NavMeshPath();
            if (!_ctx.Paths.TryFindCompletePath(start, end, _roomPath)) return false;
            var path = NavMeshPaths.CopyCorners(_roomPath);
            for (int i = 0; i + 1 < path.Length; i++)
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(path[i], path[i + 1])));
                for (int s = 0; s <= steps; s++)
                {
                    var room = RoomAt(Vector3.Lerp(path[i], path[i + 1], (float)s / steps));
                    if (room != null && room != from && room != to) return false;
                }
            }
            corners = path;
            return true;
        }

        #endregion

        #endregion
    }
}
