using System;
using System.Reflection;
using BepInEx;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace DD2Advisor
{
    public sealed partial class Plugin
    {
        private readonly AutoBattleClock autoClock = new AutoBattleClock();
        private bool autoAppPaused;
        private AutoBattle autoBattle;
        private NativeBattleActions battleActions;
        private bool autoStartVisible, failureSelection;
        private Decision autoPressed;
        private long nextHistoryPoll;

        private void BindAutoBattle()
        {
            battleActions = new NativeBattleActions(nativePlugin);
            autoBattle = new AutoBattle(battleActions, message => Logger.LogInfo("Auto battle " + message),
                requirePresentation: true);
        }

        private void StopAutoBattle(string reason, bool error = false)
        {
            autoStartVisible = false;
            autoPressed = null;
            if (autoBattle != null) autoBattle.Stop(reason, error: error);
        }

        private bool CanAdvanceAutoBattle(bool focused)
        {
            return !autoAppPaused && focused && Time.timeScale > 0f;
        }

        private void UpdateAutoBattle(Decision decision, bool inBattle, string connection, bool workerRestarting, bool heartbeatWaiting,
            ServiceHeartbeat.Reading reading, long wallTime, bool focused, string screenStop = null)
        {
            autoStartVisible = failureSelection = false;
            if (autoBattle == null) return;
            autoBattle.DwellMs = settings.State.AutoDwell * 1000;
            bool canAdvance = CanAdvanceAutoBattle(focused);
            autoClock.Observe(wallTime, canAdvance);
            var key = (KeyCode)Enum.Parse(typeof(KeyCode), settings.State.AutoKey);
            var point = !focused || input == null ? null : input.Pointer();
            bool mouseInside = point.HasValue && point.Value.x >= 0 && point.Value.x < Screen.width &&
                point.Value.y >= 0 && point.Value.y < Screen.height;
            string hit = mouseInside && settings.State.Panel && !settings.Open ? hud.Hit(point.Value) : null;
            bool pointerDown = focused && input != null && input.PointerDown;
            bool pointerUp = focused && input != null && input.PointerUp;
            if (pointerDown) autoPressed = hit == "auto-start" ? decision : null;
            bool clickStart = pointerUp && hit == "auto-start" && AutoBattle.SameAction(autoPressed, decision);
            if (pointerUp) autoPressed = null;

            var controls = new AutoBattleControls {
                Focused = focused, CanAdvance = canAdvance, PanelEnabled = settings.State.Panel,
                WorkerRestarting = workerRestarting, HeartbeatWaiting = heartbeatWaiting,
                AutoEveryFight = settings.State.AutoEveryFight
            };
            if (focused && input != null)
            {
                controls.Switching = input.SwitchingWindow;
                controls.TriggerHeld = input.AutoKeyHeld(key);
                controls.TriggerChord = input.ModifiersHeld;
                controls.TriggerPressed = (autoBattle.Active || (inBattle || controls.AutoEveryFight || autoBattle.EveryFight(false)) && !settings.Open && settings.Binding < 0)
                    && input.AutoKeyEdge(key);
                controls.StartKey = !autoBattle.Active && screenStop == null && inBattle && controls.TriggerPressed && input.AutoPressed(key);
                controls.StartClick = clickStart && screenStop == null && inBattle;
                controls.StopClick = pointerDown && hit == "auto-stop";
                controls.NeutralControls = autoBattle.NeedsNeutral && AdvisorInput.OtherControlsHeld(checkPressEdges: true);
                if (autoBattle.Active || controls.StartKey || controls.StartClick || controls.AutoEveryFight && inBattle)
                    controls.GameInput = input.BattleControlsHeld(key, settings.State.Keys, mouseInside, hit != null);
            }

            bool combatMode = ScreenGate.InCombatMode;
            bool canRead = inBattle && !settings.Open && settings.Binding < 0 && failure == null &&
                connection == "connected" && probe != null && input != null;
            // An active lease can observe a terminal record even when the results screen covers combat.
            var state = canRead || autoBattle.Active || autoBattle.HistoryBattle != null ||
                inBattle && controls.AutoEveryFight ? battleActions.State() : null;
            var frame = AutoBattleFrame.Read(state);
            failureSelection = frame != null && frame.ManualSelection;
            if (canRead && frame != null && frame.Terminal == null && (bool?)state["player"] == true)
            {
                if (!probe.Refresh())
                {
                    if (probe.Oversized) frame.Blocked = PanelText.Reason("frame_oversize");
                    else if ((bool?)state["selecting"] != true)
                    {
                        frame.Blocked = "这一步要你自己选";
                        frame.BlockGraceMs = 300;
                    }
                }
                else if (probe.Battle == frame.Battle && probe.Stream == frame.Stream)
                {
                    frame.Key = probe.Key;
                    frame.Actor = probe.Actor.ActorGuid;
                    frame.Sequence = probe.Sequence;
                    frame.Fingerprint = probe.Fingerprint;
                    var blocked = reducer.Status;
                    var retrying = blocked == "timeout" || blocked == "worker_unavailable";
                    frame.Waiting = retrying || blocked == "waiting" || (decision != null && decision.Stage == "initial");
                    if (blocked != null && blocked != "waiting" && blocked != "changed")
                    {
                        frame.Blocked = PanelText.Reason(blocked);
                        frame.BlockGraceMs = retrying ? 5000 : 0;
                        frame.BlockError = retrying;
                    }
                    if (decision != null && probe.Accepts(decision) && decision.Key == reducer.Key)
                    {
                        var controller = probe.Actor.Controller;
                        // Do not attempt to acquire a lease over a half-finished player selection.
                        frame.Ready = (autoBattle.Active || String.IsNullOrEmpty(probe.Actor.GetSelectedSkillId())) &&
                            (decision.Action == "pass" || (controller.GetIsValidSkill(decision.Skill) &&
                            controller.GetIsValidSkillTarget(decision.Skill, decision.Target)));
                        if (decision.Stage == "final" && decision.IsItem && !settings.State.AutoItems)
                            frame.Blocked = PanelPlan.ManualItem;
                    }
                }
            }

            string stop = screenStop;
            bool connectionStop = false;
            if (stop == null && autoBattle.Active)
            {
                if (settings.Open || !inBattle && combatMode) stop = "打开了其他界面";
                else if (connection != "connected" && !controls.WorkerRestarting && !controls.HeartbeatWaiting)
                {
                    stop = "连接断开";
                    connectionStop = true;
                }
                else if (!canRead && combatMode && !controls.WorkerRestarting && !controls.HeartbeatWaiting)
                {
                    stop = "读不到战斗";
                    connectionStop = true;
                }
            }
            autoBattle.Update(frame, decision, controls, stop, combatMode, autoClock.Now, wallTime, connectionStop, reading);
            if (autoBattle.History.Count != 0 && wallTime >= nextHistoryPoll)
            {
                nextHistoryPoll = wallTime + 200;
                autoBattle.ObserveHistory(battleActions.Receipt(autoBattle.HistoryBattle));
            }
            if (autoBattle.RevealPanel) settings.RevealAutoPanel();
            autoStartVisible = settings.State.Panel && autoBattle.Ready;
        }

        private sealed class NativeBattleActions : IAutoBattleActions
        {
            private readonly Func<JObject> read;
            private readonly Func<Guid, string, string, bool> begin;
            private readonly Action<Guid> end;
            private readonly Func<Guid, JObject, string> submit;
            private readonly Func<string, JObject> receipt;
            private Guid lease;

            internal NativeBattleActions(BaseUnityPlugin native)
            {
                read = Bind<Func<JObject>>(native, "ReadAdvisorBattle");
                begin = Bind<Func<Guid, string, string, bool>>(native, "BeginAdvisorBattle");
                end = Bind<Action<Guid>>(native, "EndAdvisorBattle");
                submit = Bind<Func<Guid, JObject, string>>(native, "SubmitAdvisorAction");
                receipt = Bind<Func<string, JObject>>(native, "ReadAdvisorReceipt");
            }

            private static T Bind<T>(BaseUnityPlugin native, string name) where T : class
            {
                var method = native.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
                if (method == null) throw new MissingMethodException(name);
                return (T)(object)Delegate.CreateDelegate(typeof(T), native, method);
            }

            internal JObject State() { return read(); }
            internal JObject Receipt(string battle) { return receipt(battle); }

            public bool Begin(string battle, string stream)
            {
                var candidate = Guid.NewGuid();
                try
                {
                    if (!begin(candidate, battle, stream)) return false;
                }
                catch
                {
                    end(candidate);
                    throw;
                }
                lease = candidate;
                return true;
            }

            public void End()
            {
                end(lease);
                lease = Guid.Empty;
            }

            public string Submit(AutoBattleFrame frame, Decision decision)
            {
                return submit(lease, new JObject {
                    { "battle", frame.Battle }, { "stream", frame.Stream }, { "seq", frame.Sequence },
                    { "actor", decision.Actor }, { "target", decision.Target }, { "skill", decision.Action ?? decision.Skill },
                    { "displayed_skill", decision.Skill },
                    { "expires_at_ms", (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds + 1000 }
                });
            }

            public bool Confirmed(AutoBattleFrame frame, Decision decision)
            {
                return AutoBattle.ReceiptMatches(frame, decision, receipt(frame.Battle));
            }
        }
    }
}
