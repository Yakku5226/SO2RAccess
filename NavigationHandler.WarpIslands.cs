using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppGame;
using UnityEngine;
using static SO2RAccess.FlatGeometry;
using static SO2RAccess.Compass;

namespace SO2RAccess
{
    public partial class NavigationHandler
    {
        #region Warp islands — letters for the parts of a warp maze

        // Field of Wisdom (MF_0036_02A), 2026-12-13: "Switch 1, no path, 80
        // meters" gives a blind player nothing to plan with. Every island of the
        // maze gets a fixed letter, and while the islands are known the list says
        // where a thing is: "Switch 3, island F, 61 meters North East". The
        // player still has to work out which panels lead there: the mod never
        // plans a route through the warps.

        /// <summary>Where the story enters the Field of Wisdom labyrinth (its left door).</summary>
        private static readonly Vector3 WisdomEntrance = new Vector3(27f, 0f, -18f);

        private WarpIslandMap _warpIslandMap;
        private FieldmapID _warpIslandMapId = FieldmapID.INVALID;

        /// <summary>Failed builds for the current map; the build is costly, so it is not repeated forever.</summary>
        private int _warpIslandFailures;
        private const int MaxWarpIslandBuilds = 3;

        /// <summary>The islands of the current map; null when it is no two-colour warp maze.</summary>
        private WarpIslandMap WarpIslands =>
            _warpTwoColour && _warpIslandMapId == _warpStateMap ? _warpIslandMap : null;

        /// <summary>
        /// Builds the island map the first time a warp maze is seen. Must run
        /// before the active panels are carved; the result is kept, also over
        /// battles and visits to other maps.
        /// </summary>
        private void EnsureWarpIslands(FieldmapID map, List<FieldGimmick09> panels)
        {
            bool sameMap = _warpIslandMapId == map;
            if (sameMap && (_warpIslandMap != null || _warpIslandFailures >= MaxWarpIslandBuilds)) return;
            if (_warpCarvers != null && _warpCarvers.ActiveCount > 0)
            {
                DebugLogger.LogState("NAV:ISLAND build postponed: panels are still carved.");
                return;
            }
            if (!sameMap) _warpIslandFailures = 0;
            _warpIslandMapId = map;
            _warpIslandMap = null;
            try
            {
                _warpIslandMap = WarpIslandMap.Build(
                    panels.Select(p => p.transform.position).ToList(), WisdomEntrance);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV:ISLAND build failed: {ex.Message}");
            }
            if (_warpIslandMap == null)
            {
                _warpIslandFailures++;
                DebugLogger.LogState($"NAV:ISLAND no island map, attempt {_warpIslandFailures} of {MaxWarpIslandBuilds}.");
            }
        }

        /// <summary>The spoken letter of the island at a position, null when unknown or not in a maze.</summary>
        private string IslandLetterAt(Vector3 position)
        {
            int island = WarpIslands?.IslandAt(position) ?? WarpIslandMap.Unknown;
            return island == WarpIslandMap.Unknown ? null : WarpIslandMap.Letter(island);
        }

        /// <summary>"leads West to island B", "leads West to this island", or the plain landing spot when unknown.</summary>
        private string WarpLandingText(Vector3 panel, Vector3 destination)
        {
            string direction = GetCompassDirection(panel, destination);
            string from = IslandLetterAt(panel);
            string to = IslandLetterAt(destination);
            if (from == null || to == null)
                return Loc.Get("nav_warp_lands",
                    Mathf.RoundToInt(HorizontalDistance(panel, destination)), direction);
            return from == to
                ? Loc.Get("nav_warp_leads_same", direction)
                : Loc.Get("nav_warp_leads", direction, to);
        }

        /// <summary>
        /// True when an unreachable thing stands on the player's own island: an
        /// active panel blocks the way.
        /// </summary>
        private bool OnPlayersIsland(Vector3 playerPos, Vector3 position)
        {
            string here = IslandLetterAt(playerPos);
            return here != null && here == IslandLetterAt(position);
        }

