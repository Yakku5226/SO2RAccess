namespace SO2RAccess
{
    /// <summary>Bonus gauge break cue.</summary>
    public static partial class AudioCuePlayer
    {
        private static readonly MemoryCue _gaugeBreakCue = new MemoryCue("gauge break");

        /// <summary>
        /// Loads the bonus gauge break cue (played when the gauge is lost). The bundled
        /// GaugeBreak.wav is a synthesized PLACEHOLDER until a real sound is chosen.
        /// </summary>
        public static void LoadGaugeBreakSound(string fileName) => _gaugeBreakCue.Load(fileName);

        /// <summary>Returns true if the gauge break sound was loaded successfully.</summary>
        public static bool IsGaugeBreakSoundLoaded => _gaugeBreakCue.IsLoaded;

        /// <summary>Plays the gauge break cue at the bonus gauge sound volume.</summary>
        public static void PlayGaugeBreakCue() => _gaugeBreakCue.Play(ModSettings.BonusGaugeSoundVolume);
    }
}
