using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>
    /// The statues that have to be turned to look at each other (Maze of
    /// Tribulations B2). Tells which way each one faces and which statue stands
    /// there, in the navigation list and in the game's "Turn to which direction?"
    /// question.
    ///
    /// Fairness: facing and positions are in plain view. The name is carved into the
    /// base, so it is spoken only after the player has read it. The answer the game
    /// stores is used for one thing: finding out which way the game's "North" lies.
    /// It is never spoken.
    /// </summary>
    internal static class StatuePuzzle
    {
        private sealed class Statue
        {
            public string Key;
            public int Number;
            public Vector3 Pos;
            public FieldGimmick12StoneStatue Obj;
            public string NameKey;
        }

        /// <summary>A statue counts as "that way" up to this far beside the line of sight (m).</summary>
        private const float SightHalfWidth = 5f;

        /// <summary>The player stands this close to the statue being examined (m).</summary>
        private const float ExamineRadius = 4f;

        /// <summary>The game asks with these four answers, in the order of its own direction list.</summary>
        private static readonly string[] _directionKeys = { "nav_dir_n", "nav_dir_s", "nav_dir_e", "nav_dir_w" };

        /// <summary>A name in any of the quotation marks the game's languages use.</summary>
        private static readonly Regex _quotedName =
            new Regex("[\"“”„«»「『]\\s*([^\"“”„«»「」『』]{1,30}?)\\s*[\"“”«»」』]", RegexOptions.Compiled);

        private static readonly List<Statue> _statues = new List<Statue>();

        /// <summary>Names read so far, kept until the game closes.</summary>
        private static readonly Dictionary<string, string> _names = new Dictionary<string, string>();

        /// <summary>World directions of North, South, East, West; null while unknown.</summary>
        private static Vector3[] _directions;
        private static FieldmapID _map;

        /// <summary>
        /// Takes over the statues of the current map from the navigation list.
        /// Call on every list build, also with no statues.
        /// </summary>
        /// <param name="map">The current field map.</param>
        /// <param name="found">Identity, spoken number, position and game object of each statue.</param>
        public static void Refresh(FieldmapID map, List<(string key, int number, Vector3 pos, FieldGimmickBase obj)> found)
        {
            if (map != _map) _directions = null;
            _map = map;
            _statues.Clear();
            foreach (var (key, number, pos, obj) in found)
            {
                var statue = obj.TryCast<FieldGimmick12StoneStatue>();
                if (statue == null) continue;
                _statues.Add(new Statue
                {
                    Key = key, Number = number, Pos = pos, Obj = statue, NameKey = $"{map}|{key}",
                });
            }
            if (_statues.Count > 1 && _directions == null) FindDirections();
        }

        /// <summary>
        /// The list label: "Statue 1, Sharon, facing East, towards statue 2".
        /// </summary>
        public static string Label(string key, string numberedLabel)
        {
            var statue = _statues.Find(s => s.Key == key);
            if (statue == null) return numberedLabel;
            string label = WithName(statue, numberedLabel);

            int facing = DirectionIndex(ReadDirection(statue, answer: false));
            if (facing < 0) return label;
            string direction = Loc.Get(_directionKeys[facing]);
            if (_directions == null) return Loc.Get("nav_statue_facing", label, direction);

            var seen = StatueTowards(statue, _directions[facing], out _);
            return seen == null
                ? Loc.Get("nav_statue_facing_none", label, direction)
                : Loc.Get("nav_statue_facing_statue", label, direction, NumberedName(seen));
        }

        /// <summary>
        /// Adds to each of the four direction answers which statue stands that way.
        /// Leaves every other question alone.
        /// </summary>
        public static void DescribeChoices(string[] choices)
        {
            if (_directions == null || choices == null || choices.Length != _directions.Length) return;
            var statue = Examined();
            if (statue == null) return;

            for (int i = 0; i < choices.Length; i++)
            {
                if (string.IsNullOrEmpty(choices[i])) continue;
                var seen = StatueTowards(statue, _directions[i], out float distance);
                choices[i] = seen == null
                    ? Loc.Get("statue_choice_none", choices[i])
                    : Loc.Get("statue_choice", choices[i], NumberedName(seen), Mathf.RoundToInt(distance));
            }
            DebugLogger.LogState($"STATUE choice at statue {statue.Number}: {string.Join(" | ", choices)}");
        }

        /// <summary>Remembers the name on the base when the player reads it.</summary>
        public static void NoteMessage(string message)
        {
            if (_statues.Count == 0) return;
            var match = _quotedName.Match(message);
            if (!match.Success) return;
            var statue = Examined();
            if (statue == null || _names.ContainsKey(statue.NameKey)) return;

            _names[statue.NameKey] = match.Groups[1].Value;
            DebugLogger.LogState($"STATUE {statue.Number} is named '{match.Groups[1].Value}'.");
        }

        private static string NumberedName(Statue statue) =>
            WithName(statue, Loc.Get("nav_statue_n", statue.Number));

        private static string WithName(Statue statue, string label) =>
            _names.TryGetValue(statue.NameKey, out string name) ? $"{label}, {name}" : label;

        /// <summary>The statue the player stands at, or null.</summary>
        private static Statue Examined()
        {
            if (_statues.Count == 0 || !FieldState.TryGetControlPosition(out Vector3 player)) return null;
            Statue best = null;
            float bestDistance = ExamineRadius;
            foreach (var statue in _statues)
            {
                float distance = Vector3.Distance(player, statue.Pos);
                if (distance > bestDistance) continue;
                bestDistance = distance;
                best = statue;
            }
            return best;
        }

        /// <summary>The nearest statue in a direction, or null.</summary>
        private static Statue StatueTowards(Statue from, Vector3 direction, out float distance)
        {
            Statue best = null;
            distance = float.MaxValue;
            foreach (var other in _statues)
            {
                if (other == from) continue;
                Vector3 offset = other.Pos - from.Pos;
                offset.y = 0f;
                float along = Vector3.Dot(offset, direction);
                if (along <= SightHalfWidth || along >= distance) continue;
                if ((offset - direction * along).magnitude > SightHalfWidth) continue;
                distance = along;
                best = other;
            }
            return best;
        }

        private static FieldGimmick12Direction ReadDirection(Statue statue, bool answer)
        {
            try
            {
                if (statue.Obj != null) return answer ? statue.Obj.AnswerDirection : statue.Obj.Direction;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"STATUE {statue.Number}: direction not readable: {ex.Message}");
            }
            return FieldGimmick12Direction.INVALID;
        }

        /// <summary>Index into the four directions, -1 when the statue has none.</summary>
        private static int DirectionIndex(FieldGimmick12Direction direction) =>
            direction > FieldGimmick12Direction.INVALID && direction < FieldGimmick12Direction.MAX
                ? (int)direction - (int)FieldGimmick12Direction.NORTH : -1;

        /// <summary>
        /// Finds out where the game's North and East lie in the world. Nothing states
        /// it, so all eight possibilities are tried against two witnesses: the way
        /// the statue models face, and that the solution makes statues look at each
        /// other. Only a clear winner is used; otherwise just the direction word is
        /// spoken, never a statue that may stand on the other side.
        /// </summary>
        private static void FindDirections()
        {
            Vector3[] best = null;
            int bestScore = -1, bestModels = 0, bestAnswers = 0;
            bool tie = false;
            var log = new List<string>();
            for (int turn = 0; turn < 360; turn += 90)
            {
                foreach (int hand in new[] { 1, -1 })
                {
                    Vector3 north = Quaternion.Euler(0f, turn, 0f) * Vector3.forward;
                    Vector3 east = Quaternion.Euler(0f, turn + 90 * hand, 0f) * Vector3.forward;
                    var candidate = new[] { north, -north, east, -east };
                    int models = 0, answers = 0;
                    foreach (var statue in _statues)
                    {
                        int facing = DirectionIndex(ReadDirection(statue, answer: false));
                        if (facing >= 0 && Vector3.Dot(statue.Obj.transform.forward, candidate[facing]) > 0.9f) models++;
                        int answer = DirectionIndex(ReadDirection(statue, answer: true));
                        if (answer >= 0 && StatueTowards(statue, candidate[answer], out _) != null) answers++;
                    }
                    log.Add($"north {turn}{(hand > 0 ? "" : " mirrored")}: models {models}, sight {answers}");
                    int score = models + answers;
                    if (score == bestScore) tie = true;
                    if (score <= bestScore) continue;
                    tie = false;
                    bestScore = score;
                    bestModels = models;
                    bestAnswers = answers;
                    best = candidate;
                }
            }

            // The solution may leave a statue or two looking at nobody.
            bool clear = !tie && bestAnswers >= _statues.Count - 2;
            _directions = clear ? best : null;
            var camera = Camera.main;
            DebugLogger.LogState($"STATUE compass on {_map}: {(clear ? "found" : "NOT found")}, " +
                $"best models {bestModels}, sight {bestAnswers} of {_statues.Count}, " +
                $"camera yaw {(camera == null ? "?" : camera.transform.eulerAngles.y.ToString("F0"))}. {string.Join("; ", log)}");
        }
    }
}
