using Base.Cameras;
using Base.Input;
using Base.UI;
using Base.View;
using HarmonyLib;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Abilities;
using PhoenixPoint.Tactical.Entities.Weapons;
using PhoenixPoint.Tactical.UI;
using PhoenixPoint.Tactical.View;
using PhoenixPoint.Tactical.View.ViewControllers;
using PhoenixPoint.Tactical.View.ViewModules;
using PhoenixPoint.Tactical.View.ViewStates;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.LowLevel;

namespace TFTV.TFTVVanillaFixes.Tactical
{
    /// <summary>
    /// Diagnostic (2026-12-24): where the time goes in the slow frame when free aim opens (112-137 ms, nearly all outside
    /// TacticalView.Update). Marks the start of every stage of Unity's frame, times each camera's rendering and the game's
    /// own steps, and writes "[AimOpen] ..." for the frames of 50 ms or more from the opening until a second after free aim
    /// closes. The stages are first marked when an aim view opens, and stay marked. Remove before a public release.
    /// </summary>
    internal static class FreeAimOpeningCost
    {
        private const double SlowMs = 50.0;
        private const double ListFromMs = 1.0;
        private const double SummaryAfterMs = 3000.0;
        private const double AfterCloseMs = 1000.0;
        private const int MaxLogs = 60;

        private sealed class Step
        {
            public int Calls;
            public long Ticks;
        }

        private sealed class Running
        {
            public string Name;
            public long Started, Inner;
        }

        // Unity's stages. A stage's time runs from its mark to the next mark, so stages that run several times add up.
        private static string[] _stages;
        private static long[] _stageTicks;
        private static int _stage = -1;
        private static long _stageStart;
        private static long _frameStart;
        private static bool _installed;

        /// <summary>Kept so the marks are never collected while Unity calls them.</summary>
        private static PlayerLoopSystem _marked;

        private static readonly Dictionary<string, Step> Steps = new Dictionary<string, Step>();
        private static readonly Stack<Running> Open = new Stack<Running>();
        private static readonly Dictionary<MethodBase, string> Names = new Dictionary<MethodBase, string>();
        private static readonly Dictionary<Camera, long> Rendering = new Dictionary<Camera, long>();
        private static readonly Dictionary<string, Step> Cameras = new Dictionary<string, Step>();

        /// <summary>The player has the shoot screen open. Outside it and free aim nothing is timed: the hooks took 1.6-1.8 s of an AI turn.</summary>
        private static bool _inShoot;

        /// <summary>The shoot screen closed this frame. Timing goes on to the frame's end: free aim opens right after it closes.</summary>
        private static bool _leftShoot;

