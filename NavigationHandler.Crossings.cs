using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    // Partial class fragment of NavigationHandler: CROSSINGS — ways to another
    // map that are not a door or gate (FieldMapjumpCollision) and so never
    // showed up under Exits.
    public partial class NavigationHandler
    {
        #region Crossings

        /// <summary>How a crossing is used once the player is there.</summary>
        private enum CrossingKind
        {
            /// <summary>Not a crossing.</summary>
            None,

            /// <summary>Stepping onto the spot starts it (an event trigger on the floor).</summary>
            WalkIn,

            /// <summary>Somebody takes the party across when spoken to.</summary>
            Talk,
        }

        /// <summary>
        /// The known crossings, by the map they start on and the exact name of the
        /// object that starts them. A fixed list on purpose: the game marks the
        /// pier trigger "no icon", and listing every such trigger would give away
        /// hidden events. These two are plain to see on screen (the vessel at the
        /// dock) and are needed to reach Phynal (user decision 2026-12-17).
        /// </summary>
        private static readonly (FieldmapID map, string objectName, CrossingKind kind, FieldmapID destination)[]
            KnownCrossings =
        {
            (FieldmapID.MF_0046_21A, "NPC_0046_21a_587_NARLb", CrossingKind.Talk,   FieldmapID.MF_0047_01A),
            (FieldmapID.MF_0047_01A, "ev_sub_900000",          CrossingKind.WalkIn, FieldmapID.MF_0046_21A),
        };

        /// <summary>
        /// How far (m) into a walk-in trigger the walk goes: past the edge, so the
        /// party really steps on it, but not to the middle, which may lie over water.
        /// </summary>
        private const float CrossingStepIn = 0.8f;

        /// <summary>Arrival radius (m) on a walk-in crossing: the normal radius would stop outside the trigger.</summary>
        private const float CrossingArrivalRadius = 0.4f;

        /// <summary>How the target of the current auto-walk is used, when it is a crossing.</summary>
        private CrossingKind _autoWalkCrossing;

        /// <summary>
        /// Adds this map's crossings to the Exits category. A crossing is listed
        /// only while the game has its object in the scene; one without a known
        /// path stays listed and says so. Runs after <see cref="BuildExits"/>.
        /// </summary>
        private void BuildCrossings(FieldmapID mapID, Vector3 playerPos)
        {
            var items = new List<NavItem>();
            foreach (var (map, objectName, kind, destination) in KnownCrossings)
            {
                if (map != mapID) continue;
                try
                {
                    Vector3? spot = kind == CrossingKind.Talk
                        ? FindCrossingNpc(objectName)
                        : FindCrossingTrigger(objectName, playerPos);
                    if (!spot.HasValue)
                    {
                        DebugLogger.LogState($"NAV:CROSSING '{objectName}' is not active on {mapID} — not listed.");
                        continue;
                    }

                    var item = new NavItem
                    {
                        Label    = Loc.Get("nav_crossing", ResolveMapName(destination)),
                        Distance = Vector3.Distance(playerPos, spot.Value),
                        Position = spot.Value,
                        Crossing = kind,
                    };
                    DebugLogger.LogGameValue("NAV:CROSSING",
                        $"[{item.Label}] {kind} '{objectName}' dist={item.Distance:F1} " +
                        $"pos=({spot.Value.x:F1},{spot.Value.y:F1},{spot.Value.z:F1})");
                    items.Add(item);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV:CROSSING '{objectName}': {ex.Message}");
                }
            }
            if (items.Count == 0) return;

            SortAndFilterUnreachable(items, playerPos, keepUnreachable: true);
            _categories[CAT_EXIT].AddRange(items);
            _categories[CAT_EXIT].Sort((a, b) => a.Distance.CompareTo(b.Distance));
        }

        /// <summary>Position of the person who takes the party across, or null when not in the scene.</summary>
        private static Vector3? FindCrossingNpc(string objectName)
        {
            foreach (var npc in UnityEngine.Object.FindObjectsOfType<FieldNpcCharacter>())
                if (npc != null && string.Equals(npc.name, objectName, StringComparison.OrdinalIgnoreCase))
                    return npc.transform.position;
            return null;
        }

        /// <summary>
        /// The point to walk to inside a walk-in trigger: a step in from its edge
        /// nearest to the player, on the floor. Null when the trigger is missing
        /// or the story has switched its event off.
        /// </summary>
        private Vector3? FindCrossingTrigger(string objectName, Vector3 playerPos)
        {
            foreach (var evt in UnityEngine.Object.FindObjectsOfType<FieldEventCollision>())
            {
                if (evt == null || !string.Equals(evt.name, objectName, StringComparison.OrdinalIgnoreCase)) continue;
                if (evt.GetEnableSubEvent() == null) return null;

                Vector3 centre = evt.transform.position;
                var trigger = evt.GetComponent<Collider>();
                if (trigger == null)
                {
                    DebugLogger.LogState($"NAV:CROSSING '{objectName}' has no collider — using its centre.");
                    return centre;
                }

                var box = trigger.bounds;
                Vector3 edge = box.ClosestPoint(playerPos);
                Vector3 inward = box.center - edge;
                inward.y = 0f;
                Vector3 spot = edge + Vector3.ClampMagnitude(inward, CrossingStepIn);
                bool onFloor = SampleNavMeshFloorAware(spot, out NavMeshHit floor);
                if (onFloor) spot.y = floor.position.y;
                DebugLogger.LogState(
                    $"NAV:CROSSING '{objectName}' trigger min=({box.min.x:F1},{box.min.y:F1},{box.min.z:F1}) " +
                    $"max=({box.max.x:F1},{box.max.y:F1},{box.max.z:F1}) spot=({spot.x:F1},{spot.y:F1},{spot.z:F1}) " +
                    (onFloor ? $"NavMesh {HorizontalDistance(spot, floor.position):F1} m away." : "no NavMesh near it."));
                return spot;
            }
            return null;
        }

        #endregion
    }
}
