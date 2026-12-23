using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    // Partial class fragment of NavigationHandler: the audio navigation LIST
    // (modeless keyboard cycling, gamepad hold-overlay, category + item cursor
    // movement, announcements, and the scan that populates the list). See
    // NavigationHandler.cs for the auto-walk engine and
    // NavigationHandler.MapState.cs for map/floor/traversal tracking.
    public partial class NavigationHandler
    {
        #region Navigation List UI

        /// <summary>
        /// Makes the next list read rebuild (beacon tick or the user's key), as
        /// if the list had aged out. Use when the game changed under the list
        /// without a map change.
        /// </summary>
        private void MarkListStale() => _ctx.ListBuiltTime = float.NegativeInfinity;

        /// <summary>
        /// Age at which a category-cycle key rebuilds the background list.
        /// Item keys never refresh, so item order stays stable while cycling.
        /// </summary>
        private const float ListRefreshSeconds = 10f;

        /// <summary>When a modeless nav key last used the list (Time.time); see EnsureListReady.</summary>
        private float _lastNavKeyTime = -1000f;

        /// <summary>
        /// Modeless: previous category. Rebuilds the list first when stale.
        /// Returns true if the key press was acted on.
        /// </summary>
        public bool ModelessCategoryPrev()
        {
            if (!EnsureListReady(allowRefresh: true)) return false;
            NavCategoryPrev();
            return true;
        }

        /// <summary>Modeless: next category. See <see cref="ModelessCategoryPrev"/>.</summary>
        public bool ModelessCategoryNext()
        {
            if (!EnsureListReady(allowRefresh: true)) return false;
            NavCategoryNext();
            return true;
        }

        /// <summary>
        /// Modeless: previous item in the current category. Never refreshes a
        /// live list — item order stays stable while the user cycles.
        /// </summary>
        public bool ModelessItemPrev()
        {
            if (!EnsureListReady(allowRefresh: false)) return false;
            NavUp();
            return true;
        }

        /// <summary>Modeless: next item. See <see cref="ModelessItemPrev"/>.</summary>
        public bool ModelessItemNext()
        {
            if (!EnsureListReady(allowRefresh: false)) return false;
            NavDown();
            return true;
        }

        /// <summary>
        /// Modeless: starts an auto-walk to the selected item, or cancels the
        /// active walk (with speech — a deliberate cancel must never be silent).
        /// Spoken directions are cancelled the same way: the walk key is the
        /// player's one "stop guiding me" key, whichever aid is running.
        /// </summary>
        public bool ModelessAutoWalkToggle()
        {
            if (_ctx.Guide._guideActive && !_ctx.IsAutoWalking)
            {
                _ctx.Guide.CancelGuidanceSpoken();
                return true;
            }
            if (_ctx.Flight._flyActive)
            {
                _ctx.Flight.CancelAutoFlySpoken();
                return true;
            }
            if (_ctx.IsAutoWalking)
            {
                string label = _ctx.AutoWalkLabel;
                CancelAutoWalk();
                ScreenReader.Say(Loc.Get("nav_autowalk_cancelled", label));
                return true;
            }
            if (!EnsureListReady(allowRefresh: false)) return false;
            AutoWalkTo();
            return true;
        }

        /// <summary>
        /// Keyboard twin of the gamepad "L2 + left stick down" gesture: spoken
        /// directions to the selected item. Same rules as <see cref="SpokenGuidance.GuideTo"/>:
        /// a second press on the same item stops, a press on another item
        /// switches. Returns false (key passes through to the game) when the
        /// field is not free.
        /// </summary>
        public bool ModelessGuideToggle()
        {
            if (!EnsureListReady(allowRefresh: false)) return false;
            _ctx.Guide.GuideTo();
            return true;
        }

        /// <summary>
        /// Guarantees the background list is built and current before a modeless
        /// key acts. Rebuilds when the list is absent, built for another map, or
        /// (category keys only) older than <see cref="ListRefreshSeconds"/>.
        /// A rebuild preserves the selected category when it still has items.
        /// Returns false — silently, so the key passes through to the game —
        /// when the field is not free (menus, dialogue, battle).
        /// </summary>
        /// <param name="allowRefresh">Rebuild when older than <see cref="ListRefreshSeconds"/>.</param>
        /// <param name="fromUser">
        /// True for the modeless keys (the default). The beacon system passes false
        /// and refreshes only when the user has not touched the list for a while, so
        /// item order never changes under a cursor that is being cycled.
        /// </param>
        private bool EnsureListReady(bool allowRefresh, bool fromUser = true)
        {
            if (!IsFieldFree()) return false;
            if (fromUser) _lastNavKeyTime = Time.time;

            FieldmapID currentMap = FieldmapID.INVALID;
            try
            {
                var fm = FieldManager.Instance;
                if (fm != null) currentMap = fm.currentFieldmapID;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV EnsureListReady: map read failed ({ex.Message})");
            }

            // The beacons read the list whether it is open or closed: a closed
            // list on the same map is fresh until it ages out (closing used to
            // force an immediate full rebuild, two 200 ms stalls within half a
            // second in the 2026-09-06 Krosse log). The user's keys keep the
            // old rule — a closed list rebuilds so its cursor starts fresh.
            float age = Time.time - _ctx.ListBuiltTime;
            bool stale = currentMap != _ctx.ListBuiltMapID
                || !AnyCategoryPopulated()
                || _ctx.ListForceRebuild
                || (fromUser
                    ? (!_ctx.IsListOpen || (allowRefresh && age > ListRefreshSeconds))
                    : age > ListRefreshSeconds);
            if (!stale) return true;

            DebugLogger.LogState(
                $"NAV modeless rebuild: open={_ctx.IsListOpen} builtMap={_ctx.ListBuiltMapID} " +
                $"currentMap={currentMap} age={Time.time - _ctx.ListBuiltTime:F1}s");

            // A routine age refresh on the same map is not logged item by item:
            // the full dump is ~300 lines on a big dungeon floor, and writing it
            // stalled the game 0.6 s every 10 s. First builds, map changes, the
            // user's own opening of a closed list and forced rebuilds (after a
            // warp) still log everything.
            bool routine = currentMap == _ctx.ListBuiltMapID && AnyCategoryPopulated()
                && !_ctx.ListForceRebuild && !(fromUser && !_ctx.IsListOpen);
            _ctx.ListForceRebuild = false;
            bool hadSelection = TryGetSelection(out NavItem selected) && currentMap == _ctx.ListBuiltMapID;
            var buildTimer = System.Diagnostics.Stopwatch.StartNew();
            bool built;
            using (DebugLogger.Mute(routine))
                built = _ctx.Builder.BuildList();
            if (routine)
                DebugLogger.LogState(
                    $"NAV routine refresh: {buildTimer.ElapsedMilliseconds} ms, item log muted " +
                    $"({string.Join(", ", _ctx.Builder._buildPhases)}).");
            if (!built)
            {
                _ctx.IsListOpen = false;
                return false;
            }
            _ctx.IsListOpen = true;

            RestoreSelection(hadSelection, selected);
            return true;
        }

        /// <summary>
        /// True when a rebuild dropped the item under the cursor and the player has not
        /// heard the row that took its place. Walk, guide and item keys then read that
        /// row instead of acting on it.
        /// </summary>
        private bool _selectionLost;

        /// <summary>How far apart two scans may place the same unmoving item.</summary>
        private const float SameItemMeters = 2f;

        /// <summary>The item under the cursor, open list or not. False when there is none.</summary>
        private bool TryGetSelection(out NavItem item)
        {
            var cat = _ctx.Categories[_ctx.CategoryIndex];
            bool any = _ctx.ItemIndex >= 0 && _ctx.ItemIndex < cat.Count;
            item = any ? cat[_ctx.ItemIndex] : default;
            return any;
        }

        /// <summary>
        /// Puts the cursor back on the item it was on before a rebuild. Rows are sorted
        /// by distance, so after a few steps the same index is a different item.
        /// Without a previous item (new map) the cursor goes to the first row.
        /// </summary>
        private void RestoreSelection(bool hadSelection, NavItem selected)
        {
            int found = hadSelection ? FindSameItem(_ctx.Categories[_ctx.CategoryIndex], selected) : -1;
            if (found >= 0)
            {
                _ctx.ItemIndex = found;
                return;
            }

            if (_ctx.Categories[_ctx.CategoryIndex].Count == 0)
                _ctx.CategoryIndex = FirstNonEmptyCategoryFrom(0);
            _ctx.ItemIndex = 0;
            if (!hadSelection) return;
            _selectionLost = true;
            DebugLogger.LogState($"NAV selection: '{selected.Label}' is no longer listed — cursor reset.");
        }

        /// <summary>
        /// Index of the row that is the same object as <paramref name="wanted"/>, or -1.
        /// Labels alone cannot decide: numbers and "(above)" change with the player's
        /// position. Order: identity, live object, same spot, and for things that walk
        /// about a label only one row has (a battle reloads the objects).
        /// </summary>
        private int FindSameItem(List<NavItem> rows, NavItem wanted)
        {
            if (!string.IsNullOrEmpty(wanted.Identity))
                return rows.FindIndex(r => r.Identity == wanted.Identity);

            int index = rows.FindIndex(r => IsSameTransform(r.LiveTransform, wanted.LiveTransform));
            if (index >= 0) return index;

            float best = float.MaxValue;
            for (int i = 0; i < rows.Count; i++)
            {
                float dist = Vector3.Distance(rows[i].Position, wanted.Position);
                if (dist > SameItemMeters) continue;
                // Things stacked on one spot: the same label wins over the nearer one.
                if (rows[i].Label != wanted.Label) dist += SameItemMeters;
                if (dist < best) { best = dist; index = i; }
            }
            if (index >= 0 || wanted.LiveTransform is null || _ctx.CategoryIndex == CAT_ENEMY) return index;

            var sameLabel = rows.FindAll(r => r.Label == wanted.Label);
            return sameLabel.Count == 1 ? rows.FindIndex(r => r.Label == wanted.Label) : -1;
        }

        /// <summary>
        /// Native object comparison: two fetches of one object can be two managed wrappers.
        /// Works for destroyed objects too, which Unity's own == would call null.
        /// </summary>
        internal static bool IsSameTransform(Transform a, Transform b) =>
            a is not null && b is not null && a.Pointer == b.Pointer;

        /// <summary>
        /// Reads the row under the cursor when it silently replaced the one the player
        /// had chosen. Returns true when it did, and the key press is then used up.
        /// </summary>
        internal bool AnnounceReplacedSelection()
        {
            if (!_selectionLost) return false;
            AnnounceCurrentItem();
            return true;
        }

        /// <summary>
        /// Drops the background list (called on map change — its items belong to
        /// the old map). The next modeless key rebuilds. Leaves the gamepad
        /// overlay alone; it manages its own lifecycle via open/close.
        /// </summary>
        public void InvalidateNavList()
        {
            if (_gamepadNavActive) return;
            _ctx.IsListOpen = false;
            for (int i = 0; i < CAT_COUNT; i++) _ctx.Categories[i].Clear();
        }

        /// <summary>
        /// Opens the navigation list for gamepad use (L2 modifier pressed).
        /// Cancels auto-walk if active, checks field is free, scans, opens.
        /// Sets <see cref="_gamepadNavActive"/> to enable input suppression.
        /// </summary>
        public void GamepadOpenNav()
        {
            DebugLogger.LogState("GamepadOpenNav called.");

            if (_ctx.Flight._flyActive)
            {
                // Same side effect as for a walk: say that the flight ended.
                DebugLogger.LogState("GamepadOpenNav: cancelling auto-fly first.");
                _ctx.Flight.CancelAutoFlySpoken();
            }
            else if (_ctx.IsAutoWalking)
            {
                // Opening the menu cancels the walk as a SIDE EFFECT — say so,
                // or the player believes the walk is still running (proven by
                // the 2026-08-29 world-map fishing test: the walk was 23m from
                // its goal when a menu open silently killed it).
                DebugLogger.LogState("GamepadOpenNav: cancelling auto-walk first.");
                string label = _ctx.AutoWalkLabel;
                CancelAutoWalk();
                ScreenReader.Say(Loc.Get("nav_autowalk_cancelled", label));
            }

            if (!IsFieldFree())
            {
                DebugLogger.LogState("GamepadOpenNav: IsFieldFree=false, aborting.");
                return;
            }

            DebugLogger.LogState("GamepadOpenNav: IsFieldFree=true, scanning...");
            ScanAndOpenList();

            if (_ctx.IsListOpen)
            {
                // Refresh which game actions the held modifier (L2) must block —
                // the player can rebind pad buttons in the game config.
                RebuildModifierSuppressSet();
                _gamepadNavActive = true;
                DebugLogger.LogState("GamepadOpenNav: list opened, _gamepadNavActive=true.");
            }
            else
            {
                DebugLogger.LogState("GamepadOpenNav: ScanAndOpenList did not open the list.");
            }
        }

        /// <summary>
        /// Closes the navigation list for gamepad use (L2 modifier released).
        /// Closes silently (no "closed" announcement) and disables input suppression.
        /// Category and item indices persist so the user can quickly reopen.
        /// </summary>
        public void GamepadCloseNav()
        {
            DebugLogger.LogState($"GamepadCloseNav called. _isOpen={_ctx.IsListOpen} _gamepadNavActive={_gamepadNavActive}");
            _gamepadNavActive = false;

            // The items are deliberately KEPT: every user path rebuilds on the
            // next open anyway (GamepadOpenNav scans, the modeless keys treat a
            // closed list as stale), while the beacons keep reading the closed
            // list instead of forcing a full rebuild the moment L2 is released
            // (a 370 ms stutter on the world map, log 2026-09-06).
            _ctx.IsListOpen = false;
            // No announcement — user knows they released the modifier.
        }

        /// <summary>Moves to the next item in the current category. Wraps around.</summary>
        public void NavDown()
        {
            if (!_ctx.IsListOpen) return;
            _lastNavKeyTime = Time.time;
            if (AnnounceReplacedSelection()) return;
            var cat = _ctx.Categories[_ctx.CategoryIndex];
            if (cat.Count == 0) return;
            _ctx.ItemIndex = (_ctx.ItemIndex + 1) % cat.Count;
            AnnounceCurrentItem();
        }

        /// <summary>Moves to the previous item in the current category. Wraps around.</summary>
        public void NavUp()
        {
            if (!_ctx.IsListOpen) return;
            _lastNavKeyTime = Time.time;
            if (AnnounceReplacedSelection()) return;
            var cat = _ctx.Categories[_ctx.CategoryIndex];
            if (cat.Count == 0) return;
            _ctx.ItemIndex = (_ctx.ItemIndex - 1 + cat.Count) % cat.Count;
            AnnounceCurrentItem();
        }

        /// <summary>
        /// Moves to the next non-empty category and announces it. With only one
        /// non-empty category the current one is re-announced — a press must
        /// always produce audible feedback.
        /// </summary>
        public void NavCategoryNext()
        {
            if (!_ctx.IsListOpen) return;
            _lastNavKeyTime = Time.time;
            int next = FirstNonEmptyCategoryFrom(_ctx.CategoryIndex + 1);
            if (next != _ctx.CategoryIndex)
            {
                _ctx.CategoryIndex = next;
                _ctx.ItemIndex     = 0;
            }
            AnnounceCategory();
        }

        /// <summary>Moves to the previous non-empty category and announces it.</summary>
        public void NavCategoryPrev()
        {
            if (!_ctx.IsListOpen) return;
            _lastNavKeyTime = Time.time;
            int prev = LastNonEmptyCategoryBefore(_ctx.CategoryIndex);
            if (prev != _ctx.CategoryIndex)
            {
                _ctx.CategoryIndex = prev;
                _ctx.ItemIndex     = 0;
            }
            AnnounceCategory();
        }

        /// <summary>Announces the current item as "[label], [distance] units."</summary>
        private void AnnounceCurrentItem()
        {
            _selectionLost = false;
            var cat = _ctx.Categories[_ctx.CategoryIndex];
            if (cat.Count == 0 || _ctx.ItemIndex >= cat.Count) return;
            var item = cat[_ctx.ItemIndex];
            ScreenReader.Say(_ctx.Warps.ItemLine("nav_item", null, item));
        }

        /// <summary>
        /// Announces the current category and its first item as
        /// "[category]. [label], [distance] units."
        /// </summary>
        private void AnnounceCategory()
        {
            _selectionLost = false;
            var    cat     = _ctx.Categories[_ctx.CategoryIndex];
            string catName = CurrentCategoryName;
            if (cat.Count == 0)
            {
                ScreenReader.Say(Loc.Get("nav_category_empty", catName));
                return;
            }
            var item = cat[_ctx.ItemIndex];
            ScreenReader.Say(_ctx.Warps.ItemLine("nav_category", catName, item));
        }

        /// <summary>
        /// Distance to an item measured from the player's CURRENT position.
        /// The background list can be minutes old, so the distance captured at
        /// build time misleads; falls back to it when live data is unavailable.
        /// </summary>
        internal int LiveDistanceUnits(NavItem item)
        {
            try
            {
                if (FieldState.TryGetControlPosition(out Vector3 playerPos))
                {
                    Vector3 target = item.LiveTransform != null
                        ? item.LiveTransform.position
                        : item.Position;
                    return DistanceUnits(Vector3.Distance(playerPos, target));
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV live distance failed: {ex.Message}");
            }
            return DistanceUnits(item.Distance);
        }

        /// <summary>
        /// Scans the field and opens the navigation list with an announcement —
        /// the gamepad hold-overlay entry path. (Modeless keyboard keys rebuild
        /// silently via EnsureListReady instead.)
        /// </summary>
        private void ScanAndOpenList()
        {
            if (!TryReuseWorldmapList() && !_ctx.Builder.BuildList()) return;

            _ctx.IsListOpen = true;
            _ctx.CategoryIndex = FirstNonEmptyCategoryFrom(0);
            _ctx.ItemIndex     = 0;
            _selectionLost        = false;
            _lastNavKeyTime       = Time.time;

            var firstItem = _ctx.Categories[_ctx.CategoryIndex][0];
            ScreenReader.Say(_ctx.Warps.ItemLine("nav_open", _ctx.Warps.OpeningLead(CurrentCategoryName), firstItem));
        }

        /// <summary>True when any category holds an item (the list has been built for some map).</summary>
        private bool AnyCategoryPopulated()
        {
            for (int i = 0; i < CAT_COUNT; i++)
                if (_ctx.Categories[i].Count > 0) return true;
            return false;
        }

        /// <summary>
        /// A world map list younger than this (s) is reopened without the full
        /// scan; only the things that change (chests, enemies, landmarks) are
        /// rescanned. Towns, dungeons and fishing spots come from game data and
        /// never move, yet they are what the full scan spends its ~400 ms on.
        /// </summary>
        private const float WorldmapListReuseSeconds = 60f;

        /// <summary>
        /// Reopens a fresh world map list without the full scan (three L2
        /// presses cost three 400 ms stalls in the 2026-09-06 log). Returns
        /// false when a full build is needed: not the world map, another map,
        /// nothing built yet, or the list is older than
        /// <see cref="WorldmapListReuseSeconds"/>.
        /// </summary>
        private bool TryReuseWorldmapList()
        {
            try
            {
                var fm = FieldManager.Instance;
                if (fm == null || !fm.IsWorldmap()) return false;
                if (fm.currentFieldmapID != _ctx.ListBuiltMapID) return false;
                if (_ctx.Categories[CAT_LOCATION].Count == 0) return false;
                if (Time.time - _ctx.ListBuiltTime > WorldmapListReuseSeconds) return false;
                // Mounting or dismounting changes the reachability annotations
                // and the psynard row — a full rebuild, never the stale list
                // ("Flying to X, unreachable on foot", 2026-09-27 15:11).
                if (WorldmapTravel.CurrentMode() != _ctx.ListBuiltTravelMode) return false;

                if (!FieldState.TryGetControlPosition(out Vector3 playerPos)) return false;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                _ctx.IsWorldmap = true;
                _ctx.Builder.BuildChests(playerPos);
                _ctx.Builder.BuildEnemies(playerPos);
                _ctx.Builder.BuildMarkers(fm.FieldLocationPointList, playerPos);
                DebugLogger.LogState(
                    $"NAV list reused (world map, age {Time.time - _ctx.ListBuiltTime:F0}s): chests={_ctx.Categories[CAT_CHEST].Count} " +
                    $"enemies={_ctx.Categories[CAT_ENEMY].Count} markers={_ctx.Categories[CAT_MARKER].Count} " +
                    $"rescanned in {sw.ElapsedMilliseconds} ms");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV list reuse failed ({ex.Message}) — full scan instead.");
                return false;
            }
        }

        internal bool IsFieldFree() => FieldState.IsFieldFree();

        private int FirstNonEmptyCategoryFrom(int startIndex)
        {
            for (int i = 0; i < CAT_COUNT; i++)
            {
                int idx = (startIndex + i) % CAT_COUNT;
                if (_ctx.Categories[idx].Count > 0) return idx;
            }
            return startIndex % CAT_COUNT;
        }

        private int LastNonEmptyCategoryBefore(int startIndex)
        {
            for (int i = 1; i <= CAT_COUNT; i++)
            {
                int idx = (startIndex - i + CAT_COUNT) % CAT_COUNT;
                if (_ctx.Categories[idx].Count > 0) return idx;
            }
            return startIndex;
        }

        private static int DistanceUnits(float dist) => (int)Math.Round(dist);
        #endregion
    }
}
