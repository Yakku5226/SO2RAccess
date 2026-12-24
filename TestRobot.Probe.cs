#if DEBUG
using Il2CppGame;
using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Steps that take a test save to a place it has not reached and record what is there.
    /// Nothing of it can be kept: saving is switched off for the whole run.
    /// </summary>
    public static partial class TestRobot
    {
        /// <summary>Changes the map the way the game's own exits do.</summary>
        private static IEnumerator GoTo(string map, Vector3 position)
        {
            var fm = FieldManager.Instance;
            var id = (FieldmapID)Enum.Parse(typeof(FieldmapID), map);
            bool started = id == FieldmapID.EXPEL || id == FieldmapID.NEDE
                ? fm.ChangeWorldmap((WorldmapID)Enum.Parse(typeof(WorldmapID), map), position, Vector3.forward)
                : fm.ChangeFieldmap(id, position, Vector3.forward);
            Log($"goto {map} ({position.x:F1},{position.y:F1},{position.z:F1}) accepted={started}");
            yield return new WaitForSecondsRealtime(2f);
            yield return WaitUntil(FieldState.IsFieldFree, 60f, "map not reached");
            yield return Settle();
            LogPlace();
        }

        /// <summary>Puts the player on another spot of the same map and lets the game run on.</summary>
        private static IEnumerator Place(Vector3 position)
        {
            var player = FieldManager.Instance?.GetControlPlayer();
            if (player == null) { _failure = "no player"; yield break; }
            player.transform.position = position;
            yield return new WaitForSecondsRealtime(1.5f);
            LogPlace();
        }

        private static void LogPlace()
        {
            FieldState.TryGetControlPosition(out Vector3 at);
            Log($"standing at ({at.x:F2},{at.y:F2},{at.z:F2})");
        }

        /// <summary>Logs every automatic door of the map with all its settings.</summary>
        private static void LogDoors()
        {
            var doors = FieldManager.Instance?.FieldDoorList;
            for (int i = 0; doors != null && i < doors.Count; i++)
            {
                var door = doors[i];
                if (door == null) continue;
                Vector3 p = door.transform.position, f = door.transform.forward;
                Log($"door '{door.name}' at ({p.x:F1},{p.y:F1},{p.z:F1}) forward=({f.x:F2},{f.z:F2}) " +
                    $"state={door.doorState} se={door.seType} oneWay={door.isOneWay} openDir={door.isOpenDir} " +
                    $"doubleSide={door.isOpenDoubleSide} distance={door.openDistance:F1} keepsCollision={door.isDontDisableCollision}");
                var colliders = door.colliders;
                for (int c = 0; colliders != null && c < colliders.Length; c++)
                {
                    if (colliders[c] == null) continue;
                    var b = colliders[c].bounds;
                    Log($"  collider '{colliders[c].name}' on={colliders[c].enabled} layer={colliders[c].gameObject.layer} " +
                        $"x=[{b.min.x:F1},{b.max.x:F1}] y=[{b.min.y:F1},{b.max.y:F1}] z=[{b.min.z:F1},{b.max.z:F1}]");
                }
            }
        }

        /// <summary>
        /// Puts the player at every entrance of the world map and asks the walk's check whether the place is
        /// closed in. Every town can be left on foot, so a "closed" needs an explanation.
        /// </summary>
        private static IEnumerator CheckEntrances(NavigationHandler navigation)
        {
            int open = 0, closed = 0;
            var done = new List<Vector3>();
            // A battle destroys the colliders: read all places first.
            var entrances = WorldmapMapjumps.CollectAll().Where(j => j.rings.Count > 0)
                .Select(j => (j.fieldmapID, j.position, j.rings[0].bounds.center)).ToList();
            foreach (var (map, position, centre) in entrances)
            {
                if (done.Exists(d => FlatGeometry.HorizontalDistance(d, centre) < 5f)) continue;
                done.Add(centre);
                Vector3? spot = null;
                for (float reach = 0f; reach <= 15f && spot == null; reach += 0.5f)
                for (int angle = 0; angle < 360 && spot == null; angle += 15)
                {
                    var at = centre + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * reach;
                    if (WorldmapPathfinder.IsWalkableWorld(at) && WorldmapPathfinder.GetRegionId(at) > 0) spot = at;
                }
                if (spot == null) { Log($"entrance {map}: no walkable place at ({centre.x:F0},{centre.z:F0})"); continue; }
                var player = FieldManager.Instance?.GetControlPlayer();
                if (player == null || !FieldState.IsFieldFree()) { yield return WaitUntil(FieldState.IsFieldFree, 40f, "field not free"); player = FieldManager.Instance.GetControlPlayer(); }
                float ground = WorldmapGridProbe.BakeGroundHeight(spot.Value.x, spot.Value.z, out bool ok);
                player.transform.position = new Vector3(spot.Value.x, ok ? ground : position.y, spot.Value.z);
                yield return new WaitForSecondsRealtime(1.2f);
                FieldState.TryGetControlPosition(out Vector3 stands);
                WorldmapWalker.PocketStops = new Dictionary<string, (int Count, Vector3 At)>();
                bool enclosed = navigation.IsEnclosedOnFoot(stands);
                if (enclosed)
                    foreach (var stop in WorldmapWalker.PocketStops.OrderByDescending(p => p.Value.Count).Take(8))
                        Log($"  stop {stop.Value.Count}x at ({stop.Value.At.x:F1},{stop.Value.At.y:F1},{stop.Value.At.z:F1}): {stop.Key}");
                WorldmapWalker.PocketStops = null;
                if (enclosed) closed++; else open++;
                Log($"entrance {map}: at ({stands.x:F1},{stands.y:F1},{stands.z:F1}) {(enclosed ? "CLOSED IN" : "open")}, grid region {WorldmapPathfinder.GetRegionId(spot.Value)}");
            }
            Log($"entrances: {open} open, {closed} closed in");
        }

        /// <summary>
        /// Draws floors around a point of a field map, one row per z. '.' no floor, 'n' floor with NavMesh, digit =
        /// floor without NavMesh at that depth (m) below the point; capitals N and letters a.. = the same under a wall.
        /// Then every NavMesh obstacle and collider in the square.
        /// </summary>
        private static void LogFloorMap(Vector3 at, float reach, float step)
        {
            for (float z = at.z + reach; z >= at.z - reach; z -= step)
            {
                var row = new System.Text.StringBuilder();
                for (float x = at.x - reach; x <= at.x + reach; x += step)
                {
                    if (!UnityEngine.Physics.Raycast(new Vector3(x, at.y + 1.5f, z), Vector3.down, out RaycastHit hit, 9f,
                            ~0, QueryTriggerInteraction.Ignore) || hit.collider == null) { row.Append('.'); continue; }
                    bool mesh = UnityEngine.AI.NavMesh.SamplePosition(hit.point, out var near, 0.4f, UnityEngine.AI.NavMesh.AllAreas);
                    row.Append(mesh ? (hit.point.y < at.y - 0.5f ? 'N' : 'n') : (char)('0' + Mathf.Clamp(Mathf.RoundToInt(at.y - hit.point.y), 0, 9)));
                }
                Log($"map z={z,7:F1} x={at.x - reach:F0}.. {row}");
            }
            foreach (var o in UnityEngine.Object.FindObjectsOfType<UnityEngine.AI.NavMeshObstacle>(true))
                if (FlatGeometry.HorizontalDistance(o.transform.position, at) < reach * 1.5f)
                    Log($"  obstacle {o.name} at {o.transform.position} on={o.isActiveAndEnabled} carve={o.carving} size={o.size} parent={o.transform.parent?.name}");
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Collider>(true))
            {
                if (c.bounds.size == Vector3.zero ? FlatGeometry.HorizontalDistance(c.transform.position, at) > reach
                    : Mathf.Abs(c.bounds.center.x - at.x) > reach + c.bounds.extents.x || Mathf.Abs(c.bounds.center.z - at.z) > reach + c.bounds.extents.z) continue;
                Log($"  collider L{c.gameObject.layer} on={c.enabled && c.gameObject.activeInHierarchy} trigger={c.isTrigger} min={c.bounds.min} max={c.bounds.max} at={c.transform.position} {BodySweep.ColliderChain(c)}");
            }
        }

        /// <summary>Switches an object of the map off, for example a door a story event would open.</summary>
        private static void HideObject(string name)
        {
            int hidden = 0;
            foreach (var t in UnityEngine.Object.FindObjectsOfType<Transform>())
                if (t.name == name) { t.gameObject.SetActive(false); hidden++; }
            Log($"hidden: {hidden} object(s) named {name}");
            if (hidden == 0) _failure = $"no object named {name}";
        }

        /// <summary>Logs what lies under a square around the player: the grid's own ground test and every collider below.</summary>
        private static void LogGround(float reach, float step)
        {
            FieldState.TryGetControlPosition(out Vector3 at);
            var seen = new HashSet<string>();
            int ground = 0, points = 0;
            for (float x = at.x - reach; x <= at.x + reach; x += step)
            for (float z = at.z - reach; z <= at.z + reach; z += step)
            {
                points++;
                float height = WorldmapGridProbe.BakeGroundHeight(x, z, out bool ok);
                if (ok) ground++;
                var hits = UnityEngine.Physics.RaycastAll(new Vector3(x, 200f, z), Vector3.down, 400f);
                for (int i = 0; hits != null && i < hits.Length; i++)
                {
                    var hit = hits[i].collider;
                    if (hit == null) continue;
                    string what = $"L{hit.gameObject.layer} {BodySweep.ColliderChain(hit)}";
                    if (seen.Add(what))
                        Log($"  under ({x:F0},{z:F0}): y={hits[i].point.y:F1} trigger={hit.isTrigger} grid test={(ok ? height.ToString("F1") : "none")} {what}");
                }
            }
            Log($"ground: {ground} of {points} points around ({at.x:F0},{at.z:F0}) within {reach:F0} m");
        }

        /// <summary>Logs the NavMesh way from the player to a point, with everything carved that is carved now.</summary>
        private static void LogRoute(Vector3 to)
        {
            FieldState.TryGetControlPosition(out Vector3 at);
            var path = new UnityEngine.AI.NavMeshPath();
            UnityEngine.AI.NavMesh.SamplePosition(at, out var a, 2f, UnityEngine.AI.NavMesh.AllAreas);
            UnityEngine.AI.NavMesh.SamplePosition(to, out var b, 2f, UnityEngine.AI.NavMesh.AllAreas);
            UnityEngine.AI.NavMesh.CalculatePath(a.position, b.position, UnityEngine.AI.NavMesh.AllAreas, path);
            var corners = new List<string>();
            foreach (var corner in NavMeshPaths.CopyCorners(path)) corners.Add($"({corner.x:F0},{corner.z:F0})");
            Log($"route to ({to.x:F0},{to.z:F0}): {path.status} {string.Join(" ", corners)}");
        }

        /// <summary>
        /// Walks a virtual body outwards from the player in all directions and logs how far it gets: the
        /// proof whether a place can be left on foot at all. Radius 0.5 is the game's own body.
        /// </summary>
        private static IEnumerator Flood(float radius, float step, int most, float climb)
        {
            FieldState.TryGetControlPosition(out Vector3 at);
            int mask = BodySweep.ResolveBodySweepMask(FieldManager.Instance.GetControlPlayer(), out string note) & ~(1 << 24);
            var seen = new HashSet<(int, int)> { (0, 0) };
            var open = new Queue<(int X, int Z, float Y)>();
            open.Enqueue((0, 0, at.y));
            var farthest = new (int X, int Z)[16];
            float minX = 0f, maxX = 0f, minZ = 0f, maxZ = 0f, frame = Time.realtimeSinceStartup;
            while (open.Count > 0 && seen.Count < most)
            {
                var (cx, cz, y) = open.Dequeue();
                var from = new Vector3(at.x + cx * step, y, at.z + cz * step);
                for (int d = 0; d < 8; d++)
                {
                    int nx = cx + (d < 3 ? 1 : d < 6 ? -1 : 0), nz = cz + (d == 6 ? 1 : d == 7 ? -1 : d % 3 - 1);
                    if (seen.Contains((nx, nz))) continue;
                    var to = new Vector3(at.x + nx * step, y, at.z + nz * step);
                    float ground = GameUtility.CalcHeight(to, out bool ok, 2f, 12f);
                    if (!ok || ground - y > climb || y - ground > 8f)
                    {
                        if (seen.Count == 1) Log($"  first step {d}: ground ok={ok} y={ground:F2}, standing at {y:F2}");
                        continue;
                    }
                    Vector3 low = from + Vector3.up * (0.45f + radius), high = from + Vector3.up * (1.7f - radius), way = to - from;
                    // The cast answers "hit" on empty layers too; only a hit with a collider is one.
                    if (UnityEngine.Physics.CheckCapsule(low + way, high + way, radius, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (UnityEngine.Physics.CapsuleCast(low, high, radius, way.normalized, out RaycastHit hit, way.magnitude, mask, QueryTriggerInteraction.Ignore)
                        && hit.collider != null) continue;
                    seen.Add((nx, nz));
                    open.Enqueue((nx, nz, ground));
                    int sector = (int)((Mathf.Atan2(nz, nx) + Mathf.PI) / (Mathf.PI / 8f)) % 16;
                    if (nx * nx + nz * nz > farthest[sector].X * farthest[sector].X + farthest[sector].Z * farthest[sector].Z) farthest[sector] = (nx, nz);
                    minX = Mathf.Min(minX, nx * step); maxX = Mathf.Max(maxX, nx * step);
                    minZ = Mathf.Min(minZ, nz * step); maxZ = Mathf.Max(maxZ, nz * step);
                }
                if (Time.realtimeSinceStartup - frame < 1f) continue;
                yield return null;
                frame = Time.realtimeSinceStartup;
            }
            string rim = string.Join(" ", farthest.Select(p => $"({at.x + p.X * step:F0},{at.z + p.Z * step:F0})"));
            Log($"flood radius {radius:F2} step {step:F2} from ({at.x:F1},{at.z:F1}): {seen.Count} places, " +
                $"{(open.Count == 0 ? "ENCLOSED" : "still growing")}, x {minX:F1} to {maxX:F1}, z {minZ:F1} to {maxZ:F1}; {note}, without L24; rim {rim}");
        }

        /// <summary>Logs every streamed map piece whose recorded or live place is near the player.</summary>
        private static void LogPieces(float reach)
        {
            FieldState.TryGetControlPosition(out Vector3 at);
            var units = CullingManager.Instance.cullingData.unitList;
            int near = 0;
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                if (u == null || Mathf.Abs(u.position.x - at.x) > reach || Mathf.Abs(u.position.z - at.z) > reach) continue;
                near++;
                var b = u.unitBounds;
                Log($"  recorded piece '{(u.layoutItem == null ? "none" : u.layoutItem.name)}' at ({u.position.x:F0},{u.position.y:F0},{u.position.z:F0}) " +
                    $"bounds x=[{b.min.x:F0},{b.max.x:F0}] z=[{b.min.z:F0},{b.max.z:F0}]");
            }
            var hits = UnityEngine.Physics.RaycastAll(at + Vector3.up * 100f, Vector3.down, 200f);
            for (int i = 0; hits != null && i < hits.Length; i++)
            {
                var c = hits[i].collider;
                var b = c.bounds;
                Log($"  below the player: y={hits[i].point.y:F1} L{c.gameObject.layer} {BodySweep.ColliderChain(c)} at ({c.transform.position.x:F0},{c.transform.position.y:F0},{c.transform.position.z:F0}) " +
                    $"bounds x=[{b.min.x:F0},{b.max.x:F0}] z=[{b.min.z:F0},{b.max.z:F0}]");
            }
            Log($"{near} of {units.Count} recorded pieces within {reach:F0} m");
        }

        /// <summary>Compares the collider layers of the streamed pieces in the game with those of their prefabs.</summary>
        private static void LogPieceLayers()
        {
            var units = CullingManager.Instance.cullingData.unitList;
            var recorded = new Dictionary<string, (Transform Prefab, int Layer)>();
            var unitLayers = new Dictionary<string, HashSet<int>>();
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                if (u == null || u.layoutItem == null) continue;
                string name = u.layoutItem.name;
                recorded[name] = (u.layoutItem, u.layer);
                if (!unitLayers.TryGetValue(name, out var set)) unitLayers[name] = set = new HashSet<int>();
                set.Add(u.layer);
            }
            var counts = new SortedDictionary<string, int>();
            var live = CullingManager.Instance.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < live.Length; i++)
            {
                var path = new List<string>();
                var t = live[i].transform;
                while (t != null && !t.name.EndsWith("(Clone)")) { path.Insert(0, t.name); t = t.parent; }
                if (t == null) continue;
                string name = t.name.Substring(0, t.name.Length - 7);
                if (!recorded.TryGetValue(name, out var item)) continue;
                var twin = path.Count == 0 ? item.Prefab : item.Prefab.Find(string.Join("/", path));
                string line = $"unit layer {string.Join("+", unitLayers[name])}, prefab root L{item.Prefab.gameObject.layer}, live root L{t.gameObject.layer}, " +
                    $"collider prefab L{(twin == null ? "?" : twin.gameObject.layer.ToString())} live L{live[i].gameObject.layer}";
                counts[line] = counts.TryGetValue(line, out int n) ? n + 1 : 1;
            }
            foreach (var pair in counts) Log($"  {pair.Value} colliders: {pair.Key}");
            Log($"piece layers: {counts.Count} kinds");
        }

        /// <summary>Loads one bake tile as the bake does and logs everything a ray from above hits at a point.</summary>
        private static void LogBakeColumn(float x, float z)
        {
            var grid = WorldmapGridFormat.LoadGrid(FieldManager.Instance.WorldmapID);
            const float tile = WorldmapGridGenerator.TileSizeMeters;
            int tilesX = Mathf.CeilToInt(grid.GridW * WorldmapGridGenerator.CellSize / tile);
            int tilesZ = Mathf.CeilToInt(grid.GridH * WorldmapGridGenerator.CellSize / tile);
            var loader = WorldmapChunkLoader.TryCreate(grid.WorldMinX, grid.WorldMinZ, tilesX, tilesZ, tile, out string why);
            if (loader == null) { _failure = why; return; }
            int tx = (int)((x - grid.WorldMinX) / tile), tz = (int)((z - grid.WorldMinZ) / tile);
            try
            {
                int live = loader.LoadTile(tx, tz);
                grid.WorldToGrid(x, z, out int ax, out int az);
                Log($"bake column ({x:F1},{z:F1}): tile {tx},{tz}, {live} of {loader.UnitCount(tx, tz)} pieces loaded, recorded height value {grid.Height[ax, az]}");
                foreach (float from in new[] { 300f, 100f, 30f, 10f, 5f })
                {
                    float y = GameUtility.CalcHeight(new Vector3(x, from, z), out bool ok, 400f);
                    Log($"  CalcHeight from {from:F0}: ok={ok} y={y:F2}");
                }
                float baked = WorldmapGridProbe.BakeGroundHeight(x, z, out bool bakedOk);
                Log($"  as the bake asks: ok={bakedOk} y={baked:F2}");
                var hits = UnityEngine.Physics.RaycastAll(new Vector3(x, 500f, z), Vector3.down, 1000f);
                for (int i = 0; hits != null && i < hits.Length; i++)
                    Log($"  hit y={hits[i].point.y:F2} normal.y={hits[i].normal.y:F2} L{hits[i].collider.gameObject.layer} trigger={hits[i].collider.isTrigger} {BodySweep.ColliderChain(hits[i].collider)}");
            }
            finally { loader.Dispose(); }
        }

        /// <summary>
        /// Records every 0.5 m cell where the game has ground and the world map grid has none, with the bake's
        /// own tests, to a file in the temp folder. Existing cells are not looked at: the proven roads stay.
        /// Tiles are searched with a 2 m raster first, only those with a find are recorded in full.
        /// Record: ushort ax, az, height; byte flags; float offsetX, offsetZ, clearance.
        /// </summary>
        private static IEnumerator BakeMissingGround()
        {
            var fm = FieldManager.Instance;
            string map = WorldmapFishingStands.MapName(fm.WorldmapID);
            var grid = WorldmapGridFormat.LoadGrid(fm.WorldmapID);
            const int perTile = (int)(WorldmapGridGenerator.TileSizeMeters / WorldmapGridGenerator.CellSize);
            const int raster = 4;
            int tilesX = (grid.GridW + perTile - 1) / perTile, tilesZ = (grid.GridH + perTile - 1) / perTile;
            var loader = WorldmapChunkLoader.TryCreate(grid.WorldMinX, grid.WorldMinZ, tilesX, tilesZ, WorldmapGridGenerator.TileSizeMeters, out string why);
            if (loader == null) { _failure = why; yield break; }
            const int charaWall = 1 << 23;
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"so2r_missing_{map}.bin");
            int cells = 0, tiles = 0;
            float started = Time.realtimeSinceStartup, frame = started;
            using var output = new System.IO.BinaryWriter(System.IO.File.Create(file));
            try
            {
                for (int tx = 0; tx < tilesX; tx++)
                for (int tz = 0; tz < tilesZ; tz++)
                {
                    int endX = Math.Min((tx + 1) * perTile, grid.GridW), endZ = Math.Min((tz + 1) * perTile, grid.GridH);
                    if (loader.UnitCount(tx, tz) == 0) continue;
                    loader.LoadTile(tx, tz);
                    bool any = false;
                    for (int ax = tx * perTile; ax < endX && !any; ax += raster)
                    for (int az = tz * perTile; az < endZ && !any; az += raster)
                        any = grid.Height[ax, az] < 2 && HasGround(grid, ax, az, out _);
                    if (any)
                    {
                        tiles++;
                        for (int ax = tx * perTile; ax < endX; ax++)
                        for (int az = tz * perTile; az < endZ; az++)
                        {
                            if (grid.Height[ax, az] >= 2 || !HasGround(grid, ax, az, out float y)) continue;
                            var at = grid.GridToWorld(ax, az);
                            var r = WorldmapGridProbe.ProbeObstacles(at.x, at.z, y, grid.FootMask & ~charaWall, grid.FootMask & charaWall, grid.BunnyMask);
                            output.Write((ushort)ax);
                            output.Write((ushort)az);
                            output.Write((ushort)Mathf.Clamp((int)((y + 100f) * 100f), 2, 65535));
                            output.Write((byte)((r.FootBlocked ? WorldmapGridFormat.CachedGrid.FlagFootBlocked : 0) | (r.BunnyBlocked ? WorldmapGridFormat.CachedGrid.FlagBunnyBlocked : 0)));
                            output.Write(r.HasClearanceOffset ? r.BestOffX : 0f);
                            output.Write(r.HasClearanceOffset ? r.BestOffZ : 0f);
                            output.Write(r.ClearanceValue < float.MaxValue ? r.ClearanceValue : -1f);
                            cells++;
                        }
                    }
                    loader.UnloadTile();
                    if (Time.realtimeSinceStartup - frame < 1f) continue;
                    yield return null;
                    frame = Time.realtimeSinceStartup;
                }
            }
            finally { loader.Dispose(); }
            Log($"missing ground of {map}: {cells} cells in {tiles} tiles, {Time.realtimeSinceStartup - started:F0} s, written to {file}");
        }

        /// <summary>The bake's ground test for one cell.</summary>
        private static bool HasGround(WorldmapGridFormat.CachedGrid grid, int ax, int az, out float y)
        {
            var at = grid.GridToWorld(ax, az);
            y = WorldmapGridProbe.BakeGroundHeight(at.x, at.z, out bool ok);
            return ok;
        }

        /// <summary>Logs what a standing body at a point touches, layer by layer, by every kind of physics question.</summary>
        private static void LogTouching(float x, float z, float radius)
        {
            FieldState.TryGetControlPosition(out Vector3 at);
            float y = GameUtility.CalcHeight(new Vector3(x, at.y + 2f, z), out bool ok, 8f);
            Vector3 low = new Vector3(x, y + 0.45f + radius, z), high = new Vector3(x, y + 1.7f - radius, z);
            Log($"touching at ({x:F1},{z:F1}) ground {ok} {y:F2} radius {radius:F2}");
            for (int layer = 0; layer < 32; layer++)
            {
                int mask = 1 << layer;
                bool cast = UnityEngine.Physics.CapsuleCast(low, high, radius, Vector3.forward, out RaycastHit hit, 0.2f, mask, QueryTriggerInteraction.Ignore);
                bool check = UnityEngine.Physics.CheckCapsule(low, high, radius, mask, QueryTriggerInteraction.Ignore);
                var touching = UnityEngine.Physics.OverlapCapsule(low, high, radius, mask, QueryTriggerInteraction.Ignore);
                int count = touching == null ? -1 : touching.Length;
                if (!cast && !check && count == 0) continue;
                Log($"  L{layer}: cast={cast} at {hit.distance:F2} {BodySweep.ColliderChain(hit.collider)}, check={check}, overlap={count} " +
                    (count > 0 ? string.Join(" | ", touching.Select(c => BodySweep.ColliderChain(c)).Take(4)) : ""));
            }
        }

        /// <summary>
        /// Loads the streamed pieces of the whole world map tile by tile, as the grid bake does, and logs
        /// where the game has ground but the recorded grid has none. Writes one line per tile.
        /// </summary>
        private static IEnumerator FindMissingGround(float step)
        {
            var id = FieldManager.Instance.WorldmapID;
            var grid = WorldmapGridFormat.LoadGrid(id);
            const float tile = WorldmapGridGenerator.TileSizeMeters;
            int tilesX = Mathf.CeilToInt(grid.GridW * WorldmapGridGenerator.CellSize / tile);
            int tilesZ = Mathf.CeilToInt(grid.GridH * WorldmapGridGenerator.CellSize / tile);
            var loader = WorldmapChunkLoader.TryCreate(grid.WorldMinX, grid.WorldMinZ, tilesX, tilesZ, tile, out string why);
            if (loader == null) { _failure = why; yield break; }
            float started = Time.realtimeSinceStartup, frame = started;
            int missing = 0;
            try
            {
                for (int tx = 0; tx < tilesX; tx++)
                for (int tz = 0; tz < tilesZ; tz++)
                {
                    float x0 = grid.WorldMinX + tx * tile, z0 = grid.WorldMinZ + tz * tile;
                    var empty = new List<Vector2>();
                    for (float x = x0 + step / 2; x < x0 + tile; x += step)
                    for (float z = z0 + step / 2; z < z0 + tile; z += step)
                    {
                        grid.WorldToGrid(x, z, out int ax, out int az);
                        if (ax < 0 || az < 0 || ax >= grid.GridW || az >= grid.GridH || grid.Height[ax, az] >= 2) continue;
                        empty.Add(new Vector2(x, z));
                    }
                    if (empty.Count == 0) continue;
                    int found = 0;
                    float low = float.MaxValue, high = float.MinValue;
                    loader.LoadTile(tx, tz);
                    foreach (var at in empty)
                    {
                        float y = WorldmapGridProbe.BakeGroundHeight(at.x, at.y, out bool ok);
                        if (!ok) continue;
                        found++;
                        low = Mathf.Min(low, y);
                        high = Mathf.Max(high, y);
                    }
                    int units = loader.UnitCount(tx, tz);
                    loader.UnloadTile();
                    missing += found;
                    if (found > 0)
                        Log($"missing ground: tile x=[{x0:F0},{x0 + tile:F0}] z=[{z0:F0},{z0 + tile:F0}] {found} of {empty.Count} empty samples, " +
                            $"y {low:F1} to {high:F1}, {units} streamed pieces");
                    if (Time.realtimeSinceStartup - frame < 1f) continue;
                    yield return null;
                    frame = Time.realtimeSinceStartup;
                }
            }
            finally { loader.Dispose(); }
            Log($"missing ground: {missing} samples of {step:F0} m in all, {Time.realtimeSinceStartup - started:F0} s");
        }
    }
}
#endif
