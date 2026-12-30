using System;
using System.IO;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        public static void Main(string[] args)
        {
            try
            {
                Protocol(Path.Combine(args[0], "protocol.jsonl"));
                MoreTests(args[0]);
                ObserveSelections();
                PanelConnection();
                ModalScopeAndBindings();
                TestExchangeKeepsRunning();
                TestEvidenceExchange();
                TestReservedKeyNotice();
                OnlyBattleReads();
            TestMailboxRecovery();
                TestAutoBattle();
                TestAutoStart();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
                Environment.ExitCode = 1;
            }
        }

        private static void TestMailboxRecovery()
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var claim = Path.Combine(folder, "advisor-journal.processing.json");
                var context = Path.Combine(folder, "advisor-context.processing.json");
                var other = Path.Combine(folder, "other.processing.json");
                File.WriteAllText(claim, "{\"operation\":\"battle_journal\",\"expires_at_ms\":1,\"id\":\"" +
                    Guid.NewGuid().ToString("N") + "\"}");
                File.WriteAllText(context, "player file");
                File.Copy(claim, other);
                var recover = typeof(NativeRequestPolicy).GetMethod("RecoverClaims",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                if (recover == null) throw new Exception("Missing claim recovery");
                recover.Invoke(null, new object[] { folder });
                Check(!File.Exists(claim) && File.Exists(context) && File.Exists(other), "remove only expired owned claims");
            }
            finally { Directory.Delete(folder, true); }
        }

        private static void OnlyBattleReads()
        {
            foreach (string mailbox in new[] { "advisor-context", "advisor-journal", "unknown", null })
                foreach (string operation in new[] { "combat_context", "battle_journal", "submit", "", null })
                {
                    bool allowed = mailbox == "advisor-context" && operation == "combat_context"
                        || mailbox == "advisor-journal" && operation == "battle_journal";
                    if (NativeRequestPolicy.CanRead(mailbox, operation) != allowed)
                        throw new Exception("Unexpected read permission: " + mailbox + "/" + operation);
                }
        }

        private static void ModalScopeAndBindings()
        {
            var gate = new ModalOwnership();
            if (gate.IsOpen) throw new Exception("Game input must start enabled.");
            var first = gate.Acquire();
            if (!gate.IsOpen) throw new Exception("Modal capture must block game input.");
            first.Dispose();
            if (gate.IsOpen) throw new Exception("Closing the modal must restore game input.");
            using (gate.Acquire())
            {
                first.Dispose();
                if (!gate.IsOpen) throw new Exception("An old lease cannot release a new modal.");
            }
            var keys = new[] { "F6", "F7", "F8", "F11" };
            var occupied = new[] { "F4" };
            if (Hotkeys.RebindError("F7", occupied, keys, 0, false) != "advisor_key" ||
                Hotkeys.RebindError("F4", occupied, keys, 0, false) != "game_key" ||
                Hotkeys.RebindError("R", occupied, keys, 0, true) != "game_key" ||
                Hotkeys.RebindError("Escape", occupied, keys, 0, false) != "unsupported_key" ||
                Hotkeys.RebindError("Alpha2", occupied, keys, 0, false) != null)
                throw new Exception("A binding must pass game, reserved and Advisor conflict checks.");
        }

        private static void PanelConnection()
        {
            var live = PanelText.Connection(UiStyle.Version, "connected", 0.1);
            var absent = PanelText.Connection(UiStyle.Version, "connected", 2);
            if (live != "connected" || absent != "disconnected" ||
                PanelText.Connection("0.1.6", "connected", 0.1) != "service_version" ||
                PanelText.Connection(UiStyle.Version, "connecting", 0.1) != "connecting")
                throw new Exception("Connection must depend on a fresh compatible service pulse.");
            if (PanelText.Status(live, null, false, false, null) != "connected" ||
                PanelText.Status(live, null, true, false, null) != "waiting_turn" ||
                PanelText.Status(live, null, true, true, null) != "waiting" ||
                PanelText.Status(absent, null, true, true, null) != "disconnected" ||
                PanelText.Status(live, "probe_binding", true, true, null) != "probe_binding")
                throw new Exception("Panel state must follow combat availability and connection.");
            if (!PanelText.Reason("connected").Contains("已就绪") ||
                !PanelText.Reason("connecting").Contains("连接中") ||
                !PanelText.Reason("disconnected").Contains("连接断开") ||
                !PanelText.Reason("runtime_mismatch").Contains("模组文件") ||
                PanelText.Reason("panel_closed") != "面板已隐藏，按 F8 显示")
                throw new Exception("Connection and toggle text must explain the current state.");
            if (!PanelText.KeepPanel(true, 0, 20) || !PanelText.KeepPanel(false, 30, 20) ||
                PanelText.KeepPanel(false, 20, 20))
                throw new Exception("A closed panel must show only its brief toggle hint.");
        }

        private static void ObserveSelections()
        {
            if (!NativeRequestPolicy.SupportsForcedSkill("failure_ult_hwm", 1, 22, 11) ||
                !NativeRequestPolicy.SupportsForcedSkill("failure_ult_abm_beast", 1, 22, 11) ||
                NativeRequestPolicy.SupportsForcedSkill("failure_ult_unknown", 1, 22, 11) ||
                NativeRequestPolicy.SupportsForcedSkill("failure_ult_hwm", 2, 22, 11) ||
                NativeRequestPolicy.SupportsForcedSkill("repair", 1, 22, 11))
                throw new Exception("Forced skills must be recognized and be the sole native option.");
            var frame = Newtonsoft.Json.Linq.JObject.Parse(
                "{\"kind\":\"state\",\"battle\":\"one\",\"seq\":16,\"actor\":11,\"round\":2}");
            var receipt = Newtonsoft.Json.Linq.JObject.Parse(
                "{\"turn_seq\":16,\"actor\":11,\"skill\":\"strike\",\"target\":22}");
            var observed = NativeObservedSelection.Match(frame, receipt, null);
            if (observed == null || (int)observed["round"] != 2 || (uint)observed["target"] != 22)
                throw new Exception("A hand-selected action must match its captured turn.");
            if (NativeObservedSelection.Match(frame, receipt, receipt) != null)
                throw new Exception("Repeated probe receipts cannot produce duplicate selections.");
            frame["seq"] = 17;
            if (NativeObservedSelection.Match(frame, receipt, null) != null)
                throw new Exception("A stale selection must not attach to the current turn.");
        }

        static partial void MoreTests(string fixtures);
    }
}