        private static long _openedAt;
        private static long _closedAt;
        private static bool _summaryDue;
        private static int _framesSinceOpen;
        private static double _worstMs;
        private static int _worstFrame;
        private static int _gcs;
        private static int _logs;

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>Puts a mark before every stage of the frame. The stages themselves are left as they are.</summary>
        internal static void Install()
        {
            if (_installed)
            {
                return;
            }

            _installed = true;

            try
            {
                PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();

                if (loop.subSystemList == null || loop.subSystemList.Length == 0)
                {
                    TFTVLogger.Always("[AimOpen] the frame's stages could not be read; only the game's steps are timed");
                    return;
                }

                List<string> names = new List<string>();

                for (int i = 0; i < loop.subSystemList.Length; i++)
                {
                    PlayerLoopSystem phase = loop.subSystemList[i];
                    string phaseName = phase.type?.Name ?? $"phase {i}";
                    List<PlayerLoopSystem> marked = new List<PlayerLoopSystem>();

                    foreach (PlayerLoopSystem stage in phase.subSystemList ?? new PlayerLoopSystem[0])
                    {
                        marked.Add(Mark(names, $"{phaseName}.{stage.type?.Name ?? "?"}"));
                        marked.Add(stage);
                    }

                    // What follows the phase's last stage: the next phase's own start, or the time between two frames.
                    marked.Add(Mark(names, $"after {phaseName}"));
                    phase.subSystemList = marked.ToArray();
                    loop.subSystemList[i] = phase;
                }

                _stages = names.ToArray();
                _stageTicks = new long[_stages.Length];
                _marked = loop;
                PlayerLoop.SetPlayerLoop(_marked);
                Camera.onPreCull += CameraStarts;
                Camera.onPostRender += CameraEnds;
                TFTVLogger.Always($"[AimOpen] timing {_stages.Length} stages of the frame and {Names.Count} of the game's steps");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static PlayerLoopSystem Mark(List<string> names, string name)
        {
            int index = names.Count;
            names.Add(name);
            return new PlayerLoopSystem { type = typeof(FreeAimOpeningCost), updateDelegate = () => StageStarts(index) };
        }

        private static void StageStarts(int index)
        {
            long now = Stopwatch.GetTimestamp();

            if (_stage >= 0)
            {
                _stageTicks[_stage] += now - _stageStart;
            }

            if (index == 0)
            {
                try
                {
                    CloseFrame(now);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }

                now = Stopwatch.GetTimestamp();
                _frameStart = now;
            }

            _stage = index;
            _stageStart = now;
        }

        private static void CloseFrame(long now)
        {
            int gcs = GC.CollectionCount(0);

            if (_frameStart != 0)
            {
                SceneryBreakCost.FrameEnds(Ms(now - _frameStart), gcs - _gcs, _stages, _stageTicks);
            }

            if (_frameStart != 0 && _openedAt != 0)
            {
                double ms = Ms(now - _frameStart);
                _framesSinceOpen++;

                if (ms > _worstMs)
                {
                    _worstMs = ms;
                    _worstFrame = _framesSinceOpen;
                }

                if (ms >= SlowMs && _logs < MaxLogs)
                {
                    _logs++;
                    LogFrame(ms, gcs - _gcs);
                }

                bool over = _closedAt != 0 && Ms(now - _closedAt) > AfterCloseMs;

                if (_summaryDue && (over || Ms(now - _openedAt) > SummaryAfterMs))
                {
                    _summaryDue = false;
                    TFTVLogger.Always($"[AimOpen] opening over: {_framesSinceOpen} frames, the slowest {_worstMs:0} ms (frame {_worstFrame} since the opening)");
                }

                if (over)
                {
                    _openedAt = 0;
                    _closedAt = 0;
                }
            }

            if (_leftShoot)
            {
                _leftShoot = false;
                _inShoot = false;
            }

            _gcs = gcs;
            Array.Clear(_stageTicks, 0, _stageTicks.Length);
            Steps.Clear();
            Open.Clear();
            Cameras.Clear();
            Rendering.Clear();
        }

        private static void LogFrame(double ms, int gcs)
        {
            string stages = string.Join(" | ", _stageTicks.Select((t, i) => new KeyValuePair<string, double>(_stages[i], Ms(t)))
                .Where(s => s.Value >= ListFromMs).OrderByDescending(s => s.Value).Take(12).Select(s => $"{s.Key} {s.Value:0.0}"));

            TFTVLogger.Always($"[AimOpen] {ms:0} ms, frame {_framesSinceOpen} since free aim opened ({Ms(Stopwatch.GetTimestamp() - _openedAt):0} ms ago" +
                $"{(_closedAt != 0 ? ", closed since" : "")}), {gcs} garbage collections. Stages: {stages}. " +
                $"Game's steps: {List(Steps)}. Cameras: {List(Cameras)}");
        }

        private static string List(Dictionary<string, Step> steps)
        {
            string text = string.Join(" | ", steps.Where(s => Ms(s.Value.Ticks) >= 0.5).OrderByDescending(s => s.Value.Ticks).Take(24)
                .Select(s => $"{s.Key} {Ms(s.Value.Ticks):0.0} ({s.Value.Calls}x)"));
            return text.Length > 0 ? text : "none over 0.5 ms";
        }

        private static void Add(Dictionary<string, Step> steps, string name, long ticks)
        {
            if (!steps.TryGetValue(name, out Step step))
            {
                steps[name] = step = new Step();
            }

            step.Calls++;
            step.Ticks += ticks;
        }

        private static void CameraStarts(Camera camera)
        {
            if (_openedAt != 0)
            {
                Rendering[camera] = Stopwatch.GetTimestamp();
            }
        }

        private static void CameraEnds(Camera camera)
        {
            if (_openedAt != 0 && Rendering.TryGetValue(camera, out long started))
            {
                Rendering.Remove(camera);
                Add(Cameras, camera.name, Stopwatch.GetTimestamp() - started);
            }
        }

        [HarmonyPatch(typeof(UIStateShoot), "EnterState")]
        internal static class UIStateShoot_EnterState_AimOpen_Patch
        {
            private static void Prefix()
            {
                Install();
                _inShoot = true;
                _leftShoot = false;
            }
        }

        [HarmonyPatch]
        internal static class Steps_AimOpen_Patch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                foreach ((Type type, string name) in new[]
                {
                    (typeof(UIStateShoot), "EnterFpsCamera"),
                    (typeof(UIStateShoot), "ExitState"),
                    (typeof(UIStateShoot), "InitState"),
                    (typeof(UIStateFreeCam), "EnterState"),
                    (typeof(UIStateFreeCam), "InitCamera"),
                    (typeof(UIStateFreeCam), "InitSpecificUI"),
                    (typeof(UIStateFreeCam), "TurnFPSCamToActor"),
                    (typeof(UIStateFreeCam), "OnCameraBlendOver"),
                    (typeof(UIStateFreeCam), "UpdateState"),
                    (typeof(UIStateFreeCam), "ConfirmShoot"),
                    (typeof(UIStateFreeCam), "ExitState"),
                    (typeof(UIModuleFreeFirstPersonShooting), "InitFirstPersonShootingLayout"),
                    (typeof(UIModuleAbilities), "SetAbilities"),
                    (typeof(TacticalActorViewBase), "RequestForceHidden"),
                    (typeof(TacticalView), "Update"),
                    (typeof(FirstPersonCamera), "OnActivate"),
                    (typeof(CameraDirector), "Update"),
                    (typeof(CameraDirector), "Evaluate"),
                    (typeof(CameraManager), "Update"),
                    (typeof(UILayer), "SetActiveState"),
                    (typeof(GameView), "SetInputState"),
                    (typeof(EventSystem), "Update"),
                }.Concat(Inner))
                {
                    foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type).Where(m => m.Name == name && !m.IsAbstract))
                    {
                        Names[method] = $"{type.Name}.{name}";
                        yield return method;
                    }
                }

