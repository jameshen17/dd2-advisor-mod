using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class ServiceHeartbeat
    {
        private const long FreshMs = 1000;
        private const long DisconnectMs = 3000;

        internal struct Reading
        {
            internal string Status, Version, Failure;
            internal long? AgeMs;
            internal bool ReadOk;

            public override string ToString()
            {
                return "last_status=" + (Status ?? "none") + " last_version=" + (Version ?? "none") + " pulse_age_ms=" +
                    (AgeMs.HasValue ? AgeMs.Value.ToString() : "unknown") +
                    " read_ok=" + (ReadOk ? "true" : "false") + " read_failure=" + (Failure ?? "none");
            }
        }

        private sealed class Sample
        {
            internal string Version, Status, Recording, Failure;
            internal long PulseId, Received, LastLinked = -1;
            internal bool Seen, ReadOk;
        }

        private volatile Sample current;

        // Only the transport thread observes packets. The UI reads one immutable snapshot.
        internal void Observe(JObject row, long modified, long now, string failure = null)
        {
            var previous = current;
            var version = row == null ? null : (string)row["version"];
            var status = row == null ? null : (string)row["status"];
            var pulseId = row == null ? 0 : (long?)row["pulse_ms"] ?? modified;
            bool valid = !string.IsNullOrEmpty(version) &&
                (status == "connected" || status == "connecting" || status == "worker_restarting" || status == "runtime_mismatch");
            if (!valid || previous != null && previous.Status != null && pulseId == previous.PulseId)
            {
                current = new Sample {
                    Version = previous == null ? null : previous.Version,
                    Status = previous == null ? null : previous.Status,
                    Recording = previous == null ? null : previous.Recording,
                    PulseId = previous == null ? 0 : previous.PulseId,
                    Received = previous == null ? 0 : previous.Received,
                    LastLinked = previous == null ? -1 : previous.LastLinked,
                    Seen = valid && previous != null && previous.Seen,
                    ReadOk = valid,
                    Failure = valid ? null : failure ?? (row == null ? "FileMissing" : "InvalidPulse")
                };
                return;
            }

            current = new Sample { Version = version, Status = status, Recording = (string)row["recording"],
                PulseId = pulseId, Received = now, Seen = true, ReadOk = true,
                LastLinked = status == "connected" || status == "worker_restarting"
                    ? now : previous == null ? -1 : previous.LastLinked };
        }

        internal string Connection(long now, out bool restarting, out bool heartbeatWaiting)
        {
            Reading reading;
            return Connection(now, out restarting, out heartbeatWaiting, out reading);
        }

        internal string Connection(long now, out bool restarting, out bool heartbeatWaiting, out Reading reading)
        {
            restarting = heartbeatWaiting = false;
            var pulse = current;
            reading = new Reading {
                Status = pulse == null ? null : pulse.Status,
                Version = pulse == null ? null : pulse.Version,
                AgeMs = pulse == null || pulse.Status == null ? (long?)null : now - pulse.Received,
                ReadOk = pulse != null && pulse.ReadOk,
                Failure = pulse == null ? "NotRead" : pulse.Failure
            };
            if (!reading.AgeMs.HasValue || reading.AgeMs.Value >= DisconnectMs) return "disconnected";
            if (!pulse.Seen || reading.AgeMs.Value > FreshMs || pulse.Status == "connecting")
            {
                heartbeatWaiting = pulse.LastLinked >= 0 && now - pulse.LastLinked < DisconnectMs;
                return heartbeatWaiting || pulse.LastLinked < 0 && pulse.Seen && pulse.Status == "connecting"
                    ? "connecting" : "disconnected";
            }
            return PanelText.ServiceConnection(pulse.Version, pulse.Status, 0, out restarting);
        }

        internal string Recording { get { var pulse = current; return pulse == null ? null : pulse.Recording; } }
    }
}
