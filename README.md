# SO2RAccess — Accessibility Mod for Star Ocean: The Second Story R

SO2RAccess makes Star Ocean: The Second Story R (Steam, Windows) playable for blind and visually impaired players. It reads menus, dialogue, and game state aloud through your screen reader, plays audio cues for events you would otherwise only see, and provides guided navigation so you can walk to NPCs, shops, dungeons, and towns without sighted assistance.

The mod is built on [MelonLoader](https://melonwiki.xyz/) and uses the [Tolk](https://github.com/dkager/tolk) library to talk to screen readers (NVDA, JAWS, and others, with SAPI as a fallback).

## Features

- Full menu narration — the camp menu and all of its sub-screens (items, equipment, battle skills, status, formation, tactics, item creation, specialties, operations, missions), shops, guilds, save screens, the game-over menu, and the "storage full, choose items to dump" screen that appears when an item does not fit. Where a screen has tabs along the top, cycling them with L1/R1 announces the party member or item category you land on, together with the row under the cursor.
- Dialogue readout — conversation text is read aloud, including unvoiced lines the game only shows on screen. A long message is read in full at once, and the mod scrolls the text box to its last page for you, so one press of Cross closes it as with a short message (voice lines are never cut, and a choice after the message still waits for you). This can be turned off in the mod settings menu (F4).
- Cutscene subtitles — the subtitle line under movie cutscenes and the caption text events show above characters are read as they appear. Can be turned off in the mod settings menu (F4).
- Field navigation — a navigation menu lists nearby NPCs, exits, treasure chests, save points, stairs, climb points (ladders, ivy walls) and ledges, warp panels and magic circles, puzzle doors and boulders, the rooms of the "every room once" puzzle in the Maze of Tribulations (named by where they lie from you, with the colour of their panel; every colour change is spoken), the floor map on its floor B10 (each panel with its place and whether it is lit, its colour once it has been lit, and how many of the five are used; walks keep off the other panels), and interactable objects (fishing spots, gathering points, switches, statues, floor panels and any other mechanism that takes a button press); pick one and the mod walks you there automatically. When a target sits on a level the mod cannot walk to yet, it tells you how far away it is, and where the shape of the floor suggests the climb or descent begins.
- Spoken directions — instead of being walked, be guided: pick an item and the mod calls out which way to push the stick and how far, leg by leg, as you walk it yourself. Where no walked route exists yet, it follows the shape of the floor and says so ("unverified route"); the route you then walk is remembered for next time. On the world map the directions follow the same route auto-walk would take and re-plan only when you get stuck or stray far off it.
- Warp mazes — in the Field of Wisdom labyrinth every stretch of floor has a letter. Switches, chests and exits say which island they are on and in which direction ("Switch 3, island C, 61 meters North East"), and each warp panel says its colour, whether it is active and which island it leads to. Auto-walk and spoken directions keep off active panels unless you pick one. The mod never tells you which panels to take: solving the maze is still up to you.
- Flower bridges — in the Field of Love every bridge and barrier is listed with its state ("in flower" or "bare", "open" or "closed"), you hear when flowers bloom or wither and when a barrier opens, and auto-walk goes around closed barriers and says which bridges its route crosses.
- Movie descriptions — written descriptions of the picture are spoken while a pre-rendered movie plays, in step with the movie's own clock. All twelve movies are covered, including the pictures beside the end credits. Can be turned off in the mod settings menu (F4) under Language and speech.
- Character appearance — the status screen describes what each party member looks like, at the end of the full readout and as the second line when you go through it with Up and Down.
- Manual navigation sounds — walk by ear: four looping tones grow louder as a wall gets closer ahead, to the right, behind or to the left of the camera, and nearby NPCs, unopened chests, doors and exits, locations, save points, fishing spots, gathering points and known jump ledges each have a repeating beacon that pans toward the object and grows louder as you approach. On the world map, towns and dungeons have beacons of their own, with a longer range. Every tone and beacon has its own on/off switch and volume in the mod settings menu (F4), under Wall sounds and Object beacons. Slopes and ramps are told apart from walls by the shape of the floor, so a climbable path never plays a wall tone.
- World map navigation — pathfinding auto-walk or spoken directions to towns, dungeons, undiscovered landmarks and fishing spots across the world map, on both planets (Expel and Nede), with honest feedback when a destination cannot be reached on foot or by bunny. On Nede only the Centropolis and North City connect by land; the rest of the planet is meant to be flown to. Once you own the psynard the same list works in the air: pick a destination and the mod flies you there (it steers and holds the boost; height and landing stay yours, and it tells you when you are above the spot). While you fly, the list also holds all undefeated raid enemies and unopened chests of that world, each with the place it is near. On foot, the parked psynard is listed under Interactables so you can always walk back to it; the walk ends where the game offers to get on. Hidden places the game reveals when you fly over them (such as the shady shop on Nede) join the list the moment the game shows their icon.
- Fast travel menu — every destination is read, and the icons the game draws beside a town are spoken with it: "private action available", "limited-time private action available", "story event", or "limited-time side event".
- Battle accessibility — target announcements, enemy proximity cues, dodge notifications, and status readouts during real-time battles.
- Fishing support — navigate to fishing spots and get an audio cue the moment you can cast. When no fishing prompt can appear, the mod says why: the party leader lacks the Fishing skill, or the last step onto the shore is blocked ("Stopped N meters short").
- Interaction prompts — whenever the game shows its button guide above the player (talk, open, examine, jump, save, use), the mod speaks it with the game's own words, for example "Press Cross to Examine.", once per approach. One switch in the mod settings menu turns all prompt speech off.
- Emotion bubbles and affection — the little icons the game draws over party members (a heart, a question mark, cold sweat …) are spoken as "Celine: heart.", and the bottom-right relationship toast after a private action is read as "Affection changed: Claude, Celine." A switch in the mod settings menu turns bubble speech off.
- Audio cues — distinct sounds for events like a nearby enemy, a dodge window, save points, private actions, and the bonus gauge (one beep per level when the level changes, a separate sound when the gauge breaks). Sound and speech output can be toggled independently.
- Fun City minigames — the bunny race (medal shop, the paddock bunny with speed, stamina and trait, bet rows as "Bunnies 1 and 2: prize", and the running order called during the race), the arena reception (character picker, survival rewards, duel rank info, challenge info and party), and the cooking contest (cook picker, ingredient rows with the dishes they make, the clock, both scores and pressures, and a rhythm cue: a falling chirp starts the preview, where a tone plays on each note over a soft tick; the mod says "Your turn" just before your turn, which sounds the same, and you press together with the tones). P or L3 reads the match status during the contest.
- Community translations — all spoken text lives in a plain JSON file; anyone can translate the mod without code changes, and the mod can follow the game's own language setting automatically. See [TRANSLATING.md](TRANSLATING.md).

## Requirements

- Star Ocean: The Second Story R (Steam version, Windows, 64-bit) — the free demo works too; install into the demo's folder the same way
- A screen reader (NVDA, JAWS, or another Tolk-supported reader; Windows SAPI works as a fallback)
- [MelonLoader](https://melonwiki.xyz/) (see installation below)

## Installation

1. Install MelonLoader.
   Download the MelonLoader installer from the official site or GitHub releases:
   - Website: <https://melonwiki.xyz/>
   - Installer download: <https://github.com/LavaGang/MelonLoader/releases/latest>

   Run the installer, choose Star Ocean The Second Story R (point it at the game's `.exe` in your Steam folder, typically `...\Steam\steamapps\common\STAR OCEAN THE SECOND STORY R`), and install the latest MelonLoader version for 64-bit games.

2. Run the game once.
   Start the game after installing MelonLoader and quit again. This lets MelonLoader finish its setup and create the `Mods` and `UserData` folders inside the game directory.

3. Install the mod.
   From the mod release download:
   - Copy `SO2RAccess.dll` into the game's `Mods` folder.
   - Copy `Tolk.dll` and `nvdaControllerClient64.dll` into the main game folder (the one containing the game's `.exe`).
   - Optional: copy the `lang` folder to `UserData\SO2RAccess\lang` if you want the bundled starter translations (French, German, Swedish, Portuguese, Simplified Chinese). Skip it to play in English.

   There is no `Sounds` folder to copy — every audio cue is built into `SO2RAccess.dll`.

4. Play.
   Start your screen reader, then start the game. The mod announces itself once it has loaded. If you hear nothing, check the MelonLoader console/log for errors — the most common cause is `Tolk.dll` not being in the game folder.

All navigation data and every audio cue are built into `SO2RAccess.dll` — there is nothing extra to install. The mod creates a few files of its own in `UserData` as you play (settings, learned NPC names, and navigation data).

If you would rather hear your own sound for a cue, put a WAV of the same name in `UserData\SO2RAccess\Sounds` and the mod uses that instead of the built-in one. `SOUND_CREDITS.txt` lists the file names. The folder is entirely optional — leave it out and the built-in cues play.

## Updating to a new release

You do not need to reinstall MelonLoader or repeat the full installation — updating only replaces the files that came from the mod download:

1. Quit the game.
2. Download the new release and unpack it.
3. Copy `SO2RAccess.dll` into the game's `Mods` folder, replacing the old file. This is the only step that is always required.
4. Copy the `lang` folder to `UserData\SO2RAccess\lang` again, replacing the old files. New versions usually add new spoken text, and a translation from an older release would read those new lines in English until it is updated. Skip this step only if you have edited a translation file yourself and want to keep your changes. The English template (`en.json`) never needs copying — the mod regenerates it automatically every time the game starts.
5. Nothing else is normally needed. Sounds now travel inside `SO2RAccess.dll`, so replacing the DLL updates them too. `Tolk.dll` and `nvdaControllerClient64.dll` almost never change between releases — copying them again is harmless but normally unnecessary.

If you installed version 0.3.1 or earlier, you will have a `UserData\SO2RAccess\Sounds` folder left over. The mod still reads it, and files there take priority over the built-in cues — which means an old folder would keep playing old sounds if a release ever changes one. Unless you have deliberately put your own sounds in there, you can delete that folder.

Your personal data is safe during an update. Settings, key bindings, learned NPC names, and navigation data live in their own files under `UserData\SO2RAccess` and are not part of the release download, so replacing the files above never touches them.

After updating, start the game: the mod announces itself as usual, and the MelonLoader console/log lists the SO2RAccess version that loaded, so you can confirm the new version is active.

## Controls

The mod does not take keys away from the game; its defaults were chosen to
avoid every key the game uses. Press F1 in game at any time to hear this list
read aloud.

### Keyboard

- F1 — help (reads the full control list)
- F2 — toggle dialogue voice mode (full text, or name only when a line is voiced)
- F3 — read your current Fol (money)
- F4 — open or close the mod settings menu
- Minus and Equals — previous / next navigation category
- Left bracket and Right bracket — previous / next item in the category
- Backslash — walk to the selected item; press again while walking to stop
- Apostrophe — spoken directions to the selected item (the keyboard twin of L2 + left stick down); press again on the same item to stop, or on another item to switch
- Apostrophe (while the camp menu is open) — read the current story hint
- P (while the Quick Recovery prompt is open) — read party status
- P (during the cooking contest) — read time, both scores, both pressures and the ingredient count

Navigation needs no opening or closing: press any navigation key on a field or
the world map and the mod scans your surroundings automatically. Moving on your
own (W A S D or the arrow keys) quietly stops an auto-walk.

In the battle pause menu the same four navigation keys change what you hear:
Minus and Equals switch the amount of detail (info tier), and the
brackets switch between characters.

The mod settings menu opens on a short list of five submenus — Sound and
announcements, Wall sounds, Object beacons, Language and speech, and Key
bindings. Up and Down arrows move
between rows, Enter opens the highlighted submenu, and inside a submenu the
Left and Right arrows change a setting's value. Escape goes back one level and
saves; F4 closes the whole menu from anywhere.

Language and speech also holds the Directions reminder row: Off by default, so
spoken directions only speak when the heading changes; set it to a number of
seconds to have the current leg repeated while you walk.

In Sound and announcements, Space plays the sound the highlighted row controls,
at its current volume, so you can set a level by ear without leaving the menu.
It plays even when that sound is switched off. Rows that carry no sound of
their own (the spoken announcements) say so instead.

Wall sounds holds the four wall tones (ahead, right, behind, left), each with
an on/off row and a volume row, plus Wall sound start distance (2 to 8 metres, the
distance at which a tone begins; it is loudest when touching) and Wall tones on the
world map (off by default; on the world map the tones react only to real
obstacles and the water's edge, never to slopes). Object beacons holds one on/off and volume pair
per kind of object (NPCs, chests, doors and exits, locations, towns, dungeons, save points,
jump points, stairs and ladders, fishing spots, gathering points), the Beacon range (5 to 20 metres, how far away a beacon starts),
the World map beacon range (10 to 100 metres, default 30, for chests, landmarks and fishing spots on the world map),
the World map town and dungeon range (20 to 300 metres, default 100), and Beacons behind you:
Muffled (the default) makes a beacon behind the camera sound as if through a
wall; Quieter only just lowers it. Space on that row plays the NPC beacon as it
would sound from behind, so the two can be compared. Wall tones start switched
off; turn on the ones you want.

Key bindings opens a submenu where every mod key can be
changed: arrows move through the actions, Enter on an action asks for the
new key — the next key you press becomes the binding. If the new key is already
used by the game or by another mod action, you hear the dodge warning sound (unless you
turned that sound off) and a spoken warning, but the key is still accepted. The last row is the Debug mode toggle. While debug mode is on,
it is followed by the keys debug mode uses (by default F5, F6, F7, F9, F10, F11,
semicolon and Insert), so those can be moved too; with debug mode off they are
hidden. While debug mode is on, a debug key takes priority over any other mod
action bound to the same key; the warning names the debug action that wins.
Changes only take effect when you activate Save and go back
at the bottom of the list. Escape leaves the submenu; if you have unsaved changes it
asks first — Enter discards them, Escape takes you back to the list with your
changes kept.
There is also a Reset all keys to defaults item. The menu's own keys
(arrows, Enter, Space, Escape) always stay the same and cannot be rebound.

### Gamepad

The mod lives on L2 — hold it like a shift key.

- Hold L2 — open the navigation overlay (on a field or the world map)
- L2 held, D-pad Up / Down — previous / next category
- L2 held, D-pad Left / Right — previous / next item
- L2 held, push the left stick up — walk to the selected item
- L2 held, push the left stick down — spoken directions to the selected item: you walk, the mod tells you which way to push the stick and how far, and speaks again whenever the direction changes. Push down again on the same item to stop, or on another item to switch. Directions carry on after a battle.
- Release L2 — close the overlay
- L2 + L3 (click the left stick) — open or close the mod settings menu
- L2 + R3 (click the right stick) — read your current Fol
- L3 alone — story hint in the camp menu; party status in Quick Recovery; match status in the cooking contest
- Battle pause menu: L1 / R1 — more / less detail about the selected character

Moving the left stick (without L2) quietly stops an auto-walk. In the mod
settings menu the D-pad navigates and changes values, Cross/A opens a
submenu or activates an item, Square/X plays the highlighted row's sound,
and Circle/B goes back one level or closes. Key
rebinding itself is keyboard-only — the gamepad layout is fixed.

## Translations

The mod speaks English out of the box, and community translations are plain JSON files — no code changes needed. To use one, drop the translation file (for example `de.json`) into `UserData\SO2RAccess\lang` inside the game directory, then pick the language in the mod settings menu (F4) under Language and speech, Speech language, or leave it on Automatic to follow the game's own text language. Any text a translation does not cover falls back to English automatically.

Starter translations for French (`fr.json`), German (`de.json`), Swedish (`sv.json`), Portuguese (`pt.json`), and Simplified Chinese (`zh-Hans.json`) ship with the mod. They are machine-assisted first drafts — corrections and improvements from native speakers are very welcome; open an issue or pull request on GitHub.

To create a translation yourself, see [TRANSLATING.md](TRANSLATING.md) — it walks through copying the always-current English template the mod places in that same lang folder.

## Known issues

See [KNOWN_ISSUES.md](KNOWN_ISSUES.md) for current limitations and quirks.

## Credits

- Yakku — project direction, design, and testing.
- [MelonLoader](https://github.com/LavaGang/MelonLoader) — the mod loader this project runs on.
- [Tolk](https://github.com/dkager/tolk) by Davy Kager — screen reader abstraction library.
- Gemioli / Square Enix — Star Ocean: The Second Story R. This is an unofficial fan-made accessibility mod and is not affiliated with or endorsed by Square Enix.

### Sound credits

The notification sounds are sourced from [Freesound](https://freesound.org/) under Creative Commons licenses. The full listing ships with the mod in `SOUND_CREDITS.txt`, which also explains how to substitute your own sounds.

- Dodge notification and jump prompt sounds by Yakku — made for this mod
- Menu Beep (save sound) by CogFireStudios — <https://freesound.org/s/531511/> — License: Creative Commons 0
- Dangerous City (enemy approach) by pholosho_seloane — <https://freesound.org/s/548162/> — License: Creative Commons 0
- Mobile Phone Notification Sound (private action notification) by TheArbuzikYT — <https://freesound.org/s/840284/> — License: Creative Commons 0
- Bonus gauge break sound: synthesized placeholder made for this mod (no third-party material).
- Menu Beep (bonus gauge level beeps) by DrMrSir — <https://freesound.org/s/529560/> — License: Attribution 4.0
- bubble_big (fishing spot arrival) by cdonahueucsd — <https://freesound.org/s/337133/> — License: Attribution 4.0
- correct (NPC beacon) by ertfelda — <https://freesound.org/s/243701/> — License: Creative Commons 0
- Bolt Lock 5 (chest beacon) by LordForklift — <https://freesound.org/s/448416/> — License: Creative Commons 0
- Gate Latch (door and exit beacon) by mhtaylor67 — <https://freesound.org/s/126041/> — License: Creative Commons 0
- GLEAM-GLOW-SFX-CHIME (location beacon) by newagesoup — <https://freesound.org/s/351408/> — License: Creative Commons 0
- Jump_C_04 (jump point beacon) by cabled_mess — <https://freesound.org/s/350906/> — License: Creative Commons 0
- Marimba note struck (save point beacon) by LloydEvans09 — <https://freesound.org/s/185833/> — License: Creative Commons 0
- Busy Room Ambience, Small crowd (town beacon) by Breviceps — <https://freesound.org/s/457043/> — License: Creative Commons 0
- Twin Bells (dungeon beacon) by Streetpoptunez — <https://freesound.org/s/653752/> — License: Creative Commons 0
- waves-lapping (fishing spot beacon) by cyoung510 — <https://freesound.org/s/523399/> — License: Creative Commons 0
- Gathering point beacon: synthesized placeholder made for this mod (no third-party material).
- Cooking contest rhythm tick, note tone and listen chirp — generated for this mod
- Wall proximity tones — generated for this mod

## License

This mod is released under the [MIT License](LICENSE). You are free to use, modify, and redistribute it — including in your own projects — as long as you keep the copyright notice, which credits the original author. See the `LICENSE` file for the full text.

The bundled sounds keep their own licenses as listed under [Sound credits](#sound-credits).
