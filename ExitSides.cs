using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>Which of two or three side-by-side exits to the same place an exit is.</summary>
    internal enum ExitSide
    {
        None = 0,
        Left,
        Center,
        Right
    }

    /// <summary>
    /// Tells apart exits that lead to the same map and would otherwise all read
    /// "Building entrance to X" (the Field of Wisdom hall has three doors into
    /// the labyrinth, the labyrinth three doors back; user report 2026-12-01).
    /// Works from the game's static exit tables, so it needs no loaded objects:
    /// <c>ParameterManager.GetMapjumpLayoutParameter(map)</c> (position,
    /// destination, arrival point) and <c>GetMapjumpParameter(map)</c> (type).
    ///
    /// Own geometry: the player looks at the group from the map's only other
    /// exit (the hall's town gate), so left and right are as seen walking in.
    /// Without another exit (the labyrinth), each exit takes the side of the
    /// door on the far side it leads back to — the door nearest its arrival
    /// point. Checked against the game's own names: the hall's −z door leads
    /// to the labyrinth door beside the sign "Stone_wisdom_left", the +z door
    /// to "Stone_wisdom_right" (log 2026-12-01).
    /// </summary>
    internal static class ExitSides
    {
        /// <summary>Furthest an arrival point may lie from "its" door on the far side (m).</summary>
        private const float CounterpartRadius = 10f;

        /// <summary>Side-by-side exits closer together than this (m, across the view) are not told apart.</summary>
        private const float MinSpread = 2f;

        private struct Exit
        {
            public MapjumpID  Id;
            public Vector3    Position;
            public FieldmapID Destination;
            public Vector3    Arrival;
            /// <summary>Warp panels, magic circles and lifts: not doors, never a viewpoint.</summary>
            public bool       IsWarp;
            public ExitSide   Side;
        }

        /// <summary>Static game data: per map, every exit with its side, computed once per session.</summary>
        private static readonly Dictionary<FieldmapID, List<Exit>> _cache = new Dictionary<FieldmapID, List<Exit>>();

        /// <summary>The side of one exit of <paramref name="map"/>; None when it has no siblings or no side.</summary>
        public static ExitSide SideOf(FieldmapID map, MapjumpID id)
        {
            foreach (var exit in Get(map))
                if (exit.Id == id) return exit.Side;
            return ExitSide.None;
        }

        /// <summary>
        /// The side of the exit nearest <paramref name="position"/> on
        /// <paramref name="map"/> within <paramref name="maxDistance"/> m, among
        /// exits that have one; None otherwise. Names a sign by its door.
        /// </summary>
        public static ExitSide SideNear(FieldmapID map, Vector3 position, float maxDistance)
        {
            ExitSide side = ExitSide.None;
            float best = maxDistance;
            foreach (var exit in Get(map))
            {
                if (exit.Side == ExitSide.None) continue;
                float d = FlatDistance(exit.Position, position);
                if (d >= best) continue;
                best = d;
                side = exit.Side;
            }
            return side;
        }

        private static List<Exit> Get(FieldmapID map)
        {
            if (_cache.TryGetValue(map, out var exits)) return exits;
            exits = Load(map);
            if (exits == null) return new List<Exit>();   // tables not ready: retry next time, do not cache
            AssignOwnSides(exits);
            InheritSides(map, exits);
            _cache[map] = exits;
            foreach (var e in exits)
                DebugLogger.LogGameValue("NAV:EXITSIDE",
                    $"{map} {e.Id} at ({e.Position.x:F1},{e.Position.z:F1}) → {e.Destination} warp={e.IsWarp} side={e.Side}");
            return exits;
        }

        /// <summary>Reads a map's exits from the static tables; null when the parameter manager is away.</summary>
        private static List<Exit> Load(FieldmapID map)
        {
            try
            {
                var pm = ParameterManager.Instance;
                if (pm == null) return null;

                var types = new Dictionary<MapjumpID, MapjumpType>();
                var table = pm.GetMapjumpParameter(map);
                for (int i = 0; table != null && i < table.Count; i++)
                    if (table[i] != null) types[table[i].MapjumpID] = table[i].MapjumpType;

                var exits = new List<Exit>();
                var layouts = pm.GetMapjumpLayoutParameter(map);
                for (int i = 0; layouts != null && i < layouts.Count; i++)
                {
                    var l = layouts[i];
                    if (l == null) continue;
                    types.TryGetValue(l.MapjumpID, out var type);
                    exits.Add(new Exit
                    {
                        Id          = l.MapjumpID,
                        Position    = l.Position,
                        Destination = l.ToFieldmapID,
                        Arrival     = l.ToPosition,
                        IsWarp      = type == MapjumpType.WARP_PANEL || type == MapjumpType.WARP_MAGIC_CIRCLE
                                      || type == MapjumpType.ELEVATOR,
                    });
                }
                return exits;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:EXITSIDE table read failed for {map}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Sides from the map's own layout: for each group of 2–3 doors to the
        /// same destination, seen from the map's ONE other door (the hall's
        /// town gate: you walk in there and face the doors). A map with several
        /// other doors (a town) has no single place the player looks from, so
        /// its doors keep the plain label rather than a left/right that could
        /// point the wrong way.
        /// </summary>
        private static void AssignOwnSides(List<Exit> exits)
        {
            foreach (var group in DoorGroups(exits))
            {
                var viewpoints = exits.FindAll(e => !e.IsWarp && e.Destination != exits[group[0]].Destination);
                if (viewpoints.Count != 1) continue;

                Vector3 eye = viewpoints[0].Position;
                Vector3 centre = Centroid(group.ConvertAll(i => exits[i].Position));
                Vector3 forward = centre - eye;
                forward.y = 0f;
                if (forward.sqrMagnitude < 1f) continue;
                forward.Normalize();
                // Unity is left-handed with y up: facing (x, z), right is (z, −x).
                Vector3 right = new Vector3(forward.z, 0f, -forward.x);

                group.Sort((a, b) => Vector3.Dot(exits[a].Position - centre, right)
                    .CompareTo(Vector3.Dot(exits[b].Position - centre, right)));
                float spread = Vector3.Dot(exits[group[group.Count - 1]].Position - exits[group[0]].Position, right);
                if (spread < MinSpread) continue;

                SetSide(exits, group[0], ExitSide.Left);
                SetSide(exits, group[group.Count - 1], ExitSide.Right);
                if (group.Count == 3) SetSide(exits, group[1], ExitSide.Center);
            }
        }

        /// <summary>
        /// Doors still without a side take the side of the door they lead back
        /// to: the far map's door to this map nearest their arrival point.
        /// The far map is read with its own geometry only (no chains).
        /// </summary>
        private static void InheritSides(FieldmapID map, List<Exit> exits)
        {
            foreach (var group in DoorGroups(exits))
            {
                foreach (int i in group)
                {
                    if (exits[i].Side != ExitSide.None) continue;
                    var far = Load(exits[i].Destination);
                    if (far == null) continue;
                    AssignOwnSides(far);

                    ExitSide side = ExitSide.None;
                    float best = CounterpartRadius;
                    foreach (var door in far)
                    {
                        if (door.IsWarp || door.Destination != map) continue;
                        float d = FlatDistance(door.Position, exits[i].Arrival);
                        if (d >= best) continue;
                        best = d;
                        side = door.Side;
                    }
                    SetSide(exits, i, side);
                }
            }
        }

        /// <summary>Index groups of 2–3 non-warp exits sharing a destination.</summary>
        private static List<List<int>> DoorGroups(List<Exit> exits)
        {
            var byDest = new Dictionary<FieldmapID, List<int>>();
            for (int i = 0; i < exits.Count; i++)
            {
                if (exits[i].IsWarp) continue;
                if (!byDest.TryGetValue(exits[i].Destination, out var list))
                {
                    list = new List<int>();
                    byDest[exits[i].Destination] = list;
                }
                list.Add(i);
            }
            var groups = new List<List<int>>();
            foreach (var list in byDest.Values)
                if (list.Count == 2 || list.Count == 3) groups.Add(list);
            return groups;
        }

        private static void SetSide(List<Exit> exits, int index, ExitSide side)
        {
            var e = exits[index];
            e.Side = side;
            exits[index] = e;
        }

        private static Vector3 Centroid(List<Vector3> points)
        {
            Vector3 sum = Vector3.zero;
            foreach (var p in points) sum += p;
            return sum / points.Count;
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