                // The squad bar's portraits are drawn by a coroutine whose first step runs at once.
                MethodInfo portraits = typeof(SquadMemberScrollerController).GetNestedTypes(AccessTools.all)
                    .Where(t => t.Name.Contains("RenderAndShowPortraitsCrt")).Select(t => AccessTools.Method(t, "MoveNext")).FirstOrDefault(m => m != null);

                if (portraits != null)
                {
                    Names[portraits] = "SquadMemberScrollerController.RenderAndShowPortraitsCrt";
                    yield return portraits;
                }
            }

            /// <summary>What UIStateShoot.InitState (62 ms of the opening, 2026-12-24) and the turn of the camera to the target call.</summary>
            private static readonly (Type type, string name)[] Inner =
            {
                (typeof(UIModuleInputType), "SetInputType"),
                (typeof(TacticalView), "SetOverwatchVisuals"),
                // Aiming ends (33-37 ms of TacticalView.Update with no name yet, 2026-12-24).
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "EnterState"),
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "SelectCharacter"),
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "ShowCharacterStatus"),
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "UpdateObjectives"),
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "OnCameraLevelChanged"),
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "DrawAllEnemyVisionMarkers"),
                (AccessTools.TypeByName("PhoenixPoint.Tactical.View.ViewStates.UIStateCharacterSelected"), "UpdateState"),
                (typeof(MapObstructions), "Tick"),
                (typeof(TacticalView), "SelectAtCursor"),
                (typeof(TacticalView), "UpdateSquadMembersActionAndWillPointsImpl"),
                (typeof(SceneViewElement), "DrawTargetMarkers"),
                (typeof(TacticalGroundMarkers), "SetGroundMarkers"),
                (typeof(UIModuleAbilityConfirmationButton), "SetAbility"),
                (typeof(UIModuleAbilityConfirmationButton), "InitAbilityAdditionalInfoElements"),
                (typeof(UIModuleAbilityConfirmationButton), "SetDescriptionApAndWpValues"),
                (typeof(UIModuleAbilityConfirmationButton), "SwitchModuleInterface"),
                (typeof(UIModuleWeaponSelection), "SwitchInputHints"),
                (typeof(UIModuleWeaponSelection), "SetWeapons"),
                (typeof(UIModuleSquadManagement), "SetSquad"),
                (typeof(UIModuleSquadManagement), "SetSelectedSquadMember"),
                (typeof(SquadMemberScrollerController), "SetScroller"),
                (typeof(SquadMemberScrollerController), "FillGroup"),
                (typeof(SquadMemberScrollerController), "SetupProperPortrait"),
                (typeof(SquadMemberScrollerController), "RenderPortrait"),
                (typeof(UIModuleSpottedEnemies), "ResetTargetButtons"),
                (typeof(UIModuleSpottedEnemies), "SetAllEnemies"),
                (typeof(UIModuleSpottedEnemies), "SetReturnFirePredictions"),
                (typeof(UIModuleSpottedEnemies), "SetSelectedTarget"),
                (typeof(UIModuleSpottedEnemies), "Init"),
                (typeof(UIModuleSpottedEnemies), "ShowGamepadEnemyCycleButtons"),
                (typeof(UIModuleShootingHints), "ShowBasicHints"),
                (typeof(UIModuleActionBar), "ResetPrediction"),
                (typeof(UIModuleActionBar), "SetPredictions"),
                (typeof(UIStateShoot), "HideUiIndicators"),
                (typeof(UIStateShoot), "CalculateReturnFirePredictions"),
                (typeof(UIStateShoot), "InitAbilityTargetActor"),
                (typeof(UIStateShoot), "GetDefaultTarget"),
                (typeof(UIStateShoot), "SetShootTarget"),
                (typeof(UIStateShoot), "FaceEnemy"),
                (typeof(IdleAbility), "ForceRefresh"),
                (typeof(CharacterTargetDummy), "PlaceForShooting"),
                (typeof(CharacterTargetDummy), "PlaceForIdle"),
                (typeof(CharacterTargetDummy), "PlaceForCurrentPose"),
                // Not the line-of-fire methods (GetBestShootPositionFor, TryGetShootTarget, CheckLineOfEffect, GetShotOrigin,
                // TraceLineOfEffect, MultiForceDummyTargetableLock): the AI calls them all through its turn, and timing them
                // took 1.6-1.8 s of an enemy turn (log of 2026-12-24).
                (typeof(HotkeyController), "Init"),
                (typeof(InputController), "GetDisplayStringForAction"),
            };

            [HarmonyPriority(Priority.First)]
            private static void Prefix(MethodBase __originalMethod, out object __state)
            {
                __state = null;

                if (!_installed || !_inShoot && _openedAt == 0 || !Names.TryGetValue(__originalMethod, out string name))
                {
                    return;
                }

                if (name == "UIStateFreeCam.EnterState")
                {
                    _openedAt = Stopwatch.GetTimestamp();
                    _closedAt = 0;
                    _summaryDue = true;
                    _framesSinceOpen = 0;
                    _worstMs = 0;
                    _worstFrame = 0;
                }

                Running step = new Running { Name = name, Started = Stopwatch.GetTimestamp() };
                Open.Push(step);
                __state = step;
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(object __state)
            {
                if (!(__state is Running step))
                {
                    return;
                }

                long ticks = Stopwatch.GetTimestamp() - step.Started;

                // Anything above it threw and never stopped.
                while (Open.Count > 0 && Open.Pop() != step)
                {
                }

                Add(Steps, step.Name, ticks - step.Inner);

                if (Open.Count > 0)
                {
                    Open.Peek().Inner += ticks;
                }

                if (step.Name == "UIStateShoot.ExitState")
                {
                    _leftShoot = true;
                }

                if (step.Name == "UIStateFreeCam.ExitState")
                {
                    _closedAt = Stopwatch.GetTimestamp();
                }
            }
        }
    }
}
