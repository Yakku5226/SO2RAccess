using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using static SO2RAccess.Compass;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    // On the psynard the whole world map can be reached, but the game only creates the raid enemies and
    // chests near the party. The rest are listed from the game's own placement tables (user request
    // 2026-12-25), each with the place it lies near, so the player knows where on the map it is.
    // On foot and on the bunny nothing changes: only what stands nearby is listed.
    internal sealed partial class NavigationListBuilder
    {
        /// <summary>A live object this close (m) to a table row is that row's object.</summary>
        private const float SamePlacementMeters = 60f;

        /// <summary>Closer to its place than this (m), a target is simply "near" it.</summary>
        private const float NearPlaceMeters = 40f;

        /// <summary>True while the party flies: the list then covers the whole world map.</summary>
        private bool ListsWholeWorldmap => _ctx.IsWorldmap && FieldState.IsRidingPsynard();

        /// <summary>
        /// Adds the raid enemies of this world that are not among the live ones in
        /// <paramref name="items"/>. Rows outside the story window or already defeated are
        /// left out. Every row is logged with its reason.
        /// </summary>
        /// <param name="items">The enemies found in the scene; the far ones are appended.</param>
        /// <param name="liveRaids">Party ID and position of the raid enemies found in the scene.</param>
        /// <param name="playerPos">Where the psynard is.</param>
        private void AddFarRaidEnemies(List<NavItem> items, List<(int party, Vector3 pos)> liveRaids, Vector3 playerPos)
        {
            if (!ListsWholeWorldmap) return;
            try
            {
                var pm = ParameterManager.Instance;
                var user = pm?.UserParameter;
                var table = pm?.GetRaidEnemySymbolParameter();
                var world = FieldManager.Instance?.WorldmapID ?? WorldmapID.INVALID;
                if (user == null || table == null)
                {
                    DebugLogger.LogState("NAV:RAID no raid enemy table.");
                    return;
                }

                int progress = user.MainScenarioProgress;
                bool IsLive(ConstRaidEnemySymbolParameter r) => liveRaids.Exists(
                    l => l.party == r.EnemyPartyID && HorizontalDistance(l.pos, r.position) < SamePlacementMeters);

                // That the flag means "defeated" is read from its name only. An enemy standing there with
                // the flag set would disprove it; then nothing is left out because of the flag.
                bool flagTrusted = true;
                for (int i = 0; i < table.Count; i++)
                    if (table[i] != null && table[i].WorldmapID == world && user.GetRaidEnemySymbolFlag(i) && IsLive(table[i]))
                    {
                        flagTrusted = false;
                        DebugLogger.LogState($"NAV:RAID row {i} stands there with its flag set: the flag is not 'defeated', ignored.");
                    }

                for (int i = 0; i < table.Count; i++)
                {
                    var row = table[i];
                    if (row == null || row.WorldmapID != world) continue;
                    Vector3 pos = row.position;
                    int party = row.EnemyPartyID;
                    bool inWindow = progress >= row.StartScenarioProgress
                        && (row.EndScenarioProgress <= 0 || progress <= row.EndScenarioProgress);
                    bool defeated = user.GetRaidEnemySymbolFlag(i);
                    bool live = IsLive(row);
                    DebugLogger.LogState(
                        $"NAV:RAID row {i} party={party} level={row.Level} pos=({pos.x:F0},{pos.y:F0},{pos.z:F0}) " +
                        $"story=[{row.StartScenarioProgress},{row.EndScenarioProgress}] now={progress} flag={defeated} live={live} " +
                        $"dist={HorizontalDistance(playerPos, pos):F0}.");
                    if (live || (defeated && flagTrusted) || !inWindow) continue;

                    string name = EnemyPartyName(party);
                    string label = string.IsNullOrEmpty(name)
                        ? Loc.Get("nav_enemy_typed", Loc.Get("nav_enemy_raid"))
                        : Loc.Get("nav_enemy_named", name, Loc.Get("nav_enemy_raid"));
                    items.Add(new NavItem
                    {
                        Label    = label,
                        Distance = Vector3.Distance(playerPos, pos),
                        Position = pos,
                        Identity = "raid:" + i,
                    });
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:RAID table read failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Adds the unopened chests of this world map that are not among the live ones in
        /// <paramref name="items"/>. The opened state is the save flag, the same number the
        /// live chest carries.
        /// </summary>
        private void AddFarChests(List<NavItem> items, Vector3 playerPos)
        {
            if (!ListsWholeWorldmap) return;
            try
            {
                var pm = ParameterManager.Instance;
                var user = pm?.UserParameter;
                var fm = FieldManager.Instance;
                var table = fm != null ? pm?.GetTreasureBoxParameter(fm.currentFieldmapID) : null;
                if (user == null || table == null)
                {
                    DebugLogger.LogState("NAV:FARCHEST no chest table for this map.");
                    return;
                }

                var listed = new HashSet<string>();
                foreach (var item in items) listed.Add(item.Identity ?? "");
                int opened = 0, added = 0, near = 0;
                for (int i = 0; i < table.Count; i++)
                {
                    var row = table[i];
                    if (row == null) continue;
                    if (listed.Contains("chest:" + row.Flag)) { near++; continue; }
                    if (row.Flag > 0 && user.GetTreasureBoxFlag((uint)row.Flag)) { opened++; continue; }
                    Vector3 pos = row.Position;
                    items.Add(new NavItem
                    {
                        Label    = Loc.Get("nav_chest_unopened"),
                        Distance = Vector3.Distance(playerPos, pos),
                        Position = pos,
                        Identity = row.Flag > 0 ? "chest:" + row.Flag : null,
                    });
                    added++;
                    DebugLogger.LogState(
                        $"NAV:FARCHEST flag={row.Flag} pos=({pos.x:F0},{pos.y:F0},{pos.z:F0}) scenarioFlag={row.ScenarioFlag}.");
                }
                DebugLogger.LogState(
                    $"NAV:FARCHEST {table.Count} in the table: {near} live, {opened} opened, {added} added.");
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:FARCHEST table read failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Says where on the world map each target lies: "…, 120 meters North of Krosse City".
        /// Only while flying; the short name stays for the messages of the flight.
        /// </summary>
        private void NamePlacesNearby(List<NavItem> items)
        {
            if (!ListsWholeWorldmap) return;
            var places = _ctx.Categories[CAT_LOCATION];
            if (places.Count == 0) return;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                NavItem nearest = places[0];
                float best = float.MaxValue;
                foreach (var place in places)
                {
                    float d = HorizontalDistance(place.Position, item.Position);
                    if (d >= best) continue;
                    best = d;
                    nearest = place;
                }
                if (!WorldmapWalker.PlaceNameByLabel.TryGetValue(nearest.Label, out string name)) name = nearest.Label;
                item.ArrivalLabel ??= item.Label;
                item.Label = best < NearPlaceMeters
                    ? Loc.Get("nav_near_place", item.Label, name)
                    : Loc.Get("nav_from_place", item.Label, Mathf.RoundToInt(best),
                        GetCompassDirection(nearest.Position, item.Position, worldRelative: true), name);
                items[i] = item;
            }
        }

        /// <summary>Name of an enemy party's first member, "" when unknown.</summary>
        private static string EnemyPartyName(int partyID)
        {
            if (partyID == 0) return "";
            try
            {
                var members = ParameterManager.Instance?.GetEnemyParameterListByPartyID(partyID);
                string key = members != null && members.Count > 0 ? members[0].charaNameID : null;
                return string.IsNullOrEmpty(key) ? "" : TextUtil.ResolveCharaNameKey(key,
                    TextManager.MessageType.System, TextManager.MessageType.Skill, TextManager.MessageType.Item) ?? "";
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ENEMY name of party {partyID} failed: {ex.Message}");
                return "";
            }
        }
    }
}
