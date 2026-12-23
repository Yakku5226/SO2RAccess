using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Map settle and late exits

        // After a scene load the field turns free TWICE: once for a moment
        // (~0.5 s after the load), then the map's start-up event runs ("event
        // running", ~0.1 s) and the field is free again. The game creates the
        // map-exit triggers (FieldMapjumpCollision) during that start-up event:
        // every list built in the first free moment had 0 exits, every list
        // built after the second had them all (logs 2026-12-01/02, 20+ map
        // entries). The list then waited for its 10 s refresh, so exits (and
        // their door beacons) appeared 10+ s after entering a map (user report
        // 2026-12-02, "especially in cities"). Two parts:
        //  * automatic list builds (the beacons, and anything else that builds
        //    the list on its own, see MapSettled) wait until the field has
        //    stayed free for MapSettleSeconds after a scene load;
        //  * for ExitWatchSeconds after that, the live exit count is compared
        //    with the list's twice a second; a difference marks the list stale
        //    (a list key or the next beacon tick rebuilds it), for maps whose
        //    start-up takes longer and for a list key pressed before settling.

        /// <summary>How long (s) the field must stay free after a scene load before automatic list builds run.</summary>
        private const float MapSettleSeconds = 0.5f;

        /// <summary>How long (s) after settling the live exit count is still compared with the list's.</summary>
        private const float ExitWatchSeconds = 20f;

        /// <summary>Seconds between two exit counts while watching.</summary>
        private const float ExitWatchPollSeconds = 0.5f;

        /// <summary>A scene loaded and the field has not yet stayed free for <see cref="MapSettleSeconds"/>.</summary>
        private bool _mapSettlePending;

        /// <summary>When the field last turned free (Time.time); negative while it is not free.</summary>
        private float _fieldFreeSince = -1f;

        private float _exitWatchUntil = float.NegativeInfinity;
        private float _exitWatchNextPoll;

        /// <summary>Map-exit triggers the last list build found (<see cref="BuildExits"/>); -1 = none built yet.</summary>
        private int _listExitCount = -1;

        /// <summary>
        /// Called from <c>Main.OnSceneWasLoaded</c>: holds automatic list builds
        /// until the new scene has settled (see the region notes).
        /// </summary>
        public void OnSceneChangeSettle()
        {
            _mapSettlePending = true;
            _fieldFreeSince = -1f;
        }

        /// <summary>False from a scene load until the field has stayed free for <see cref="MapSettleSeconds"/>.</summary>
        private bool MapSettled => !_mapSettlePending;

        /// <summary>Every frame from <see cref="Update"/>: tracks how long the field has been free, settles, watches exits.</summary>
        private void UpdateMapSettle()
        {
            bool free = IsFieldFree();
            if (!free) _fieldFreeSince = -1f;
            else if (_fieldFreeSince < 0f) _fieldFreeSince = Time.time;

            if (_mapSettlePending && free && Time.time - _fieldFreeSince >= MapSettleSeconds)
            {
                _mapSettlePending = false;
                _exitWatchUntil = Time.time + ExitWatchSeconds;
                _exitWatchNextPoll = Time.time;
                DebugLogger.LogState($"NAV: map settled ({LiveExits().Count} map exits in the scene).");
            }

            if (free) UpdateExitWatch();
        }

        /// <summary>
        /// While watching, marks the list stale when the scene holds a different
        /// number of map exits than the list was built with. Field maps only:
        /// the world map's list is built and refreshed by its own rules.
        /// </summary>
        private void UpdateExitWatch()
        {
            if (Time.time > _exitWatchUntil || Time.time < _exitWatchNextPoll) return;
            _exitWatchNextPoll = Time.time + ExitWatchPollSeconds;
            if (_listExitCount < 0 || _ctx.IsWorldmap || !ListBuiltForCurrentMap()) return;

            int live = LiveExits().Count;
            if (live == _listExitCount) return;
            DebugLogger.LogState(
                $"NAV:EXITWATCH {live} map exits in the scene, the list has {_listExitCount} — list marked stale.");
            _listExitCount = live;   // one refresh per change, not one per poll
            MarkListStale();
        }

        /// <summary>The map-exit triggers in the scene now (none until the map's start-up event has run).</summary>
        private static List<FieldMapjumpCollision> LiveExits()
        {
            var exits = new List<FieldMapjumpCollision>();
            try
            {
                var found = UnityEngine.Object.FindObjectsOfType<FieldMapjumpCollision>();
                if (found != null)
                    foreach (var exit in found)
                        if (exit != null) exits.Add(exit);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV: exit scan failed: {ex.Message}");
            }
            return exits;
        }

        /// <summary>True when the background list was built for the map the player is on.</summary>
        private bool ListBuiltForCurrentMap()
        {
            try
            {
                var fm = FieldManager.Instance;
                return fm != null && fm.currentFieldmapID == _listBuiltMapID;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:EXITWATCH map read failed: {ex.Message}");
                return false;
            }
        }

        #endregion
    }
}
