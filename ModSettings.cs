using System;
using System.IO;
using System.Text.Json;
using MelonLoader;

namespace SO2RAccess
{
    /// <summary>
    /// Controls how dialogue is announced when voice acting is present.
    /// </summary>
    public enum DialogueVoiceMode
    {
        /// <summary>Always read speaker name and full text.</summary>
        Full = 0,
        /// <summary>Read only the speaker name when the line is voiced.</summary>
        NameOnlyWhenVoiced = 1
    }

    /// <summary>
    /// Where NPCs that currently have an active event (the red "!") appear in the
    /// navigation list. In crowded maps (castle, arena) they are hard to find among
    /// dozens of identically-named NPCs, so they can be surfaced in the Events
    /// category instead of, or in addition to, the NPCs category.
    /// </summary>
    public enum EventNpcDisplayMode
    {
        /// <summary>Only in the NPCs category (tagged "(event)").</summary>
        NpcList = 0,
        /// <summary>Only in the Events category.</summary>
        EventsList = 1,
        /// <summary>In both the NPCs and the Events categories.</summary>
        Both = 2
    }

    /// <summary>
    /// Persistent mod settings. Loads from and saves to a JSON file
    /// in UserData/SO2RAccess/settings.json. Settings are exposed as
    /// static properties for easy access from handlers and the future
    /// mod settings menu.
    /// </summary>
    public static class ModSettings
    {
        #region Settings Properties

        /// <summary>Whether to play the save sound when the game auto-saves.</summary>
        public static bool SaveSoundEnabled { get; set; } = true;

        /// <summary>Volume of the save sound (0.0 to 1.0).</summary>
        public static float SaveSoundVolume { get; set; } = 0.5f;

        /// <summary>Whether the dodge warning audio cue is enabled.</summary>
        public static bool DodgeSoundEnabled { get; set; } = true;

        /// <summary>Volume of the dodge warning audio cue (0.0 to 1.0).</summary>
        public static float DodgeSoundVolume { get; set; } = 0.8f;

        /// <summary>Whether the enemy proximity audio cue is enabled.</summary>
        public static bool EnemyProximitySoundEnabled { get; set; } = true;

        /// <summary>Volume of the enemy proximity audio cue (0.0 to 1.0).</summary>
        public static float EnemyProximitySoundVolume { get; set; } = 1.0f;

        /// <summary>How dialogue is announced when voice acting is present.</summary>
        public static DialogueVoiceMode DialogueVoiceMode { get; set; } = DialogueVoiceMode.Full;

        /// <summary>Whether ally health warnings (below 50%, below 25%, KO) are announced in battle.</summary>
        public static bool AllyHealthWarningEnabled { get; set; } = true;

        /// <summary>Whether ally negative status ailments are announced in battle.</summary>
        public static bool AllyStatusAilmentEnabled { get; set; } = true;

        /// <summary>Whether damage dealt by the player-controlled character is announced.</summary>
        public static bool PlayerDamageDealtEnabled { get; set; } = true;

        /// <summary>Whether emotion bubbles over party members (heart, question mark …) are spoken.</summary>
        public static bool EmotionBubblesEnabled { get; set; } = true;

        /// <summary>Whether the mod scrolls a long dialogue message (already spoken in full) to its last box, so one press closes it.</summary>
        public static bool DialogueSkipAheadEnabled { get; set; } = true;

        /// <summary>Volume of the private action notification sound (0.0 to 1.0). 0 = off.</summary>
        public static float PrivateActionSoundVolume { get; set; } = 0.7f;

        /// <summary>Volume of the bonus gauge fill sound (0.0 to 1.0). 0 = off.</summary>
        public static float BonusGaugeSoundVolume { get; set; } = 0.7f;

        /// <summary>Volume of the cooking master rhythm ticks and hit tone (0.0 to 1.0). 0 = off.</summary>
        public static float CookingCueVolume { get; set; } = 0.8f;

        /// <summary>Whether the bonus gauge BREAK (the gauge being lost) is spoken.</summary>
        public static bool BonusGaugeBreakAnnouncementEnabled { get; set; } = true;

        /// <summary>Whether the break cue plays when the bonus gauge is lost.</summary>
        public static bool BonusGaugeBreakSoundEnabled { get; set; } = true;

        /// <summary>
        /// Whether the bonus gauge level is spoken: once at battle start (when above
        /// zero) and on every level change, with the bonuses the new level switched on.
        /// </summary>
        public static bool BonusGaugeLevelAnnounceEnabled { get; set; } = true;

