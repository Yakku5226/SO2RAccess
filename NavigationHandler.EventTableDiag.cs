using Il2CppGame;
using System;
using System.Collections.Generic;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Sub-event table diagnostic (debug mode only)

        /// <summary>Map whose exit table <see cref="LogMapjumpTable"/> last wrote (once per visit).</summary>
        private static FieldmapID _mapjumpTableLoggedFor = FieldmapID.INVALID;

        /// <summary>
        /// Debug-only: dumps every sub-event the game defines for the current map,
        /// with the conditions that enable it, plus the player's current story and
        /// sub-scenario progress. A single event trigger (one `ev_sub_...` object)
        /// can carry several stages that unlock at different progress values; the
        /// live trigger only reports the stage that is enabled NOW. This dump shows
        /// the later stages too — e.g. a "we could climb up here if we tried" hint
        /// stage followed by the actual climb stage and what gates it.
        /// Reads ParameterManager.GetSubEventParameter(FieldmapID) and
        /// UserParameter.GetSubScenarioProgress(SubScenarioID).
        /// </summary>
        private static void LogSubEventTable(FieldmapID mapID)
        {
            if (!Main.DebugMode) return;

            try
            {
                var pm = ParameterManager.Instance;
                var user = pm?.UserParameter;
                var table = pm?.GetSubEventParameter(mapID);
                if (table == null)
                {
                    DebugLogger.LogState($"NAV:SUBEVT table for {mapID} is null.");
                    return;
                }

                int mainProgress = -1;
                try { if (user != null) mainProgress = user.MainScenarioProgress; }
                catch (Exception ex) { DebugLogger.LogState($"NAV:SUBEVT main progress: {ex.Message}"); }

                DebugLogger.LogState(
                    $"NAV:SUBEVT table for {mapID}: {table.Count} entries. mainScenarioProgress={mainProgress}");

                for (int i = 0; i < table.Count; i++)
                {
                    var e = table[i];
                    if (e == null) continue;

                    int subProgress = -1;
                    try { if (user != null) subProgress = user.GetSubScenarioProgress(e.SubScenarioID); }
                    catch (Exception ex) { DebugLogger.LogState($"NAV:SUBEVT sub progress: {ex.Message}"); }

                    DebugLogger.LogState(
                        $"NAV:SUBEVT [{i}] placement='{e.PlacementID}' start={e.EventStartType} " +
                        $"function='{e.EventFunction}' sub={e.SubScenarioID} " +
                        $"subRange={e.StartSubScenarioProgress}..{e.EndSubScenarioProgress} next={e.NextSubScenarioProgress} " +
                        $"(current={subProgress}) mainRange={e.StartMainScenarioProgress}..{e.EndMainScenarioProgress} " +
                        $"mapjump={e.MapjumpID} nextMap={e.NextFieldmapID} treasure={e.TreasureID} enemyParty={e.EnemyPartyID} " +
                        $"enablePlayer={e.EnablePlayerID} disablePlayer={e.DisablePlayerID} partyCount={e.PartyCount} " +
                        $"enableFlags={FormatFlags(e.EnableFlag)} disableFlags={FormatFlags(e.DisableFlag)} " +
                        $"hiddenIcon={e.IsDisableIcon}");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:SUBEVT dump failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Debug-only: every map exit the game defines for this map (placement
        /// table, with the story range and save flag that gate it) and every
        /// exit collision in the scene INCLUDING switched-off ones, which the
        /// Exits list cannot see (it finds active objects only). Written for the
        /// Field of Wisdom entrance hall, whose middle entrance never appeared
        /// in the list (user report 2026-12-01).
        /// </summary>
        private static void LogMapjumpTable(FieldmapID mapID)
        {
            // Once per map visit: the list rebuilds every 10 s.
            if (!Main.DebugMode || mapID == _mapjumpTableLoggedFor) return;
            _mapjumpTableLoggedFor = mapID;

            try
            {
                var table = ParameterManager.Instance?.GetMapjumpParameter(mapID);
                DebugLogger.LogState($"NAV:MAPJUMP table for {mapID}: {(table == null ? "null" : table.Count + " entries")}.");
                for (int i = 0; table != null && i < table.Count; i++)
                {
                    var e = table[i];
                    if (e == null) continue;
                    DebugLogger.LogState(
                        $"NAV:MAPJUMP [{i}] id={e.MapjumpID} type={e.MapjumpType} icon={e.MapIconType} " +
                        $"control='{e.ControlObjectName}' progress={e.StartScenarioProgress}..{e.EndScenarioProgress} " +
                        $"flag={e.ScenarioFlag}={(SwitchPuzzleModel.IsFlagSet(e.ScenarioFlag) ? 1 : 0)}");
                }

                var live = UnityEngine.Resources.FindObjectsOfTypeAll<FieldMapjumpCollision>();
                for (int i = 0; live != null && i < live.Length; i++)
                {
                    var c = live[i];
                    if (c == null || !c.gameObject.scene.IsValid()) continue;   // prefabs and assets
                    var p = c.transform.position;
                    DebugLogger.LogState(
                        $"NAV:MAPJUMP live '{c.name}' active={c.gameObject.activeInHierarchy} id={c.MapjumpID} " +
                        $"dest={c.FieldmapID} type={c.mapjumpType} icon={c.IconType}/{c.SubIconType} " +
                        $"control='{c.ControlObjectName}' pos=({p.x:F1},{p.y:F1},{p.z:F1})");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:MAPJUMP dump failed: {ex.Message}");
            }
        }

        /// <summary>Formats a scenario-flag list for the log.</summary>
        private static string FormatFlags(Il2CppSystem.Collections.Generic.List<ScenarioFlag> flags)
        {
            if (flags == null || flags.Count == 0) return "[]";
            var names = new List<string>(flags.Count);
            for (int i = 0; i < flags.Count; i++) names.Add(flags[i].ToString());
            return "[" + string.Join(",", names) + "]";
        }

        #endregion
    }
}
