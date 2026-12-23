using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Shortcut doors ("ev_shortcutdoor_NN", Phynal) and lever doors ("ev_leverdoor_NN", Maze of Tribulations)

        // Phynal 8F, 2026-12-22 (log logs/2026-12-22_phynal_8F_stuck.log): the
        // middle of ALL wall boxes under the marker lay in the free room 6 m from
        // the place where the player was stopped, so the door was called open.
        // Now every box is judged by itself: a box the NavMesh runs through at
        // body height stands in a doorway (the NavMesh ignores these doors).
        // The points where it does are remembered, because the NavMesh is gone
        // from the doorway as soon as it is carved; the door is closed for as
        // long as its boxes still cover those points.
        // Lever doors (Maze of Tribulations B1, log 2026-12-23_batch3_maze.log)
        // are built the same way and handled here too. Their leaves may swing out
        // over walkable floor, so they need every leaf in one doorway to be closed.

        /// <summary>Spacing of the test points inside a wall box (m).</summary>
        private const float DoorwaySampleStep = 0.5f;

        /// <summary>Most test points along one side of a box.</summary>
        private const int DoorwayMaxSamplesPerSide = 24;

        /// <summary>Vertical reach when looking for the NavMesh at a box's foot (m).</summary>
        private const float DoorwayFloorReach = 0.6f;

        /// <summary>A NavMesh point this close (horizontally) counts as being inside the box.</summary>
        private const float DoorwaySnapTolerance = 0.15f;

        /// <summary>Height above the floor at which a box must be solid to stop the player.</summary>
        private const float DoorwayBodyHeight = 0.8f;

        /// <summary>Fewer covered points than this is a wall edge touching the NavMesh, not a door.</summary>
        private const int DoorwayMinPoints = 2;

        /// <summary>Boxes closer than this belong to the same doorway (the two leaves of a door).</summary>
        private const float DoorwayJoinGap = 0.5f;

        /// <summary>A door counts as closed while at least this share of its doorway is covered.</summary>
        private const float DoorwayClosedShare = 0.5f;

        /// <summary>How far outside the door's faces its two approach points lie.</summary>
        private const float DoorwaySideMargin = 1.2f;

        /// <summary>
        /// Lower boxes are furniture, not doors: the marker on Phynal 8F also
        /// holds the switch's console (1.3 m high; the door leaves are 3.5 m).
        /// </summary>
        private const float DoorwayMinBoxHeight = 2f;

        /// <summary>
        /// After a battle the scene is loaded again with every shortcut door
        /// closed, and the game opens the used ones a moment later (0.2 s in the
        /// log of 2026-12-22). The state from before counts for this long (s).
        /// </summary>
        private const float ShortcutReloadHold = 1f;

        /// <summary>One doorway of a shortcut door, found while it was closed.</summary>
        private sealed class ShortcutDoorway
        {
            /// <summary>The walkable points the closed door stands on.</summary>
            public List<Vector3> Points = new List<Vector3>();
            /// <summary>Bounds of its boxes when it was found.</summary>
            public Bounds Bounds;
            /// <summary>Names of the door leaves its boxes belong to.</summary>
            public HashSet<string> Leaves = new HashSet<string>();
        }

        /// <summary>Marker name → its doorways, kept for the map visit.</summary>
        private readonly Dictionary<string, List<ShortcutDoorway>> _shortcutDoorways =
            new Dictionary<string, List<ShortcutDoorway>>();

        /// <summary>Door name → closed at the last trusted read, kept for the map visit.</summary>
        private readonly Dictionary<string, bool> _shortcutClosed = new Dictionary<string, bool>();
        private float _shortcutReloadedAt = float.NegativeInfinity;

        /// <summary>
        /// Adds the map's shortcut doors. The scene is searched only when a list
        /// is built (<paramref name="search"/>) or the known objects are gone (a
        /// battle reloads the scene), never on every poll. A marker without a
        /// blocked doorway is listed as open and looked at again on each search.
        /// </summary>
        private void ReadShortcutDoors(FieldmapID map, bool search)
        {
            bool reloaded = _shortcutMarkers.Exists(m => m == null);
            if (reloaded) _shortcutReloadedAt = Time.unscaledTime;
            if (search || reloaded)
            {
                _shortcutMarkers.Clear();
                var found = UnityEngine.Object.FindObjectsOfType<EventObjectMarker>();
                for (int i = 0; found != null && i < found.Length; i++)
                    if (found[i] != null && (IsLeverDoor(found[i].name) || IsMazeDoor(map, found[i].name)
                        || found[i].name.StartsWith(ShortcutDoorPrefix, StringComparison.Ordinal)))
                        _shortcutMarkers.Add(found[i].transform);
                AddUnmarkedLeverDoors(map);
            }

            foreach (var marker in _shortcutMarkers)
            {
                if (marker == null) continue;
                string name = marker.name;
                var boxes = ShortcutWallBoxes(marker);
                if (!_shortcutDoorways.TryGetValue(name, out var doorways) && search)
                {
                    doorways = FindShortcutDoorways(name, boxes);
                    if (IsLeafDoor(name)) KeepWholeDoorways(name, doorways, boxes);
                    if (doorways.Count > 0) _shortcutDoorways[name] = doorways;
                }

                if (doorways == null || doorways.Count == 0)
                {
                    AddOpenShortcutDoor(name, boxes, search);
                    continue;
                }
                for (int i = 0; i < doorways.Count; i++)
                    AddShortcutDoorway(i == 0 ? name : $"{name}#{i + 1}", doorways[i], boxes);
            }
        }

        private static bool IsLeverDoor(string name) => name.StartsWith(LeverDoorPrefix, StringComparison.Ordinal);

        /// <summary>A door of the maze that opens without a lever.</summary>
        private static bool IsMazeDoor(FieldmapID map, string name) =>
            name.StartsWith(MazeDoorPrefix, StringComparison.Ordinal)
            && map.ToString().StartsWith(LeverDoorMaps, StringComparison.Ordinal);

        /// <summary>A door whose leaves swing out, so all of them must stand in the doorway to close it.</summary>
        private static bool IsLeafDoor(string name) =>
            IsLeverDoor(name) || name.StartsWith(MazeDoorPrefix, StringComparison.Ordinal);

        /// <summary>
        /// Looks for the maze's lever doors by name when none carries an
        /// <see cref="EventObjectMarker"/> (not yet proven that they do).
        /// </summary>
        private void AddUnmarkedLeverDoors(FieldmapID map)
        {
            if (!map.ToString().StartsWith(LeverDoorMaps, StringComparison.Ordinal)
                || _shortcutMarkers.Exists(m => IsLeverDoor(m.name))) return;
            for (int n = 1; n <= LeverDoorMaxNumber; n++)
            {
                var door = GameObject.Find($"{LeverDoorPrefix}_{n:D2}");
                if (door == null) continue;
                _shortcutMarkers.Add(door.transform);
                DebugLogger.LogState($"NAV:DOOR11 '{door.name}' found by name, it has no event marker.");
            }
        }

        /// <summary>The leaf a box belongs to ("LeftDoor"), null for other parts of the door.</summary>
        private static string LeafOf(BoxCollider box)
        {
            for (var t = box.transform; t != null; t = t.parent)
            {
                if (IsLeafDoor(t.name)) return null;
                if (t.name.EndsWith("Door", StringComparison.Ordinal)) return t.name;
            }
            return null;
        }

        /// <summary>
        /// Drops doorways that do not hold every leaf of the door: leaves that
        /// swung open stand apart, on floor that is free to walk around them.
        /// </summary>
        private static void KeepWholeDoorways(string name, List<ShortcutDoorway> doorways, List<BoxCollider> boxes)
        {
            var leaves = new HashSet<string>();
            foreach (var box in boxes)
            {
                string leaf = LeafOf(box);
                if (leaf != null) leaves.Add(leaf);
            }
            int dropped = doorways.RemoveAll(d => !leaves.IsSubsetOf(d.Leaves));
            if (dropped > 0)
                DebugLogger.LogState(
                    $"NAV:DOOR11 '{name}': {dropped} place(s) without all of [{string.Join(", ", leaves)}], leaves stand open.");
        }

        /// <summary>The marker's door-high solid boxes on the wall layer that are switched on.</summary>
        private static List<BoxCollider> ShortcutWallBoxes(Transform marker)
        {
            var result = new List<BoxCollider>();
            var boxes = marker.GetComponentsInChildren<BoxCollider>(true);
            for (int i = 0; boxes != null && i < boxes.Length; i++)
            {
                var box = boxes[i];
                if (box == null || box.isTrigger || !box.enabled || !box.gameObject.activeInHierarchy
                    || box.gameObject.layer != PuzzleWalls.BarrierWallLayer
                    || box.bounds.size.y < DoorwayMinBoxHeight) continue;
                result.Add(box);
            }
            return result;
        }

        /// <summary>Finds the boxes standing on walkable floor and joins neighbours into doorways.</summary>
        private static List<ShortcutDoorway> FindShortcutDoorways(string name, List<BoxCollider> boxes)
        {
            var doorways = new List<ShortcutDoorway>();
            foreach (var box in boxes)
            {
                var bounds = box.bounds;
                var points = WalkablePointsInside(box, bounds);
                DebugLogger.LogState(
                    $"NAV:DOOR11 shortcut '{name}' box '{box.name}' " +
                    $"x=[{bounds.min.x:F1},{bounds.max.x:F1}] y=[{bounds.min.y:F1},{bounds.max.y:F1}] " +
                    $"z=[{bounds.min.z:F1},{bounds.max.z:F1}] walkable points inside={points.Count}");
                if (points.Count < DoorwayMinPoints) continue;

                var joined = new ShortcutDoorway { Points = points, Bounds = bounds };
                string ownLeaf = LeafOf(box);
                if (ownLeaf != null) joined.Leaves.Add(ownLeaf);
                for (int i = doorways.Count - 1; i >= 0; i--)
                {
                    var near = doorways[i].Bounds;
                    near.Expand(DoorwayJoinGap * 2f);
                    if (!near.Intersects(joined.Bounds)) continue;
                    joined.Points.AddRange(doorways[i].Points);
                    joined.Bounds.Encapsulate(doorways[i].Bounds);
                    joined.Leaves.UnionWith(doorways[i].Leaves);
                    doorways.RemoveAt(i);
                }
                doorways.Add(joined);
            }
            // The order must not depend on the order of the colliders.
            doorways.Sort((a, b) =>
            {
                int byX = a.Bounds.center.x.CompareTo(b.Bounds.center.x);
                return byX != 0 ? byX : a.Bounds.center.z.CompareTo(b.Bounds.center.z);
            });
            return doorways;
        }

        /// <summary>NavMesh points at the foot of a box where the box is solid at body height.</summary>
        private static List<Vector3> WalkablePointsInside(BoxCollider box, Bounds bounds)
        {
            var points = new List<Vector3>();
            int nx = Mathf.Clamp(Mathf.CeilToInt(bounds.size.x / DoorwaySampleStep), 1, DoorwayMaxSamplesPerSide);
            int nz = Mathf.Clamp(Mathf.CeilToInt(bounds.size.z / DoorwaySampleStep), 1, DoorwayMaxSamplesPerSide);
            for (int ix = 0; ix < nx; ix++)
            for (int iz = 0; iz < nz; iz++)
            {
                var at = new Vector3(bounds.min.x + bounds.size.x * (ix + 0.5f) / nx, bounds.min.y,
                                     bounds.min.z + bounds.size.z * (iz + 0.5f) / nz);
                if (!NavMesh.SamplePosition(at, out NavMeshHit hit, DoorwayFloorReach, NavMesh.AllAreas)
                    || HorizontalDistance(hit.position, at) > DoorwaySnapTolerance) continue;
                var floor = new Vector3(at.x, hit.position.y, at.z);
                if (BoxCoversFloorPoint(box, floor)) points.Add(floor);
            }
            return points;
        }

        /// <summary>True when the box is solid at body height above this floor point.</summary>
        private static bool BoxCoversFloorPoint(BoxCollider box, Vector3 floor)
        {
            Vector3 local = box.transform.InverseTransformPoint(floor + Vector3.up * DoorwayBodyHeight) - box.center;
            Vector3 half = box.size * 0.5f;
            return Mathf.Abs(local.x) <= Mathf.Abs(half.x)
                && Mathf.Abs(local.y) <= Mathf.Abs(half.y)
                && Mathf.Abs(local.z) <= Mathf.Abs(half.z);
        }

        /// <summary>Adds one doorway as a door: closed, and a wall, while its boxes still cover it.</summary>
        private void AddShortcutDoorway(string name, ShortcutDoorway doorway, List<BoxCollider> boxes)
        {
            int covered = 0;
            foreach (var point in doorway.Points)
                if (boxes.Exists(box => BoxCoversFloorPoint(box, point))) covered++;
            bool closed = covered >= doorway.Points.Count * DoorwayClosedShare;
            bool held = Time.unscaledTime - _shortcutReloadedAt < ShortcutReloadHold
                        && _shortcutClosed.TryGetValue(name, out bool before) && before != closed;
            if (held) closed = !closed;
            else _shortcutClosed[name] = closed;

            var b = doorway.Bounds;
            var centre = new Vector3(b.center.x, doorway.Points[0].y, b.center.z);
            // The way through a door runs across its thin side.
            bool thinX = b.size.x <= b.size.z;
            float thick = thinX ? b.size.x : b.size.z;
            float wide  = thinX ? b.size.z : b.size.x;
            float yaw   = thinX ? 90f : 0f;

            var door = new ColourDoor
            {
                Key = "shortcut:" + name, Position = centre, Shortcut = true, Locked = closed,
                Lever = IsLeverDoor(name),
            };
            var sides = FindColourDoorSides(door, yaw, thick * 0.5f + DoorwaySideMargin);
            // The lever stands right beside its door: carve no further than needed.
            float carveWidth = IsLeafDoor(name) ? wide + LeverDoorCarveMargin : Mathf.Max(wide, ColourDoorCarveWidth);
            door.Wall = new PuzzleWalls.PuzzleWall
            {
                Name     = door.Key,
                Centre   = centre,
                Rotation = Quaternion.Euler(0f, yaw, 0f),
                Size     = new Vector3(carveWidth, ColourDoorCarveHeight, PuzzleWalls.BarrierMinCarveThickness),
                HasBox   = true,
                Closed   = closed,
            };
            door.Detail =
                $"shortcut '{name}' centre=({centre.x:F1},{centre.y:F1},{centre.z:F1}) size=({b.size.x:F1},{b.size.z:F1}) " +
                $"covered={covered}/{doorway.Points.Count} " +
                (sides == null ? "sides=none" : $"sides=({sides.A.x:F1},{sides.A.z:F1})/({sides.B.x:F1},{sides.B.z:F1})") +
                $" wall={closed}{(held ? " (state from before the scene reload)" : "")}";
            _colourDoors.Add(door);
        }

        /// <summary>Lists a marker none of whose boxes stands in a walkable place: an open door.</summary>
        private void AddOpenShortcutDoor(string name, List<BoxCollider> boxes, bool search)
        {
            if (!_shortcutCentres.TryGetValue(name, out Vector3 centre))
            {
                if (!search) return;
                if (boxes.Count == 0)
                {
                    DebugLogger.LogState($"NAV:DOOR11 shortcut '{name}' has no wall collider yet.");
                    return;
                }
                var all = boxes[0].bounds;
                foreach (var box in boxes) all.Encapsulate(box.bounds);
                centre = new Vector3(all.center.x, all.min.y, all.center.z);
                _shortcutCentres[name] = centre;
            }
            string key = "shortcut:" + name;
            _colourDoors.Add(new ColourDoor
            {
                Key      = key,
                Position = centre,
                Shortcut = true,
                Lever    = IsLeverDoor(name),
                Wall     = new PuzzleWalls.PuzzleWall { Name = key, Centre = centre, Rotation = Quaternion.identity },
                Detail   = $"shortcut '{name}' centre=({centre.x:F1},{centre.y:F1},{centre.z:F1}) no box on walkable floor, taken as open",
            });
        }

        #endregion

        #region Stuck evidence

        /// <summary>How far ahead of a stuck player the blocking object is looked for (m).</summary>
        private const float StuckBlockerRange = 2f;

        /// <summary>
        /// Debug log only: what stands in front of a player whose auto-walk made
        /// no progress, with its parents, so the log names the object to blame.
        /// </summary>
        private void LogStuckBlocker(Vector3 playerPos, Vector3 towards)
        {
            Vector3 dir = new Vector3(towards.x - playerPos.x, 0f, towards.z - playerPos.z);
            if (dir.sqrMagnitude < 0.0001f) return;
            dir.Normalize();
            var hits = Physics.RaycastAll(playerPos + Vector3.up * DoorwayBodyHeight, dir, StuckBlockerRange,
                ~0, QueryTriggerInteraction.Ignore);
            int count = hits?.Length ?? 0;
            DebugLogger.LogState(
                $"NAV:STUCK at ({playerPos.x:F1},{playerPos.y:F1},{playerPos.z:F1}) heading ({dir.x:F2},{dir.z:F2}): {count} solid hit(s) ahead.");
            for (int i = 0; i < count; i++)
            {
                var col = hits[i].collider;
                if (col == null) continue;
                var chain = new List<string>();
                for (var t = col.transform; t != null; t = t.parent) chain.Add(t.name);
                DebugLogger.LogState(
                    $"NAV:STUCK blocker at {hits[i].distance:F1} m, layer {col.gameObject.layer}: {string.Join(" < ", chain)}");
            }
        }

        #endregion
    }
}