        /// <summary>Whether a level change plays one beep per level (level 2 = 2 beeps).</summary>
        public static bool BonusGaugeLevelBeepEnabled { get; set; } = true;

        /// <summary>
        /// Whether the bonus gauge fill percentage is spoken (every 5%) as it rises.
        /// Independent of the beep cue. Default off.
        /// </summary>
        public static bool BonusGaugePercentAnnounceEnabled { get; set; } = false;

        /// <summary>
        /// Whether the jump-prompt audio cue plays when the "press X to jump down"
        /// prompt appears above the player at a one-way ledge.
        /// </summary>
        public static bool JumpPromptSoundEnabled { get; set; } = true;

        /// <summary>Volume of the jump-prompt audio cue (0.0 to 1.0).</summary>
        public static float JumpPromptSoundVolume { get; set; } = 0.8f;

        /// <summary>
        /// Whether the game's interaction prompts — the button guide above the
        /// player at an NPC, chest, gathering point, ledge, save point, switch or
        /// world-map entrance — are spoken once when they appear. One switch for
        /// all of them (user decision 2026-09-23). Independent of the jump and
        /// fishing sounds.
        /// </summary>
        public static bool PromptSpeechEnabled { get; set; } = true;

        /// <summary>
        /// Seconds of silence after which spoken directions repeat the current
        /// leg (direction and remaining distance) while the player is walking.
        /// 0 = never repeat (default — the user's rule: directions only when the
        /// heading changes); a value turns on a periodic repeat of the leg.
        /// </summary>
        public static int GuideReminderSeconds { get; set; } = 0;

        /// <summary>The choices the mod menu cycles through for <see cref="GuideReminderSeconds"/>.</summary>
        public static readonly int[] GuideReminderChoices = { 0, 3, 5, 8, 12, 20 };

        /// <summary>
        /// Whether the fishing-prompt bubble sound plays when the "you can fish"
        /// bubble appears. The sound replaces the spoken "You can fish here.";
        /// speech is used only as a fallback when the sound file is missing.
        /// </summary>
        public static bool FishPromptSoundEnabled { get; set; } = true;

        /// <summary>Volume of the fishing-prompt bubble sound (0.0 to 1.0).</summary>
        public static float FishPromptSoundVolume { get; set; } = 0.8f;

        /// <summary>
        /// Whether on-screen captions and cutscene subtitles are read aloud.
        /// Covers the movie subtitle line and the caption balloons events place
        /// above characters — the text layer that is separate from the dialogue
        /// box. See <see cref="SubtitleHandler"/>.
        /// </summary>
        public static bool SubtitlesEnabled { get; set; } = true;

        /// <summary>
        /// Whether written descriptions of the picture are spoken during pre-rendered
        /// movies. See <see cref="MovieDescriptionHandler"/>.
        /// </summary>
        public static bool MovieDescriptionsEnabled { get; set; } = true;

        /// <summary>
        /// Whether the soft spatial-awareness walk assist is enabled. When on, the
        /// auto-walk heading is gently nudged around nearby NPCs/clutter so the
        /// player gets stuck less often. The nudge is hard-capped in angle and
        /// never changes the destination. See <see cref="SpatialSensor"/>.
        /// </summary>
        public static bool WalkAssistEnabled { get; set; } = true;

        /// <summary>
        /// Where event-carrying NPCs (the red "!") appear in the navigation list:
        /// the NPCs category, the Events category, or both. Default Both so they are
        /// easy to find in crowded maps without disappearing from the usual NPC list.
        /// </summary>
        public static EventNpcDisplayMode EventNpcDisplay { get; set; } = EventNpcDisplayMode.Both;

        /// <summary>
        /// Whether field auto-walk carves nearby standing NPCs into the NavMesh so the
        /// game's own pathfinder routes around crowds (castle/arena). When off, auto-walk
        /// behaves as before (NavMesh-only path + reactive walk-assist/detour). See
        /// <see cref="NavMeshCarverPool"/>.
        /// </summary>
        public static bool NpcAwarePathfindingEnabled { get; set; } = true;

        /// <summary>
        /// Speech language: "auto" follows the game's text language, "en" is
        /// the embedded English, any other code loads
        /// UserData\SO2RAccess\lang\[code].json. A string rather than an enum
        /// so community translations for languages the game does not have
        /// (e.g. "ru") work too; validated by file existence at load time.
        /// </summary>
        public static string Language { get; set; } = "auto";

