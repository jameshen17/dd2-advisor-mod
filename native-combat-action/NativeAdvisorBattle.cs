using System;
using System.Threading;
using Assets.Code.Actor;
using Assets.Code.Combat;
using Assets.Code.Game;
using Assets.Code.UI.Screens;
using DD2ProbeContract;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed partial class NativeCombatAction
{
    private Guid advisorLease;
    private string advisorBattle, advisorStream;
    private string observedAdvisorBattle, observedAdvisorStream;
    private BattleStateMachine advisorMachine;
    private int advisorScene, advisorThread;

    private string writerBattle;

    private static long NowMs()
    {
        return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
    }

    // Detect competing input before processing the next request.
    // Keep the lockout for this battle, including after a lease is released.
    private bool DetectWriter()
    {
        var id = (string)probeBattle.GetValue(probe);
        if (id == null) return false;
        if (writerBattle != id && !SubmissionFence.Conflict(folder)) return false;
        writerBattle = id;
        if (advisorLease != Guid.Empty) EndAdvisorBattle(advisorLease);
        return true;
    }

    private bool CanWrite(bool advisor)
    {
        if (Thread.CurrentThread.ManagedThreadId != advisorThread || !compatibility.Poll() ||
            !CompatibilityReady || ActionFailure != null || !TurnGuard.Screen()) return false;
        return HasSubmissionPermit(advisor);
    }

    private bool HasAdvisorLease()
    {
        return advisorLease != Guid.Empty && !DetectWriter() &&
            advisorScene == SceneManager.GetActiveScene().handle &&
            ReferenceEquals(advisorMachine, machine.GetValue(probe)) &&
            advisorBattle == (string)probeBattle.GetValue(probe);
    }

    private bool AdvisorScreen
    {
        get { return JournalReady && AdvisorExclusive && TurnGuard.ReadableScreen(); }
    }

    // Exit alone does not prove completion. Only a result can
    // certify an end, whether it is current, looked up or attached to a new ID.
    private static JObject AdvisorResult(JObject terminal)
    {
        if (terminal == null || ((bool?)terminal["fight_complete"] != true &&
            (bool?)terminal["retreated"] != true && (string)terminal["outcome"] != "lost")) return null;
        return new JObject { { "outcome", terminal["outcome"] }, { "fight_complete", terminal["fight_complete"] },
            { "retreated", terminal["retreated"] } };
    }

    public JObject ReadAdvisorBattle()
    {
        if (Thread.CurrentThread.ManagedThreadId != advisorThread || !compatibility.Poll() || !CompatibilityReady) return null;
        BattleJournal journal;
        var id = (string)probeBattle.GetValue(probe);
        var row = frame.GetValue(probe) as JObject;
        var stream = row == null ? null : (string)row["stream"];
        // A lookup is evidence about the previous journal only. Never represent
        // it as a current terminal when the live probe has no battle identity.
        var previous = advisorBattle ?? observedAdvisorBattle;
        var previousResult = previous != null && previous != id && journals.TryGetValue(previous, out journal)
            ? AdvisorResult(journal.Terminal) : null;
        var ended = previousResult == null ? null : previous;
        var terminalId = String.IsNullOrEmpty(id) ? previous : id;
        if (terminalId != null && journals.TryGetValue(terminalId, out journal) && journal.Terminal != null)
        {
            var result = AdvisorResult(journal.Terminal);
            return new JObject { { "battle", terminalId }, { "ended_battle", ended }, { "ended_terminal", previousResult },
                { "identity", result == null ? "provisional" : terminalId == id ? "terminal" : "historical" },
                { "player", false }, { "stream", terminalId == observedAdvisorBattle ? observedAdvisorStream : stream },
                { "terminal", result } };
        }
        // During initialization currentFrame can still be the previous battle_end.
        // Confirm only a matching selection, then keep that identity while inactive.
        if (String.IsNullOrEmpty(id) || !AdvisorScreen) return null;
        if (row == null || (string)row["battle"] != id || (string)row["kind"] == "battle_end" ||
            id != observedAdvisorBattle && ((string)row["kind"] != "state" ||
                ((long?)row["seq"] ?? 0) <= 0 || ((long?)row["action_generation"] ?? 0) <= 0))
            return new JObject { { "battle", id }, { "identity", "provisional" }, { "player", false },
                { "ended_battle", ended }, { "ended_terminal", previousResult } };
        var battleMachine = machine.GetValue(probe) as BattleStateMachine;
        if (battleMachine == null) return null;
        journal = CurrentJournal();
        if (journal == null || journal.Terminal != null) return null;
        ReadExecution(journal);
        var order = BattleOrderField.GetValue(battleMachine) as BattleTurnOrder;
        var current = order == null ? null : order.GetCurrentActor();
        observedAdvisorBattle = id;
        observedAdvisorStream = stream;
        bool selectingTurn = battleMachine.GetState() == BattleState.IN_TURN_SELECT &&
            current != null && !current.GetIsSelectionComplete();
        bool itemPending = (bool)probeItemPending.GetValue(probe, null);
        bool player = selectingTurn && current.TeamIndex == 0 && !itemPending;
        // Leave the boss duel selection to the player.
        bool faceFailure = selectingTurn && order.GetCurrentTurnType() == BattleTurnType.END_ROUND &&
            current.TeamIndex == 1 && current.ActorDataId == "boss_body_phase3" &&
            current.GetSelectedSkillId() == "god_face_your_failure" &&
            current.Controller != null && current.Controller.GetIsInputValid();
        return new JObject {
            { "battle", id }, { "identity", "confirmed" }, { "ended_battle", ended }, { "ended_terminal", previousResult },
            { "stream", stream },
            { "player", player },
            { "face_failure", faceFailure },
            { "progress", journal.Sequence }, { "manual_execution", journal.ManualExecution },
            { "unknown_execution", journal.UnknownExecution }, { "item_pending", itemPending },
            { "lost_item_turn", (long)probeLostItem.GetValue(probe, null) },
            { "generation", row?["action_generation"] }, { "step", row?["action_step"] },
            { "auto_generation", journal.LastAction?["action_generation"] },
            { "auto_step", journal.LastAction?["action_step"] },
            { "selecting", (bool)selecting.GetValue(probe) }
        };
    }

    public bool BeginAdvisorBattle(Guid lease, string battle, string stream)
    {
        if (Thread.CurrentThread.ManagedThreadId != advisorThread || !compatibility.Poll() || !CompatibilityReady ||
            ActionFailure != null || DetectWriter() || advisorLease != Guid.Empty || lease == Guid.Empty || !TurnGuard.Screen() ||
            String.IsNullOrEmpty(battle) || String.IsNullOrEmpty(stream)) return false;
        var state = ReadAdvisorBattle();
        if (state == null || (string)state["battle"] != battle || (string)state["stream"] != stream ||
            (bool?)state["player"] != true || (bool?)state["selecting"] != true) return false;
        var current = actor.GetValue(probe) as ActorInstance;
        if (!live.Current(machine.GetValue(probe) as BattleStateMachine, current, frame.GetValue(probe) as JObject) ||
            !String.IsNullOrEmpty(current.GetSelectedSkillId())) return false;
        advisorLease = lease;
        advisorBattle = battle;
        advisorStream = stream;
        advisorMachine = machine.GetValue(probe) as BattleStateMachine;
        advisorScene = SceneManager.GetActiveScene().handle;
        return true;
    }

    public void EndAdvisorBattle(Guid lease)
    {
        if (Thread.CurrentThread.ManagedThreadId != advisorThread || lease != advisorLease) return;
        advisorLease = Guid.Empty;
        advisorBattle = advisorStream = null;
        advisorMachine = null;
    }

    public string SubmitAdvisorAction(Guid lease, JObject request)
    {
        if (Thread.CurrentThread.ManagedThreadId != advisorThread || lease == Guid.Empty ||
            lease != advisorLease) return "revoked";
        if (!CanWrite(true))
        {
            EndAdvisorBattle(lease);
            return "revoked";
        }
        var state = ReadAdvisorBattle();
        if (state == null || state["terminal"] != null || (string)state["battle"] != advisorBattle ||
            (string)state["stream"] != advisorStream || advisorMachine != machine.GetValue(probe) as BattleStateMachine ||
            advisorScene != SceneManager.GetActiveScene().handle)
        {
            EndAdvisorBattle(lease);
            return "revoked";
        }
        if ((string)request["battle"] != advisorBattle || (string)request["stream"] != advisorStream ||
            (bool?)state["player"] != true || Time.timeScale <= 0f || request["displayed_skill"] == null) return "stale_turn";

        string skill;
        var result = Execute(request, out skill);
        if (result == "revoked" || result == "player_selected") EndAdvisorBattle(lease);
        return result;
    }

    public JObject ReadAdvisorReceipt(string battle)
    {
        if (Thread.CurrentThread.ManagedThreadId != advisorThread || !compatibility.Poll() || !CompatibilityReady || String.IsNullOrEmpty(battle))
            return null;
        BattleJournal journal;
        if (!journals.TryGetValue(battle, out journal)) return null;
        if (battle == activeBattleId && battle == (string)probeBattle.GetValue(probe) && journal.Terminal == null) ReadExecution(journal);
        return journal.LastAction == null ? null : (JObject)journal.LastAction.DeepClone();
    }
}
