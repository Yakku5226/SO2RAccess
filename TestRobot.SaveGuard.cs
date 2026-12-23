#if DEBUG
using HarmonyLib;
using Il2CppGame;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SO2RAccess
{
    /// <summary>
    /// What keeps a robot run away from the user's saves: only listed slots may be loaded,
    /// and every way the game saves or deletes is switched off. The runner script adds a
    /// second lock from outside by making the files read-only.
    /// </summary>
    public static partial class TestRobot
    {
        /// <summary>
        /// Slot label and the place name its row must show. The user's current game
        /// (slot 9, Maze of Tribulations) and slot 8 must never be added here.
        /// </summary>
        private static readonly Dictionary<string, string> _allowedSlots = new Dictionary<string, string>
        {
            { "4", "Kurik Entrance" },
            { "6", "Kurik Entrance" },
            { "7", "Eluria Tower 5F Hall" },
            { "99", "Field of Love Central Area" },
        };

        /// <summary>These must be among the blocked methods, or the run does not start.</summary>
        private static readonly string[] _mustBlock =
        {
            nameof(GameSaveManager.Save), nameof(GameSaveManager.AutoSave),
            nameof(GameSaveManager.SaveSystemSaveData), nameof(GameSaveManager.Delete),
        };

        /// <summary>
        /// Blocks every method of the game's save manager that saves or deletes. Methods with
        /// a "ref" parameter (SaveCommon) are left alone: hooking one can crash the game.
        /// Returns false when a method could not be blocked; the run must stop then.
        /// </summary>
        private static bool BlockSaving(HarmonyLib.Harmony harmony)
        {
            var blocked = new List<string>();
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.DeclaredOnly;
            foreach (var method in typeof(GameSaveManager).GetMethods(flags))
            {
                if (!Regex.IsMatch(method.Name, "^(Save|AutoSave|Delete|SystemDelete)")) continue;
                if (Array.Exists(method.GetParameters(), p => p.ParameterType.IsByRef)) continue;
                try
                {
                    string prefix = method.ReturnType == typeof(bool)
                        ? nameof(BlockedWithResult_Prefix) : nameof(Blocked_Prefix);
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(TestRobot), prefix) { priority = Priority.First });
                    blocked.Add(method.Name);
                }
                catch (Exception ex)
                {
                    Log($"save lock failed for {method.Name}: {ex.Message}");
                    return false;
                }
            }
            Log("blocked for this run: " + string.Join(", ", blocked));
            return Array.TrueForAll(_mustBlock, blocked.Contains);
        }

        private static bool Blocked_Prefix(System.Reflection.MethodBase __originalMethod)
        {
            Log($"blocked {__originalMethod.Name}");
            return false;
        }

        private static bool BlockedWithResult_Prefix(System.Reflection.MethodBase __originalMethod, ref bool __result)
        {
            Log($"blocked {__originalMethod.Name}");
            __result = false;
            return false;
        }

        /// <summary>
        /// Refuses buttons that could save or delete: Square deletes a slot on the save and
        /// load screen, and Decision there is only allowed from the checked load step.
        /// </summary>
        private static string WhyNotPress(GameInputManager.InputAction action, bool checkedLoad)
        {
            var saves = UnityEngine.Object.FindObjectOfType<UISaveLoadSelector>();
            if (saves == null || !saves.gameObject.activeInHierarchy) return null;
            if (action == GameInputManager.InputAction.Square) return "Square deletes saves on this screen";
            if (action == GameInputManager.InputAction.Decision && !checkedLoad) return "Decision on a save or load screen";
            return null;
        }
    }
}
#endif
