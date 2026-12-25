#if DEBUG
using Il2CppGame;
using System;
using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace SO2RAccess
{
    /// <summary>The steps a tour can be made of.</summary>
    public static partial class TestRobot
    {
        /// <summary>A screen counts as settled when nothing was spoken for this long.</summary>
        private const float QuietSeconds = 0.4f;

        /// <summary>Least and longest wait after a button.</summary>
        private const float MinSettleSeconds = 0.6f;
        private const float MaxSettleSeconds = 8f;

        /// <summary>
        /// Runs one line of a tour. Words are separated by spaces, texts stand in quotes and
        /// are compared without regard to case.
        ///   mark NAME               only names the part of the log that follows
        ///   load SLOT               title screen to the field; allowed slots only
        ///   wait-field SECONDS      until the player can walk
        ///   wait-camp SECONDS       until the camp menu is open
        ///   wait-battle SECONDS     until a battle has started
        ///   camp "NAME"             opens the camp menu afresh and enters the row NAME
        ///   field                   leaves every menu with Cancel until the player can walk
        ///   press ACTION [TIMES]    a GameInputManager.InputAction
        ///   until ACTION "TEXT" MAX press until a message contains TEXT
        ///   list ACTION MAX         press until the first message of the list comes again
        ///   nav COMMAND             CategoryNext, CategoryPrev, ItemNext, ItemPrev, Walk, Guide
        ///   find COMMAND "TEXT" MAX a nav command until a message contains TEXT
        ///   wait-walk SECONDS       until the automatic walk has ended
        ///   expect "TEXT"           the last step must have spoken TEXT
        ///   wait-text "TEXT" SECONDS
        ///   audit field|worldmap
        ///   goto MAP X Y Z          changes to another map (nothing of it can be saved)
        ///   place X Y Z             puts the player on another spot of this map
        ///   doors                   logs every automatic door of the map
        ///   missing-ground STEP     compares the recorded world map grid with the game's ground
        ///   route X Y Z             logs the NavMesh way from the player to a point
        ///   flood RADIUS STEP MOST CLIMB  logs how far a body of that radius gets on foot from here
        ///   pieces REACH            logs the streamed map pieces around the player
        ///   bake-column X Z         what the grid bake sees at one point of the world map
        ///   piece-layers            collider layers of the streamed pieces, game against prefab
        ///   bake-missing            records ground the world map grid lacks to a temp file
        ///   touching X Z RADIUS     what a standing body at a point touches, per layer
        ///   entrances               is any world map entrance wrongly called closed in
        ///   ground REACH STEP       logs what lies under the area around the player
        ///   sleep SECONDS
        ///   selftest freeze|crash   proves that the runner script notices both
        /// </summary>
        private static IEnumerator RunStep(string line)
        {
            var parts = Regex.Matches(line, "\"([^\"]*)\"|\\S+");
            string Word(int i) => i >= parts.Count ? null
                : parts[i].Groups[1].Success ? parts[i].Groups[1].Value : parts[i].Value;
            float Number(int i, float fallback) => Word(i) == null ? fallback
                : float.Parse(Word(i), CultureInfo.InvariantCulture);

            switch (Word(0))
            {
                case "mark": break;
                case "load": yield return LoadSlot(Word(1)); break;
                case "wait-field": yield return WaitUntil(FieldState.IsFieldFree, Number(1, 30f), "field not free"); break;
                case "wait-camp": yield return WaitUntil(() => CampMenuHandler.IsCampOpen, Number(1, 10f), "camp menu not open"); break;
                case "wait-battle": yield return WaitUntil(IsBattle, Number(1, 60f), "no battle"); break;
                case "camp": yield return OpenCampRow(Word(1)); break;
                case "field": yield return LeaveMenus(); break;
                case "press":
                    for (int i = 0; i < (int)Number(2, 1f); i++) yield return PressAndSettle(Action(Word(1)));
                    break;
                case "until": yield return Until(() => PressAndSettle(Action(Word(1))), Word(2), (int)Number(3, 20f)); break;
                case "list": yield return ReadList(Action(Word(1)), (int)Number(2, 50f)); break;
                case "nav": yield return Navigate(Word(1)); break;
                case "find": yield return Until(() => Navigate(Word(1)), Word(2), (int)Number(3, 30f)); break;
                case "wait-walk": yield return WaitWalk(Number(1, 60f)); break;
                case "expect":
                    if (!Spoken(Word(1))) _failure = $"'{Word(1)}' was not spoken, last message '{_lastSpoken}'";
                    break;
                case "wait-text": yield return WaitUntil(() => Spoken(Word(1)), Number(2, 10f), $"'{Word(1)}' was not spoken"); break;
                case "audit": yield return Audit(Word(1)); break;
                case "goto": yield return GoTo(Word(1), new Vector3(Number(2, 0f), Number(3, 0f), Number(4, 0f))); break;
                case "place": yield return Place(new Vector3(Number(1, 0f), Number(2, 0f), Number(3, 0f))); break;
                case "doors": LogDoors(); break;
                case "hide": HideObject(Word(1)); break;
                case "floor-map": LogFloorMap(new Vector3(Number(1, 0f), Number(2, 0f), Number(3, 0f)), Number(4, 12f), Number(5, 0.5f)); break;
                case "entrances": yield return CheckEntrances(_navigation); break;
                case "missing-ground": yield return FindMissingGround(Number(1, 4f)); break;
                case "route": LogRoute(new Vector3(Number(1, 0f), Number(2, 0f), Number(3, 0f))); break;
                case "flood": yield return Flood(Number(1, 0.5f), Number(2, 0.25f), (int)Number(3, 60000f), Number(4, 1f)); break;
                case "pieces": LogPieces(Number(1, 60f)); break;
                case "bake-column": LogBakeColumn(Number(1, 0f), Number(2, 0f)); break;
                case "piece-layers": LogPieceLayers(); break;
                case "bake-missing": yield return BakeMissingGround(); break;
                case "touching": LogTouching(Number(1, 0f), Number(2, 0f), Number(3, 0.5f)); break;
                case "ground": LogGround(Number(1, 40f), Number(2, 5f)); break;
                case "sleep": yield return new WaitForSecondsRealtime(Number(1, 1f)); break;
                case "selftest":
                    if (Word(1) == "freeze") System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
                    Environment.FailFast("robot self test");
                    break;
                default: _failure = "unknown step"; break;
            }
        }

        private static GameInputManager.InputAction Action(string name) =>
            (GameInputManager.InputAction)Enum.Parse(typeof(GameInputManager.InputAction), name);

        private static bool Contains(string text, string part) =>
            text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>True when the text was the last message or one of the current step.</summary>
        private static bool Spoken(string part) =>
            Contains(_lastSpoken, part) || _spokenInStep.Exists(t => Contains(t, part));

        private static bool IsBattle() => BattleManager.Instance?.battlePlayerList?.Count > 0;

        private static IEnumerator WaitUntil(Func<bool> done, float seconds, string problem)
        {
            float deadline = Time.unscaledTime + seconds;
            while (!done())
            {
                if (Time.unscaledTime > deadline) { _failure = $"{problem} after {seconds} s"; yield break; }
                yield return null;
            }
        }

        private static IEnumerator Settle()
        {
            float start = Time.unscaledTime;
            yield return null;
            while (Time.unscaledTime - start < MaxSettleSeconds
                && (Time.unscaledTime - start < MinSettleSeconds || Time.unscaledTime - _lastSpokenTime < QuietSeconds))
                yield return null;
        }

        /// <summary>Holds a button for exactly one frame.</summary>
        private static IEnumerator Tap(GameInputManager.InputAction action, bool checkedLoad = false)
        {
            string refusal = WhyNotPress(action, checkedLoad);
            if (refusal != null) { _failure = $"refused {action}: {refusal}"; yield break; }
            UnattendedMode.Press(action);
            yield return null;
            UnattendedMode.Press(GameInputManager.InputAction.Invalid);
            yield return null;
        }

        private static IEnumerator PressAndSettle(GameInputManager.InputAction action)
        {
            yield return Tap(action);
            yield return Settle();
        }

        private static IEnumerator LeaveMenus()
        {
            for (int i = 0; i < 12 && !FieldState.IsFieldFree(); i++)
            {
                yield return PressAndSettle(GameInputManager.InputAction.Cancel);
                if (_failure != null) yield break;
            }
            yield return WaitUntil(FieldState.IsFieldFree, 5f, "menus do not close");
        }

        private static readonly string[] _lowerCampRows = { "Status", "Missions", "Database", "System" };

        private static IEnumerator OpenCampRow(string name)
        {
            yield return LeaveMenus();
            if (_failure != null) yield break;
            yield return PressAndSettle(GameInputManager.InputAction.CampMenu);
            yield return WaitUntil(() => CampMenuHandler.IsCampOpen, 10f, "camp menu not open");
            if (_failure != null) yield break;
            // Ten rows and the cursor starts at the top: the lower half is nearer going up.
            bool lower = Array.IndexOf(_lowerCampRows, name) >= 0;
            yield return Until(() => PressAndSettle(lower ? GameInputManager.InputAction.Up
                : GameInputManager.InputAction.Down), name + ",", 12);
            if (_failure != null) yield break;
            yield return PressAndSettle(GameInputManager.InputAction.Decision);
        }

        private static IEnumerator Until(Func<IEnumerator> press, string text, int max)
        {
            if (Contains(_lastSpoken, text)) yield break;
            for (int i = 0; i < max; i++)
            {
                int before = _spokenInStep.Count;
                yield return press();
                if (_failure != null) yield break;
                for (int s = before; s < _spokenInStep.Count; s++)
                    if (Contains(_spokenInStep[s], text)) yield break;
            }
            _failure = $"'{text}' not found in {max} presses, last message '{_lastSpoken}'";
        }

        /// <summary>Reads a list once around: ends when its first new message is spoken again.</summary>
        private static IEnumerator ReadList(GameInputManager.InputAction action, int max)
        {
            string first = null;
            string previous = _lastSpoken;
            for (int i = 0; i < max; i++)
            {
                yield return PressAndSettle(action);
                if (_failure != null || _lastSpoken == previous) yield break; // the end, or one row
                if (_lastSpoken == first) yield break;
                first ??= _lastSpoken;
                previous = _lastSpoken;
            }
        }

        private static IEnumerator Navigate(string command)
        {
            bool done = command switch
            {
                "CategoryNext" => _navigation.ModelessCategoryNext(),
                "CategoryPrev" => _navigation.ModelessCategoryPrev(),
                "ItemNext" => _navigation.ModelessItemNext(),
                "ItemPrev" => _navigation.ModelessItemPrev(),
                "Walk" => _navigation.ModelessAutoWalkToggle(),
                "Guide" => _navigation.ModelessGuideToggle(),
                _ => throw new ArgumentException(command),
            };
            if (!done) { _failure = $"navigation refused {command}"; yield break; }
            yield return Settle();
        }

        private static IEnumerator WaitWalk(float seconds)
        {
            yield return WaitUntil(() => !_navigation.IsAutoWalking, seconds, "still walking");
            yield return Settle();
        }

        private static IEnumerator Audit(string kind)
        {
            if (!FieldState.TryGetControlPosition(out Vector3 position)) { _failure = "no player"; yield break; }
            if (kind == "worldmap")
            {
                _navigation.RunWorldmapRouteAudit();
            }
            else
            {
                _navigation.RunFloorGridAudit(position);
                _navigation.RunWallProbeAudit(position);
                _navigation.RunNavMeshAudit(position);
            }
            yield return Settle();
        }

        /// <summary>From the title screen into the game. The row must show the slot's known place.</summary>
        private static IEnumerator LoadSlot(string slot)
        {
            if (slot == null || !_allowedSlots.TryGetValue(slot, out string place))
            {
                _failure = $"slot '{slot}' is not allowed";
                yield break;
            }

            // The opening movie comes first; any button skips it.
            float deadline = Time.unscaledTime + 90f;
            while (UnityEngine.Object.FindObjectOfType<UITitleMenuSelector>() == null
                || !Contains(_lastSpoken, "Load Game"))
            {
                if (Time.unscaledTime > deadline) { _failure = $"no title menu, last message '{_lastSpoken}'"; yield break; }
                bool menu = UnityEngine.Object.FindObjectOfType<UITitleMenuSelector>() != null;
                if (MovieStarter.IsPlaying()) MovieStarter.Stop();
                yield return PressAndSettle(menu ? GameInputManager.InputAction.Down : GameInputManager.InputAction.Decision);
                if (_failure != null) yield break;
            }

            // The menu ignores buttons while it is still moving in, so press again if needed.
            UISaveLoadSelector list = null;
            for (int i = 0; i < 8 && !IsListReady(list); i++)
            {
                if (!Contains(_lastSpoken, "Load Game")) break;
                yield return PressAndSettle(GameInputManager.InputAction.Decision);
                if (_failure != null) yield break;
                list = UnityEngine.Object.FindObjectOfType<UISaveLoadSelector>();
            }
            yield return WaitUntil(() => IsListReady(list = UnityEngine.Object.FindObjectOfType<UISaveLoadSelector>()),
                10f, "load list not open");
            if (_failure != null) yield break;
            yield return Settle();
            if (list.SaveLoadState != UIDefine.SaveLoadState.Load) { _failure = "this is not the load list"; yield break; }

            for (int i = 0; i < 200 && Row(list, list.currentIndex)?.slotText != slot; i++)
            {
                int wanted = FindSlot(list, slot);
                if (wanted < 0) { _failure = $"slot {slot} is not listed"; yield break; }
                yield return Tap(wanted > list.currentIndex
                    ? GameInputManager.InputAction.Down : GameInputManager.InputAction.Up);
                yield return null;
            }
            yield return Settle();

            var row = Row(list, list.currentIndex);
            if (row == null || row.isAutoSave || !row.isExistData || row.slotText != slot || row.fieldName != place)
            {
                _failure = $"wrong row: slot '{row?.slotText}' place '{row?.fieldName}', wanted '{slot}' '{place}'";
                yield break;
            }
            Log($"loading slot {slot}, {row.fieldName}");
            yield return Tap(GameInputManager.InputAction.Decision, checkedLoad: true);
            yield return WaitUntil(FieldState.IsFieldFree, 60f, "field not reached");
            yield return Settle();
        }

        private static bool IsListReady(UISaveLoadSelector list) =>
            list != null && list.currentDataList != null && list.currentDataList.Count > 0;

        private static UISaveLoadListItemData Row(UISaveLoadSelector list, int index)
        {
            var rows = list.currentDataList;
            return rows == null || index < 0 || index >= rows.Count ? null
                : rows[index]?.TryCast<UISaveLoadListItemData>();
        }

        private static int FindSlot(UISaveLoadSelector list, string slot)
        {
            for (int i = 0; i < list.currentDataList.Count; i++)
            {
                var row = Row(list, i);
                if (row != null && !row.isAutoSave && row.slotText == slot) return i;
            }
            return -1;
        }
    }
}
#endif