        /// <summary>On/off and volume of each manual-navigation cue (walls and beacons).</summary>
        private static readonly System.Collections.Generic.Dictionary<NavCueKind, CueSetting> _navCues =
            NavCues.Defaults();

        /// <summary>Settings of one manual-navigation cue; mutate the returned object.</summary>
        public static CueSetting NavCue(NavCueKind kind) => _navCues[kind];

        /// <summary>How beacons behind the player are distinguished. Default muffled.</summary>
        public static BeaconRearMode BeaconRear { get; set; } = BeaconRearMode.Muffled;

        /// <summary>Beacons farther than this (m) are silent. Menu slider 5 to 20 m (user request 2026-09-06).</summary>
        public static int BeaconRangeMeters { get; set; } = 15;
        public const int BeaconRangeMin = 5, BeaconRangeMax = 20;

        /// <summary>
        /// Beacon range (m) for chests, landmarks and fishing spots on the world map.
        /// Its own slider (user decision 2026-09-06); the first test at 100 m was
        /// "worthless without wall sounds" — things sounded that could not be reached —
        /// so the default is short. (Renamed from WorldmapBeaconRangeMeters so a saved
        /// 100 does not survive.)
        /// </summary>
        public static int WorldmapObjectBeaconRangeMeters { get; set; } = 30;
        public const int WorldmapObjectBeaconRangeMin = 10, WorldmapObjectBeaconRangeMax = 100;

        /// <summary>Beacon range (m) for towns and dungeons on the world map, which are hundreds of metres apart.</summary>
        public static int WorldmapTownBeaconRangeMeters { get; set; } = 100;
        public const int WorldmapTownBeaconRangeMin = 20, WorldmapTownBeaconRangeMax = 300;

        /// <summary>
        /// Whether the wall tones also play on the world map. Off by default: the world map
        /// probe only reports real colliders and the ocean edge, but has its own audit
        /// (F11 with a recorded trail) that must pass before the default can flip.
        /// </summary>
        public static bool WorldmapWallTonesEnabled { get; set; } = false;

        /// <summary>
        /// A wall tone starts (silent) at this distance (m) and is at full volume when
        /// touching; also how far the wall probe looks. Menu slider 2 to 8 m (capped at 8 on
        /// the user's request 2026-09-06: a long probe over unaudited floor invites false tones).
        /// </summary>
        public static int WallRangeMeters { get; set; } = 6;
        public const int WallRangeMin = 2, WallRangeMax = 8;

        #endregion

        #region Persistence

        private static string _settingsPath;

