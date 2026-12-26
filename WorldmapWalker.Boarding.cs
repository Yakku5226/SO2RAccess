using Il2CppGame;
using System;
using UnityEngine;
using static SO2RAccess.FlatGeometry;

namespace SO2RAccess
{
    // The last metres to the parked psynard. The game offers "Get on" only while
    // the player touches the mount, and a walk that ends beside it leaves a gap of
    // about a metre: seven "Arrived at Psynard" in a row without the prompt (log
    // 2026-12-25 12:24-12:26). So the walk ends the way a sighted player does it:
    // push against the mount, and where that gives no prompt, go a bit around it
    // and push again. Only the game's own prompt counts as arrival.
    internal sealed partial class WorldmapWalker
    {
        /// <summary>True from standing beside the mount until its prompt shows or the attempt is given up.</summary>
        internal bool WmBoardingActive;

        /// <summary>The boarding step starts this close to the middle of the mount (its body is 5 m wide).</summary>
        private const float BoardingStartMeters = 5f;

        /// <summary>The whole attempt ends after this long (s): enough to go around the mount once.</summary>
        private const float BoardingMaxSeconds = 25f;

        /// <summary>The prompt must stay this long with the player standing still; at the edge it vanishes again.</summary>
        private const float BoardingHoldSeconds = 0.4f;

        /// <summary>Pushing without moving <see cref="BoardingStallMeters"/> for this long means the mount is touched.</summary>
        private const float BoardingStallSeconds = 0.6f;
        private const float BoardingStallMeters = 0.15f;

        /// <summary>One push toward the mount lasts at most this long (s).</summary>
        private const float BoardingPushSeconds = 2.5f;

        /// <summary>One step around the mount (s).</summary>
        private const float BoardingRoundSeconds = 1.1f;

        /// <summary>How far ahead (m) both ways around are compared for a map entrance.</summary>
        private const float BoardingLookMeters = 4f;

        private float _boardingStarted;
        private float _boardingPhaseEnds;
        private bool _boardingRound;
        private int _boardingTurn;
        private int _boardingPushes;
        private float _boardingPromptSince;
        private Vector3 _boardingCheckPos;
        private float _boardingCheckAt;

        /// <summary>
        /// Takes over a walk to the psynard near the mount. Returns true while it owns the frame.
        /// </summary>
        private bool UpdateBoarding(Vector3 playerPos, float targetDist)
        {
            if (!_ctx.AutoWalkIsPsynard || !_ctx.AutoWalkFacePosition.HasValue) return false;
            Vector3 mount = _ctx.AutoWalkFacePosition.Value;
            float toMount = HorizontalDistance(playerPos, mount);
            if (!WmBoardingActive)
            {
                if (toMount > BoardingStartMeters && targetDist > NavigationHandler.InteractableArrivalRadius)
                    return false;
                WmBoardingActive = true;
                _boardingStarted = Time.time;
                _boardingTurn = 0;
                _boardingPushes = 0;
                _boardingPromptSince = 0f;
                BeginPush(playerPos);
                DebugLogger.LogState($"NAV BOARD: {toMount:F1} m from the middle of the mount, pushing toward it.");
            }

            // With a map entrance's prompt up as well, the button could mean either.
            bool prompt = FieldPromptHandler.TryGetPsynardPrompt(out string speech, out float spokenAt)
                          && !FieldPromptHandler.EnterPromptShowing;
            if (prompt)
            {
                ReleaseStick();
                if (_boardingPromptSince <= 0f) _boardingPromptSince = Time.time;
                if (Time.time - _boardingPromptSince < BoardingHoldSeconds) return true;
                EndBoarding(playerPos, toMount, spokenAt >= _boardingStarted ? null : speech);
                return true;
            }
            _boardingPromptSince = 0f;

            if (Time.time - _boardingStarted >= BoardingMaxSeconds)
            {
                string label = _ctx.AutoWalkLabel;
                DebugLogger.LogState(
                    $"NAV BOARD: no prompt after {_boardingPushes} pushes, {toMount:F1} m from the middle at " +
                    $"({playerPos.x:F1},{playerPos.z:F1}), game contact={GameContact()}.");
                _ctx.Nav.StopAutoWalk();
                _ctx.Nav.AnnounceArrival(Loc.Get("nav_psynard_no_prompt", label));
                return true;
            }

            bool stalled = false;
            if (Time.time - _boardingCheckAt >= BoardingStallSeconds)
            {
                stalled = HorizontalDistance(playerPos, _boardingCheckPos) < BoardingStallMeters;
                _boardingCheckPos = playerPos;
                _boardingCheckAt = Time.time;
            }

            if (stalled || Time.time >= _boardingPhaseEnds)
            {
                if (_boardingRound)
                {
                    if (stalled) _boardingTurn = -_boardingTurn; // something stands there: the other way round
                    BeginPush(playerPos);
                }
                else BeginRound(playerPos, mount, stalled);
            }

            if (_boardingRound)
            {
                InjectedInput.IsWalking = true;
                InjectedInput.Stick = NavigationHandler.WorldDirToCameraStick(AroundMount(playerPos, mount, _boardingTurn));
            }
            else CreepToward(mount, playerPos);
            return true;
        }

