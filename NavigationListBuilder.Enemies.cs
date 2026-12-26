using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    // Partial class fragment of NavigationListBuilder: Enemy scanning + type naming (BuildEnemies, GetEnemyTypeName).
    internal sealed partial class NavigationListBuilder
    {
        /// <summary>
        /// Scans for FieldEnemy objects and builds the Enemies category.
        /// Resolves enemy names from party data via ParameterManager + TextManager.
        /// </summary>
        internal void BuildEnemies(Vector3 playerPos)
        {
            _ctx.Categories[CAT_ENEMY].Clear();

            var found = UnityEngine.Object.FindObjectsOfType<FieldEnemy>();
            var pm = ParameterManager.Instance;
            var items = new List<NavItem>();
            var liveRaids = new List<(int party, Vector3 pos)>();

            for (int i = 0; found != null && i < found.Length; i++)
            {
                var enemy = found[i];
                if (enemy == null) continue;

                Vector3 pos  = enemy.transform.position;
                float   dist = Vector3.Distance(playerPos, pos);

                // World map: skip distant enemies.
                if (_ctx.IsWorldmap && dist > WorldmapWalker.WorldmapEnemyMaxDistance) continue;

                // Get symbol type for difficulty label
                string typeName = "";
                try
                {
                    var symbolType = enemy.EnemySymbolType;
                    typeName = GetEnemyTypeName(symbolType);
                }
                catch { }

                // Resolve enemy name via encounter chain: FieldEnemy.EncountID → encounter
                // params → partyID → enemy params → name. A raid enemy has no encounter,
                // it carries its party itself.
                string enemyName = "";
                try
                {
                    int encountID = enemy.encountID;
                    var encParams = encountID != 0 ? pm?.GetFieldmapEncountParameter(encountID) : null;
                    int partyID = encParams != null && encParams.Count > 0
                        ? encParams[0].enemyPartyID : enemy.EnemyPartyID;
                    enemyName = EnemyPartyName(partyID);
                    if (enemy.EnemySymbolType == FieldEnemySymbolType.Raid) liveRaids.Add((enemy.EnemyPartyID, pos));
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState(
                        $"NAV:ENEMY name resolve failed: {ex.Message}");
                }

                // Build label: "Name, type" or "Type enemy" fallback
                string label;
                if (!string.IsNullOrEmpty(enemyName))
                {
                    label = string.IsNullOrEmpty(typeName)
                        ? enemyName
                        : Loc.Get("nav_enemy_named", enemyName, typeName);
                }
                else
                {
                    label = string.IsNullOrEmpty(typeName)
                        ? Loc.Get("nav_enemy_unknown")
                        : Loc.Get("nav_enemy_typed", typeName);
                }

                items.Add(new NavItem
                {
                    Label         = label,
                    Distance      = dist,
                    Position      = pos,
                    LiveTransform = enemy.transform,
                });

                DebugLogger.LogGameValue("NAV:ENEMY",
                    $"label='{label}' type={typeName} " +
                    $"partyID={enemy.EnemyPartyID} symbolID={enemy.SymbolID} pos=({pos.x:F0},{pos.z:F0}) dist={dist:F1}");
            }
            AddFarRaidEnemies(items, liveRaids, playerPos); // NavigationListBuilder.FarTargets.cs
            if (items.Count == 0) return;

            SortAndFilterUnreachable(items, playerPos);

            // Number duplicates of the same base label
            var labelCounts = new Dictionary<string, int>();
            foreach (var item in items)
            {
                if (!labelCounts.ContainsKey(item.Label))
                    labelCounts[item.Label] = 0;
                labelCounts[item.Label]++;
            }

            var labelNums = new Dictionary<string, int>();
            for (int i = 0; i < items.Count; i++)
            {
                string baseLabel = items[i].Label;
                if (labelCounts[baseLabel] > 1)
                {
                    if (!labelNums.ContainsKey(baseLabel))
                        labelNums[baseLabel] = 1;
                    var item = items[i];
                    int number = labelNums[baseLabel]++;
                    item.Label = $"{baseLabel} {number}";
                    if (item.ArrivalLabel != null) item.ArrivalLabel = $"{item.ArrivalLabel} {number}";
                    items[i] = item;
                }
            }

            NamePlacesNearby(items);
            _ctx.Categories[CAT_ENEMY].AddRange(items);
        }

        /// <summary>Returns a friendly name for the enemy symbol type.</summary>
        private static string GetEnemyTypeName(FieldEnemySymbolType type)
        {
            switch (type)
            {
                case FieldEnemySymbolType.Weak:
                case FieldEnemySymbolType.SubspecificWeak:
                    return Loc.Get("nav_enemy_weak");
                case FieldEnemySymbolType.Medium:
                case FieldEnemySymbolType.SubspecificMedium:
                    return Loc.Get("nav_enemy_medium");
                case FieldEnemySymbolType.Strong:
                case FieldEnemySymbolType.SubspecificStrong:
                    return Loc.Get("nav_enemy_strong");
                case FieldEnemySymbolType.Raid:
                    return Loc.Get("nav_enemy_raid");
                default:
                    return "";
            }
        }
    }
}
