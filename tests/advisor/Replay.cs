using System.Text;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        static partial void MoreTests(string fixtures)
        {
            for (int i = 0; i < 100; i++) VerifyOrdering();
            ReviewRegressions();
            PendingSupersedesFinal();
            AdditionalTests(fixtures);
        }

        static partial void AdditionalTests(string fixtures);

        internal static Decision Message(Reducer r, long ping, int rev, string type = "advice",
            string skill = "skill_x", string reason = "reviewed", long job = 0)
        {
            var row = new JObject {
                { "v", 1 }, { "type", type }, { "session", r.Session }, { "epoch", r.Epoch },
                { "key", r.Key }, { "ping", ping }, { "rev", rev }, { "stage", rev == 1 ? "initial" : "final" },
                { "actor", 12 }, { "target", rev + 30 }, { "skill", skill }, { "reason", reason }
            };
            if (job != 0) row.Add("job", job);
            return Decision.Decode(Encoding.UTF8.GetBytes(row.ToString()));
        }

        private static void PendingSupersedesFinal()
        {
            var r = new Reducer("test");
            r.Context("A", "");
            r.Receive(Message(r, r.Sent(50000), 2, job: 10), 50001);
            Check(r.Visible(50001) != null, "previous final visible");
            var ping = r.Sent(50250);
            var pending = Message(r, ping, 2, "pending", job: 20);
            Check(Decision.KeepQueued(pending, Message(r, ping, 2, job: 10)),
                "late result cannot displace pending before the UI consumes it");
            Check(!Decision.KeepQueued(pending, Message(r, ping, 2, job: 20)),
                "new final can replace its queued pending");
            r.Receive(pending, 50260);
            Check(r.Visible(50260) == null && PanelText.Format(null, r.Status) == "计算中…",
                "new pending clears previous advice during its lease");
            r.Receive(Message(r, ping, 2, job: 10), 50261);
            Check(r.Visible(50261) == null, "retired final stays hidden");
            for (long time = 50500; time <= 100500; time += 250)
            {
                ping = r.Sent(time);
                r.Receive(Message(r, ping, 2, "pending", job: 20), time + 1);
                Check(r.Visible(time + 1) == null && !r.Reconnect, "long wait does not restart the job");
            }
            var final = Message(r, ping, 2, skill: "skill_y", job: 20);
            r.Receive(final, 100510);
            r.Receive(Message(r, ping, 2, "pending", job: 20), 100520);
            r.Receive(Message(r, ping, 2, "revoke", job: 10), 100530);
            Check(r.Visible(100530) == final, "same-job pending and retired revocation ignored");
            var direct = Message(r, r.Sent(100750), 2, skill: "skill_z", job: 30);
            r.Receive(direct, 100751);
            Check(r.Visible(100751) == direct, "a fast new final may supersede without an observed pending");

            r.Context("B", "");
            ping = r.Sent(101000);
            r.Receive(Message(r, ping, 2), 101001);
            r.Receive(Message(r, ping, 2, "pending"), 101002);
            r.Receive(Message(r, ping, 2), 101003);
            Check(r.Visible(101003) == null && r.Reconnect, "legacy pending also clears the old result");
        }

        private static void ReviewRegressions()
        {
            var failed = new System.Collections.Generic.List<string>();
            var r = new Reducer("test");
            r.Context("A", "skill_x");
            var ping = r.Sent(0);
            var initial = Message(r, ping, 1);
            r.Receive(initial, 1);
            if (r.Visible(1) != null) failed.Add("initial must not highlight");
            r.Receive(Message(r, ping, 2, skill: "skill_y"), 2);
            if (r.Visible(2) == null || r.Visible(2).Skill != "skill_y")
                failed.Add("03: show a valid recommendation when another skill is selected");
            long epoch = r.Epoch;
            r.Context("A", "skill_z");
            if (r.Epoch != epoch || r.Visible(2) == null || r.Visible(2).Skill != "skill_y")
                failed.Add("03: changing the selected skill cleared the current recommendation");
            r.Receive(initial, 3);
            if (r.Visible(3) == null || r.Visible(3).Revision != 2) failed.Add("03: delayed initial restored");
            r.Context("B", "");
            if (r.Visible(4) != null) failed.Add("03: previous turn recommendation survived");
            ping = r.Sent(5);
            r.Receive(Message(r, ping, 1), 6);
            r.Receive(Message(r, ping, 2), 7, false);
            if (r.Visible(7) != null) failed.Add("03: illegal final does not revoke initial");
            r.Context("C", "");
            r.Receive(Message(r, r.Sent(10), 2, "blocked", reason: "timeout"), 11);
            r.Visible(12);
            if (r.Reconnect) failed.Add("04: retry needs backoff");
            r.Visible(5011);
            if (!r.Reconnect) failed.Add("04: no later retry after timeout");
            var bounds = Layout.Panel(new Bounds2(0, 0, 1280, 720), Corner.TopRight, 160,
                164, new Bounds2[0]);
            if (bounds.Height < 180) failed.Add("09: fixed layout clips measured 164px body with padding");
            Check(failed.Count == 0, string.Join("; ", failed.ToArray()));
        }

        private static void VerifyOrdering()
        {
            var r = new Reducer("test");
            r.Context("A", "");
            var ping = r.Sent(0);
            Decision initial = Message(r, ping, 1), final = Message(r, ping, 2);
            r.Receive(initial, 1);
            r.Receive(final, 2);
            r.Receive(initial, 3);
            Check(r.Visible(3) == final && r.Status == null, "initial cannot change a final");
            r.Context(null, null);
            Check(r.Visible(3) == null, "pause");
            r.Context("B", "");
            r.Context("A", "");
            r.Receive(final, 4);
            Check(r.Visible(4) == null, "A-B-A");
            ping = r.Sent(4);
            final = Message(r, ping, 2);
            r.Receive(final, 5);
            Check(r.Visible(1003) == final && r.Visible(1004) == null && r.Reconnect, "expiry");
            r.Receive(final, 1005);
            Check(r.Visible(1005) == null, "no resurrection");
            r.Context("A", "", true);
            ping = r.Sent(1006);
            r.Receive(Message(r, ping, 2, "revoke"), 1007);
            r.Receive(Message(r, ping, 2), 1008);
            Check(r.Visible(1008) == null, "revoked");
        }
    }
}
