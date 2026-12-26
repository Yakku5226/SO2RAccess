using Il2CppCommon;
using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    /// <summary>
    /// The floor map of the Maze of Tribulations B10: one panel per room. A stepped-on panel lights
    /// its room, a door opens when both rooms beside it are lit, and only five can be lit at a time.
    /// Speaks what a step did and lists the panels with place and state.
    /// </summary>
    /// <remarks>
    /// Fairness: place and light of the panels are in plain view, and a panel shows its colour when it
    /// lights up. So a colour is spoken only after that panel was lit; the way through never is.
    /// </remarks>
    internal sealed partial class PanelPathPuzzle
    {
        /// <summary>One panel of the floor map and the room it stands for.</summary>
        private sealed class PathPanel
        {
            /// <summary>The game's number, also the spoken one: row by row from the North West.</summary>
            public int     Id;
            public Vector3 Centre;
            public Vector3 Size;
            public float   Yaw;
            public FieldGimmick14RoomType Type;
            public bool    Lit;
            /// <summary>Start and goal are lit from the beginning and take none of the five.</summary>
            public bool    IsEnd => Type == FieldGimmick14RoomType.START || Type == FieldGimmick14RoomType.GOAL;
        }

        /// <summary>How many panels can be lit besides start and goal.</summary>
        private const int MaxLitPanels = 5;

        /// <summary>How often the panels are read (s).</summary>
        private const float PollInterval = 0.25f;

        /// <summary>
        /// How long a state may contradict the doors, or lose a lit panel, before it is believed (s).
        /// The scene is loaded again after a battle and is wrong for a moment.
        /// </summary>
        private const float SettleTime = 2f;

        /// <summary>Doors of this puzzle are called "ev_door_13_14" after the rooms they join.</summary>
        private const string DoorPrefix = "ev_door_";

        private readonly NavigationContext _ctx;
        private readonly List<PathPanel> _panels = new List<PathPanel>();
        /// <summary>Panels whose colour the player has been shown since the game was started.</summary>
        private readonly HashSet<int> _seenColours = new HashSet<int>();
        private FieldmapID _map = FieldmapID.INVALID;
        private float _nextPoll;
        private bool _readOnce;
        /// <summary>Panel number of bit 0 in the game's flags; checked against the doors on every change.</summary>
        private int _bitBase;
        private float _unsettledSince = -1f;

        /// <summary>Works on the shared navigation state in <paramref name="ctx"/>.</summary>
        public PanelPathPuzzle(NavigationContext ctx) => _ctx = ctx;

        /// <summary>True on a map with this puzzle.</summary>
        internal bool HasPuzzle => _panels.Count > 0;

        private int UsedCount => _panels.Count(p => p.Lit && !p.IsEnd);

        /// <summary>Called every frame the player is in control on a field map.</summary>
        internal void Track(FieldManager fm)
        {
            float now = Time.unscaledTime;
            if (now < _nextPoll) return;
            _nextPoll = now + PollInterval;
            Refresh(fm);
        }

        /// <summary>Loads the panels on a new map, then reads them and speaks what changed.</summary>
        internal void Refresh(FieldManager fm)
        {
            try
            {
                FieldmapID map = fm.currentFieldmapID;
                if (map != _map)
                {
                    _panels.Clear();
                    _walkable = null;
                    _readOnce = false;
                    _unsettledSince = -1f;
                    _map = map;
                    if (!fm.IsWorldmap()) LoadPanels(map);
                }
                if (HasPuzzle) ReadPanels(fm);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:PANEL read failed: {ex.Message}");
            }
        }

        private void LoadPanels(FieldmapID map)
        {
            var table = ParameterManager.Instance?.GetGimmick14ColParameterList(map);
            if (table == null || table.Count == 0) return;
            for (int i = 0; i < table.Count; i++)
            {
                var row = table[i];
                if (row == null) continue;
                DebugLogger.LogState($"NAV:PANEL table id={row.GimmickID} type={row.RoomType} panel='{row.PanelName}' " +
                    $"pos={row.PanelColPosition} size={row.PanelColSize} yaw={row.PanelColDirection:F0} " +
                    $"room={row.ColPosition} flag={row.ScenarioFlag}");
                if (row.PanelColSize.x <= 0f || _panels.Exists(p => p.Id == row.GimmickID)) continue;
                _panels.Add(new PathPanel
                {
                    Id = row.GimmickID, Type = row.RoomType, Centre = row.PanelColPosition,
                    Size = row.PanelColSize, Yaw = row.PanelColDirection,
                });
            }
            var setup = ParameterManager.Instance.GetGimmick14Parameter(map);
            DebugLogger.LogState($"NAV:PANEL {map}: {_panels.Count} panels, reset from {setup?.ResetFromFieldmapID}, " +
                $"treasure door '{setup?.TreasureDoorName}'.");
        }

        #region State

        private void ReadPanels(FieldManager fm)
        {
            var manager = fm.FieldGimmickManager;
            var flag = manager?.fieldGimmick14Controller?.passingFlag;
            var list = manager?.FieldGimmickList;
            if (flag == null || list == null) return;

            var doors = new List<(int A, int B, bool Open)>();
            for (int i = 0; i < list.Count; i++)
            {
                var door = list[i]?.TryCast<FieldGimmick14Door>();
                var rooms = door?.OpenGimmickIDs;
                if (rooms != null && rooms.Length >= 2) doors.Add((rooms[0], rooms[1], door.isOpened));
            }
            if (doors.Count == 0) return; // the scene is still loading

            var bits = new bool[Mathf.Min((int)flag.flagCount, 64)];
            for (int i = 0; i < bits.Length; i++) bits[i] = flag.GetBit((uint)i);

            // Whether bit 0 belongs to panel 0 or 1 is not known; the doors tell.
            HashSet<int> LitWith(int bitBase) => new HashSet<int>(_panels
                .Where(p => p.IsEnd || (p.Id - bitBase >= 0 && p.Id - bitBase < bits.Length && bits[p.Id - bitBase]))
                .Select(p => p.Id));
            int Mismatches(HashSet<int> lit) => doors.Count(d => d.Open != (lit.Contains(d.A) && lit.Contains(d.B)));

            var now = LitWith(_bitBase);
            int wrong = Mismatches(now);
            if (wrong > 0)
            {
                var other = LitWith(1 - _bitBase);
                int otherWrong = Mismatches(other);
                if (otherWrong < wrong)
                {
                    _bitBase = 1 - _bitBase;
                    DebugLogger.LogState($"NAV:PANEL bit 0 is panel {_bitBase}: {otherWrong} instead of {wrong} doors disagree.");
                    now = other;
                    wrong = otherWrong;
                }
            }

            bool lost = _readOnce && _panels.Exists(p => p.Lit && !now.Contains(p.Id));
            if (wrong > 0 || lost)
            {
                if (_unsettledSince < 0f) _unsettledSince = Time.unscaledTime;
                if (Time.unscaledTime - _unsettledSince < SettleTime) return;
            }
            else _unsettledSince = -1f;
            // The doors are what the player meets, so they win over flags that keep contradicting them.
            if (wrong > 0)
                now = new HashSet<int>(_panels.Where(p => p.IsEnd || doors.Exists(d => d.Open && (d.A == p.Id || d.B == p.Id)))
                    .Select(p => p.Id));

            var changed = _panels.Where(p => p.Lit != now.Contains(p.Id)).ToList();
            foreach (var panel in changed)
            {
                panel.Lit = !panel.Lit;
                if (panel.Lit) _seenColours.Add(panel.Id);
            }
            bool first = !_readOnce;
            _readOnce = true;
            if (!first && changed.Count == 0) return;

            LogState(fm, bits, doors.Count(d => d.Open), wrong, changed);
            _ctx.ListForceRebuild = true;
            if (!first) Announce(changed);
        }

        private void Announce(List<PathPanel> changed)
        {
            var parts = new List<string>();
            foreach (var panel in changed.Where(p => p.Lit && !p.IsEnd))
            {
                string colour = ColourName(panel);
                parts.Add(colour == null ? Loc.Get("panel_now_lit", PanelName(panel))
                                         : Loc.Get("panel_now_lit_colour", PanelName(panel), colour));
            }
            if (parts.Count == 0 && changed.TrueForAll(p => p.IsEnd)) return;
            int used = UsedCount;
            parts.Add(Loc.Get("panel_used", used, MaxLitPanels));
            if (used >= MaxLitPanels) parts.Add(Loc.Get("panel_all_used"));
            ScreenReader.Say(string.Join(" ", parts), interrupt: false);
        }

        /// <summary>The colour the panel shows when lit; null for start and goal.</summary>
        private static string ColourName(PathPanel panel)
        {
            switch (panel.Type)
            {
                case FieldGimmick14RoomType.NORMAL:      return Loc.Get("nav_colour_green");
                case FieldGimmick14RoomType.HP_DAMAGE:   return Loc.Get("nav_colour_yellow");
                case FieldGimmick14RoomType.HPMP_DAMAGE: return Loc.Get("nav_colour_red");
                default:                                 return null;
            }
        }

        /// <summary>Debug log only: flags, doors, position and the materials of the panels that changed.</summary>
        private static void LogState(FieldManager fm, bool[] bits, int openDoors, int wrong, List<PathPanel> changed)
        {
            if (!DebugLogger.Enabled) return;
            FieldState.TryGetControlPosition(out Vector3 player);
            DebugLogger.LogState($"NAV:PANEL flags {string.Concat(bits.Select(b => b ? '1' : '0'))}, {openDoors} doors open, " +
                $"{wrong} disagree, changed [{string.Join(",", changed.Select(p => p.Id))}], player ({player.x:F1},{player.z:F1}).");
            var list = fm.FieldGimmickManager.FieldGimmickList;
            for (int i = 0; i < list.Count; i++)
            {
                var live = list[i]?.TryCast<FieldGimmick14Panel>();
                if (live?.PanelObject == null) continue;
                var materials = new List<string>();
                WarpMaze.AddMaterials(live.PanelObject.gameObject, materials);
                DebugLogger.LogState($"NAV:PANEL live id={live.GimmickID} type={live.RoomType} {string.Join(" ", materials)}");
            }
        }

        #endregion

        #region List

        private static string PanelName(PathPanel panel) => Loc.Get("panel_n", panel.Id);

        /// <summary>"Door 13 to 14" for a door of this puzzle, from its object name; otherwise null.</summary>
        internal string DoorName(string key)
        {
            int at = HasPuzzle ? key.IndexOf(DoorPrefix, StringComparison.Ordinal) : -1;
            if (at < 0) return null;
            var rooms = key.Substring(at + DoorPrefix.Length).Split('_');
            return rooms.Length == 2 && int.TryParse(rooms[0], out int a) && int.TryParse(rooms[1], out int b)
                ? Loc.Get("panel_door", a, b) : null;
        }

        /// <summary>Adds the panels to Interactables. Must run after the builder that clears it.</summary>
        internal void BuildPanels(Vector3 playerPos)
        {
            if (!HasPuzzle) return;
            RoomPuzzle.RoomAxes(out Vector3 north, out Vector3 east);
            var rows = Lines(north);
            var cols = Lines(east);
            var items = new List<NavItem>();
            foreach (var panel in _panels)
            {
                var label = new List<string>
                {
                    PanelName(panel),
                    Loc.Get("panel_place", rows.IndexOf(Along(panel, north)) + 1, cols.IndexOf(Along(panel, east)) + 1),
                };
                if (Contains(panel, playerPos, 0f)) label.Add(Loc.Get("room_here"));
                if (panel.IsEnd) label.Add(Loc.Get(panel.Type == FieldGimmick14RoomType.START ? "panel_start" : "panel_goal"));
                string colour = _seenColours.Contains(panel.Id) ? ColourName(panel) : null;
                if (panel.Lit) label.Add(Loc.Get("panel_lit"));
                else label.Add(colour == null ? Loc.Get("panel_unlit") : Loc.Get("panel_unlit_seen", colour));
                if (panel.Lit && colour != null) label.Add(colour);
                items.Add(new NavItem
                {
                    Kind         = InteractableKind.FloorPanel,
                    Label        = string.Join(", ", label),
                    ArrivalLabel = PanelName(panel),
                    Position     = panel.Centre,
                    Distance     = Vector3.Distance(playerPos, panel.Centre),
                    Identity     = "pathpanel:" + panel.Id,
                });
            }
            _ctx.Builder.SortAndFilterUnreachable(items, playerPos, keepUnreachable: true);
            _ctx.Categories[CAT_INTERACTABLE].AddRange(items);
        }

        private static int Along(PathPanel panel, Vector3 axis) => Mathf.RoundToInt(Vector3.Dot(panel.Centre, axis));

        /// <summary>The positions of the rows (or columns) along an axis, in its direction.</summary>
        private List<int> Lines(Vector3 axis) => _panels.Select(p => Along(p, axis)).Distinct().OrderBy(v => v).ToList();

        #endregion
    }
}