        private void BeginPush(Vector3 playerPos)
        {
            _boardingRound = false;
            _boardingPushes++;
            StartBoardingPhase(playerPos, BoardingPushSeconds);
        }

        private void BeginRound(Vector3 playerPos, Vector3 mount, bool touched)
        {
            DebugLogger.LogState(
                $"NAV BOARD: push {_boardingPushes} gave no prompt ({(touched ? "stopped by the mount" : "time over")}) at " +
                $"({playerPos.x:F1},{playerPos.z:F1}), game contact={GameContact()}, " +
                $"enter prompt={FieldPromptHandler.EnterPromptShowing}.");
            if (_boardingTurn == 0) _boardingTurn = TurnAwayFromEntrances(playerPos, mount);
            _boardingRound = true;
            StartBoardingPhase(playerPos, BoardingRoundSeconds);
        }

        private void StartBoardingPhase(Vector3 playerPos, float seconds)
        {
            _boardingPhaseEnds = Time.time + seconds;
            _boardingCheckPos = playerPos;
            _boardingCheckAt = Time.time;
        }

        /// <summary>+1 or -1: the way around the mount that leads farther from a map entrance.</summary>
        private int TurnAwayFromEntrances(Vector3 playerPos, Vector3 mount)
        {
            float? one = WorldmapMapjumps.NearestRingDistance(
                WmMapjumpCache, playerPos + AroundMount(playerPos, mount, 1) * BoardingLookMeters, out _);
            float? other = WorldmapMapjumps.NearestRingDistance(
                WmMapjumpCache, playerPos + AroundMount(playerPos, mount, -1) * BoardingLookMeters, out _);
            return one.HasValue && other.HasValue && other.Value > one.Value ? -1 : 1;
        }

        /// <summary>Flat direction along the mount's side, a little outward so its corners do not catch the player.</summary>
        private static Vector3 AroundMount(Vector3 playerPos, Vector3 mount, int turn)
        {
            Vector3 outward = playerPos - mount;
            outward.y = 0f;
            outward = outward.sqrMagnitude < 0.01f ? Vector3.forward : outward.normalized;
            Vector3 along = new Vector3(outward.z, 0f, -outward.x) * turn;
            return (along + outward * 0.35f).normalized;
        }

        /// <summary>The prompt is up and stays: stop here and say so, with the prompt when it was not just spoken.</summary>
        private void EndBoarding(Vector3 playerPos, float toMount, string promptSpeech)
        {
            string arrived = Loc.Get("nav_autowalk_arrived", _ctx.AutoWalkLabel);
            _ctx.Nav.StopAutoWalk();
            DebugLogger.LogState(
                $"NAV BOARD: prompt showing after {_boardingPushes} push(es), {toMount:F1} m from the middle at " +
                $"({playerPos.x:F1},{playerPos.z:F1}).");
            if (string.IsNullOrEmpty(promptSpeech) || !ModSettings.PromptSpeechEnabled)
                ScreenReader.Say(arrived, interrupt: false);
            else ScreenReader.Say(string.Join(" ", arrived, promptSpeech));
        }

        /// <summary>The game's own contact test, for the log only.</summary>
        private static string GameContact()
        {
            try { return FieldManager.Instance?.IsContactPsynard().ToString() ?? "?"; }
            catch (Exception ex) { return "unreadable: " + ex.Message; }
        }
    }
}