        /// <summary>
        /// Loads settings from disk. Call once at mod startup.
        /// Creates the settings file with defaults if it doesn't exist.
        /// </summary>
        public static void Load()
        {
            string dir = Path.Combine(Directory.GetCurrentDirectory(),
                "UserData", "SO2RAccess");
            Directory.CreateDirectory(dir);
            _settingsPath = Path.Combine(dir, "settings.json");

            if (!File.Exists(_settingsPath))
            {
                Save();
                MelonLogger.Msg("ModSettings: created default settings file.");
                return;
            }

            try
            {
                string json = File.ReadAllText(_settingsPath);
                var data = JsonSerializer.Deserialize<SettingsData>(json);
                if (data != null)
                {
                    SaveSoundEnabled = data.SaveSoundEnabled;
                    SaveSoundVolume = Math.Clamp(data.SaveSoundVolume, 0f, 1f);
                    DodgeSoundEnabled = data.DodgeSoundEnabled;
                    DodgeSoundVolume = Math.Clamp(data.DodgeSoundVolume, 0f, 1f);
                    EnemyProximitySoundEnabled = data.EnemyProximitySoundEnabled;
                    EnemyProximitySoundVolume = Math.Clamp(data.EnemyProximitySoundVolume, 0f, 1f);
                    DialogueVoiceMode = Enum.IsDefined(typeof(DialogueVoiceMode), data.DialogueVoiceMode)
                        ? (DialogueVoiceMode)data.DialogueVoiceMode
                        : DialogueVoiceMode.Full;
                    AllyHealthWarningEnabled = data.AllyHealthWarningEnabled;
                    AllyStatusAilmentEnabled = data.AllyStatusAilmentEnabled;
                    PlayerDamageDealtEnabled = data.PlayerDamageDealtEnabled;
                    EmotionBubblesEnabled = data.EmotionBubblesEnabled;
                    DialogueSkipAheadEnabled = data.DialogueSkipAheadEnabled;
                    PrivateActionSoundVolume = Math.Clamp(data.PrivateActionSoundVolume, 0f, 1f);
                    BonusGaugeSoundVolume = Math.Clamp(data.BonusGaugeSoundVolume, 0f, 1f);
                    CookingCueVolume = Math.Clamp(data.CookingCueVolume, 0f, 1f);
                    BonusGaugeBreakAnnouncementEnabled = data.BonusGaugeBreakAnnouncementEnabled;
                    BonusGaugeBreakSoundEnabled = data.BonusGaugeBreakSoundEnabled;
                    BonusGaugeLevelAnnounceEnabled = data.BonusGaugeLevelAnnounceEnabled;
                    BonusGaugeLevelBeepEnabled = data.BonusGaugeLevelBeepEnabled;
                    BonusGaugePercentAnnounceEnabled = data.BonusGaugePercentAnnounceEnabled;
                    JumpPromptSoundEnabled = data.JumpPromptSoundEnabled;
                    JumpPromptSoundVolume = Math.Clamp(data.JumpPromptSoundVolume, 0f, 1f);
                    // One prompt-speech switch since 2026-09-23; a file from before
                    // carries the two old switches instead.
                    PromptSpeechEnabled = data.PromptSpeechEnabled
                        ?? (data.JumpPromptSpeechEnabled || data.EnterPromptSpeechEnabled);
                    GuideReminderSeconds = Math.Clamp(data.GuideReminderSeconds, 0, 60);
                    FishPromptSoundEnabled = data.FishPromptSoundEnabled;
                    FishPromptSoundVolume = Math.Clamp(data.FishPromptSoundVolume, 0f, 1f);
                    SubtitlesEnabled = data.SubtitlesEnabled;
                    MovieDescriptionsEnabled = data.MovieDescriptionsEnabled;
                    WalkAssistEnabled = data.WalkAssistEnabled;
                    EventNpcDisplay = Enum.IsDefined(typeof(EventNpcDisplayMode), data.EventNpcDisplay)
                        ? (EventNpcDisplayMode)data.EventNpcDisplay
                        : EventNpcDisplayMode.Both;
                    NpcAwarePathfindingEnabled = data.NpcAwarePathfindingEnabled;
                    Language = string.IsNullOrWhiteSpace(data.Language) ? "auto" : data.Language.Trim();
                    if (data.NavCues != null)
                    {
                        foreach (var pair in data.NavCues)
                        {
                            if (!Enum.TryParse(pair.Key, out NavCueKind kind) || pair.Value == null) continue;
                            _navCues[kind].Enabled = pair.Value.Enabled;
                            _navCues[kind].Volume = Math.Clamp(pair.Value.Volume, 0f, 1f);
                        }
                    }
                    BeaconRear = Enum.IsDefined(typeof(BeaconRearMode), data.BeaconRear)
                        ? (BeaconRearMode)data.BeaconRear
                        : BeaconRearMode.Muffled;
                    BeaconRangeMeters = Math.Clamp(data.BeaconRangeMeters, BeaconRangeMin, BeaconRangeMax);
                    WorldmapObjectBeaconRangeMeters = Math.Clamp(data.WorldmapObjectBeaconRangeMeters,
                        WorldmapObjectBeaconRangeMin, WorldmapObjectBeaconRangeMax);
                    WorldmapTownBeaconRangeMeters = Math.Clamp(data.WorldmapTownBeaconRangeMeters,
                        WorldmapTownBeaconRangeMin, WorldmapTownBeaconRangeMax);
                    WorldmapWallTonesEnabled = data.WorldmapWallTonesEnabled;
                    WallRangeMeters = Math.Clamp(data.WallRangeMeters, WallRangeMin, WallRangeMax);
                    ApplyKeyBindings(data.KeyBindings);
                }
                MelonLogger.Msg("ModSettings: loaded.");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"ModSettings.Load failed, using defaults: {ex.Message}");
            }
        }

