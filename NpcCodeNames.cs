using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// Finds the code name (e.g. "NPC_0046_21a_587_NARLb") of a field NPC. The
    /// game names the NPC's object after its placement entry, so the object
    /// itself says who it is. Until 2026-12-17 the FIRST placement entry within
    /// 2 m of the spawn point was taken, which gave people standing close
    /// together a neighbour's name (the L'Aqua ferryman Nall was listed as
    /// "Mariana"). Shared by the nav list and the dialogue name learning, so
    /// both always mean the same person.
    /// </summary>
    public sealed class NpcCodeNames
    {
        /// <summary>
        /// Flat distance (m) within which a placement entry is taken to be the
        /// NPC's own when its object carries no placement name.
        /// </summary>
        private const float OwnSpotRadius = 0.5f;

        /// <summary>
        /// Height slack (m) for the same test: the object is put on the ground,
        /// the placement entry is not always at ground level.
        /// </summary>
        private const float OwnSpotMaxDy = 2.0f;

        /// <summary>Entries up to this far (m) are named in the log when refused, so a missing name is explainable.</summary>
        private const float NearMissRadius = 2.0f;

        /// <summary>Message IDs of an NPC's own conversation: group, name, stage, line.</summary>
        private static readonly Regex ConversationId =
            new Regex(@"^NPC_(\d+_.+)_\d+_CON_\d+$", RegexOptions.IgnoreCase);

        private readonly List<(string name, Vector3 pos)> _entries = new List<(string, Vector3)>();
        private readonly Dictionary<string, string> _byName =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Reads the placement table of one map. A null table gives an empty lookup.</summary>
        public NpcCodeNames(Il2CppSystem.Collections.Generic.List<ConstNpcParameter> table)
        {
            if (table == null) return;
            for (int i = 0; i < table.Count; i++)
            {
                var entry = table[i];
                if (entry == null) continue;
                string name = entry.Name;
                if (string.IsNullOrEmpty(name)) continue;
                _entries.Add((name, entry.Position));
                _byName[name] = name;
            }
        }

        /// <summary>
        /// The NPC's code name, or null when it has none (scenery, guests the
        /// game places by script). The object name decides; only an object
        /// without a placement name is looked up by its spawn point, and then
        /// the NEAREST entry on that very spot is taken.
        /// </summary>
        public string Resolve(FieldNpcCharacter npc)
        {
            if (npc == null) return null;
            try
            {
                string objectName = npc.name;
                if (!string.IsNullOrEmpty(objectName)
                    && _byName.TryGetValue(objectName, out string own))
                    return own;

                Vector3 spawn = npc.InitialPosition;
                string best = null;
                float bestDist = float.MaxValue;
                foreach (var (name, pos) in _entries)
                {
                    if (Mathf.Abs(pos.y - spawn.y) > OwnSpotMaxDy) continue;
                    float dx = pos.x - spawn.x, dz = pos.z - spawn.z;
                    float dist = Mathf.Sqrt(dx * dx + dz * dz);
                    if (dist < bestDist) { bestDist = dist; best = name; }
                }
                if (best == null || bestDist > NearMissRadius) return null;

                bool accepted = bestDist <= OwnSpotRadius;
                DebugLogger.LogState(
                    $"NPC name: object '{objectName}' is not in the placement table; nearest entry " +
                    $"'{best}' {bestDist:F2} m away — {(accepted ? "taken" : "too far, no name")}.");
                return accepted ? best : null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NPC name: code name lookup failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The NPC a line of dialogue belongs to, read from the message ID:
        /// "NPC_587_NARLb_10000_CON_01" is spoken by the object
        /// "NPC_0046_21a_587_NARLb". Null when the ID is not an NPC's own
        /// conversation (story scenes, events) or nobody matches.
        /// </summary>
        public static FieldNpcCharacter FindSpeaker(IEnumerable<FieldNpcCharacter> npcs, string messageId)
        {
            if (npcs == null || string.IsNullOrEmpty(messageId)) return null;
            var match = ConversationId.Match(messageId);
            if (!match.Success) return null;

            string ending = "_" + match.Groups[1].Value;
            foreach (var npc in npcs)
            {
                if (npc == null) continue;
                string name = npc.name;
                if (name != null && name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) return npc;
            }
            return null;
        }

        /// <summary>True for the first line of an NPC's conversation, which the NPC speaks.</summary>
        public static bool IsOpeningLine(string messageId) =>
            messageId != null && messageId.EndsWith("_CON_01", StringComparison.OrdinalIgnoreCase);
    }
}
