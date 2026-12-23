using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.Compass;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Flower bridges (FieldGimmick07) — Field of Love

        // Field of Love (MF_0039_01A), 2026-09-28, facts in game-api.md §26:
        // 20 bridges (FieldGimmick07Sub, two ends each) that bloom or wither as
        // the player crosses them, and 5 barriers (FieldGimmick07Door) whose
        // solid layer-22 box the NavMesh does not know about. Before this file
        // auto-walk ground into closed barriers for ~25 s. Here:
        //   - closed barriers are carved out of the NavMesh and every route is
        //     checked against them (recorded breadcrumb routes too: a trail
        //     walked while a barrier was open would lead straight through it),
        //   - barriers are listed "Barrier 2, closed" at the walkable spot on the
        //     player's side, bridges "Bridge 3, in flower, crosses North",
        //   - walking to a bridge crosses it: to the near end, then straight over,
        //   - a bridge blooming or withering and a barrier opening or closing is
        //     spoken the moment the game changes it.
        // Only what a sighted player sees: flowers on a bridge, a barrier shut or
        // open. Which bridges open which barrier stays in the debug log.

        private const float FlowerPollInterval = 0.25f;

        /// <summary>How far past a barrier's face its approach point lies.</summary>
        private const float BarrierApproachMargin = 1.2f;

        /// <summary>How far outside a bridge end its approach point lies (clear of the end trigger).</summary>
        private const float BridgeApproachMargin = 1.5f;

        /// <summary>Slack around a closed barrier's box when testing a route against it.</summary>
        private const float BarrierCrossMargin = 0.3f;

        /// <summary>Thinnest box carved for a barrier (its collider can be a few centimetres thick).</summary>
        private const float BarrierMinCarveThickness = 0.6f;

        /// <summary>A player this close to a bridge's axis, between its ends, is on the bridge.</summary>
        private const float BridgeCorridorHalfWidth = 3f;

        /// <summary>Search radius for snapping a bridge end or barrier side onto the NavMesh.</summary>
        private const float FlowerSampleRadius = 3f;

        /// <summary>Wall layer of the barrier's MapCollision box (GameRenderManager Obstacle).</summary>
        private const int BarrierWallLayer = 22;

        private const string BarrierNumberGroup = "fol_barrier";
        private const string BridgeNumberGroup  = "fol_bridge";

        /// <summary>One barrier as read this poll.</summary>
        private sealed class FlowerBarrier
        {
            public string     Name;
            public Vector3    Centre;
            public Quaternion Rotation;
            public Vector3    Size;
            public bool       HasBox;
            public bool       Closed;
            public bool       GameCleared;
        }

        /// <summary>One bridge as read this poll: its flag and the approach point outside each end.</summary>
        private sealed class FlowerBridge
        {
            public int         Road;
            public ScenarioFlag Flag;
            public bool        Bloom;
            /// <summary>Where each end's trigger begins (the span runs between them).</summary>
            public Vector3     StartA;
            public Vector3     StartB;
            /// <summary>Walkable approach point just outside each end.</summary>
            public Vector3     EndA;
            public Vector3     EndB;
        }

        private readonly List<FlowerBarrier> _flowerBarriers = new List<FlowerBarrier>();
        private readonly List<FlowerBridge>  _flowerBridges  = new List<FlowerBridge>();
        private FieldmapID _flowerMap = FieldmapID.INVALID;
        private float _flowerNextPoll;
        private NavMeshCarverPool _barrierCarvers;
        private string _carvedBarrierKey = "";

        /// <summary>Crossing target (far end, by <see cref="PositionKey"/>) → near end, set at list build.</summary>
        private readonly Dictionary<string, Vector3> _bridgeNearEnds = new Dictionary<string, Vector3>();

        /// <summary>The last path calculation failed because the route runs through a closed barrier.</summary>
        private bool _lastPathBlockedByBarrier;

        /// <summary>True on a map with the flower-bridge puzzle.</summary>
        private bool HasFlowerPuzzle => _flowerBarriers.Count > 0 || _flowerBridges.Count > 0;

        /// <summary>
        /// Called every frame the player is in control on a field map: re-reads
        /// the puzzle every <see cref="FlowerPollInterval"/> seconds and speaks
        /// what changed.
        /// </summary>
        private void TrackFlowerPuzzle(FieldManager fm)
        {
            float now = Time.unscaledTime;
            if (now < _flowerNextPoll) return;
            _flowerNextPoll = now + FlowerPollInterval;
            RefreshFlowerPuzzle(fm, announce: true);
        }

        /// <summary>
        /// Reads every bridge and barrier of the current map, carves the closed
        /// barriers and, with <paramref name="announce"/>, speaks each bridge that
        /// bloomed or withered and each barrier that opened or closed since the
        /// last read on the same map. On any other map the lists empty and the
        /// carvers are removed.
        /// </summary>
        private void RefreshFlowerPuzzle(FieldManager fm, bool announce)
        {
            var oldBarriers = new List<FlowerBarrier>(_flowerBarriers);
            var oldBridges  = new List<FlowerBridge>(_flowerBridges);
            _flowerBarriers.Clear();
            _flowerBridges.Clear();

            FieldmapID map = FieldmapID.INVALID;
            try
            {
                map = fm.currentFieldmapID;
                var list = fm.IsWorldmap() ? null : fm.FieldGimmickManager?.FieldGimmickList;
                var user = ParameterManager.Instance?.UserParameter;
                if (list != null)
                    ReadFlowerObjects(list, user);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:FLOWER read failed: {ex.Message}");
            }

            bool sameMap = map == _flowerMap;
            _flowerMap = map;
            // Crossing targets belong to the list built on this map.
            if (!sameMap || !HasFlowerPuzzle) _bridgeNearEnds.Clear();
            if (announce && sameMap)
                AnnounceFlowerChanges(oldBarriers, oldBridges);
            RefreshColourDoors(fm, map, announce);   // ColourDoors.cs, same carvers
            UpdatePuzzleCarvers(map);
        }

        /// <summary>Fills the barrier and bridge lists from the game's gimmick list.</summary>
        private void ReadFlowerObjects(Il2CppSystem.Collections.Generic.List<FieldGimmickBase> list, UserParameter user)
        {
            var ends = new Dictionary<int, List<FieldGimmick07Sub>>();
            for (int i = 0; i < list.Count; i++)
            {
                var g = list[i];
                if (g == null) continue;

                var door = g.TryCast<FieldGimmick07Door>();
                if (door != null)
                {
                    _flowerBarriers.Add(ReadBarrier(door));
                    continue;
                }

                var sub = g.TryCast<FieldGimmick07Sub>();
                if (sub == null || !sub.gameObject.activeInHierarchy) continue;
                int road = sub.RoadID;
                if (!ends.TryGetValue(road, out var pair))
                {
                    pair = new List<FieldGimmick07Sub>();
                    ends[road] = pair;
                }
                pair.Add(sub);
            }

            foreach (var entry in ends)
            {
                if (entry.Value.Count != 2)
                {
                    DebugLogger.LogState($"NAV:FLOWER bridge {entry.Key} has {entry.Value.Count} ends, skipped.");
                    continue;
                }
                var a = entry.Value[0];
                var b = entry.Value[1];
                var flag = a.ScenarioFlag;
                _flowerBridges.Add(new FlowerBridge
                {
                    Road  = entry.Key,
                    Flag  = flag,
                    Bloom = user != null && user.GetScenarioFlag(flag),
                    StartA = a.StartPosition,
                    StartB = b.StartPosition,
                    EndA  = BridgeEndApproach(a),
                    EndB  = BridgeEndApproach(b),
                });
            }
            _flowerBridges.Sort((x, y) => x.Road.CompareTo(y.Road));
        }

        /// <summary>
        /// The point just outside a bridge end, on the island: the end's start
        /// position moved back against the crossing direction. Not snapped here
        /// (the poll runs four times a second); see <see cref="SnapFlowerPoint"/>.
        /// </summary>
        private static Vector3 BridgeEndApproach(FieldGimmick07Sub end)
        {
            Vector3 dir = end.Direction;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.0001f) dir.Normalize();
            return end.StartPosition - dir * BridgeApproachMargin;
        }

        /// <summary>
        /// A barrier's solid box (the non-trigger BoxCollider on the wall layer)
        /// and whether it blocks right now: the barrier object and that box are
        /// both switched on. The game's own IsCleared is logged next to it (not
        /// yet proven to flip when a barrier opens).
        /// </summary>
        private static FlowerBarrier ReadBarrier(FieldGimmick07Door door)
        {
            var barrier = new FlowerBarrier
            {
                Name        = door.name,
                Centre      = door.transform.position,
                Rotation    = Quaternion.identity,
                GameCleared = door.IsCleared,
            };
            bool active = door.gameObject.activeInHierarchy;
            try
            {
                var boxes = door.GetComponentsInChildren<BoxCollider>(true);
                for (int i = 0; i < boxes.Length; i++)
                {
                    var box = boxes[i];
                    if (box == null || box.isTrigger || box.gameObject.layer != BarrierWallLayer) continue;
                    var t = box.transform;
                    Vector3 scale = t.lossyScale;
                    barrier.Centre   = t.TransformPoint(box.center);
                    barrier.Rotation = t.rotation;
                    barrier.Size     = new Vector3(Mathf.Abs(box.size.x * scale.x),
                                                   Mathf.Abs(box.size.y * scale.y),
                                                   Mathf.Abs(box.size.z * scale.z));
                    barrier.HasBox   = true;
                    barrier.Closed   = active && box.enabled && box.gameObject.activeInHierarchy;
                    return barrier;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:FLOWER barrier '{barrier.Name}' collider read failed: {ex.Message}");
            }
            // No wall box: fall back to the game's flag, and never carve.
            barrier.Closed = active && !barrier.GameCleared;
            return barrier;
        }

        /// <summary>
        /// Speaks every bridge whose flowers changed and every barrier that
        /// opened or closed since the previous read, and flags the list for a
        /// rebuild (labels and reachability changed).
        /// </summary>
        private void AnnounceFlowerChanges(List<FlowerBarrier> oldBarriers, List<FlowerBridge> oldBridges)
        {
            var spoken = new List<string>();
            foreach (var bridge in _flowerBridges)
            {
                var old = oldBridges.Find(b => b.Road == bridge.Road);
                if (old == null || old.Bloom == bridge.Bloom) continue;
                int? n = KnownStableNumber(BridgeNumberGroup, BridgeIdentity(bridge.Road));
                DebugLogger.LogState($"NAV:FLOWER bridge road {bridge.Road} ({bridge.Flag}) bloom {old.Bloom} -> {bridge.Bloom}, number {n?.ToString() ?? "none"}.");
                string key = bridge.Bloom ? "nav_bridge_bloomed" : "nav_bridge_withered";
                spoken.Add(n.HasValue ? Loc.Get(key, Loc.Get("nav_bridge_n", n.Value)) : Loc.Get(key + "_plain"));
            }
            foreach (var barrier in _flowerBarriers)
            {
                var old = oldBarriers.Find(b => b.Name == barrier.Name);
                if (old == null || old.Closed == barrier.Closed) continue;
                int? n = KnownStableNumber(BarrierNumberGroup, BarrierIdentity(barrier.Name));
                DebugLogger.LogState($"NAV:FLOWER barrier '{barrier.Name}' closed {old.Closed} -> {barrier.Closed} (game cleared={barrier.GameCleared}), number {n?.ToString() ?? "none"}.");
                string key = barrier.Closed ? "nav_barrier_now_closed" : "nav_barrier_opened";
                spoken.Add(n.HasValue ? Loc.Get(key, Loc.Get("nav_barrier_n", n.Value)) : Loc.Get(key + "_plain"));
            }
            if (spoken.Count == 0) return;
            _listForceRebuild = true;
            ScreenReader.Say(string.Join(" ", spoken), interrupt: false);
        }

        /// <summary>
        /// Carves the closed barriers and every bridge span (FlowerRouting.cs
        /// routes over bridges on purpose, never by accident); only touches the
        /// carvers when the carved set changed, and then marks the island map
        /// stale.
        /// </summary>
        private void UpdatePuzzleCarvers(FieldmapID map)
        {
            var boxes = new List<CarveBox>();
            var names = new List<string>();
            foreach (var barrier in PuzzleBarriers())
            {
                if (!barrier.Closed || !barrier.HasBox) continue;
                Vector3 size = barrier.Size;
                size.x = Mathf.Max(size.x, BarrierMinCarveThickness);
                size.z = Mathf.Max(size.z, BarrierMinCarveThickness);
                boxes.Add(new CarveBox { Centre = barrier.Centre, Rotation = barrier.Rotation, Size = size });
                names.Add(barrier.Name);
            }
            foreach (var bridge in _flowerBridges)
            {
                if (!TryBridgeCarveBox(bridge, out var box)) continue;
                boxes.Add(box);
                names.Add("bridge " + bridge.Road);
            }

            string key = map + ":" + string.Join(",", names);
            if (key == _carvedBarrierKey) return;
            _carvedBarrierKey = key;
            _puzzleCarveChangedAt = Time.unscaledTime;
            _colourCarveRebuildPending = HasColourDoors;

            if (boxes.Count > 0 && _barrierCarvers == null)
                _barrierCarvers = new NavMeshCarverPool(PuzzleCarverCap) { CarveOnlyStationary = false };
            _barrierCarvers?.SetBoxes(boxes);
            DebugLogger.LogState($"NAV:FLOWER carving {boxes.Count} box(es) on {map}: [{string.Join(", ", names)}].");
        }

        #region List rows

        private static string BridgeIdentity(int road) => "fol_bridge:" + road;
        private static string BarrierIdentity(string name) => "fol_barrier:" + name;

        /// <summary>The stable number already handed out for this identity, null when there is none yet.</summary>
        private int? KnownStableNumber(string group, string identity) =>
            _stableNumbers.TryGetValue(group, out var numbers) && numbers.TryGetValue(identity, out int n)
                ? n : (int?)null;

        /// <summary>
        /// Adds the barriers to Doors and the bridges to Interactables. Both stay
        /// listed when unreachable ("…, no path"). Must run after the builders
        /// that clear those categories (after BuildGimmicks).
        /// </summary>
        private void BuildFlowerPuzzle(Vector3 playerPos)
        {
            _bridgeNearEnds.Clear();
            _bridgeCrossingSpoken = null;   // a fresh list: the next walk says its crossings again
            if (!HasFlowerPuzzle) return;

            var barriers = new List<NavItem>();
            var ordered = new List<FlowerBarrier>(_flowerBarriers);
            ordered.Sort((a, b) => HorizontalDistance(playerPos, a.Centre).CompareTo(HorizontalDistance(playerPos, b.Centre)));
            foreach (var barrier in ordered)
            {
                Vector3 pos = BarrierTarget(barrier, playerPos);
                var item = new NavItem
                {
                    Kind     = InteractableKind.Door,
                    Position = pos,
                    Distance = Vector3.Distance(playerPos, pos),
                    Identity = BarrierIdentity(barrier.Name),
                };
                int n = GetStableNumber(BarrierNumberGroup, item);
                item.Label = string.Join(", ", Loc.Get("nav_barrier_n", n),
                    Loc.Get(barrier.Closed ? "nav_barrier_closed" : "nav_barrier_open"));
                barriers.Add(item);
            }

            var bridges = new List<NavItem>();
            var bridgeOrder = new List<FlowerBridge>(_flowerBridges);
            bridgeOrder.Sort((a, b) => NearestEndDistance(playerPos, a).CompareTo(NearestEndDistance(playerPos, b)));
            foreach (var bridge in bridgeOrder)
            {
                Vector3 endA = SnapFlowerPoint(bridge.EndA);
                Vector3 endB = SnapFlowerPoint(bridge.EndB);
                // The near end is the one reached over the fewest other bridges
                // (0 = on the player's own island), then the closer one.
                int hopsA = BridgeHopsTo(playerPos, endA);
                int hopsB = BridgeHopsTo(playerPos, endB);
                bool aNear = hopsA != hopsB
                    ? hopsA < hopsB
                    : HorizontalDistance(playerPos, endA) <= HorizontalDistance(playerPos, endB);
                Vector3 near = aNear ? endA : endB;
                Vector3 far  = aNear ? endB : endA;
                int hops = aNear ? hopsA : hopsB;
                bool reachA = hopsA < int.MaxValue, reachB = hopsB < int.MaxValue;
                _bridgeNearEnds[PositionKey(far)] = near;

                var item = new NavItem
                {
                    Kind     = InteractableKind.FloorPanel,
                    Position = far,
                    Distance = Vector3.Distance(playerPos, near),
                    Identity = BridgeIdentity(bridge.Road),
                };
                int n = GetStableNumber(BridgeNumberGroup, item);
                item.Label = string.Join(", ", Loc.Get("nav_bridge_n", n),
                    Loc.Get(bridge.Bloom ? "nav_bridge_bloom" : "nav_bridge_bare"),
                    Loc.Get("nav_bridge_crosses", GetCompassDirection(near, far)));
                bridges.Add(item);
                DebugLogger.LogState(
                    $"NAV:FLOWER bridge road {bridge.Road} = number {n}, {bridge.Flag}={bridge.Bloom}, " +
                    $"near ({near.x:F1},{near.z:F1}) reach={(aNear ? reachA : reachB)} over {(hops == int.MaxValue ? "-" : hops.ToString())} other bridge(s), " +
                    $"far ({far.x:F1},{far.z:F1}).");
            }

            // Sorting by distance keeps the nearest first; the filter only marks.
            SortAndFilterUnreachable(barriers, playerPos, keepUnreachable: true);
            SortAndFilterUnreachable(bridges, playerPos, keepUnreachable: true);
            _categories[CAT_DOOR].AddRange(barriers);
            _categories[CAT_INTERACTABLE].AddRange(bridges);

            foreach (var barrier in _flowerBarriers)
                DebugLogger.LogState(
                    $"NAV:FLOWER barrier '{barrier.Name}' closed={barrier.Closed} gameCleared={barrier.GameCleared} " +
                    $"box={barrier.HasBox} centre=({barrier.Centre.x:F1},{barrier.Centre.y:F1},{barrier.Centre.z:F1}) " +
                    $"size=({barrier.Size.x:F1},{barrier.Size.y:F1},{barrier.Size.z:F1}).");
        }

        private static float NearestEndDistance(Vector3 playerPos, FlowerBridge bridge) =>
            Mathf.Min(HorizontalDistance(playerPos, bridge.EndA), HorizontalDistance(playerPos, bridge.EndB));

        /// <summary>
        /// Where walking to a barrier ends. Closed: the reachable side just in
        /// front of its face (nearest side first; the nearest when neither is
        /// reachable, so the row honestly says the way is blocked). Open: its middle.
        /// </summary>
        private Vector3 BarrierTarget(FlowerBarrier barrier, Vector3 playerPos)
        {
            if (!barrier.Closed || !barrier.HasBox) return SnapFlowerPoint(barrier.Centre);

            bool thinX = barrier.Size.x <= barrier.Size.z;
            Vector3 axis = barrier.Rotation * (thinX ? Vector3.right : Vector3.forward);
            axis.y = 0f;
            if (axis.sqrMagnitude < 0.0001f) axis = Vector3.right;
            axis.Normalize();
            float off = (thinX ? barrier.Size.x : barrier.Size.z) * 0.5f + BarrierApproachMargin;

            var sides = new List<Vector3>
            {
                SnapFlowerPoint(barrier.Centre + axis * off),
                SnapFlowerPoint(barrier.Centre - axis * off),
            };
            sides.Sort((a, b) => HorizontalDistance(a, playerPos).CompareTo(HorizontalDistance(b, playerPos)));
            foreach (var side in sides)
                if (IsReachable(playerPos, side)) return side;

            // Behind other locked doors: the side with fewer of them before it,
            // so the row never names this door as an obstacle to itself.
            int first  = LockedDoorsTo(playerPos, sides[0])?.Count ?? int.MaxValue;
            int second = LockedDoorsTo(playerPos, sides[1])?.Count ?? int.MaxValue;
            return second < first ? sides[1] : sides[0];
        }

        /// <summary>The point snapped onto the NavMesh below or around it; unchanged when there is none.</summary>
        private static Vector3 SnapFlowerPoint(Vector3 p) =>
            NavMesh.SamplePosition(p, out NavMeshHit hit, FlowerSampleRadius, NavMesh.AllAreas) ? hit.position : p;

        #endregion

        #endregion
    }
}
