using HarmonyLib;
using Il2CppGame;
using Il2CppSystem.Collections.Generic;
using MelonLoader;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SO2RAccess
{
    /// <summary>
    /// Announces tutorial text boxes, dialog popups, and description popups
    /// (e.g. acquired battle art notifications) to the screen reader.
    ///
    /// Patches applied:
    ///   UITutorialInformationPresenter.SetInformation — fires on each tutorial page
    ///       display; announces the page title and body text.
    ///   UIDialogPresenter.Setup — fires for simple yes/no and OK dialog boxes;
    ///       announces the dialog message.
    ///   UIDialogPresenter.SelectChoices — fires when the cursor moves between Yes/No/OK
    ///       buttons; announces the focused button label.
    ///   UIDialogWindow.SetupDescription — fires for description-style popups such
    ///       as acquired battle arts; announces the name and description text.
    /// </summary>
    public class NotificationHandler
    {
        #region Fields

        private bool _patchesApplied = false;

        /// <summary>Extracts the name from sprite tags (e.g. "&lt;sprite name=PS4_Cross&gt;" → "Cross").</summary>
        private static readonly Regex _spriteNameExtractor = new Regex(
            @"<sprite\s+name\s*=\s*([^>]+?)>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        /// <summary>Strips any remaining rich text tags from game strings.</summary>
        private static readonly Regex _tagStripper = new Regex("<[^>]+>", RegexOptions.Compiled);

        /// <summary>
        /// Set to true by DialogPresenter_Setup_Postfix so that the immediate
        /// SelectChoices call made during Setup initialization is suppressed.
        /// The initial choice is already included in the Setup announcement.
        /// </summary>
        private static bool _skipNextSelectChoices = false;

        /// <summary>
        /// Same suppression as <see cref="_skipNextSelectChoices"/> but for the overflow
        /// popup's own Yes/No prompt (the "inventory full — discard?" confirm).
        /// </summary>
        private static bool _skipNextOverflowSelectChoices = false;

        /// <summary>
        /// Last message text passed to UIOverflowItemPresenter.SetMessage. Cached so the
        /// discard-prompt announcement has the message text regardless of whether
        /// SetMessage or Set is called first.
        /// </summary>
        private static string _lastOverflowMessage = null;

        /// <summary>
        /// The overflow "inventory full — discard?" prompt awaiting its text. Set when the
        /// Set(YesNo) call fires; the prompt's message/description fields are still empty at
        /// that instant, so the announcement is deferred and polled in <see cref="Update"/>
        /// until the text populates (or a short deadline passes).
        /// </summary>
        private static UIOverflowItemPresenter _pendingDiscardPrompt = null;

        /// <summary>The focused button on the pending discard prompt.</summary>
        private static UIDefine.DialogChoices _pendingDiscardChoice;

        /// <summary>Time.time after which the pending discard prompt is announced regardless.</summary>
        private static float _pendingDiscardDeadline = 0f;

        /// <summary>
        /// Queue for stacked field notifications (EXP, Fol, items, level-ups, etc.)
        /// that fire in rapid succession. Messages are collected and announced
        /// together after a short delay so the screen reader doesn't interrupt itself.
        /// </summary>
        private static readonly System.Collections.Generic.List<string> _notificationQueue =
            new System.Collections.Generic.List<string>();

        /// <summary>Time remaining before the notification queue is flushed and announced.</summary>
        private static float _notificationFlushTimer = 0f;

        /// <summary>Delay in seconds to wait for more notifications before announcing.</summary>
        private const float NotificationFlushDelay = 0.5f;

        /// <summary>
        /// When each talent ("characterID:talentID") was last reported. OpenSecretTalent
        /// can be polled repeatedly, so a repeat within <see cref="TalentRepeatSeconds"/>
        /// stays silent. Not for the whole session: after loading an older save the same
        /// talent can be discovered again.
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<string, float> _announcedTalents =
            new System.Collections.Generic.Dictionary<string, float>();

        private const float TalentRepeatSeconds = 30f;

        #endregion

        #region Patch Application

        /// <summary>
        /// Applies Harmony patches for tutorial and notification announcements.
        /// Safe to call multiple times — patches are only applied once.
        /// </summary>
        /// <param name="harmony">The mod's Harmony instance from Main.</param>
        public void ApplyPatches(HarmonyLib.Harmony harmony)
        {
            if (_patchesApplied) return;

            try
            {
                RuntimeHelpers.RunClassConstructor(typeof(UITutorialInformationPresenter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(UIDialogPresenter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(UIDialogWindow).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(UIOverflowItemPresenter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(OverflowResourceData).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(UIFieldLocationPointPresenter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(GameManager).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(ConstRewardParameter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(ConstItemParameter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(ConstFactorParameter).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(CharacterParameter).TypeHandle);

                RuntimeHelpers.RunClassConstructor(typeof(UIFieldInformationStackSelector).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(UIFieldInformationStackDataBase).TypeHandle);
                RuntimeHelpers.RunClassConstructor(typeof(UIFieldItemInformationStackData).TypeHandle);

                // Item pickup popups: count argument + stock for the carry-cap wording.
                RuntimeHelpers.RunClassConstructor(typeof(UIFieldController).TypeHandle);
                harmony.Patch(
                    AccessTools.Method(typeof(UIFieldController), "ShowItemInformation",
                        new Type[] { typeof(int), typeof(int), typeof(FactorID) }),
                    prefix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(ShowItemInformation_Prefix)),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(ShowItemInformation_Postfix))
                );

                // Fires when a tutorial page is displayed or navigated to.
                harmony.Patch(
                    AccessTools.Method(typeof(UITutorialInformationPresenter),
                        nameof(UITutorialInformationPresenter.SetInformation)),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(TutorialInformation_SetInformation_Postfix))
                );

                // Fires for yes/no and OK dialog boxes.
                harmony.Patch(
                    AccessTools.Method(typeof(UIDialogPresenter), "Setup",
                        new Type[]
                        {
                            typeof(string),                 // message
                            typeof(UIDefine.DialogType),    // type
                            typeof(UIDefine.DialogChoices)  // choice
                        }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(DialogPresenter_Setup_Postfix))
                );

                // Fires when the cursor moves between Yes/No/OK buttons.
                harmony.Patch(
                    AccessTools.Method(typeof(UIDialogPresenter), "SelectChoices",
                        new Type[]
                        {
                            typeof(UIDefine.DialogChoices), // choice
                            typeof(float)                   // cursorMoveTime
                        }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(DialogPresenter_SelectChoices_Postfix))
                );

                // Fires for description-style popups (acquired arts, items, etc.).
                // Uses method name only to avoid matching complex optional-parameter types.
                harmony.Patch(
                    AccessTools.Method(typeof(UIDialogWindow), "SetupDescription"),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(DialogWindow_SetupDescription_Postfix))
                );

                // Fires when an item acquisition popup is populated (treasure chests,
                // quest rewards, etc.). CallerCount(3) — hookable.
                harmony.Patch(
                    AccessTools.Method(typeof(UIOverflowItemPresenter), "SetItem",
                        new Type[] { typeof(List<OverflowResourceData>) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(OverflowItemPresenter_SetItem_Postfix))
                );

                // The overflow popup doubles as a Yes/No dialog for the "inventory full
                // — discard?" prompt. Cache its message and read the choices, mirroring
                // the UIDialogPresenter handling.
                harmony.Patch(
                    AccessTools.Method(typeof(UIOverflowItemPresenter), "SetMessage",
                        new Type[] { typeof(string) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(OverflowItemPresenter_SetMessage_Postfix))
                );
                harmony.Patch(
                    AccessTools.Method(typeof(UIOverflowItemPresenter), "Set",
                        new Type[] { typeof(UIDefine.DialogType), typeof(UIDefine.DialogChoices) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(OverflowItemPresenter_Set_Postfix))
                );
                harmony.Patch(
                    AccessTools.Method(typeof(UIOverflowItemPresenter), "SelectChoices",
                        new Type[] { typeof(UIDefine.DialogChoices), typeof(float) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(OverflowItemPresenter_SelectChoices_Postfix))
                );

                // Fires when a location discovery notification popup appears.
                // CallerCount(1) — hookable.
                harmony.Patch(
                    AccessTools.Method(typeof(UIFieldLocationPointPresenter), "Set",
                        new Type[] { typeof(string), typeof(string) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(LocationPointPresenter_Set_Postfix))
                );

                // Fires when the game gives rewards with a UI window (location points,
                // missions, etc.). CallerCount(6) — hookable. Announces reward contents.
                harmony.Patch(
                    AccessTools.Method(typeof(GameManager), "GiveRewardWithWindow",
                        new Type[]
                        {
                            typeof(Il2CppSystem.Collections.Generic.List<ConstRewardParameter>),
                            typeof(Il2CppSystem.Action<GameManager.IncreaseItemResult>),
                            typeof(bool),
                            typeof(string),
                            typeof(string),
                            typeof(GameDefine.Jingle)
                        }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(GiveRewardWithWindow_Postfix))
                );

                // Fires every time a stacked field notification popup is shown
                // (EXP gained, Fol gained, items received, level-ups, talents,
                // skill learning, etc.). CallerCount(15) — hookable.
                harmony.Patch(
                    AccessTools.Method(typeof(UIFieldInformationStackSelector),
                        nameof(UIFieldInformationStackSelector.ShowInformation),
                        new Type[] { typeof(UIFieldInformationStackDataBase) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(FieldInformationStack_ShowInformation_Postfix))
                );

                // Relationship change after a private action. The game queues the
                // characters involved (CallerCount(4), PlayerID by value — safe) and
                // later shows an icon-only toast: either a favorability entry on the
                // stack above (no text, so it used to be dropped silently) or the
                // dedicated face-icon presenter (CallerCount(2)). Log 2026-09-27:
                // Celine fortune-teller PA — sound heard, nothing spoken.
                RuntimeHelpers.RunClassConstructor(typeof(UIFieldFavorabilityInformationPresenter).TypeHandle);
                harmony.Patch(
                    AccessTools.Method(typeof(UIFieldController), "AddFavorabilityNotification",
                        new Type[] { typeof(PlayerID) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(AddFavorabilityNotification_Postfix))
                );
                harmony.Patch(
                    AccessTools.Method(typeof(UIFieldFavorabilityInformationPresenter), "Set",
                        new Type[] { typeof(List<PlayerID>) }),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(FavorabilityPresenter_Set_Postfix))
                );
                // The direction: the toast itself is icon-only, so the change is
                // taken from the game's own setter (CallerCount(18), enum + short
                // by value — safe). The prefix reads the old value before it is
                // overwritten; the status screen shows the same numbers as percent.
                RuntimeHelpers.RunClassConstructor(typeof(EmotionParameter).TypeHandle);
                harmony.Patch(
                    AccessTools.Method(typeof(EmotionParameter), "SetFriendEmotion",
                        new Type[] { typeof(PlayerID), typeof(PlayerID), typeof(short) }),
                    prefix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(SetFriendEmotion_Prefix))
                );

                // Fires when a character uses a specialty and a hidden talent is
                // discovered. Returns the discovered TalentID (INVALID if none this
                // time). CallerCount(11) — hookable. The talent-discovery popup itself
                // uses no managed-hookable presenter, so we announce from the data.
                harmony.Patch(
                    AccessTools.Method(typeof(CharacterParameter),
                        nameof(CharacterParameter.OpenSecretTalent)),
                    postfix: new HarmonyMethod(typeof(NotificationHandler),
                        nameof(OpenSecretTalent_Postfix))
                );

                _patchesApplied = true;
                DebugLogger.LogState("NotificationHandler: patches applied.");
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"NotificationHandler.ApplyPatches failed: {ex.Message}");
            }
        }

        #endregion

        #region Harmony Patch Methods

        /// <summary>
        /// Postfix for UITutorialInformationPresenter.SetInformation(UITutorialInformationData).
        /// Fires each time a tutorial page is shown. Announces the page title and body.
        /// </summary>
        private static void TutorialInformation_SetInformation_Postfix(
            UITutorialInformationData data)
        {
            try
            {
                if (data == null) return;

                string title = StripTags(data.title ?? "");
                string description = StripTags(data.description ?? "");
                string operation = StripTags(data.operation ?? "");

                if (string.IsNullOrEmpty(description) && string.IsNullOrEmpty(title)) return;

                string announcement;
                if (string.IsNullOrEmpty(title))
                    announcement = Loc.Get("tutorial_page_no_title", description);
                else
                    announcement = Loc.Get("tutorial_page", title, description);

                // Append operation/controls text if present.
                if (!string.IsNullOrEmpty(operation))
                    announcement += " " + Loc.Get("tutorial_operation", operation);

                ScreenReader.Say(announcement);
                DebugLogger.LogGameValue("Tutorial",
                    $"title='{title}' desc='{description}' operation='{operation}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning(
                    $"TutorialInformation_SetInformation_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIDialogPresenter.Setup(string message, DialogType, DialogChoices).
        /// Fires for simple yes/no and OK dialogs. Announces the dialog question together
        /// with the initially focused button label so the user hears the full context.
        /// Sets a flag to suppress the redundant SelectChoices call that fires right after.
        /// </summary>
        private static void DialogPresenter_Setup_Postfix(
            UIDialogPresenter __instance, string message, UIDefine.DialogType type,
            UIDefine.DialogChoices choice)
        {
            try
            {
                string cleanMsg = StripTags(message ?? "");
                if (string.IsNullOrEmpty(cleanMsg)) return;

                // OK-type dialogs are informational popups ("X can now be used") with no
                // real choice: announce only the message and mark it High priority so the
                // routine readout that races it can't choke it. YesNo dialogs are
                // interactive confirms ("Implement IC?"): keep them Normal priority and
                // append the focused button, so moving the Yes/No cursor interrupts as
                // usual and they don't protect-window over later announcements.
                bool isInfo = type == UIDefine.DialogType.OK;

                string announcement;
                if (isInfo)
                {
                    announcement = Loc.Get("dialog_message", cleanMsg);
                }
                else
                {
                    string choiceLabel = GetChoiceLabel(__instance, choice);
                    announcement = string.IsNullOrEmpty(choiceLabel)
                        ? Loc.Get("dialog_message", cleanMsg)
                        : Loc.Get("dialog_message_with_choice", cleanMsg, choiceLabel);
                }

                _skipNextSelectChoices = true;
                ScreenReader.Say(announcement, true,
                    isInfo ? ScreenReader.Priority.High : ScreenReader.Priority.Normal);
                DebugLogger.LogGameValue("Dialog",
                    $"msg='{cleanMsg}' type={type} initialChoice={choice}");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"DialogPresenter_Setup_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIDialogPresenter.SelectChoices(DialogChoices, float).
        /// Fires each time the cursor moves between dialog buttons (Yes, No, OK).
        /// Skips the first call after Setup (that call is the initial state, already
        /// announced by DialogPresenter_Setup_Postfix). Announces on real navigation.
        /// </summary>
        private static void DialogPresenter_SelectChoices_Postfix(
            UIDialogPresenter __instance, UIDefine.DialogChoices choice)
        {
            try
            {
                // Suppress the automatic call made during dialog initialization.
                if (_skipNextSelectChoices)
                {
                    _skipNextSelectChoices = false;
                    return;
                }

                string text = GetChoiceLabel(__instance, choice);
                if (string.IsNullOrEmpty(text)) return;

                ScreenReader.Say(Loc.Get("dialog_choice", text));
                DebugLogger.LogGameValue("DialogChoice",
                    $"choice={choice} label='{text}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning(
                    $"DialogPresenter_SelectChoices_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIDialogWindow.SetupDescription(string message, string description, ...).
        /// Fires for description-style popups such as acquired battle arts.
        /// Announces the item or skill name followed by its description.
        /// </summary>
        private static void DialogWindow_SetupDescription_Postfix(
            string message, string description)
        {
            try
            {
                string cleanName = StripTags(message ?? "");
                string cleanDesc = StripTags(description ?? "");

                if (string.IsNullOrEmpty(cleanName) && string.IsNullOrEmpty(cleanDesc)) return;

                string announcement = string.IsNullOrEmpty(cleanDesc)
                    ? Loc.Get("dialog_description_no_desc", cleanName)
                    : Loc.Get("dialog_description", cleanName, cleanDesc);

                ScreenReader.Say(announcement);
                DebugLogger.LogGameValue("DialogDescription",
                    $"name='{cleanName}' desc='{cleanDesc}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning(
                    $"DialogWindow_SetupDescription_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIOverflowItemPresenter.SetItem(List&lt;OverflowResourceData&gt;).
        /// Fires when an item acquisition popup is populated (treasure chests, quest
        /// rewards, etc.). Announces the popup message and all acquired items.
        /// </summary>
        private static void OverflowItemPresenter_SetItem_Postfix(
            UIOverflowItemPresenter __instance, List<OverflowResourceData> itemList)
        {
            try
            {
                if (itemList == null || itemList.Count == 0) return;

                // When this popup is the inventory-full discard prompt, its item list is
                // redundant with the discard question (and the mission reward is already
                // read on highlight). Skip the item readout; the discard prompt poll
                // handles the announcement.
                if (_pendingDiscardPrompt != null)
                {
                    DebugLogger.LogState(
                        "OverflowItem: suppressed (discard prompt active).");
                    return;
                }

                var sb = new StringBuilder();

                // Read the popup message text (e.g. "Obtained the following items").
                string msg = StripTags(__instance.message?.text ?? "");
                if (!string.IsNullOrEmpty(msg))
                {
                    sb.Append(msg);
                    sb.Append(" ");
                }

                // Resolve and list every reward entry. An entry can be a named
                // resource (SP/BP/Fol), an item (itemID), or a talent (factorID with
                // no plain name) — the old code only handled named entries and
                // silently dropped talents and unresolved items.
                int appended = 0;
                for (int i = 0; i < itemList.Count; i++)
                {
                    var item = itemList[i];
                    if (item == null) continue;

                    string entry = BuildOverflowEntryText(item);
                    if (string.IsNullOrEmpty(entry)) continue;

                    if (appended > 0)
                        sb.Append(", ");
                    sb.Append(entry);
                    appended++;
                }

                string announcement = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(announcement))
                {
                    // High priority: reward popups must not be choked by the skill
                    // readout that fires a few frames later.
                    ScreenReader.Say(announcement, true, ScreenReader.Priority.High);
                    _lastOverflowAnnounceTime = UnityEngine.Time.unscaledTime;
                    DebugLogger.LogGameValue("OverflowItem",
                        $"msg='{msg}' itemCount={itemList.Count} announced={appended}");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning(
                    $"OverflowItemPresenter_SetItem_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIOverflowItemPresenter.SetMessage(string). Caches the message so
        /// the discard-prompt announcement (see <see cref="OverflowItemPresenter_Set_Postfix"/>)
        /// has the text regardless of call order. Does not announce on its own.
        /// </summary>
        private static void OverflowItemPresenter_SetMessage_Postfix(string message)
        {
            _lastOverflowMessage = StripTags(message ?? "");
        }

        /// <summary>
        /// Postfix for UIOverflowItemPresenter.Set(DialogType, DialogChoices). The overflow
        /// popup becomes an interactive Yes/No dialog when the inventory is full and the
        /// game asks whether to discard the item. Announces that prompt with its focused
        /// button. Non-interactive popups (simple reward toasts) pass type None/OK and are
        /// already announced by SetItem, so they are ignored here.
        /// </summary>
        private static void OverflowItemPresenter_Set_Postfix(
            UIOverflowItemPresenter __instance, UIDefine.DialogType type,
            UIDefine.DialogChoices choice)
        {
            try
            {
                if (type != UIDefine.DialogType.YesNo) return;

                // The prompt's text fields are still empty at this instant; defer the
                // announcement and let Update() poll until the text populates.
                _pendingDiscardPrompt = __instance;
                _pendingDiscardChoice = choice;
                _pendingDiscardDeadline = UnityEngine.Time.time + 0.5f;
                _skipNextOverflowSelectChoices = true;

                DebugLogger.LogGameValue("OverflowDialog",
                    $"type={type} choice={choice} (deferred read)");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"OverflowItemPresenter_Set_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIOverflowItemPresenter.SelectChoices(DialogChoices, float). Fires
        /// when the cursor moves between Yes/No on the discard prompt. Skips the first
        /// call after Set (already announced) and announces real navigation.
        /// </summary>
        private static void OverflowItemPresenter_SelectChoices_Postfix(
            UIOverflowItemPresenter __instance, UIDefine.DialogChoices choice)
        {
            try
            {
                if (_skipNextOverflowSelectChoices)
                {
                    _skipNextOverflowSelectChoices = false;
                    return;
                }

                string text = GetOverflowChoiceLabel(__instance, choice);
                if (string.IsNullOrEmpty(text)) return;

                ScreenReader.Say(Loc.Get("dialog_choice", text));
                DebugLogger.LogGameValue("OverflowDialogChoice",
                    $"choice={choice} label='{text}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"OverflowItemPresenter_SelectChoices_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Returns the displayed label for an overflow-popup choice button. Cancel is
        /// treated as No. Mirrors <see cref="GetChoiceLabel"/> for the overflow presenter.
        /// </summary>
        private static string GetOverflowChoiceLabel(
            UIOverflowItemPresenter presenter, UIDefine.DialogChoices choice)
        {
            UIGameTextPresenter btn = choice switch
            {
                UIDefine.DialogChoices.Yes    => presenter.yes,
                UIDefine.DialogChoices.No     => presenter.no,
                UIDefine.DialogChoices.Cancel => presenter.no,
                _                             => presenter.ok
            };
            return StripTags(btn?.gameText?.text ?? "");
        }

        /// <summary>
        /// Postfix for CharacterParameter.OpenSecretTalent(SpecialSkillID).
        /// Fires when a character uses a specialty; the return value is the newly
        /// discovered talent (or INVALID when nothing new was found). Announces the
        /// discovery directly because the in-game talent popup uses no presenter the
        /// mod can hook. Deduplicated per character+talent so repeated polling is silent.
        /// </summary>
        private static void OpenSecretTalent_Postfix(
            CharacterParameter __instance, TalentID __result)
        {
            try
            {
                if (__result == TalentID.INVALID) return;

                int charId = __instance != null ? __instance.CharacterID : 0;
                string key = charId + ":" + (int)__result;
                float now = UnityEngine.Time.unscaledTime;
                bool repeat = _announcedTalents.TryGetValue(key, out float last)
                    && now - last < TalentRepeatSeconds;
                _announcedTalents[key] = now;
                if (repeat) return;

                string talentName = CampMenuHandler.ResolveTalentName(__result);
                if (string.IsNullOrEmpty(talentName)) return;

                string charName = StripTags(__instance?.CharacterName ?? "");

                // CharacterName is empty for some members (log 2026-09-19: char=''
                // charId=9) — resolve it from the ID like the item creation tabs do.
                if (string.IsNullOrEmpty(charName) && charId > 0)
                {
                    try { charName = ParameterManager.Instance?.GetCharacterFirstName((PlayerID)charId) ?? ""; }
                    catch (Exception ex) { DebugLogger.LogState($"TalentLearned: name lookup failed: {ex.Message}"); }
                }

                string announcement = string.IsNullOrEmpty(charName)
                    ? Loc.Get("talent_learned", talentName)
                    : Loc.Get("talent_learned_named", charName, talentName);

                // High priority: must not be choked by the skill readout that races it.
                ScreenReader.Say(announcement, true, ScreenReader.Priority.High);
                DebugLogger.LogGameValue("TalentLearned",
                    $"char='{charName}' charId={charId} talent={__result} name='{talentName}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"OpenSecretTalent_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Builds the screen-reader text for a single reward popup entry, resolving
        /// whichever field carries its identity: a plain <c>name</c> (SP/BP/Fol), an
        /// <c>itemID</c> (item), or a <c>factorID</c> (talent / passive ability). Falls
        /// back to the raw SP/BP amounts when nothing else is set. Returns null when the
        /// entry carries no announceable content.
        /// </summary>
        private static string BuildOverflowEntryText(OverflowResourceData item)
        {
            string name = StripTags(item.name ?? "");
            int count = item.count;
            int sp = item.sp;
            int bp = item.bp;
            int itemID = item.itemID;
            FactorID factorID = item.factorID;

            // Talent / passive ability: no plain name, identified by factorID.
            if (string.IsNullOrEmpty(name) && itemID <= 0 && factorID != FactorID.INVALID)
            {
                string factorName = TextUtil.ResolveFactorName(factorID);
                if (!string.IsNullOrEmpty(factorName))
                    return Loc.Get("overflow_talent", factorName);
            }

            // Item with no plain name: resolve from itemID.
            if (string.IsNullOrEmpty(name) && itemID > 0)
            {
                string itemName = TextUtil.ResolveItemName(itemID);
                if (!string.IsNullOrEmpty(itemName))
                    name = itemName;
            }

            // Money (royalty cheques etc.): the game builds the entry with the raw
            // resource name "FOL" — spoken as "GET! FOL x1008000" (log 2026-09-19).
            if (itemID <= 0 && string.Equals(name, "FOL", StringComparison.OrdinalIgnoreCase))
                return Loc.Get("reward_fol", count.ToString("N0"));

            if (!string.IsNullOrEmpty(name))
            {
                return count > 1
                    ? Loc.Get("overflow_item_multi", name, count)
                    : Loc.Get("overflow_item", name);
            }

            // Pure stat reward carried in the sp/bp fields (no name, no id).
            if (sp > 0) return Loc.Get("reward_sp", sp);
            if (bp > 0) return Loc.Get("reward_bp", bp);

            return null;
        }

        /// <summary>
        /// Postfix for UIFieldLocationPointPresenter.Set(string name, string description).
        /// Fires when a location discovery notification popup appears on the field.
        /// Announces "Discovered [name]. [description]" to the screen reader.
        /// </summary>
        private static void LocationPointPresenter_Set_Postfix(string name, string description)
        {
            try
            {
                string cleanName = StripTags(name ?? "");
                string cleanDesc = StripTags(description ?? "");

                if (string.IsNullOrEmpty(cleanName) && string.IsNullOrEmpty(cleanDesc))
                    return;

                string announcement;
                if (!string.IsNullOrEmpty(cleanDesc))
                    announcement = Loc.Get("location_discovered_desc", cleanName, cleanDesc);
                else
                    announcement = Loc.Get("location_discovered", cleanName);

                ScreenReader.Say(announcement);
                DebugLogger.LogGameValue("LocationDiscovered",
                    $"name='{cleanName}' desc='{cleanDesc}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"LocationPointPresenter_Set_Postfix: {ex.Message}");
            }
        }

        /// <summary>Unscaled time of the last item popup announcement; far in the past before the first one.</summary>
        private static float _lastOverflowAnnounceTime = -100f;

        /// <summary>Seconds after an item popup announcement during which the reward line for the same popup is dropped.</summary>
        private const float RewardAfterOverflowWindow = 0.5f;

        /// <summary>
        /// Postfix for GameManager.GiveRewardWithWindow(List, Action, bool, string, string, Jingle).
        /// Fires when the game awards rewards with a popup window via managed code
        /// (missions, etc.). Location point rewards bypass this (native-only flow).
        /// </summary>
        private static void GiveRewardWithWindow_Postfix(
            Il2CppSystem.Collections.Generic.List<ConstRewardParameter> rewardParameterList,
            string message, string description)
        {
            try
            {
                if (rewardParameterList == null || rewardParameterList.Count == 0) return;

                // The reward window is the overflow popup: when that one has just read the
                // complete list, this second line only cuts it off with a poorer text
                // (item names unresolved here — a bare "CLEAR", log 2026-09-19 15:46:34).
                if (UnityEngine.Time.unscaledTime - _lastOverflowAnnounceTime < RewardAfterOverflowWindow)
                {
                    DebugLogger.LogState("Reward: skipped, the item popup already announced this reward.");
                    return;
                }

                var sb = new StringBuilder();

                // Include the popup message if present.
                string cleanMsg = StripTags(message ?? "");
                if (!string.IsNullOrEmpty(cleanMsg))
                {
                    sb.Append(cleanMsg);
                    sb.Append(" ");
                }

                string rewardText = FormatRewardList(rewardParameterList);
                if (!string.IsNullOrEmpty(rewardText))
                    sb.Append(rewardText);

                string announcement = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(announcement))
                {
                    ScreenReader.Say(announcement);
                    DebugLogger.LogGameValue("Reward",
                        $"count={rewardParameterList.Count} msg='{cleanMsg}'");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"GiveRewardWithWindow_Postfix: {ex.Message}");
            }
        }

        /// <summary>
        /// Postfix for UIFieldInformationStackSelector.ShowInformation(UIFieldInformationStackDataBase).
        /// Fires every time a stacked field notification popup appears — EXP, Fol, items,
        /// level-ups, talents, battle skills, etc. Queues notifications for combined
        /// announcement after a short delay (see Update method).
        /// </summary>
        private static void FieldInformationStack_ShowInformation_Postfix(
            UIFieldInformationStackDataBase data)
        {
            try
            {
                if (data == null) return;

                string info = StripTags(data.information ?? "");

                // Relationship-change toast: icons only (heart + two faces), no text.
                var favorData = data.TryCast<UIFieldFavorabilityInfromationStackData>();
                if (favorData != null)
                {
                    DebugLogger.LogGameValue("FieldInfoStack(favorability)",
                        $"info='{info}' icon='{SafeSpriteName(favorData.favorabilityIcon)}' " +
                        $"first='{SafeSpriteName(favorData.characterIconFirst)}' " +
                        $"second='{SafeSpriteName(favorData.characterIconSecond)}' " +
                        $"sound='{data.soundName}'");
                    AnnounceFavorabilityChange(TakePendingFavorability());
                    return;
                }

                // Check if this is an item-style notification with extra fields.
                var itemData = data.TryCast<UIFieldItemInformationStackData>();
                if (itemData != null)
                {
                    string getText = StripTags(itemData.getText ?? "");
                    int count = itemData.count;
                    string unit = StripTags(itemData.unit ?? "");

                    // Build a richer announcement for item notifications.
                    // getText is typically "Got" or similar prefix text.
                    var sb = new StringBuilder();
                    if (!string.IsNullOrEmpty(getText))
                    {
                        sb.Append(getText);
                        sb.Append(" ");
                    }
                    if (!string.IsNullOrEmpty(info))
                        sb.Append(info);
                    if (count > 0)
                    {
                        sb.Append(" x");
                        sb.Append(count);
                    }
                    if (!string.IsNullOrEmpty(unit))
                    {
                        sb.Append(" ");
                        sb.Append(unit);
                    }

                    string itemAnnouncement = sb.ToString().Trim();

                    // Money lines carry no word at all: the game draws a Fol icon next
                    // to a bare number (log 2026-09-18: info='169' count=-1 unit=''),
                    // so "EXP 684. 169" was spoken. A line that is only digits with no
                    // count and no unit is the Fol gain — give it its label.
                    if (IsBareFolAmount(info, getText, count, unit))
                        itemAnnouncement = Loc.Get("reward_fol", info);

                    // Pickup at the carry cap: the game is asked to show 1 but shows
                    // the capped stock instead ("Pet Food x20") and adds nothing
                    // (probe 2026-09-19). Say that rather than a misleading amount.
                    else if (_pickupCountArg >= 0 && count > _pickupCountArg && count == _pickupStock)
                        itemAnnouncement = Loc.Get("pickup_at_cap", info, count);

                    if (!string.IsNullOrEmpty(itemAnnouncement))
                    {
                        QueueNotification(itemAnnouncement);
                        DebugLogger.LogGameValue("FieldInfoStack(item)",
                            $"getText='{getText}' info='{info}' count={count} unit='{unit}' "
                            + $"icon='{SafeIconName(itemData)}'");
                    }
                    return;
                }

                // Generic text notification (EXP, Fol, level-up, talent, etc.).
                if (!string.IsNullOrEmpty(info))
                {
                    QueueNotification(info);
                    DebugLogger.LogGameValue("FieldInfoStack", $"info='{info}'");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning(
                    $"FieldInformationStack_ShowInformation_Postfix: {ex.Message}");
            }
        }

        /// <summary>Count argument and stock of the item pickup being shown; -1 outside one.</summary>
        private static int _pickupCountArg = -1;
        private static int _pickupStock = -1;

        /// <summary>
        /// Prefix for UIFieldController.ShowItemInformation: the popup data built inside
        /// carries no item ID, so the amount really gained and the stock are noted here.
        /// </summary>
        private static void ShowItemInformation_Prefix(int itemID, int count)
        {
            _pickupCountArg = count;
            try { _pickupStock = ItemManager.Instance?.GetItemCount(itemID) ?? -1; }
            catch (Exception ex)
            {
                _pickupStock = -1;
                DebugLogger.LogState($"Pickup: stock read error: {ex.Message}");
            }
        }

        /// <summary>Postfix for UIFieldController.ShowItemInformation: the pickup popup is built.</summary>
        private static void ShowItemInformation_Postfix()
        {
            _pickupCountArg = -1;
            _pickupStock = -1;
        }

        /// <summary>
        /// True when an item-style field notification is the icon-only Fol gain: the
        /// text is digits (thousands separators allowed) and nothing else is filled in.
        /// </summary>
        private static bool IsBareFolAmount(string info, string getText, int count, string unit)
        {
            if (string.IsNullOrEmpty(info) || count > 0) return false;
            if (!string.IsNullOrEmpty(getText) || !string.IsNullOrEmpty(unit)) return false;
            return info.Any(char.IsDigit)
                && info.All(c => char.IsDigit(c) || c == ',' || c == '.' || c == ' ');
        }

        /// <summary>Icon sprite name of a field notification, for the debug log only.</summary>
        /// <summary>Characters queued by AddFavorabilityNotification, consumed when the toast shows.</summary>
        private static readonly System.Collections.Generic.List<PlayerID> _pendingFavorability =
            new System.Collections.Generic.List<PlayerID>();

        /// <summary>When the last relationship toast was spoken, to speak one event once.</summary>
        private static float _lastFavorabilityTime = -999f;
        private const float FavorabilityDedupeWindow = 2.0f;

        /// <summary>Postfix for UIFieldController.AddFavorabilityNotification(PlayerID): remembers who changed.</summary>
        private static void AddFavorabilityNotification_Postfix(PlayerID playerID)
        {
            try
            {
                if (!_pendingFavorability.Contains(playerID)) _pendingFavorability.Add(playerID);
                DebugLogger.LogGameValue("Favorability.add", $"playerID={playerID}");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"AddFavorabilityNotification_Postfix: {ex.Message}");
            }
        }

        /// <summary>Postfix for UIFieldFavorabilityInformationPresenter.Set(List&lt;PlayerID&gt;): the face-icon toast.</summary>
        private static void FavorabilityPresenter_Set_Postfix(List<PlayerID> playerIDList)
        {
            try
            {
                var ids = new System.Collections.Generic.List<PlayerID>();
                if (playerIDList != null)
                    for (int i = 0; i < playerIDList.Count; i++)
                        ids.Add(playerIDList[i]);
                DebugLogger.LogGameValue("Favorability.presenter", string.Join(", ", ids));
                if (ids.Count == 0) ids = TakePendingFavorability();
                else _pendingFavorability.Clear();
                AnnounceFavorabilityChange(ids);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"FavorabilityPresenter_Set_Postfix: {ex.Message}");
            }
        }

        /// <summary>Queued characters, clearing the queue.</summary>
        private static System.Collections.Generic.List<PlayerID> TakePendingFavorability()
        {
            var ids = new System.Collections.Generic.List<PlayerID>(_pendingFavorability);
            _pendingFavorability.Clear();
            return ids;
        }

        /// <summary>
        /// Affection changes seen by the setter prefix, keyed by (from, to), with the
        /// time they were recorded. Consumed by the next relationship toast.
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<(PlayerID, PlayerID), (int delta, float time)>
            _favorabilityDeltas = new System.Collections.Generic.Dictionary<(PlayerID, PlayerID), (int, float)>();

        /// <summary>A change older than this belongs to some earlier event, not to the toast.</summary>
        private const float FavorabilityDeltaMaxAge = 600f;

        /// <summary>
        /// Prefix for EmotionParameter.SetFriendEmotion(from, to, value): records
        /// the sign of the change before the game overwrites the old value.
        /// </summary>
        private static void SetFriendEmotion_Prefix(EmotionParameter __instance,
            PlayerID from, PlayerID to, short value)
        {
            try
            {
                int old = __instance.GetFriendEmotion(from, to);
                int delta = value - old;
                DebugLogger.LogGameValue("Favorability.set", $"{from}->{to} {old} -> {value} (delta {delta})");
                if (delta == 0) return;
                var key = (from, to);
                int total = delta;
                if (_favorabilityDeltas.TryGetValue(key, out var previous)
                    && UnityEngine.Time.unscaledTime - previous.time < FavorabilityDeltaMaxAge)
                    total += previous.delta;
                _favorabilityDeltas[key] = (total, UnityEngine.Time.unscaledTime);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"SetFriendEmotion_Prefix: {ex.Message}");
            }
        }

        /// <summary>The recorded recent change from one character toward another, 0 when none.</summary>
        private static int TakeFavorabilityDelta(PlayerID from, PlayerID to)
        {
            if (!_favorabilityDeltas.TryGetValue((from, to), out var entry)) return 0;
            _favorabilityDeltas.Remove((from, to));
            return UnityEngine.Time.unscaledTime - entry.time < FavorabilityDeltaMaxAge ? entry.delta : 0;
        }

        /// <summary>
        /// Queues the relationship toast onto the announcement: per pair of queued
        /// characters "A and B: affection up." when both directions moved the same
        /// way, "A toward B: affection up." per direction otherwise, and the plain
        /// "Affection changed: A, B." when no change was recorded. At most once per
        /// <see cref="FavorabilityDedupeWindow"/> because the stack entry and the
        /// face-icon presenter can both fire for one toast.
        /// </summary>
        private static void AnnounceFavorabilityChange(System.Collections.Generic.List<PlayerID> ids)
        {
            if (UnityEngine.Time.unscaledTime - _lastFavorabilityTime < FavorabilityDedupeWindow)
            {
                DebugLogger.LogState("Favorability: duplicate toast dropped.");
                return;
            }
            _lastFavorabilityTime = UnityEngine.Time.unscaledTime;

            var lines = new System.Collections.Generic.List<string>();
            for (int i = 0; i < ids.Count; i++)
            {
                for (int j = i + 1; j < ids.Count; j++)
                {
                    int ab = TakeFavorabilityDelta(ids[i], ids[j]);
                    int ba = TakeFavorabilityDelta(ids[j], ids[i]);
                    string a = CharacterFirstName(ids[i]), b = CharacterFirstName(ids[j]);
                    if (ab == 0 && ba == 0) continue;
                    if (Math.Sign(ab) == Math.Sign(ba))
                        lines.Add(Loc.Get(ab > 0 ? "favorability_pair_up" : "favorability_pair_down", a, b));
                    else
                    {
                        if (ab != 0)
                            lines.Add(Loc.Get(ab > 0 ? "favorability_dir_up" : "favorability_dir_down", a, b));
                        if (ba != 0)
                            lines.Add(Loc.Get(ba > 0 ? "favorability_dir_up" : "favorability_dir_down", b, a));
                    }
                }
            }
            _favorabilityDeltas.Clear();

            string text;
            if (lines.Count > 0)
                text = string.Join(" ", lines);
            else
            {
                var names = new System.Collections.Generic.List<string>();
                foreach (var id in ids) names.Add(CharacterFirstName(id));
                text = names.Count > 0
                    ? Loc.Get("favorability_changed", string.Join(", ", names))
                    : Loc.Get("favorability_changed_unknown");
            }
            QueueNotification(text);
        }

        /// <summary>A party member's first name from the game's tables, or the enum name.</summary>
        private static string CharacterFirstName(PlayerID id)
        {
            try
            {
                string name = ParameterManager.Instance?.GetCharacterFirstName(id);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NotificationHandler.CharacterFirstName: {ex.Message}");
            }
            return id.ToString();
        }

        /// <summary>Sprite name for the log, "-" when absent.</summary>
        private static string SafeSpriteName(UnityEngine.Sprite sprite)
        {
            try { return sprite != null ? sprite.name : "-"; }
            catch { return "?"; }
        }

        private static string SafeIconName(UIFieldItemInformationStackData itemData)
        {
            try { return itemData.icon != null ? itemData.icon.name : ""; }
            catch { return "?"; }
        }

        #endregion

        #region Notification Queue

        /// <summary>
        /// Adds a message to the notification queue and resets the flush timer.
        /// Messages are held until no new notifications arrive for NotificationFlushDelay
        /// seconds, then announced together as a single combined message.
        /// </summary>
        private static void QueueNotification(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _notificationQueue.Add(text);
            _notificationFlushTimer = NotificationFlushDelay;
        }

        /// <summary>
        /// Called each frame from Main.UpdateHandlers(). Counts down the flush timer
        /// and announces all queued notifications as one combined message when it expires.
        /// </summary>
        public void Update()
        {
            PollPendingDiscardPrompt();

            if (_notificationQueue.Count == 0) return;

            _notificationFlushTimer -= UnityEngine.Time.deltaTime;
            if (_notificationFlushTimer > 0f) return;

            // Flush: combine all queued messages into one announcement.
            string combined = string.Join(". ", _notificationQueue);
            _notificationQueue.Clear();
            _notificationFlushTimer = 0f;

            // Queued, never interrupting: item pickups and skill notices are
            // background news and must not cut off spoken directions or a
            // navigation announcement mid-sentence.
            ScreenReader.Say(combined, interrupt: false);
            DebugLogger.LogGameValue("FieldInfoStack(flush)",
                $"count={combined.Length} text='{combined}'");
        }

        /// <summary>
        /// Polls a pending overflow discard prompt until its text populates (message or
        /// description), then announces the question with its focused button. The prompt's
        /// text fields are empty when Set(YesNo) fires, so the read is deferred to here.
        /// Falls back to a generic message if the text never appears before the deadline.
        /// </summary>
        private static void PollPendingDiscardPrompt()
        {
            if (_pendingDiscardPrompt == null) return;

            try
            {
                string msg = StripTags(_pendingDiscardPrompt.message?.text ?? "");
                if (string.IsNullOrEmpty(msg))
                    msg = StripTags(_pendingDiscardPrompt.description?.text ?? "");
                if (string.IsNullOrEmpty(msg) && !string.IsNullOrEmpty(_lastOverflowMessage))
                    msg = _lastOverflowMessage;

                bool timedOut = UnityEngine.Time.time >= _pendingDiscardDeadline;
                if (string.IsNullOrEmpty(msg) && !timedOut) return; // keep waiting

                if (string.IsNullOrEmpty(msg))
                    msg = Loc.Get("overflow_discard_fallback");

                string choiceLabel =
                    GetOverflowChoiceLabel(_pendingDiscardPrompt, _pendingDiscardChoice);
                string announcement = string.IsNullOrEmpty(choiceLabel)
                    ? Loc.Get("dialog_message", msg)
                    : Loc.Get("dialog_message_with_choice", msg, choiceLabel);

                // High priority: the discard question must not be choked by the reward
                // toast that fires alongside it.
                ScreenReader.Say(announcement, true, ScreenReader.Priority.High);
                DebugLogger.LogGameValue("OverflowDialogText",
                    $"msg='{msg}' choice={_pendingDiscardChoice} timedOut={timedOut}");

                _pendingDiscardPrompt = null;
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"PollPendingDiscardPrompt: {ex.Message}");
                _pendingDiscardPrompt = null;
            }
        }

        #endregion

        #region Helpers

        /// <summary>
        /// Returns the displayed label text for the given dialog choice button.
        /// Cancel is treated the same as No (both dismiss the dialog).
        /// </summary>
        private static string GetChoiceLabel(
            UIDialogPresenter presenter, UIDefine.DialogChoices choice)
        {
            UIGameTextPresenter btn = choice switch
            {
                UIDefine.DialogChoices.Yes    => presenter.yes,
                UIDefine.DialogChoices.No     => presenter.no,
                UIDefine.DialogChoices.Cancel => presenter.no,
                _                             => presenter.Ok
            };
            return StripTags(btn?.gameText?.text ?? "");
        }

        /// <summary>
        /// Public wrapper for StripTags, used by other handlers that need tag stripping.
        /// </summary>
        public static string StripTagsPublic(string text) => StripTags(text);

        /// <summary>
        /// Public wrapper for StripControllerPrefix, used by other handlers that parse
        /// button sprite names (e.g. "PS4_Cross" → "Cross").
        /// </summary>
        public static string StripControllerPrefixPublic(string spriteName) =>
            TextUtil.StripControllerPrefix(spriteName);

        /// <summary>
        /// Cleans rich text from a game string. Sprite tags have their name
        /// extracted and controller prefixes stripped (e.g. "&lt;sprite name=PS4_Cross&gt;"
        /// → "Cross"), then any remaining tags are removed.
        /// </summary>
        private static string StripTags(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = _spriteNameExtractor.Replace(text, m => TextUtil.StripControllerPrefix(m.Groups[1].Value));
            text = _tagStripper.Replace(text, "");
            return text.Trim();
        }

        /// <summary>
        /// Formats a list of ConstRewardParameter into a readable string.
        /// Used by GiveRewardWithWindow_Postfix.
        /// </summary>
        private static string FormatRewardList(
            Il2CppSystem.Collections.Generic.List<ConstRewardParameter> rewards)
        {
            if (rewards == null || rewards.Count == 0) return null;

            var sb = new StringBuilder();
            for (int i = 0; i < rewards.Count; i++)
            {
                var param = rewards[i];
                if (param == null) continue;

                RewardType type = param.rewardType;
                int val = param.value;
                int count = param.count;

                string rewardText = type switch
                {
                    RewardType.EXP  => Loc.Get("reward_exp", val),
                    RewardType.FOL  => Loc.Get("reward_fol", val),
                    RewardType.SP   => Loc.Get("reward_sp", val),
                    RewardType.BP   => Loc.Get("reward_bp", val),
                    RewardType.ITEM => FormatItemReward(val, count),
                    _               => null
                };

                if (string.IsNullOrEmpty(rewardText)) continue;

                if (sb.Length > 0)
                    sb.Append(", ");
                sb.Append(rewardText);
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        /// <summary>
        /// Resolves an item reward to a readable string. Looks up the item name
        /// from ParameterManager and TextManager. Falls back to parsing the key
        /// if TextManager cannot resolve it.
        /// </summary>
        private static string FormatItemReward(int itemID, int count)
        {
            string name = null;
            string diagNameID = "(no param)", diagResolved = "(not tried)";
            try
            {
                var pm = ParameterManager.Instance;
                if (pm != null)
                {
                    var itemParam = pm.GetItemParameter(itemID);
                    if (itemParam != null)
                    {
                        string nameID = itemParam.itemNameID;
                        diagNameID = nameID ?? "(null)";
                        if (!string.IsNullOrEmpty(nameID))
                        {
                            // Try TextManager to resolve the name ID to a display name.
                            var tm = TextManager.Instance;
                            if (tm != null)
                            {
                                string resolved = tm.GetMessage(nameID, TextManager.MessageType.Item);
                                diagResolved = $"'{resolved}'";
                                if (!string.IsNullOrEmpty(resolved) && resolved != nameID)
                                    name = resolved;
                            }

                            // Fallback: parse the key (strip "ITEM_", title case),
                            // but ONLY when it yields real words. Some items have a
                            // purely-numeric name key (e.g. ITEM_0024) that TextManager
                            // can't resolve here — parsing those just produces "0024",
                            // so leave the name unresolved and let the caller skip it.
                            if (string.IsNullOrEmpty(name))
                            {
                                string key = nameID;
                                if (key.StartsWith("ITEM_", StringComparison.OrdinalIgnoreCase))
                                    key = key.Substring(5);
                                bool hasLetters = false;
                                foreach (char c in key)
                                    if (char.IsLetter(c)) { hasLetters = true; break; }
                                if (hasLetters)
                                    name = System.Globalization.CultureInfo.InvariantCulture
                                        .TextInfo.ToTitleCase(key.Replace("_", " ").ToLower());
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"FormatItemReward: failed for itemID={itemID}: {ex.Message}");
            }

            DebugLogger.LogState(
                $"FormatItemReward DIAG: itemID={itemID} itemNameID={diagNameID} " +
                $"textManager={diagResolved} -> name='{name ?? "(unresolved)"}'");

            // No readable name (e.g. a numeric-key item the reward window can't resolve).
            // Skip it rather than announce a raw code — the overflow-item toast already
            // announces the game's rendered name for the same reward.
            if (string.IsNullOrEmpty(name))
                return null;

            return count > 1
                ? Loc.Get("reward_item_multi", name, count)
                : Loc.Get("reward_item", name);
        }

        #endregion
    }
}