        /// <summary>
        /// Saves current settings to disk.
        /// </summary>
        public static void Save()
        {
#if DEBUG
            if (UnattendedMode.IsActive) return; // a test run never changes player data
#endif
            if (string.IsNullOrEmpty(_settingsPath)) return;

            try
            {
                var data = new SettingsData
                {
                    SaveSoundEnabled = SaveSoundEnabled,
                    SaveSoundVolume = SaveSoundVolume,
                    DodgeSoundEnabled = DodgeSoundEnabled,
                    DodgeSoundVolume = DodgeSoundVolume,
                    EnemyProximitySoundEnabled = EnemyProximitySoundEnabled,
                    EnemyProximitySoundVolume = EnemyProximitySoundVolume,
                    DialogueVoiceMode = (int)DialogueVoiceMode,
                    AllyHealthWarningEnabled = AllyHealthWarningEnabled,
                    AllyStatusAilmentEnabled = AllyStatusAilmentEnabled,
                    PlayerDamageDealtEnabled = PlayerDamageDealtEnabled,
                    EmotionBubblesEnabled = EmotionBubblesEnabled,
                    DialogueSkipAheadEnabled = DialogueSkipAheadEnabled,
                    PrivateActionSoundVolume = PrivateActionSoundVolume,
                    BonusGaugeSoundVolume = BonusGaugeSoundVolume,
                    CookingCueVolume = CookingCueVolume,
                    BonusGaugeBreakAnnouncementEnabled = BonusGaugeBreakAnnouncementEnabled,
                    BonusGaugeBreakSoundEnabled = BonusGaugeBreakSoundEnabled,
                    BonusGaugeLevelAnnounceEnabled = BonusGaugeLevelAnnounceEnabled,
                    BonusGaugeLevelBeepEnabled = BonusGaugeLevelBeepEnabled,
                    BonusGaugePercentAnnounceEnabled = BonusGaugePercentAnnounceEnabled,
                    JumpPromptSoundEnabled = JumpPromptSoundEnabled,
                    JumpPromptSoundVolume = JumpPromptSoundVolume,
                    PromptSpeechEnabled = PromptSpeechEnabled,
                    GuideReminderSeconds = GuideReminderSeconds,
                    FishPromptSoundEnabled = FishPromptSoundEnabled,
                    FishPromptSoundVolume = FishPromptSoundVolume,
                    SubtitlesEnabled = SubtitlesEnabled,
                    MovieDescriptionsEnabled = MovieDescriptionsEnabled,
                    WalkAssistEnabled = WalkAssistEnabled,
                    EventNpcDisplay = (int)EventNpcDisplay,
                    NpcAwarePathfindingEnabled = NpcAwarePathfindingEnabled,
                    Language = Language,
                    NavCues = CollectNavCues(),
                    BeaconRear = (int)BeaconRear,
                    BeaconRangeMeters = BeaconRangeMeters,
                    WorldmapObjectBeaconRangeMeters = WorldmapObjectBeaconRangeMeters,
                    WorldmapTownBeaconRangeMeters = WorldmapTownBeaconRangeMeters,
                    WorldmapWallTonesEnabled = WorldmapWallTonesEnabled,
                    WallRangeMeters = WallRangeMeters,
                    KeyBindings = CollectKeyBindingOverrides()
                };

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(data, options);
                File.WriteAllText(_settingsPath, json);
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"ModSettings.Save failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Applies user key-binding overrides from the settings file to
        /// <see cref="ModKeys"/>. Unknown action or key names (e.g. from an
        /// older mod version) are logged and skipped, never fatal.
        /// </summary>
        private static void ApplyKeyBindings(System.Collections.Generic.Dictionary<string, string> saved)
        {
            if (saved == null || saved.Count == 0) return;

            var overrides = new System.Collections.Generic.Dictionary<ModAction, UnityEngine.InputSystem.Key>();
            foreach (var pair in saved)
            {
                if (!Enum.TryParse(pair.Key, out ModAction action))
                {
                    MelonLogger.Warning($"ModSettings: unknown key-binding action '{pair.Key}' skipped.");
                    continue;
                }
                if (!Enum.TryParse(pair.Value, out UnityEngine.InputSystem.Key key) ||
                    key == UnityEngine.InputSystem.Key.None)
                {
                    MelonLogger.Warning($"ModSettings: unknown key '{pair.Value}' for action '{pair.Key}' skipped.");
                    continue;
                }
                overrides[action] = key;
            }

            if (overrides.Count > 0)
            {
                ModKeys.Apply(overrides);
                MelonLogger.Msg($"ModSettings: applied {overrides.Count} key-binding override(s).");
            }
        }

        /// <summary>Manual-navigation cue settings as kind-name → setting, for the settings file.</summary>
        private static System.Collections.Generic.Dictionary<string, CueSetting> CollectNavCues()
        {
            var result = new System.Collections.Generic.Dictionary<string, CueSetting>();
            foreach (var pair in _navCues)
                result[pair.Key.ToString()] = new CueSetting { Enabled = pair.Value.Enabled, Volume = pair.Value.Volume };
            return result;
        }

        /// <summary>
        /// Collects current key bindings that differ from the shipped defaults,
        /// as action-name → key-name strings for the settings file. Bindings
        /// still at their default are not saved, so a future default change
        /// reaches users who never rebound that action.
        /// </summary>
        private static System.Collections.Generic.Dictionary<string, string> CollectKeyBindingOverrides()
        {
            var overrides = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var pair in ModKeys.AllKeyboard)
            {
                if (pair.Value != ModKeys.GetDefault(pair.Key))
                    overrides[pair.Key.ToString()] = pair.Value.ToString();
            }
            return overrides;
        }

        #endregion

        #region Data Class

        private class SettingsData
        {
            public bool SaveSoundEnabled { get; set; } = true;
            public float SaveSoundVolume { get; set; } = 0.5f;
            public bool DodgeSoundEnabled { get; set; } = true;
            public float DodgeSoundVolume { get; set; } = 0.8f;
            public bool EnemyProximitySoundEnabled { get; set; } = true;
            public float EnemyProximitySoundVolume { get; set; } = 1.0f;
            public int DialogueVoiceMode { get; set; } = 0;
            public bool AllyHealthWarningEnabled { get; set; } = true;
            public bool AllyStatusAilmentEnabled { get; set; } = true;
            public bool PlayerDamageDealtEnabled { get; set; } = true;
            public bool EmotionBubblesEnabled { get; set; } = true;
            public bool DialogueSkipAheadEnabled { get; set; } = true;
            public float PrivateActionSoundVolume { get; set; } = 0.7f;
            public float BonusGaugeSoundVolume { get; set; } = 0.7f;
            public float CookingCueVolume { get; set; } = 0.8f;
            public bool BonusGaugeBreakAnnouncementEnabled { get; set; } = true;
            public bool BonusGaugeBreakSoundEnabled { get; set; } = true;
            public bool BonusGaugeLevelAnnounceEnabled { get; set; } = true;
            public bool BonusGaugeLevelBeepEnabled { get; set; } = true;
            public bool BonusGaugePercentAnnounceEnabled { get; set; } = false;
            public bool JumpPromptSoundEnabled { get; set; } = true;
            public float JumpPromptSoundVolume { get; set; } = 0.8f;
            /// <summary>Null in a settings file written before 2026-09-23; then the two legacy switches below decide.</summary>
            public bool? PromptSpeechEnabled { get; set; }
            /// <summary>Legacy (read only, never written): replaced by <see cref="PromptSpeechEnabled"/>.</summary>
            public bool JumpPromptSpeechEnabled { get; set; } = true;
            /// <summary>Legacy (read only, never written): replaced by <see cref="PromptSpeechEnabled"/>.</summary>
            public bool EnterPromptSpeechEnabled { get; set; } = true;
            public int GuideReminderSeconds { get; set; } = 0;
            public bool FishPromptSoundEnabled { get; set; } = true;
            public float FishPromptSoundVolume { get; set; } = 0.8f;
            public bool SubtitlesEnabled { get; set; } = true;
            public bool MovieDescriptionsEnabled { get; set; } = true;
            public bool WalkAssistEnabled { get; set; } = true;
            public int EventNpcDisplay { get; set; } = (int)EventNpcDisplayMode.Both;
            public bool NpcAwarePathfindingEnabled { get; set; } = true;
            public string Language { get; set; } = "auto";

            /// <summary>Manual-navigation cues: kind name → on/off and volume. Missing kinds keep their defaults.</summary>
            public System.Collections.Generic.Dictionary<string, CueSetting> NavCues { get; set; }
            public int BeaconRear { get; set; } = (int)BeaconRearMode.Muffled;
            public int BeaconRangeMeters { get; set; } = 15;
            public int WorldmapObjectBeaconRangeMeters { get; set; } = 30;
            public int WorldmapTownBeaconRangeMeters { get; set; } = 100;
            public bool WorldmapWallTonesEnabled { get; set; } = false;
            public int WallRangeMeters { get; set; } = 6;

            /// <summary>
            /// User key-binding overrides: mod action name → keyboard key name.
            /// Only bindings that differ from the defaults appear here.
            /// </summary>
            public System.Collections.Generic.Dictionary<string, string> KeyBindings { get; set; }
        }

        #endregion
    }
}
