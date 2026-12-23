using Il2CppGame;
using System;
using UnityEngine;
using static SO2RAccess.NavCategory;

namespace SO2RAccess
{
    // Going on with a walk that a battle interrupted; any other interruption ends it.
    internal sealed partial class FieldWalker
    {
        // Mirrors the world map battle-resume (see WorldmapWalker.Walk.cs),
        // but field maps get interrupted by many things that are NOT battles
        // (dialogue, cutscenes, menus). So a saved resume is only "pending" until
        // its cause is classified: it resumes after a battle, and is discarded for
        // every other interruption (see UpdateFieldResume / ResumeFieldAutoWalk).

        /// <summary>
        /// Snapshots the current field auto-walk target so it can be resumed after
        /// a battle. Must be called BEFORE <see cref="NavigationHandler.CancelAutoWalk"/> (which clears
        /// the live auto-walk fields). The resume only actually fires if a battle is
        /// detected during the pending window — see <see cref="UpdateFieldResume"/>.
        /// </summary>
        internal void SaveFieldResume()
        {
            _fieldResumePending       = true;
            _fieldResumeBattleSeen    = false;
            _fieldResumeFreeTimer     = 0f;
            _fieldResumeTarget        = _ctx.AutoWalkTarget;
            _fieldResumeLabel         = _ctx.AutoWalkLabel;
            _fieldResumeCategoryIndex = _ctx.AutoWalkCategoryIndex;
            _fieldResumeTransform     = _ctx.AutoWalkTransform;
            _fieldResumeFacePosition  = _ctx.AutoWalkFacePosition;
            _fieldResumeIsCounter     = _ctx.AutoWalkIsCounter;
            _fieldResumeIsFishing     = _ctx.AutoWalkIsFishing;
            _fieldResumeCrossing      = _ctx.AutoWalkCrossing;
            try { _fieldResumeMapId = FieldManager.Instance?.currentFieldmapID ?? FieldmapID.INVALID; }
            catch { _fieldResumeMapId = FieldmapID.INVALID; }
            DebugLogger.LogState(
                $"NAV field: interruption, saving potential resume for '{_ctx.AutoWalkLabel}'.");
        }

        /// <summary>Clears a pending field resume without resuming.</summary>
        internal void ClearFieldResume()
        {
            _fieldResumePending    = false;
            _fieldResumeBattleSeen = false;
            _fieldResumeFreeTimer  = 0f;
            _fieldResumeTransform  = null;
        }

        /// <summary>
        /// Per-frame handler for a pending field auto-walk resume. Called from
        /// Update() while a resume is pending and auto-walk is not running.
        /// Classifies the interruption: if a battle becomes active it resumes once
        /// the battle ends and the field is free again; any other interruption
        /// (dialogue, cutscene, menu) is discarded after a short grace period.
        /// </summary>
        internal void UpdateFieldResume()
        {
            try
            {
                if (NavigationHandler.IsBattleActive())
                {
                    _fieldResumeBattleSeen = true;
                    _fieldResumeFreeTimer = 0f;
                }

                if (!_ctx.Nav.IsFieldFree())
                {
                    _fieldResumeFreeTimer = 0f;
                    return;
                }

                // Field is free again. Discard if the player left the original map
                // (e.g. a story warp after the fight) — resuming elsewhere is wrong.
                var fm = FieldManager.Instance;
                if (fm != null && _fieldResumeMapId != FieldmapID.INVALID
                    && fm.currentFieldmapID != _fieldResumeMapId)
                {
                    DebugLogger.LogState("NAV field resume: map changed, discarding.");
                    ClearFieldResume();
                    return;
                }

                if (_fieldResumeBattleSeen)
                {
                    // Battle finished and the field is usable again — resume.
                    ResumeFieldAutoWalk();
                    return;
                }

                // No battle seen yet. Wait out a short grace period (covers the
                // encounter-transition gap before the battle scene loads) before
                // concluding this was a non-battle interruption and dropping it.
                _fieldResumeFreeTimer += Time.deltaTime;
                if (_fieldResumeFreeTimer >= FieldResumeDiscardDelay)
                {
                    DebugLogger.LogState("NAV field resume: non-battle interruption, discarding.");
                    ClearFieldResume();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV field resume error: {ex.Message}");
                ClearFieldResume();
            }
        }

        /// <summary>
        /// Restores the saved field auto-walk target, re-routes from the player's
        /// current position, and resumes walking with a spoken confirmation.
        /// </summary>
        private void ResumeFieldAutoWalk()
        {
            var fm = FieldManager.Instance;
            var player = fm?.GetControlPlayer();
            if (player == null) { ClearFieldResume(); return; }

            Vector3 playerPos = player.transform.position;

            // The live transform may have been destroyed during the battle —
            // fall back to the saved position.
            Vector3 target = _fieldResumeTarget;
            if (_fieldResumeTransform != null)
            {
                try { target = _fieldResumeTransform.position; }
                catch { _fieldResumeTransform = null; }
            }

            _ctx.AutoWalkAllowExit = IsExitCategory(_fieldResumeCategoryIndex);

            bool pathFound;
            try
            {
                pathFound = _ctx.Planner.PlanFieldWalk(playerPos, target, _fieldResumeIsCounter);
            }
            catch (Exception ex)
            {
                DebugLogger.LogState($"NAV field resume: path error: {ex.Message}");
                ScreenReader.Say(Loc.Get("nav_autowalk_unreachable", _fieldResumeLabel));
                ClearFieldResume();
                return;
            }

            if (!pathFound)
            {
                DebugLogger.LogState("NAV field resume: no path after battle, discarding.");
                // The player expects the walk to go on: say why it does not.
                ScreenReader.Say(Loc.Get(_ctx.Planner.PathFailKey(false), _fieldResumeLabel));
                ClearFieldResume();
                return;
            }

            _ctx.AutoWalkTarget         = target;
            _ctx.AutoWalkLabel          = _fieldResumeLabel;
            _ctx.AutoWalkTransform      = _fieldResumeTransform;
            _ctx.AutoWalkIsCounter      = _fieldResumeIsCounter;
            _ctx.AutoWalkFacePosition   = _fieldResumeFacePosition;
            _ctx.AutoWalkIsFishing      = _fieldResumeIsFishing;
            _ctx.AutoWalkCrossing       = _fieldResumeCrossing;
            _ctx.AutoWalkDifferentFloor = !_ctx.Planner.IsOnTargetLevel(playerPos.y, target);
            _ctx.AutoWalkCategoryIndex  = _fieldResumeCategoryIndex;
            _ctx.IsWorldmap             = false;
            _ctx.Nav.ActivateWalk();
            ResetFieldWalkState(playerPos);
            ResetLivelockState();
            _carveRefreshTimer          = CarverRefreshInterval; // first placement at once

            string label = _ctx.AutoWalkLabel;
            ClearFieldResume();

            ScreenReader.Say(Loc.Get("nav_autowalk_resuming", label));
            DebugLogger.LogState($"NAV field auto-walk resumed after battle. target={label}");
        }
    }
}