        /// <summary>
        /// Marks a listed item as unreachable. The label gets ", no path", except
        /// in a maze with known islands, where <see cref="IslandPlace"/> says
        /// more when the item is spoken, and behind locked colour doors, where
        /// the label names those doors (DoorRoutes.cs).
        /// </summary>
        private void MarkUnreachable(ref NavItem item, Vector3 playerPos)
        {
            item.Unreachable = true;
            string letter = IslandLetterAt(item.Position);
            if (letter == null)
            {
                item.ArrivalLabel ??= item.Label;
                item.Label = BlockedByDoorsLabel(item.Label, playerPos, item.Position)
                             ?? Loc.Get("nav_label_nopath", item.Label);
            }
            else
                DebugLogger.LogState($"NAV:ISLAND '{item.Label}' is on island {letter}.");
        }

        /// <summary>
        /// Where an item is relative to the player's island: "island F", "this
        /// island, blocked by an active panel", or null when it can be walked to
        /// (nothing to add) or its island is unknown.
        /// </summary>
        private string IslandPlace(NavItem item, Vector3 playerPos, Vector3 target)
        {
            string there = IslandLetterAt(target);
            if (there == null) return null;
            if (there != IslandLetterAt(playerPos)) return Loc.Get("nav_island", there);
            return item.Unreachable ? Loc.Get("nav_island_blocked") : null;
        }

        /// <summary>
        /// The spoken line for a list item, from the Loc text <paramref name="key"/>
        /// ("nav_item", "nav_category", "nav_open"). In a warp maze the "…_island"
        /// version of the text is used, which also tells island and direction.
        /// </summary>
        /// <param name="key">The Loc key for ordinary maps.</param>
        /// <param name="lead">The text's leading part (category name), null when it has none.</param>
        /// <param name="item">The item to announce.</param>
        private string ItemLine(string key, string lead, NavItem item)
        {
            bool maze = WarpIslands != null;
            var args = new List<object>();
            if (lead != null) args.Add(lead);
            args.Add(item.Label);
            args.Add(maze ? ItemWhereabouts(item) : (object)LiveDistanceUnits(item));
            return Loc.Get(maze ? key + "_island" : key, args.ToArray());
        }

        /// <summary>The first words of a freshly opened list: the category, in a maze after the player's island.</summary>
        private string OpeningLead(string categoryName)
        {
            string here = FieldState.TryGetControlPosition(out Vector3 playerPos) ? IslandLetterAt(playerPos) : null;
            return here == null ? categoryName : string.Join(" ", Loc.Get("nav_island_here", here), categoryName);
        }

        /// <summary>Island, distance and direction of an item in a warp maze: "island F, 61 meters North East".</summary>
        private string ItemWhereabouts(NavItem item)
        {
            string distance = Loc.Get("nav_distance", LiveDistanceUnits(item));
            if (!FieldState.TryGetControlPosition(out Vector3 playerPos)) return distance;

            Vector3 target = item.LiveTransform != null ? item.LiveTransform.position : item.Position;
            if (LiveDistanceUnits(item) > 0)
                distance = Loc.Get("nav_distance_direction", LiveDistanceUnits(item),
                    GetCompassDirection(playerPos, target));
            string place = IslandPlace(item, playerPos, target);
            return place == null ? distance : string.Join(", ", place, distance);
        }

        /// <summary>"Warped. Island B. Yellow panels now active.", leaving out what is unknown.</summary>
        private string WarpedMessage(Vector3 landing)
        {
            var parts = new List<string> { Loc.Get("nav_warped_plain") };
            string letter = IslandLetterAt(landing);
            if (letter != null) parts.Add(Loc.Get("nav_island_here", letter));
            string colour = _activeWarpColour.HasValue ? WarpColourName(_activeWarpColour.Value) : null;
            if (colour != null) parts.Add(Loc.Get("nav_warp_now_active", colour));
            return string.Join(" ", parts);
        }

        #endregion
    }
}
