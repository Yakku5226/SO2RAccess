using Il2CppGame;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SO2RAccess
{
    // Partial class fragment of NavigationHandler.Build: objects the game places
    // as NPCs (NpcType CHECK = switches, signs; BED) — naming, numbering, the
    // switches already pressed, diagnostics.
    public partial class NavigationHandler
    {
        #region Private — Build: NPC-type objects

        /// <summary>How far (m) a sign may stand from a door to be named after it.</summary>
        private const float SignDoorRadius = 8f;

        /// <summary>
        /// First code-name words of objects a sighted player sees as a sign
        /// (Field of Wisdom: "Stone_wisdom", "Stone_wisdom_left", "Stone_wisdom_right" —
        /// stone tablets that read a hint; the bare last word "Left" meant nothing
        /// to the user, 2026-12-01). Upper case.
        /// </summary>
        private static readonly HashSet<string> _signWords = new HashSet<string> { "STONE", "SIGN", "SIGNBOARD" };

        /// <summary>One object-type NPC as read by <see cref="LabelNpcObjects"/>.</summary>
        private struct NpcObject
        {
            public int     Id;
            public string  CodeName;
            /// <summary>Index in the map's placement table (ConstNpcParameter list); -1 = not in it.</summary>
            public int     ParamIndex;
            public Vector3 Spawn;
            /// <summary>The game's own number from the code name ("Switch_06" → 6); null = none.</summary>
            public int?    CodeNumber;
        }

        /// <summary>
        /// Names every object-type NPC (switches, signs, beds) once per list
        /// build. Numbers come from the game when its code name carries one
        /// ("Switch_06" → "Switch 6", so the numbers never shift when a pressed
        /// switch disappears); other objects that share a name are numbered in
        /// the map's placement-table order, west to east for the rest. Signs
        /// are named after the door they stand by ("Sign, by the left
        /// entrance", <see cref="ExitSides"/>). Switches the game removed
        /// because their save flag is set come back as "Switch 2, pressed"
        /// rows in <paramref name="pressedItems"/> (see <see cref="AddPressedObjects"/>).
        /// Returns instance ID → (label, code name) for every live object.
        /// </summary>
        private Dictionary<int, (string Label, string CodeName)> LabelNpcObjects(
            IEnumerable<FieldNpcCharacter> found,
            Il2CppSystem.Collections.Generic.List<ConstNpcParameter> npcParams,
            FieldmapID mapID, Vector3 playerPos, List<NavItem> pressedItems)
        {
            var labels = new Dictionary<int, (string Label, string CodeName)>();
            var groups = new Dictionary<string, List<NpcObject>>();
            // Code-name word ("Switch") → the spoken base label of that set, for the pressed rows.
            var setLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var liveParams = new HashSet<int>();

            foreach (var npc in found)
            {
                if (npc == null) continue;
                try
                {
                    if (npc.npcType == NpcType.INVALID || !IsInteractableNpcType(npc.npcType)) continue;

                    string label = ResolveNpcName(npc, npcParams, out string codeName, out int paramIndex);
                    var obj = new NpcObject
                    {
                        Id         = npc.GetInstanceID(),
                        CodeName   = codeName,
                        ParamIndex = paramIndex,
                        Spawn      = npc.InitialPosition,
                        CodeNumber = CodeNumber(codeName, out string codeWord),
                    };
                    if (IsSignCode(codeName)) label = SignLabel(mapID, obj.Spawn);
                    if (obj.CodeNumber.HasValue) setLabels[codeWord] = label;
                    if (paramIndex >= 0) liveParams.Add(paramIndex);

                    labels[obj.Id] = (label, codeName);
                    if (!groups.TryGetValue(label, out var group))
                    {
                        group = new List<NpcObject>();
                        groups[label] = group;
                    }
                    group.Add(obj);

                    if (Main.DebugMode) LogNpcObject(npc, label, obj, npcParams);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV:OBJECT read failed: {ex.Message}");
                }
            }

            foreach (var pair in groups)
                NumberGroup(pair.Key, pair.Value, labels);

            AddPressedObjects(npcParams, liveParams, setLabels, playerPos, pressedItems);
            return labels;
        }

        /// <summary>
        /// Numbers one group of objects sharing a label: by the game's own
        /// numbers when every member has one (even a group of one), else by
        /// placement order when there are several.
        /// </summary>
        private void NumberGroup(string label, List<NpcObject> group,
            Dictionary<int, (string Label, string CodeName)> labels)
        {
            bool gameNumbers = group.TrueForAll(o => o.CodeNumber.HasValue);
            if (!gameNumbers && group.Count < 2) return;
            group.Sort(CompareByPlacement);
            foreach (var obj in group)
            {
                int number = gameNumbers
                    ? obj.CodeNumber.Value
                    : GetStableNumber("object:" + label, new NavItem
                    {
                        Identity = obj.ParamIndex >= 0 ? "npcparam:" + obj.ParamIndex : null,
                        Position = obj.Spawn,
                    });
                labels[obj.Id] = (Loc.Get("nav_name_n", label, number), obj.CodeName);
            }
        }

        /// <summary>
        /// The game removes a Field of Wisdom switch once it is pressed: its
        /// placement entry has a disable flag (Switch_02 → FLAG_WISDOM_CRYSTAL1,
        /// log 2026-12-01) and the object is gone from the scene. A sighted
        /// player still sees where it was, and the user needs to know which of
        /// the six are done, so each such entry becomes a row "Switch 2,
        /// pressed" at its spot. Only entries of a numbered set that is on the
        /// map right now ("Switch_NN" while other switches are live) and only
        /// when one of their disable flags is set — an object hidden for any
        /// other reason is not listed.
        /// </summary>
        private static void AddPressedObjects(
            Il2CppSystem.Collections.Generic.List<ConstNpcParameter> npcParams, HashSet<int> liveParams,
            Dictionary<string, string> setLabels, Vector3 playerPos, List<NavItem> pressedItems)
        {
            for (int i = 0; npcParams != null && setLabels.Count > 0 && i < npcParams.Count; i++)
            {
                if (liveParams.Contains(i)) continue;
                try
                {
                    var param = npcParams[i];
                    if (param == null || !IsInteractableNpcType(param.NpcType)) continue;
                    int? number = CodeNumber(param.Name, out string word);
                    if (!number.HasValue || !setLabels.TryGetValue(word, out string baseLabel)) continue;
                    if (!AnyFlagSet(param.disableFlag)) continue;

                    string label = Loc.Get("nav_switch_pressed", Loc.Get("nav_name_n", baseLabel, number.Value));
                    pressedItems.Add(new NavItem
                    {
                        Label    = label,
                        Distance = Vector3.Distance(playerPos, param.Position),
                        Position = param.Position,
                    });
                    DebugLogger.LogGameValue("NAV:OBJECT",
                        $"[{label}] param#{i} code={param.Name} hidden by a set disable flag {FormatFlags(param.disableFlag)}");
                }
                catch (Exception ex)
                {
                    DebugLogger.LogState($"NAV:OBJECT placement entry {i} read failed: {ex.Message}");
                }
            }
        }

        /// <summary>True when any flag in the list is set in the save data.</summary>
        private static bool AnyFlagSet(Il2CppSystem.Collections.Generic.List<ScenarioFlag> flags)
        {
            for (int i = 0; flags != null && i < flags.Count; i++)
                if (SwitchPuzzleModel.IsFlagSet(flags[i])) return true;
            return false;
        }

        /// <summary>
        /// The game's own number at the end of an object code name: "Switch_06"
        /// → 6 with <paramref name="word"/> "Switch". Null when the last segment
        /// is not all digits or nothing names the set before it.
        /// </summary>
        private static int? CodeNumber(string codeName, out string word)
        {
            word = null;
            if (string.IsNullOrEmpty(codeName)) return null;
            string[] parts = codeName.Split('_');
            if (parts.Length < 2) return null;
            string last = parts[parts.Length - 1];
            string before = parts[parts.Length - 2];
            if (last.Length == 0 || !IsAllDigits(last) || before.Length == 0 || IsAllDigits(before)) return null;
            if (!int.TryParse(last, out int number)) return null;
            word = before;
            return number;
        }

        private static bool IsAllDigits(string s)
        {
            foreach (char c in s)
                if (!char.IsDigit(c)) return false;
            return true;
        }

        /// <summary>True when the code name's first word marks a sign (<see cref="_signWords"/>).</summary>
        private static bool IsSignCode(string codeName)
        {
            if (string.IsNullOrEmpty(codeName)) return false;
            int cut = codeName.IndexOf('_');
            string first = cut < 0 ? codeName : codeName.Substring(0, cut);
            return _signWords.Contains(first.ToUpperInvariant());
        }

        /// <summary>"Sign", or "Sign, by the left entrance" when it stands by a door that has a side.</summary>
        private static string SignLabel(FieldmapID mapID, Vector3 spawn)
        {
            string sign = Loc.Get("nav_sign");
            switch (ExitSides.SideNear(mapID, spawn, SignDoorRadius))
            {
                case ExitSide.Left:   return Loc.Get("nav_near_entrance_left", sign);
                case ExitSide.Center: return Loc.Get("nav_near_entrance_center", sign);
                case ExitSide.Right:  return Loc.Get("nav_near_entrance_right", sign);
                default:              return sign;
            }
        }

        /// <summary>Loc key "Left / Center / Right entrance to {0}" for a door side; null for None.</summary>
        private static string SideEntranceKey(ExitSide side)
        {
            switch (side)
            {
                case ExitSide.Left:   return "nav_exit_side_left";
                case ExitSide.Center: return "nav_exit_side_center";
                case ExitSide.Right:  return "nav_exit_side_right";
                default:              return null;
            }
        }

        /// <summary>Placement-table order first; objects outside the table after it, west to east, then south to north.</summary>
        private static int CompareByPlacement(NpcObject a, NpcObject b)
        {
            int ia = a.ParamIndex >= 0 ? a.ParamIndex : int.MaxValue;
            int ib = b.ParamIndex >= 0 ? b.ParamIndex : int.MaxValue;
            if (ia != ib) return ia.CompareTo(ib);
            int byX = a.Spawn.x.CompareTo(b.Spawn.x);
            return byX != 0 ? byX : a.Spawn.z.CompareTo(b.Spawn.z);
        }

        /// <summary>
        /// Debug only: what the game says about one object — placement entry,
        /// event script and the save flags that switch it on and off. Never spoken.
        /// </summary>
        private static void LogNpcObject(FieldNpcCharacter npc, string label, NpcObject obj,
            Il2CppSystem.Collections.Generic.List<ConstNpcParameter> npcParams)
        {
            string flags = "";
            if (obj.ParamIndex >= 0 && npcParams != null && obj.ParamIndex < npcParams.Count)
            {
                var param = npcParams[obj.ParamIndex];
                if (param != null)
                    flags = $" enable={FormatFlags(param.enableFlag)} (all={param.IsNeedAllEnableFlag})" +
                            $" disable={FormatFlags(param.disableFlag)} (all={param.IsNeedAllDisableFlag})" +
                            $" paramEvent='{param.EventFunction}'";
            }
            Vector3 p = obj.Spawn;
            DebugLogger.LogGameValue("NAV:OBJECT",
                $"[{label}] type={npc.npcType} param#{obj.ParamIndex} code={obj.CodeName ?? "-"} " +
                $"event='{npc.EventFunction}' active={npc.gameObject.activeInHierarchy} " +
                $"spawn=({p.x:F1},{p.y:F1},{p.z:F1}){flags}");
        }

        #endregion
    }
}
