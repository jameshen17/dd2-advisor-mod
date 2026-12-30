using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal interface IAutoBattleActions
    {
        bool Begin(string battle, string stream);
        void End();
        string Submit(AutoBattleFrame frame, Decision decision);
        bool Confirmed(AutoBattleFrame frame, Decision decision);
    }

    internal sealed class AutoBattleClock
    {
        private long observedAt;
        private bool running;
        internal long Now { get; private set; }

        internal void Observe(long wallTime, bool canAdvance)
        {
            if (wallTime < observedAt) return;
            if (running && canAdvance) Now += wallTime - observedAt;
            observedAt = wallTime;
            running = canAdvance;
        }
    }

    internal struct AutoBattleControls
    {
        internal bool Focused, Switching, TriggerPressed, TriggerHeld, StartKey, StartClick, StopClick;
        internal bool GameInput, NeutralControls, CanAdvance, TriggerChord, PanelEnabled, WorkerRestarting, HeartbeatWaiting;
        internal bool AutoEveryFight;
    }

    internal sealed class AutoBattleInput
    {
        private const long NeutralMs = 150;
        private bool suppress, startedWithKey;
        private long neutralAt = -1;

        internal bool NeedsNeutral { get { return suppress; } }

        internal void FocusChanged()
        {
            suppress = true;
            neutralAt = -1;
        }

        internal bool AllowInput(bool focused, bool switching, bool controlsActive, long wallTime)
        {
            if (!focused || switching) { FocusChanged(); return false; }
            if (!suppress) return true;
            if (controlsActive) { neutralAt = -1; return false; }
            if (neutralAt < 0) neutralAt = wallTime;
            if (wallTime - neutralAt < NeutralMs) return false;
            suppress = false;
            return true;
        }

        internal bool Manual(AutoBattleControls controls)
        {
            if (!controls.TriggerHeld) startedWithKey = false;
            else if (controls.TriggerChord) startedWithKey = true;
            return controls.GameInput || (controls.TriggerHeld && !startedWithKey);
        }

        internal void Started(bool viaKey) { startedWithKey = viaKey; }
    }

    internal enum BattleIdentity { Unknown, Provisional, Confirmed, Historical }

    internal sealed class AutoBattleFrame
    {
        internal string Battle, Stream, Key, Fingerprint, Blocked;
        internal JObject Terminal, EndedTerminal;
        internal string EndedBattle;
        internal BattleIdentity Identity;

        internal static AutoBattleFrame Read(JObject state)
        {
            if (state == null) return null;
            var identity = (string)state["identity"];
            var previous = state["ended_terminal"] as JObject;
            return new AutoBattleFrame {
                Battle = (string)state["battle"], Stream = (string)state["stream"],
                Identity = identity == "historical" ? BattleIdentity.Historical :
                    identity == "provisional" ? BattleIdentity.Provisional :
                    identity == "confirmed" ? BattleIdentity.Confirmed : BattleIdentity.Unknown,
                EndedBattle = Completed(previous) ? (string)state["ended_battle"] : null, EndedTerminal = previous,
                ManualExecution = (long?)state["manual_execution"] ?? 0,
                UnknownExecution = (long?)state["unknown_execution"] ?? 0,
                ItemPending = (bool?)state["item_pending"] == true,
                LostItem = (long?)state["lost_item_turn"] ?? 0,
                Generation = (long?)state["generation"] ?? 0, Step = (long?)state["step"] ?? 0,
                AutoGeneration = (long?)state["auto_generation"] ?? 0, AutoStep = (long?)state["auto_step"] ?? 0,
                Progress = (long?)state["progress"] ?? 0, Terminal = state["terminal"] as JObject,
                ManualSelection = (bool?)state["face_failure"] == true
            };
        }

        internal static bool Completed(JObject result)
        {
            return result != null && ((bool?)result["fight_complete"] == true ||
                (bool?)result["retreated"] == true || (string)result["outcome"] == "lost");
        }

        internal long Sequence, Progress, BlockGraceMs, ManualExecution;
        internal long UnknownExecution, LostItem, Generation, Step, AutoGeneration, AutoStep;
        internal bool ItemPending;
        internal uint Actor;
        internal bool Ready, Waiting, BlockError, ManualSelection;
    }

    internal enum AutoBattleState { Off, Waiting, Running, Paused, Stopped, TakenOver }

    internal sealed class AutoBattle
    {
        private const long NoProgressMs = 15000, AdviceLimitMs = 90000, PreviewMs = 600, RetryMs = 500;
        private readonly IAutoBattleActions actions;
        private readonly Action<string> log;
        private readonly bool requirePresentation;
        private readonly AutoBattleInput input = new AutoBattleInput();
        private string battle, stream, consumedKey, waitingKey, lastBlock, lastPlayerKey, stoppedOnKey;
        private Decision preview, submitted;
        private AutoBattleFrame pending;
        private long sentAt, progressAt, progress, waitingAt, previewAt, retryAt, blockedAt, noticeUntil;
        private int failures;
        private long workerRestartAt = -1;
        // History survives the end screen. Only battle identifies the current fight.
        private string trackedBattle, lastLiveSample;

        // Separate from the lease and the display state. Only a deliberate start
        // or an observed end followed by a different live fight can release it.
        private sealed class StopLock
        {
            private string owner;
            private readonly string uncertainPrevious;
            private bool ended;
            internal bool Carried { get; private set; }

            internal StopLock(string current, string previous)
            {
                owner = current;
                Carried = current == null;
                if (Carried) uncertainPrevious = previous;
            }

            internal void End(string id)
            {
                if (id != null && id == owner) ended = true;
            }

            internal bool Enter(string id)
            {
                if (id == owner || id == uncertainPrevious) return false;
                if (ended) return true;
                // A different GUID alone proves no end. Protect that fight too.
                owner = id;
                Carried = true;
                return false;
            }
        }
        private StopLock stopLock;
        private long nextStopNotice;

        internal bool ShowNextStop(long now)
        {
            if (stopLock == null) nextStopNotice = 0;
            if (nextStopNotice == -1) nextStopNotice = now + 2500;
            return nextStopNotice > now;
        }
        private readonly HashSet<string> retired = new HashSet<string>();
        private bool fightHadError, fightRan, manualRecovery;
        private bool autoEveryFightEnabled;
        private long lastManualExecution, lastUnknownExecution, lastLostItem, generation, step;
        private long acceptStartClickAt, itemPendingAt = -1, firstAdviceAt = -1;
        private int failedFights;
        private long presentedAt = -1;
        internal int DwellMs { get; set; }
        internal readonly List<AutoBattleMove> History = new List<AutoBattleMove>(6);
        internal string HistoryBattle { get { return trackedBattle; } }

        internal AutoBattle(IAutoBattleActions actions, Action<string> log, bool requirePresentation = false)
        {
            this.actions = actions;
            this.log = log;
            this.requirePresentation = requirePresentation;
        }

        internal AutoBattleState State { get; private set; }
        internal bool Active { get { return State == AutoBattleState.Running; } }
        private bool Armed { get { return Active || State == AutoBattleState.Waiting; } }
        internal bool Settling { get { return pending != null; } }
        internal bool NeedsNeutral { get { return input.NeedsNeutral; } }
        internal bool Ready { get; private set; }
        internal bool RevealPanel { get; private set; }
        internal bool ShowStopCard { get; private set; }
        internal string StopReason { get; private set; }
        internal string Outcome { get; private set; }
        private string outcomeBattle;
        private long outcomeUntil;
        internal string StartHint { get; private set; }
        internal void FocusChanged()
        {
            input.FocusChanged();
        }

        internal bool IsPreview(Decision decision) { return Active && pending == null && SameAction(preview, decision); }

        internal void Presented(Decision decision, long now)
        {
            if (presentedAt < 0 && IsPreview(decision)) presentedAt = now;
        }
        internal bool PlayerStopped
        {
            get { return State == AutoBattleState.Stopped || State == AutoBattleState.TakenOver; }
        }
        internal bool EveryFight(bool enabled)
        {
            return State == AutoBattleState.Waiting || (enabled && Active);
        }
        internal bool EveryFightPaused(bool enabled) { return enabled && failedFights >= 2; }
        internal float DwellProgress(long now)
        {
            return Active && presentedAt >= 0 && DwellMs > 0 && pending == null
                ? Math.Max(0, Math.Min(1, (float)(now - presentedAt) / DwellMs)) : 0;
        }

        private void TrackBattle(AutoBattleFrame frame)
        {
            if (frame.Battle == battle) return;
            battle = frame.Battle;
            if (trackedBattle == battle) return;
            if (trackedBattle != null) retired.Add(trackedBattle);
            trackedBattle = battle;
            pending = null;
            submitted = null;
            consumedKey = null;
            itemPendingAt = -1;
            lastManualExecution = lastUnknownExecution = lastLostItem = generation = step = 0;
            fightHadError = fightRan = manualRecovery = false;
            History.Clear();
        }

        internal void ObserveHistory(JObject receipt)
        {
            for (int i = History.Count - 1; i >= 0; i--)
                if (History[i].Observe(receipt)) return;
        }

        internal bool CanStart(AutoBattleFrame frame, Decision decision)
        {
            return !Active && !Settling && Matches(frame, decision) && frame.Key != consumedKey;
        }

        private static bool Matches(AutoBattleFrame frame, Decision decision)
        {
            return frame != null && frame.Terminal == null && frame.Ready && frame.Battle != null &&
                frame.Stream != null && frame.Fingerprint != null && frame.Blocked == null && !frame.ManualSelection &&
                decision != null && decision.Stage == "final" && decision.Key == frame.Key &&
                decision.Fingerprint == frame.Fingerprint && decision.Actor == frame.Actor;
        }

        internal static bool SameAction(Decision first, Decision second)
        {
            return first != null && second != null && first.Key == second.Key &&
                first.Fingerprint == second.Fingerprint && first.Actor == second.Actor &&
                first.Skill == second.Skill && first.Action == second.Action && first.Target == second.Target;
        }

        internal bool Start(AutoBattleFrame frame, Decision decision, long now)
        {
            if (stopLock != null || !CanStart(frame, decision)) return false;
            TrackBattle(frame);
            lastLiveSample = battle;

            try
            {
                if (!actions.Begin(frame.Battle, frame.Stream))
                    return BeginFailed(frame, UiText.NotReady);
            }
            catch (Exception error) { return BeginFailed(frame, UiText.ActionError, error); }
            Transition(AutoBattleState.Running);
            fightRan = true;
            stream = frame.Stream;
            waitingKey = lastBlock = null;
            lastPlayerKey = frame.Key;
            workerRestartAt = -1;
            preview = decision;
            presentedAt = -1;
            previewAt = progressAt = now;
            progress = frame.Progress;
            retryAt = 0;
            failures = 0;
            log("start battle=" + battle + " stream=" + stream);
            return true;
        }

        private bool BeginFailed(AutoBattleFrame frame, string reason, Exception error = null)
        {
            NoteFailure(frame.Battle);
            Transition(AutoBattleState.Paused, reason);
            stoppedOnKey = frame.Key;
            if (error != null) log("begin_failed " + error.GetType().Name + ": " + error.Message);
            return false;
        }

        private void NoteFailure(string currentBattle)
        {
            manualRecovery = false;
            if (trackedBattle != currentBattle || fightHadError) return;
            fightHadError = true;
            failedFights++;
        }

        private void Transition(AutoBattleState next, string reason = null)
        {
            bool release = Active && next != AutoBattleState.Running;
            State = next;
            firstAdviceAt = -1;
            ClearNotice();
            StopReason = reason;
            ShowStopCard = reason != null;
            stoppedOnKey = lastPlayerKey;
            if (!release) return;
            stream = null;
            preview = null;
            presentedAt = -1;
            actions.End();
            log("stop battle=" + battle + " reason=" + reason);
        }

        internal void Stop(string reason, bool show = true, bool error = false)
        {
            if (!Active) return;
            if (error) NoteFailure(battle);
            Transition(AutoBattleState.Paused, reason);
            if (!show) ClearNotice();
        }

        private void FinishBattle()
        {
            if (battle == null) return; // An unbound stop must survive missing samples.
            retired.Add(battle);
            Transition(AutoBattleState.Off);
            battle = lastPlayerKey = consumedKey = null;
            pending = null;
            submitted = null;
            itemPendingAt = -1;
            if (stopLock == null) acceptStartClickAt = 0;
        }

        private void ClearNotice()
        {
            StopReason = StartHint = stoppedOnKey = null;
            ShowStopCard = false;
            noticeUntil = 0;
        }

        private void ObserveExecution(AutoBattleFrame frame, long now, out bool executed, out bool uncertain,
            out bool item, out bool itemExpired)
        {
            executed = uncertain = false;
            if (frame != null && frame.Battle == battle)
            {
                executed = frame.ManualExecution > lastManualExecution;
                uncertain = frame.UnknownExecution > lastUnknownExecution || frame.LostItem > lastLostItem;
                lastManualExecution = Math.Max(lastManualExecution, frame.ManualExecution);
                lastUnknownExecution = Math.Max(lastUnknownExecution, frame.UnknownExecution);
                lastLostItem = Math.Max(lastLostItem, frame.LostItem);
                // A focus recapture changes seq but not generation/step. Advancing
                // without evidence for the previous player selection is unsafe.
                if (itemPendingAt >= 0 && !frame.ItemPending &&
                    (pending == null || pending.Generation == 0 || frame.AutoGeneration != pending.Generation ||
                        frame.AutoStep != pending.Step))
                    uncertain = true;
                if (executed || uncertain) generation = 0;
                if (frame.Generation > 0)
                {
                    if (generation > 0 && (generation != frame.Generation || step != frame.Step) &&
                        (frame.AutoGeneration != generation || frame.AutoStep != step) && !frame.ItemPending)
                        uncertain = true;
                    generation = frame.Generation;
                    step = frame.Step;
                }
            }
            if (executed || uncertain)
            {
                // The observed action supersedes an unconfirmed command. It can
                // no longer create history or hold a later explicit restart.
                pending = null;
                submitted = null;
            }
            item = frame == null ? itemPendingAt >= 0 : frame.ItemPending;
            if (!item) itemPendingAt = -1;
            else if (itemPendingAt < 0) itemPendingAt = now;
            itemExpired = item && now - itemPendingAt >= NoProgressMs;
        }

        // This is the frame entry point used by the plug-in and the offline input tests.
        internal void Update(AutoBattleFrame frame, Decision decision, AutoBattleControls controls,
            string stop, bool combat, long now, long wallTime, bool connectionStop = false,
            ServiceHeartbeat.Reading connectionReading = default(ServiceHeartbeat.Reading))
        {
            // The edge belongs to the switch the player saw before this sample.
            bool wasArmed = Armed;
            Ready = RevealPanel = false;
            if (wallTime >= outcomeUntil) Outcome = null;
            if (controls.AutoEveryFight && !autoEveryFightEnabled) failedFights = 0;
            if (autoEveryFightEnabled && !controls.AutoEveryFight && State == AutoBattleState.Waiting)
                Transition(AutoBattleState.Off);
            autoEveryFightEnabled = controls.AutoEveryFight;
            if (noticeUntil != 0 && wallTime >= noticeUntil) ClearNotice();

            bool startKey = controls.StartKey && !controls.TriggerChord;
            bool toggle = controls.Focused && (controls.StartKey || controls.TriggerPressed);
            if (!combat) firstAdviceAt = -1;
            bool stale = frame != null && (retired.Contains(frame.Battle) ||
                frame.Terminal != null && frame.Battle != battle);
            bool confirmedEnd = frame != null && AutoBattleFrame.Completed(frame.Terminal);
            bool initializing = !stale && frame != null && (frame.Identity == BattleIdentity.Provisional ||
                frame.Terminal != null && !confirmedEnd);
            bool ignore = stale || initializing || frame != null && frame.Identity == BattleIdentity.Historical;
            bool terminal = !ignore && confirmedEnd;
            bool live = combat && !ignore && !terminal && frame != null && !String.IsNullOrEmpty(frame.Battle) &&
                (frame.Identity == BattleIdentity.Confirmed || frame.Ready || frame.Battle == battle);
            bool next = live && frame.Battle != battle;
            bool enteringAuto = controls.AutoEveryFight && failedFights < 2 &&
                (!combat || State == AutoBattleState.Off || next);
            bool explicitStop = (controls.Focused && controls.StopClick) || (toggle && (wasArmed || Armed || enteringAuto));

            // Record intent before any terminal, lease release or early return.
            if (explicitStop)
            {
                // A terminal is current only with uninterrupted live evidence.
                // After a gap even a nonempty ID may belong to the old mode.
                bool known = live || (terminal && frame.Battle == lastLiveSample);
                stopLock = new StopLock(known ? frame.Battle : null, trackedBattle);
                nextStopNotice = !known && !combat ? -1 : 0;
                if (controls.StopClick) acceptStartClickAt = wallTime + 500;
            }
            lastLiveSample = live ? frame.Battle : null;
            if (stopLock != null && frame != null)
            {
                stopLock.End(frame.EndedBattle);
                if (confirmedEnd) stopLock.End(frame.Battle);
                if (live && stopLock.Enter(frame.Battle))
                {
                    stopLock = null; nextStopNotice = 0;
                    if (State == AutoBattleState.Stopped) Transition(AutoBattleState.Off);
                }
            }
            // A lookup can close the tracked fight's accounting only. Never
            // route it through Tick as the current frame or display its outcome.
            if (frame != null && battle != null)
            {
                var result = frame.Identity == BattleIdentity.Historical && frame.Battle == battle && confirmedEnd
                    ? frame.Terminal : frame.EndedBattle == battle ? frame.EndedTerminal : null;
                if (result != null)
                {
                    ConfirmPending(now);
                    SettleResult(result);
                }
            }
            if (ignore) { frame = null; decision = null; }
            if (terminal)
            {
                outcomeBattle = frame.Battle;
                Outcome = TerminalReason(frame.Terminal);
                outcomeUntil = wallTime + 8000;
                log("terminal battle=" + outcomeBattle + " result=" + Outcome);
                Tick(frame, null, null, now, false);
                FinishBattle();
                return;
            }
            if (live)
            {
                if (battle != null && frame.Battle != battle) FinishBattle();
                TrackBattle(frame);
                if (battle != outcomeBattle) Outcome = null;
            }
            if (stopLock != null)
            {
                string reason = !combat && stopLock.Carried ? UiText.StopNext : ignore ? UiText.StopAwaiting : stopLock.Carried ? UiText.StopHeld : UiText.AutoOff;
                if (explicitStop || State != AutoBattleState.Stopped || StopReason != reason)
                    Transition(AutoBattleState.Stopped, reason);
            }
            if (combat && State == AutoBattleState.Off && controls.AutoEveryFight && failedFights < 2)
                Transition(AutoBattleState.Waiting);
            if (frame != null && frame.Key != null)
            {
                if (StopReason != null && frame.Key != stoppedOnKey) ShowStopCard = false;
                lastPlayerKey = frame.Key;
            }

            if (frame != null && frame.ManualSelection) input.FocusChanged();
            bool allowInput = input.AllowInput(controls.Focused, controls.Switching, controls.NeutralControls, wallTime);
            bool manual = input.Manual(controls);
            bool active = Active;
            bool executed, uncertain, item, itemExpired;
            ObserveExecution(frame, now, out executed, out uncertain, out item, out itemExpired);
            if (explicitStop) return;
            if (executed && State != AutoBattleState.Off && State != AutoBattleState.Stopped)
                Transition(AutoBattleState.TakenOver, UiText.PlayerStopped);
            else if ((Armed || State == AutoBattleState.TakenOver && noticeUntil != 0) && (uncertain || itemExpired))
                Transition(AutoBattleState.Paused, itemExpired ? UiText.ItemMissing : UiText.Uncertain);
            else if (!combat || (initializing && Active))
            {
                // Mode changes release the lease, not the identity or a player veto.
                // Only a terminal or a different live battle retires this identity.
                if (Active)
                {
                    if (controls.AutoEveryFight && !Settling) Transition(AutoBattleState.Waiting);
                    else Stop(UiText.Uncertain);
                }
                return;
            }
            else if (active && allowInput && manual)
            {
                Transition(AutoBattleState.TakenOver, UiText.PlayerStopped);
                noticeUntil = wallTime + 3000;
            }
            if (executed || uncertain || itemExpired)
            {
                if (itemExpired)
                {
                    pending = null;
                    submitted = null;
                    if (startKey && PlayerStopped) StartHint = UiText.ItemWaiting;
                }
                return;
            }
            if (State == AutoBattleState.Waiting)
            {
                if (firstAdviceAt < 0 || item || (frame != null && (frame.ManualSelection || frame.Progress != progress)))
                {
                    firstAdviceAt = now;
                    if (frame != null) progress = frame.Progress;
                }
                else if (now - firstAdviceAt >= AdviceLimitMs)
                {
                    Transition(AutoBattleState.Paused, UiText.Slow);
                    return;
                }
            }
            if (ignore)
            {
                // An out-of-order sample cannot drive a restart or a submission,
                // but a stream of such samples must not freeze the watchdog.
                if (Active && now - progressAt >= NoProgressMs) Stop(UiText.Uncertain);
                return;
            }
            bool waiting = controls.WorkerRestarting || controls.HeartbeatWaiting;
            if (active && stop == null)
            {
                if (!waiting) workerRestartAt = -1;
                else if (controls.WorkerRestarting && workerRestartAt < 0) workerRestartAt = wallTime;
                if (workerRestartAt >= 0 && wallTime - workerRestartAt >= 5000)
                {
                    stop = UiText.ConnectionLost;
                    connectionStop = true;
                }
            }
            if (active && (waiting || item))
            {
                progressAt = now;
                preview = null;
                presentedAt = -1;
            }
            bool dispatch = controls.CanAdvance && !waiting && controls.Focused && allowInput && !item;
            if (Active && (frame == null || frame.Battle == null))
            {
                if (stop != null) Stop(stop, error: connectionStop);
                else if (allowInput) Stop(UiText.Uncertain);
                return;
            }
            Tick(frame, waiting || item ? null : decision, stop, now, dispatch, waiting && stop == null, connectionStop,
                !controls.PanelEnabled);
            if (active && !Active && connectionStop && StopReason == stop)
                log("connection_stop " + connectionReading);
            if (active && State == AutoBattleState.TakenOver) noticeUntil = wallTime + 3000;
            if (Armed && (item || Settling))
                StartHint = item ? UiText.ItemWaiting : UiText.WaitingReceipt;
            else if (StartHint == UiText.ItemWaiting || StartHint == UiText.WaitingReceipt ||
                StartHint == UiText.Settling) StartHint = null;
            if (active || !allowInput || stop != null) return;
            if (item || Settling)
            {
                if (startKey) StartHint = item ? UiText.ItemWaiting : UiText.Settling;
                return;
            }
            if (Armed && frame != null && frame.Blocked == UiText.ManualItem)
            {
                Transition(AutoBattleState.Paused, UiText.ManualItem);
                return;
            }
            bool canStart = dispatch && CanStart(frame, decision);
            Ready = canStart && !Armed && wallTime >= acceptStartClickAt;
            bool startClick = controls.StartClick && Ready;
            if (startKey && !canStart && (controls.AutoEveryFight || State != AutoBattleState.Off) &&
                !controls.GameInput && failedFights < 2)
            {
                stopLock = null; nextStopNotice = 0;
                Transition(AutoBattleState.Waiting);
                return;
            }
            bool automatic = State == AutoBattleState.Waiting && !controls.TriggerHeld && !controls.TriggerPressed;
            if ((!startKey && !startClick && !automatic) || controls.GameInput) return;
            if (canStart && (startKey || startClick)) { stopLock = null; nextStopNotice = 0; }
            if (canStart && Start(frame, decision, now))
            {
                manualRecovery = (startKey || startClick) && failedFights >= 2;
                input.Started(startKey);
                RevealPanel = (startKey || automatic) && !controls.PanelEnabled;
                Ready = false;
            }
            else if (!automatic && StopReason == null)
            {
                StartHint = UiText.Computing;
                noticeUntil = wallTime + 3000;
            }
        }

        private void SettleResult(JObject terminal)
        {
            if (fightRan && (!fightHadError || manualRecovery) && (bool?)terminal["retreated"] != true &&
                ((bool?)terminal["fight_complete"] == true || TerminalReason(terminal) == UiText.Defeat))
                failedFights = 0;
            fightRan = false;
        }

        private void ConfirmPending(long now)
        {
            if (pending == null || !actions.Confirmed(pending, submitted)) return;
            log("confirmed " + Describe(pending, submitted) + " elapsed_ms=" + (now - sentAt));
            if (pending.Battle == trackedBattle)
            {
                if (History.Count == 6) History.RemoveAt(0);
                History.Add(new AutoBattleMove(pending, submitted));
            }
            pending = null;
            submitted = null;
            progressAt = now;
            failures = 0;
        }

        internal void Tick(AutoBattleFrame frame, Decision decision, string stop, long now, bool dispatch = true,
            bool workerGrace = false, bool errorStop = false, bool allowUndisplayed = false)
        {
            if (frame != null && frame.Battle == battle && frame.Terminal != null)
            {
                SettleResult(frame.Terminal);
                Stop(TerminalReason(frame.Terminal), false);
            }
            if (stop != null) Stop(stop, error: errorStop);
            if (Active && (frame == null || frame.Battle != battle ||
                (frame.Stream != null && frame.Stream != stream)))
                Stop(UiText.Uncertain);

            ConfirmPending(now);
            if (pending != null && !workerGrace && now - sentAt >= NoProgressMs)
            {
                log("missing_receipt " + Describe(pending, submitted) + " elapsed_ms=" + (now - sentAt));
                pending = null;
                submitted = null;
                Stop(UiText.NoReceipt, error: true);
            }
            if (!Active) return;
            if (frame.ManualSelection)
            {
                progressAt = now;
                waitingKey = lastBlock = null;
                preview = null;
                presentedAt = -1;
                return;
            }
            if (progress != frame.Progress)
            {
                progress = frame.Progress;
                progressAt = now;
            }
            if (frame.Blocked != lastBlock)
            {
                lastBlock = frame.Blocked;
                blockedAt = now;
            }
            if (lastBlock != null && now - blockedAt >= frame.BlockGraceMs)
            {
                Stop(lastBlock, error: frame.BlockError);
                return;
            }
            if (pending == null && frame.Waiting)
            {
                if (waitingKey != frame.Key)
                {
                    waitingKey = frame.Key;
                    waitingAt = now;
                }
                progressAt = now;
                preview = null;
                presentedAt = -1;
                if (now - waitingAt >= AdviceLimitMs) Stop(UiText.Slow, error: true);
                return;
            }
            waitingKey = null;
            bool validPreview = pending == null && Matches(frame, decision) && frame.Key != consumedKey;
            if (requirePresentation && validPreview) progressAt = now;
            if (pending == null && now - progressAt >= NoProgressMs) { Stop(UiText.Idle, error: true); return; }
            if (!validPreview)
            {
                preview = null;
                presentedAt = -1;
                return;
            }
            if (!SameAction(preview, decision))
            {
                preview = decision;
                previewAt = now;
                presentedAt = -1;
            }
            if (stopLock != null || !dispatch || now < retryAt) return;
            if (requirePresentation && allowUndisplayed && presentedAt < 0) presentedAt = now;
            if (requirePresentation ? presentedAt < 0 || now - presentedAt < DwellMs : now - previewAt < PreviewMs)
                return;

            pending = frame;
            submitted = decision;
            sentAt = now;
            consumedKey = frame.Key;
            string description = Describe(frame, decision);
            log("recommendation " + description);
            var status = actions.Submit(frame, decision);
            log("submission " + description + " status=" + status);

            // Only explicit pre-write refusals may be retried. Any other result needs proof.
            if (status != "illegal_action" && status != "stale_turn" && status != "not_selecting" &&
                status != "expired" && status != "revoked" && status != "player_selected") return;
            pending = null;
            submitted = null;
            consumedKey = null;
            if (status == "player_selected")
            {
                Transition(AutoBattleState.TakenOver, UiText.PlayerStopped);
                return;
            }
            retryAt = now + RetryMs;
            progressAt = now;
            if (++failures >= 2 || status == "revoked") Stop(UiText.NotSent, error: true);
        }

        private static string TerminalReason(JObject terminal)
        {
            if ((bool?)terminal["retreated"] == true) return UiText.Retreated;
            if ((string)terminal["outcome"] == "lost") return UiText.Defeat;
            var actors = terminal["actors"] as JArray;
            if (actors != null && actors.Any(unit => (int?)unit["team"] == 0) &&
                !actors.Any(unit => (int?)unit["team"] == 0 && (bool?)unit["dead"] != true))
                return UiText.Defeat;
            return (bool?)terminal["fight_complete"] == true ? UiText.Victory : UiText.End;
        }

        internal static bool ReceiptMatches(AutoBattleFrame frame, Decision decision, JObject row)
        {
            return row != null && (string)row["status"] == "executed" &&
                (string)row["battle"] == frame.Battle && (long?)row["turn_seq"] == frame.Sequence &&
                (uint?)row["actor"] == decision.Actor && (uint?)row["target"] == decision.Target &&
                (string)row["skill"] == decision.Skill && (string)row["action"] == (decision.Action ?? decision.Skill);
        }

        private static string Describe(AutoBattleFrame frame, Decision decision)
        {
            return "turn=" + frame.Key + " actor=" + decision.Actor + " action=" +
                (decision.Action ?? decision.Skill) + " skill=" + decision.Skill + " target=" + decision.Target;
        }
    }
}
