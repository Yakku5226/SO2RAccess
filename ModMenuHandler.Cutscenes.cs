#if DEBUG
using System.Collections.Generic;
using UnityEngine.InputSystem;

namespace SO2RAccess
{
    /// <summary>
    /// TEMPORARY "Cutscene player" submenu of the mod settings menu: Debug builds only,
    /// and only listed while debug mode (F12) is on. See <see cref="CutscenePlayer"/>.
    /// </summary>
    public partial class ModMenuHandler
    {
        private void OpenCutsceneScreen()
        {
            OpenSettingsSubmenu("mod_menu_cutscenes_open", BuildCutsceneItems());
        }

        private List<ModMenuItem> BuildCutsceneItems()
        {
            var items = new List<ModMenuItem>();
            foreach (var cutscene in CutscenePlayer.All)
            {
                items.Add(new ModMenuItem
                {
                    GetLabel = () => Loc.Get("mod_menu_cutscene_row", cutscene.Number),
                    GetValue = () => Loc.Get(
                        cutscene.HasDialogue ? "mod_menu_cutscene_dialogue" : "mod_menu_cutscene_silent",
                        cutscene.Seconds / 60, cutscene.Seconds % 60),
                    Activate = () => PlayCutscene(cutscene)
                });
            }
            return items;
        }

        private void PlayCutscene(CutscenePlayer.Cutscene cutscene)
        {
            if (CutscenePlayer.CurrentTitleScene == null)
            {
                ScreenReader.Say(Loc.Get("mod_menu_cutscene_title_only"));
                return;
            }
            if (!CutscenePlayer.Start(cutscene))
            {
                ScreenReader.Say(Loc.Get("mod_menu_cutscene_failed"));
                return;
            }
            ScreenReader.Say(Loc.Get("mod_menu_cutscene_playing"));
            _screen = MenuScreen.Cutscene;
        }

        /// <summary>Returns to the list once the movie is over. Called every frame.</summary>
        private void TickCutscene()
        {
            if (_screen != MenuScreen.Cutscene) return;
            CutscenePlayer.Tick();
            if (CutscenePlayer.IsBusy) return;

            _screen = MenuScreen.SubSettings;
            _dpadRepeater.Reset();
            string ended = Loc.Get(CutscenePlayer.FailedToStart ? "mod_menu_cutscene_failed" : "mod_menu_cutscene_ended");
            ScreenReader.Say($"{ended} {FormatItem(_currentIndex)}");
        }

        /// <summary>
        /// While a movie runs only "stop" is handled. Returns whether a key was used; when
        /// not, Main goes on to the normal handlers, which speak the movie as in real play.
        /// </summary>
        private static bool ProcessCutsceneKeyboard(Keyboard kb)
        {
            if (!kb[Key.Escape].wasPressedThisFrame && !kb[ModKeys.ModMenu].wasPressedThisFrame) return false;
            CutscenePlayer.Stop();
            return true;
        }

        private static void ProcessCutsceneGamepad(Gamepad gp)
        {
            if (gp.buttonEast.wasPressedThisFrame) CutscenePlayer.Stop();
        }
    }
}
#endif
