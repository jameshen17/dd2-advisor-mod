using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        private static JObject Heartbeat(long id, string status = "connected")
        {
            return new JObject { { "version", UiStyle.Version }, { "pulse_ms", id }, { "status", status } };
        }

        private static void TestHeartbeatClock()
        {
            var pulse = new ServiceHeartbeat();
            bool restart, waiting;
            pulse.Observe(Heartbeat(1710000000000), 0, 0);
            pulse.Observe(Heartbeat(1709999940000), 0, 400);
            CheckAuto(pulse.Connection(400, out restart, out waiting) == "connected", "accept a changed stamp after wall clock rollback");
            pulse.Observe(Heartbeat(1710000060000), 0, 800);
            CheckAuto(pulse.Connection(800, out restart, out waiting) == "connected", "accept a changed stamp after a forward clock jump");
            pulse.Observe(Heartbeat(1710000060000), 0, 3799);
            CheckAuto(pulse.Connection(3799, out restart, out waiting) == "connecting" && waiting,
                "successful reread of the same stamp does not extend grace");
            CheckAuto(pulse.Connection(3800, out restart, out waiting) == "disconnected", "disconnect exactly 3 seconds after new pulse");
        }

        private static void TestRestartTimeoutAcrossPulseGap()
        {
            var port = new FakeBattleActions();
            var auto = port.Create();
            var first = AutoFrame();
            var advice = AutoDecision(first);
            var controls = new AutoBattleControls { CanAdvance = true, WorkerRestarting = true };
            auto.Start(first, advice, 0);
            auto.Update(first, null, controls, null, true, 1000, 1000);
            controls.WorkerRestarting = false;
            controls.HeartbeatWaiting = true;
            auto.Update(first, null, controls, null, true, 5900, 5900);
            CheckAuto(auto.Active && port.Writes == 0, "restart grace continues during missed heartbeat");
            auto.Update(first, null, controls, null, true, 6000, 6000);
            CheckAuto(!auto.Active && port.Writes == 0 && port.Log.Exists(row => row.StartsWith("connection_stop ")),
                "missed heartbeat cannot extend restart deadline");
        }

        private static void TestExchangeKeepsRunning()
        {
            var badPath = Path.Combine(Path.GetTempPath(), "dd2-advisor-test:invalid-directory");
            int warnings = 0;
            string message = null;
            using (var notified = new ManualResetEvent(false))
            using (var client = new Client(badPath, warning => {
                message = warning;
                Interlocked.Increment(ref warnings);
                notified.Set();
            }))
            {
                CheckAuto(notified.WaitOne(2000) && message.EndsWith("NotSupportedException"), "unexpected exchange failure logs its type");
                Thread.Sleep(160);
                var thread = (Thread)typeof(Client).GetField("thread", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(client);
                CheckAuto(thread.IsAlive && Volatile.Read(ref warnings) == 1, "exchange keeps retrying without flooding the log");
            }
        }

        private static void TestEvidenceExchange()
        {
            var folder = Path.Combine(Path.GetTempPath(), "dd2-evidence-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                using (var client = new Client(folder, message => { }))
                {
                    var task = client.RequestEvidence(new JObject { { "op", "preview" }, { "battle", "latest" } });
                    var request = Path.Combine(folder, "advisor-evidence.request.json");
                    CheckAuto(SpinWait.SpinUntil(() => File.Exists(request), 2000), "settings preview was not published");
                    var command = JObject.Parse(File.ReadAllText(request));
                    Guid nonce;
                    CheckAuto((string)command["battle"] == "latest" &&
                        Guid.TryParseExact((string)command["id"], "N", out nonce), "preview uses an opaque request identity");
                    var occupied = client.RequestEvidence(new JObject { { "op", "delete" } }).Result;
                    CheckAuto((string)occupied["error"] == "busy", "an in-flight preview cannot be replaced");
                    var response = Path.Combine(folder, "evidence-" + (string)command["id"] + ".result.json");
                    File.Delete(request);
                    var temporary = response + ".tmp";
                    File.WriteAllText(temporary, "{\"ok\":true,\"number\":1,\"ticket\":\"opaque\"}");
                    File.Move(temporary, response);
                    CheckAuto(task.Wait(2000) && (bool)task.Result["ok"] &&
                        (string)task.Result["ticket"] == "opaque", "settings received the response for its own request");
                    CheckAuto(!File.Exists(response), "settings retired its response");
                }
            }
            finally { Directory.Delete(folder, true); }
        }

        private static void TestConnectionStopDiagnostic()
        {
            var pulse = new ServiceHeartbeat();
            var port = new FakeBattleActions();
            var auto = port.Create();
            var first = AutoFrame();
            auto.Start(first, AutoDecision(first), 0);
            pulse.Observe(Heartbeat(10000), 0, 0);
            pulse.Observe(null, 0, 2700, "JsonReaderException");
            bool restart, waiting;
            ServiceHeartbeat.Reading reading;
            CheckAuto(pulse.Connection(3000, out restart, out waiting, out reading) == "disconnected", "failed read keeps last sample for logging");
            var controls = new AutoBattleControls { CanAdvance = true };
            const string stop = "disconnected";
            auto.Update(first, null, controls, stop, true, 3000, 3000, true, reading);
            auto.Update(first, null, controls, stop, true, 3001, 3001, true, reading);
            var diagnostic = port.Log.FindAll(row => row.StartsWith("connection_stop "));
            CheckAuto(diagnostic.Count == 1 &&
                diagnostic[0] == "connection_stop last_status=connected last_version=" + UiStyle.Version + " pulse_age_ms=3000 read_ok=false read_failure=JsonReaderException",
                "a connection stop logs age, status and last read failure exactly once");
        }
    }
}
