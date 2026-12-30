using System;

namespace DD2Advisor
{
    internal sealed class Reducer
    {
        internal const long LeaseMs = 1000;
        private readonly long[] pings = new long[8], sent = new long[8];
        private Decision current;
        private bool closed;
        private long expires, acceptedPing, revision, retryAt, activeJob;
        private int retries;
        private bool timeoutRetried;

        internal readonly string Session;
        internal string Key { get; private set; }
        internal string Selected { get; private set; }
        internal string Fingerprint { get; private set; }
        internal long Epoch { get; private set; }
        internal long Ping { get; private set; }
        internal string Status { get; private set; }
        internal bool Reconnect { get; private set; }

        internal Reducer(string session)
        {
            Session = session;
        }

        internal void Context(string key, string selected, bool reset = false, string fingerprint = null)
        {
            if (!reset && key == Key && fingerprint == Fingerprint)
            {
                Selected = selected;
                return;
            }
            if (key != Key) { retries = 0; timeoutRetried = false; }
            Epoch++;
            Key = key;
            Fingerprint = fingerprint;
            Selected = selected;
            current = null;
            closed = false;
            expires = acceptedPing = revision = retryAt = activeJob = 0;
            Reconnect = false;
            Status = key == null ? null : "waiting";
            Array.Clear(pings, 0, pings.Length);
        }

        internal long Sent(long time)
        {
            int i = (int)(++Ping % pings.Length);
            pings[i] = Ping;
            sent[i] = time;
            return Ping;
        }

        internal void Receive(Decision row, long time, bool legal = true)
        {
            Visible(time);
            if (closed || Key == null || row.Session != Session || row.Epoch != Epoch || row.Key != Key || row.Fingerprint != Fingerprint)
                return;
            int i = (int)(row.Ping % pings.Length);
            if (pings[i] != row.Ping || row.Ping < acceptedPing || time >= sent[i] + LeaseMs)
                return;
            if (row.Job < activeJob) return;
            if (row.Job > activeJob)
            {
                activeJob = row.Job;
                acceptedPing = row.Ping;
                revision = expires = 0;
                current = null;
                Status = "waiting";
            }
            // A newer job invalidates the previous final, but its preview is never actionable.
            if (row.Type == "advice" && row.Revision == 1) return;
            if (row.Type == "pending")
            {
                if (row.Job == 0 && current != null)
                {
                    // Untagged legacy transport cannot prove which later result is fresh.
                    current = null;
                    closed = true;
                    Reconnect = true;
                    Status = "waiting";
                }
                return;
            }
            if (row.Type == "blocked" || row.Type == "revoke")
            {
                current = null;
                closed = true;
                Status = row.Reason ?? "waiting";
                if (row.Type == "revoke" || row.Reason == "worker_unavailable" ||
                    (row.Reason == "timeout" && !timeoutRetried))
                {
                    if (row.Reason == "timeout") timeoutRetried = true;
                    retryAt = time + (500L << Math.Min(retries++, 3));
                }
                return;
            }

            if (row.Type != "advice" || row.Revision < revision) return;
            bool display = legal;
            if (!display)
            {
                if (row.Revision == 2)
                {
                    revision = row.Revision;
                    acceptedPing = row.Ping;
                    current = null;
                    closed = true;
                    Status = "unmapped";
                }
                return;
            }
            if (current != null)
            {
                if (row.Revision < current.Revision) return;
                if (row.Revision == current.Revision &&
                    (row.Skill != current.Skill || row.Actor != current.Actor ||
                     row.Target != current.Target || row.Reason != current.Reason ||
                     row.Action != current.Action || row.IsItem != current.IsItem ||
                     row.Samples != current.Samples || row.Win != current.Win ||
                     row.CleanWin != current.CleanWin || row.AnyDeath != current.AnyDeath ||
                     row.Rounds != current.Rounds || row.Hp != current.Hp || row.Stress != current.Stress ||
                     row.Explanation != current.Explanation || row.ExplanationDetail != current.ExplanationDetail ||
                     row.ActorName != current.ActorName || row.TargetName != current.TargetName ||
                     row.SkillName != current.SkillName || row.AlternateSkill != current.AlternateSkill ||
                     row.AlternateTarget != current.AlternateTarget || row.AlternateWin != current.AlternateWin)) return;
            }
            Status = current != null && (row.Skill != current.Skill || row.Target != current.Target)
                ? "changed" : row.Revision != 1 && Status == "changed" ? "changed" : null;
            acceptedPing = row.Ping;
            revision = row.Revision;
            expires = sent[i] + LeaseMs;
            current = row;
        }

        internal Decision Visible(long time)
        {
            if (retryAt != 0 && time >= retryAt) Reconnect = true;
            if (current != null && time >= expires)
            {
                current = null;
                closed = true;
                Reconnect = true;
                Status = "waiting";
            }
            return current;
        }
    }
}
