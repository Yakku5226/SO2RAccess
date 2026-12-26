using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    internal sealed partial class DoorNetwork
    {
        // Maze of Tribulations B5, 2026-12-24 (log logs/2026-12-24_refactor_user_test.log):
        // 'onewaydoor' is an automatic FieldDoor with isOneWay set. It opens for a player on the side
        // its forward axis points to and never from the other side (measured with the test robot:
        // tests\selftest\probe-doors.txt). The NavMesh runs through it, so walks pushed against its back.
        //
        // It is a wall only for someone who would have to pass it from behind. That is the case when the
        // way to its back is shorter than the way to its front: then the shortest way to the front leads
        // through the door itself.
        //
        // The NavMesh ways are not exactly the shortest and change by several metres when a door is carved
        // out. On B7 (log 2026-12-25 11:09) the ways to both sides were 166-173 m and 170 m, and the door
        // flipped between wall and way several times a second. So a door that is a wall opens only when
        // its front is clearly nearer: with both sides about equally far nobody needs to pass it.

        /// <summary>The way to the front must be this much longer than to the back for a wall (m).</summary>
        private const float OneWayLengthSlack = 1f;

        /// <summary>A door that is a wall opens only when its front is this much nearer than its back (m).</summary>
        private const float OneWayOpenMargin = 10f;

        /// <summary>Door key → size of its closed leaves; a door that stands open has no usable colliders.</summary>
        private readonly Dictionary<string, Vector3> _oneWaySizes = new Dictionary<string, Vector3>();

        /// <summary>Door key → was it a wall at the last read.</summary>
        private readonly Dictionary<string, bool> _oneWayBlocked = new Dictionary<string, bool>();

        private NavMeshPath _oneWayPath;

        private static string OneWayKey(FieldDoor door) =>
            "oneway:" + NavigationListBuilder.PositionKey(door.transform.position);

        /// <summary>Adds the map's one-way doors. Called on every poll.</summary>
        private void ReadOneWayDoors(FieldManager fm)
        {
            var list = fm.FieldDoorList;
            for (int i = 0; list != null && i < list.Count; i++)
            {
                var live = list[i];
                if (live != null && live.isOneWay) AddOneWayDoor(fm, live);
            }
        }

        private void AddOneWayDoor(FieldManager fm, FieldDoor live)
        {
            string key = OneWayKey(live);
            Vector3 centre = live.transform.position;
            Vector3 forward = live.transform.forward;
            float yaw = live.transform.eulerAngles.y;
            bool open = live.doorState == FieldDoor.State.Open;
            if (!open && !_oneWaySizes.ContainsKey(key) && TryLeafSize(live, out Vector3 leaves))
                _oneWaySizes[key] = leaves;

            var door = new ColourDoor { Key = key, Position = centre, Shortcut = true, OneWay = true };
            door.Wall = new PuzzleWalls.PuzzleWall { Name = key, Centre = centre, Rotation = Quaternion.Euler(0f, yaw, 0f) };
            ColourDoors.Add(door);

            if (!_oneWaySizes.TryGetValue(key, out Vector3 size))
            {
                door.Detail = $"one-way '{live.name}' leaves not measured yet, no wall";
                return;
            }
            bool alongX = Mathf.Abs(forward.x) > Mathf.Abs(forward.z);
            float thick = alongX ? size.x : size.z, wide = alongX ? size.z : size.x;
            var sides = FindColourDoorSides(door, yaw, thick * 0.5f + DoorwaySideMargin);
            // Side A lies in front when the doorway was found along the door's own axis.
            if (sides == null || Vector3.Dot(sides.A - sides.B, forward) <= 0f)
            {
                door.Detail = $"one-way '{live.name}' doorway not found, no wall";
                return;
            }

            bool known = _oneWayBlocked.TryGetValue(key, out bool blocked);
            float toFront = -1f, toBack = -1f;
            var player = fm.GetControlPlayer();
            if (player != null)
            {
                Vector3 at = player.transform.position;
                if (!known) blocked = Vector3.Dot(at - centre, forward) < 0f;
                toFront = OneWayPathLength(at, sides.A);
                toBack  = OneWayPathLength(at, sides.B);
                if (toBack >= 0f && (toFront < 0f || toFront > toBack + OneWayLengthSlack)) blocked = true;
                else if (toFront >= 0f && (toBack < 0f
                    || toBack > toFront + (known && blocked ? OneWayOpenMargin : OneWayLengthSlack))) blocked = false;
                if (!known || _oneWayBlocked[key] != blocked)
                {
                    _oneWayBlocked[key] = blocked;
                    if (known) _ctx.ListForceRebuild = true;
                    DebugLogger.LogState(
                        $"NAV:DOOR11 one-way '{live.name}' at ({centre.x:F1},{centre.z:F1}): way to the front {toFront:F0} m, " +
                        $"to the back {toBack:F0} m (-1 = none), {(blocked ? "a wall from here" : "opens from here")}.");
                }
            }

            door.Locked = blocked && !open;
            door.Wall.Size = new Vector3(wide + LeverDoorCarveMargin, ColourDoorCarveHeight, PuzzleWalls.BarrierMinCarveThickness);
            door.Wall.HasBox = true;
            door.Wall.Closed = door.Locked;
            door.Detail = $"one-way '{live.name}' open={open} blocked={blocked}";
        }

        /// <summary>The space the closed leaves take up together.</summary>
        private static bool TryLeafSize(FieldDoor door, out Vector3 size)
        {
            size = Vector3.zero;
            var colliders = door.colliders;
            Bounds? all = null;
            for (int i = 0; colliders != null && i < colliders.Length; i++)
            {
                var leaf = colliders[i];
                if (leaf == null || !leaf.enabled || leaf.isTrigger || leaf.bounds.size.y < DoorwayMinBoxHeight) continue;
                var joined = all ?? leaf.bounds;
                joined.Encapsulate(leaf.bounds);
                all = joined;
            }
            if (all == null) return false;
            size = all.Value.size;
            return true;
        }

        /// <summary>Length of the complete NavMesh way between two points, -1 when there is none.</summary>
        private float OneWayPathLength(Vector3 from, Vector3 to)
        {
            if (!_ctx.Paths.SampleNavMeshFloorAware(from, out NavMeshHit start)) return -1f;
            _oneWayPath ??= new NavMeshPath();
            NavMesh.CalculatePath(start.position, to, NavMesh.AllAreas, _oneWayPath);
            if (_oneWayPath.status != NavMeshPathStatus.PathComplete) return -1f;
            var corners = NavMeshPaths.CopyCorners(_oneWayPath);
            float length = 0f;
            for (int i = 1; i < corners.Length; i++) length += HorizontalDistance(corners[i - 1], corners[i]);
            return length;
        }

        /// <summary>
        /// Where the row of an automatic door leads: a one-way door that is a wall from here is
        /// approached in front of its face, every other door at its own place.
        /// </summary>
        internal Vector3 AutomaticDoorTarget(FieldDoor door, Vector3 playerPos)
        {
            var known = door.isOneWay ? ColourDoors.Find(d => d.OneWay && d.Key == OneWayKey(door)) : null;
            return known != null && known.Locked
                ? _ctx.Walls.BarrierTarget(known.Wall, playerPos) : door.transform.position;
        }
    }
}
