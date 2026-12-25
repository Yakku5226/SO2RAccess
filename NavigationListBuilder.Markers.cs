using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    // Landmarks and story events: everything the game marks on a map.
    internal sealed partial class NavigationListBuilder
    {
        /// <summary>
        /// Reads quest markers from FieldManager.FieldLocationPointList.
        /// Numbers markers if more than one is present.
        /// </summary>
        internal void BuildMarkers(
            Il2CppSystem.Collections.Generic.List<FieldLocationPoint> list,
            Vector3 playerPos)
        {
            _ctx.Categories[CAT_MARKER].Clear();

            // DIAGNOSTIC (debug-only): dump every location point defined for this
            // map from game data, with world position and discovered flag. This is
            // independent of whether the live sparkle object currently exists, so it
            // reveals points the live list omits (e.g. far ones) and recovers their
            // coordinates. See IsLocationPointDiscovered for why effectComponent is
            // NOT a reliable "discovered" signal.
            LogLocationPointDiagnostics(playerPos);

            if (list == null) return;

            var items = new List<NavItem>();
            var discoveredItems = new List<NavItem>();
            for (int i = 0; i < list.Count; i++)
            {
                var marker = list[i];
                if (marker == null) continue;

                // The sparkle (effectComponent) is distance-gated: the game only
                // spawns it within the point's visibleDistance, so a null sparkle
                // does NOT mean "discovered" — it also happens when the player is
                // simply too far away. The reliable discovered signal is the
                // persistent released flag (IsLocationPointDiscovered).
                bool hasSparkle;
                try { hasSparkle = marker.effectComponent != null; }
                catch { hasSparkle = true; }
                bool discovered = IsLocationPointDiscovered(marker.locationPointID);

                Vector3 pos  = marker.transform.position;
                float   dist = Vector3.Distance(playerPos, pos);

                DebugLogger.LogGameValue("NAV:MARKER:LIVE",
                    $"id={marker.locationPointID} dist={dist:F1} " +
                    $"sparkle={hasSparkle} discovered={discovered}");

                // Do NOT gate on the sparkle: it is distance-gated, so a far
                // undiscovered point (e.g. the Old Lighthouse, ~65 m away and
                // ~12 m up a tower) has no sparkle yet but must still be listed.
                // Discovered points (persistent released flag) stay listed too,
                // under the name the game now shows for them — a discovered
                // landmark is still a place to go back to (2026-09-27: "For a Few
                // Fol More" vanished from the list the moment the psynard flew
                // over it). Unresolvable names fall back to a generic label.
                if (discovered)
                {
                    string name = ResolveLocationPointName(marker.locationPointID, out string nameNote);
                    DebugLogger.LogState(
                        $"NAV:MARKER: discovered {marker.locationPointID} → " +
                        (name != null ? $"'{name}'" : "no name") + $" ({nameNote}).");
                    discoveredItems.Add(new NavItem
                    {
                        Label         = name ?? Loc.Get("nav_marker_discovered"),
                        Distance      = dist,
                        Position      = pos,
                        LiveTransform = marker.transform,
                        Identity      = "locpoint:" + marker.locationPointID,
                    });
                    continue;
                }

                items.Add(new NavItem
                {
                    Label         = Loc.Get("nav_marker"),
                    Distance      = dist,
                    Position      = pos,
                    LiveTransform = marker.transform,
                });
            }

            SortAndFilterUnreachable(items, playerPos, false, ("nav_marker", "nav_marker_n"));

            // Discovered landmarks follow the undiscovered ones; nameless ones
            // are numbered among themselves.
            SortAndFilterUnreachable(discoveredItems, playerPos, false,
                ("nav_marker_discovered", "nav_marker_discovered_n"));

            _ctx.Categories[CAT_MARKER].AddRange(items);
            _ctx.Categories[CAT_MARKER].AddRange(discoveredItems);
        }

        /// <summary>
        /// The name the game shows for a discovered location point: its
        /// <c>locationNameID</c> from the map's location point table, resolved
        /// through the System message table like the world map symbol names.
        /// Null when the table lacks the point or the key does not resolve;
        /// <paramref name="note"/> says which, for the log.
        /// </summary>
        private static string ResolveLocationPointName(LocationPointID id, out string note)
        {
            note = null;
            try
            {
                var fm = FieldManager.Instance;
                var pm = ParameterManager.Instance;
                var tm = TextManager.Instance;
                if (fm == null || pm == null) { note = "no managers"; return null; }

                var list = pm.GetLocationPointParameterList(fm.currentFieldmapID);
                if (list == null) { note = "map has no location point table"; return null; }

                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p == null || p.locationPointID != id) continue;
                    string key = p.locationNameID;
                    if (string.IsNullOrEmpty(key)) { note = "empty locationNameID"; return null; }
                    // System keys resolve for localities but not for landmarks
                    // (confirmed 2026-09-27: 'LOCATION_POINT_011' echoed back);
                    // the other two message tables are tried before giving up.
                    if (tm != null)
                    {
                        foreach (var type in new[] { TextManager.MessageType.System,
                                                     TextManager.MessageType.Skill,
                                                     TextManager.MessageType.Item })
                        {
                            string text = tm.GetMessage(key, type);
                            if (!string.IsNullOrEmpty(text) && text != key)
                            {
                                note = $"key '{key}' via {type}";
                                return text;
                            }
                        }
                    }
                    note = $"key '{key}' did not resolve in any message table";
                    return null;
                }
                note = "point not in the table";
                return null;
            }
            catch (Exception ex)
            {
                note = $"exception: {ex.Message}";
                return null;
            }
        }

        /// <summary>
        /// True if the given location point has already been discovered by the
        /// player. Reads the persistent "released" flag from save data
        /// (<see cref="UserParameter.GetReleasedLocationPointFlag"/>) — the reliable
        /// discovered-state source. NOTE: the sparkle (effectComponent) is NOT a
        /// reliable discovered signal because it is distance-gated (only spawned
        /// within the point's visibleDistance), so a distant undiscovered point and
        /// an already-discovered point both report a null sparkle.
        /// Returns false (treat as undiscovered) if the data is unavailable.
        /// </summary>
        private bool IsLocationPointDiscovered(LocationPointID id)
        {
            try
            {
                var user = ParameterManager.Instance?.UserParameter;
                if (user == null) return false;
                return user.GetReleasedLocationPointFlag(id);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState(
                    $"NAV: GetReleasedLocationPointFlag failed for {id}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// DIAGNOSTIC (debug-only): logs every location point defined for the
        /// current field map from game data — ID, name key, world position,
        /// distance from the player, and whether it has already been discovered.
        /// Sourced from <see cref="ParameterManager.GetLocationPointParameterList"/>,
        /// which is complete and position-bearing regardless of how far away the
        /// player is — unlike the live sparkle list. Used to diagnose why a
        /// discoverable location (e.g. the Old Lighthouse) does or does not appear
        /// in the navigation list, and to recover its coordinates.
        /// </summary>
        private void LogLocationPointDiagnostics(Vector3 playerPos)
        {
            if (!DebugLogger.Enabled) return;

            try
            {
                var fm = FieldManager.Instance;
                var pm = ParameterManager.Instance;
                if (fm == null || pm == null)
                {
                    DebugLogger.LogState(
                        "NAV:LOCDIAG: FieldManager/ParameterManager unavailable.");
                    return;
                }

                FieldmapID mapID = fm.currentFieldmapID;
                var paramList = pm.GetLocationPointParameterList(mapID);
                if (paramList == null)
                {
                    DebugLogger.LogState(
                        $"NAV:LOCDIAG: map {mapID} defines no location points.");
                    return;
                }

                var user = pm.UserParameter;
                DebugLogger.LogState(
                    $"NAV:LOCDIAG: map={mapID} defines {paramList.Count} location " +
                    $"point(s). player=({playerPos.x:F1},{playerPos.y:F1},{playerPos.z:F1})");

                for (int i = 0; i < paramList.Count; i++)
                {
                    var p = paramList[i];
                    if (p == null) continue;

                    Vector3 pos  = p.position;
                    float   dist = Vector3.Distance(playerPos, pos);
                    bool discovered = false;
                    try
                    {
                        if (user != null)
                            discovered = user.GetReleasedLocationPointFlag(p.locationPointID);
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogState(
                            $"NAV:LOCDIAG: released-flag read failed for " +
                            $"{p.locationPointID}: {ex.Message}");
                    }

                    DebugLogger.LogState(
                        $"NAV:LOCDIAG: [{p.locationPointID}] nameID='{p.locationNameID}' " +
                        $"pos=({pos.x:F1},{pos.y:F1},{pos.z:F1}) dist={dist:F1} " +
                        $"discovered={discovered}");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:LOCDIAG error: {ex.Message}");
            }
        }

        /// <summary>
        /// Scans for active event triggers (story, private action, sub-event).
        /// Only includes triggers whose conditions are currently satisfied.
        /// Generic events (no type matched) are dropped — they have no content.
        /// PAs and sub-events with isDisableIcon are skipped (game hides them).
        /// Sub-events are annotated with "(reward)" or "(battle)" hints when applicable.
        /// </summary>
        private void BuildEvents(Vector3 playerPos)
        {
            // NOTE: do not clear CAT_EVENT here — BuildNpcs may have already
            // added private-action NPCs to this category earlier in the scan.

            var found = UnityEngine.Object.FindObjectsOfType<FieldEventCollision>();
            if (found == null)
            {
                DebugLogger.LogState("NAV:EVENTDIAG: FindObjectsOfType<FieldEventCollision> returned null.");
                return;
            }

            // DIAGNOSTIC (debug-only): log how many event-collision triggers exist and
            // why each is included or dropped. Without this only SURVIVING events were
            // logged, so a story-event marker that fails a filter was invisible in the
            // log (could not tell "no trigger present" from "trigger rejected").
            DebugLogger.LogState($"NAV:EVENTDIAG: {found.Length} FieldEventCollision in scene.");

            var items = new List<NavItem>();
            foreach (var evt in found)
            {
                if (evt == null) continue;
                try
                {
                    Vector3 evtPos  = evt.transform.position;
                    float   evtDist = Vector3.Distance(playerPos, evtPos);

                    if (!evt.IsEventActivate())
                    {
                        DebugLogger.LogState(
                            $"NAV:EVENTDIAG: drop '{evt.name}' dist={evtDist:F1} — IsEventActivate=false.");
                        continue;
                    }

                    var scenario = evt.GetEnableScenarioEvent();
                    var pa       = evt.GetEnablePrivateActionEvent();
                    var sub      = evt.GetEnableSubEvent();

                    // Drop generic events — no script attached, nothing happens
                    if (scenario == null && pa == null && sub == null)
                    {
                        DebugLogger.LogState(
                            $"NAV:EVENTDIAG: drop '{evt.name}' dist={evtDist:F1} — "
                            + "no scenario/PA/sub event enabled (generic).");
                        continue;
                    }

                    // Skip events the game itself marks as hidden
                    if (pa != null && pa.isDisableIcon)
                    {
                        DebugLogger.LogState(
                            $"NAV:EVENTDIAG: drop '{evt.name}' dist={evtDist:F1} — PA isDisableIcon.");
                        continue;
                    }
                    if (sub != null && sub.isDisableIcon)
                    {
                        DebugLogger.LogState(
                            $"NAV:EVENTDIAG: drop '{evt.name}' dist={evtDist:F1} — sub isDisableIcon.");
                        continue;
                    }

                    DebugLogger.LogState(
                        $"NAV:EVENTDIAG: keep '{evt.name}' dist={evtDist:F1} "
                        + $"scenario={scenario != null} pa={pa != null} sub={sub != null} "
                        + "(pre-reachability).");

                    Vector3 pos  = evtPos;
                    float   dist = evtDist;

                    string label;
                    if (scenario != null)
                    {
                        label = Loc.Get("nav_event_story");
                    }
                    else if (pa != null)
                    {
                        label = Loc.Get("nav_event_pa");
                    }
                    else
                    {
                        // Sub-event — add hints for reward or battle
                        bool hasReward = sub.treasureID > 0;
                        bool hasBattle = sub.enemyPartyID > 0;
                        if (hasReward && hasBattle)
                            label = Loc.Get("nav_event_side_reward_battle");
                        else if (hasReward)
                            label = Loc.Get("nav_event_side_reward");
                        else if (hasBattle)
                            label = Loc.Get("nav_event_side_battle");
                        else
                            label = Loc.Get("nav_event_side");
                    }

                    items.Add(new NavItem
                    {
                        Label         = label,
                        Distance      = dist,
                        Position      = pos,
                        LiveTransform = null,
                    });
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV:EVENT error: {ex.Message}");
                }
            }

            SortAndFilterUnreachable(items, playerPos);

            // Number duplicates within each label type
            var counts = new Dictionary<string, int>();
            var totals = new Dictionary<string, int>();
            foreach (var item in items)
            {
                if (!totals.ContainsKey(item.Label))
                    totals[item.Label] = 0;
                totals[item.Label]++;
            }

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (totals[item.Label] > 1)
                {
                    if (!counts.ContainsKey(item.Label))
                        counts[item.Label] = 0;
                    int number = ++counts[item.Label];
                    item.Label = $"{item.Label} {number}";
                    if (item.ArrivalLabel != null) item.ArrivalLabel = $"{item.ArrivalLabel} {number}";
                }
                items[i] = item;
                DebugLogger.LogGameValue("NAV:EVENT",
                    $"[{item.Label}] dist={item.Distance:F1} " +
                    $"pos=({item.Position.x:F1},{item.Position.y:F1},{item.Position.z:F1})");
            }

            _ctx.Categories[CAT_EVENT].AddRange(items);
        }
    }
}
