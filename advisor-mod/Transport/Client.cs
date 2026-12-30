using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class Client : IDisposable
    {
        private sealed class Context
        {
            internal string Session, Key, Selected, Fingerprint;
            internal long Epoch, Ping;
        }

        private readonly string folder;
        private readonly Thread thread;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Action<string> warn;
        private volatile bool stopped;
        private int evidenceBusy;
        private volatile bool ready;
        private volatile string serviceInstance;
        private volatile Context outgoing;
        private Decision incoming;
        private readonly ServiceHeartbeat heartbeat = new ServiceHeartbeat();

        internal string Connection
        {
            get { bool restarting, waiting; return heartbeat.Connection(clock.ElapsedMilliseconds, out restarting, out waiting); }
        }

        internal string ReadConnection(out bool workerRestarting, out bool heartbeatWaiting, out ServiceHeartbeat.Reading reading)
        {
            return heartbeat.Connection(clock.ElapsedMilliseconds, out workerRestarting, out heartbeatWaiting, out reading);
        }

        internal string Recording
        {
            get
            {
                if (Connection != "connected") return "等待连接";
                var recording = heartbeat.Recording;
                return recording == "active" ? UiStyle.RecordingActive :
                    recording == "error" ? "记录失败" : "未开启";
            }
        }

        internal bool Ready { get { return ready && thread.IsAlive; } }
        internal string ServiceInstance { get { return serviceInstance; } }

        internal Client(string folder, Action<string> warn)
        {
            this.folder = folder;
            this.warn = warn;
            thread = new Thread(Exchange);
            thread.IsBackground = true;
            thread.Name = "DD2 Advisor file exchange";
            thread.Start();
        }

        internal void Send(Reducer state, long ping)
        {
            outgoing = state.Key == null ? null : new Context {
                Session = state.Session, Key = state.Key, Selected = state.Selected, Fingerprint = state.Fingerprint,
                Epoch = state.Epoch, Ping = ping
            };
        }

        internal Decision Take()
        {
            return Interlocked.Exchange(ref incoming, null);
        }

        private void Queue(Decision row, Context context)
        {
            if (row.Session != context.Session || row.Epoch != context.Epoch || row.Key != context.Key || row.Fingerprint != context.Fingerprint) return;
            if (row.Type == "context" || (row.Stage == "initial" && row.Reason != "policy")) return;
            Decision queued;
            do
            {
                queued = Interlocked.CompareExchange(ref incoming, null, null);
                if (Decision.KeepQueued(queued, row)) return;
            } while (Interlocked.CompareExchange(ref incoming, row, queued) != queued);
        }

        private void Exchange()
        {
            string contextFile = null;
            Context last = null;
            string owned = null;
            DateTime lastWrite = DateTime.MinValue;
            string lastResultFile = null;
            long nextServiceCheck = 0, nextWarningAt = 0;

            while (!stopped)
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    ready = true;
                    long now = clock.ElapsedMilliseconds;
                    if (now >= nextServiceCheck)
                    {
                        nextServiceCheck = now + 250;
                        ReadService();
                    }
                    var next = outgoing;
                    if (next != last)
                    {
                        if (next == null)
                        {
                            RetireContext(contextFile, owned);
                            owned = null;
                        }
                        else
                        {
                            var row = new JObject {
                                { "v", 1 }, { "type", "context" }, { "session", next.Session },
                                { "epoch", next.Epoch }, { "key", next.Key }, { "ping", next.Ping },
                                { "selected", next.Selected }
                            };
                            if (next.Fingerprint != null) row["fingerprint"] = next.Fingerprint;
                            var serialized = row.ToString(Formatting.None);
                            var temp = Path.Combine(folder, ".dd2-advisor-" + Guid.NewGuid().ToString("N") + ".tmp");
                            bool ownsTemp = false;
                            try
                            {
                                using (var sink = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                                {
                                    ownsTemp = true;
                                    using (var writer = new StreamWriter(sink, new UTF8Encoding(false)))
                                        writer.Write(serialized);
                                }
                                var replacement = Path.Combine(folder, "context-" + Guid.NewGuid().ToString("N") + ".json");
                                File.Move(temp, replacement);
                                string previous = contextFile, previousPayload = owned;
                                contextFile = replacement;
                                owned = serialized;
                                try { RetireContext(previous, previousPayload); }
                                catch (IOException) { } // An older context is ignored once a fresh one is present.
                            }
                            finally { if (ownsTemp) File.Delete(temp); }
                        }
                        last = next;
                    }
                    if (next != null)
                    {
                        string resultFile = null;
                        var timestamp = DateTime.MinValue;
                        foreach (var candidate in Directory.EnumerateFiles(folder, "advice-*.json"))
                        {
                            Guid nonce;
                            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(candidate).Substring(7), "N", out nonce))
                                continue;
                            var updated = File.GetLastWriteTimeUtc(candidate);
                            if (updated <= timestamp) continue;
                            resultFile = candidate;
                            timestamp = updated;
                        }
                        if (resultFile == null || (lastWrite == timestamp && lastResultFile == resultFile))
                        { Thread.Sleep(40); continue; }
                        using (var stream = new FileStream(resultFile, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete))
                        {
                            if (stream.Length > Decision.MaxBytes) throw new FormatException("packet");
                            using (var reader = new BinaryReader(stream))
                                Queue(Decision.Decode(reader.ReadBytes((int)stream.Length)), next);
                        }
                        lastWrite = timestamp;
                        lastResultFile = resultFile;
                    }
                }
                catch (Exception ex)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (!ExpectedReadError(ex) && now >= nextWarningAt)
                    {
                        nextWarningAt = now + 30000;
                        warn("Advisor file exchange will retry after " + ex.GetType().Name);
                    }
                }
                Thread.Sleep(40);
            }
            try
            {
                RetireContext(contextFile, owned);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool ExpectedReadError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is FormatException ||
                ex is JsonException || ex is OverflowException || ex is ArgumentException;
        }

        private void ReadService()
        {
            JObject row = null;
            DateTime updated = DateTime.MinValue;
            try
            {
                string latest = null;
                foreach (var path in Directory.EnumerateFiles(folder, "service-*.json"))
                {
                    Guid nonce;
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path).Substring(8), "N", out nonce))
                        continue;
                    var timestamp = File.GetLastWriteTimeUtc(path);
                    if (timestamp <= updated) continue;
                    latest = path;
                    updated = timestamp;
                }
                if (latest != null)
                    using (var stream = new FileStream(latest, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        if (stream.Length > 1024) throw new FormatException("service pulse");
                        var payload = reader.ReadToEnd();
                        if (String.IsNullOrWhiteSpace(payload))
                        {
                            heartbeat.Observe(null, 0, clock.ElapsedMilliseconds, "EmptyPulse");
                            return;
                        }
                        row = JObject.Parse(payload);
                        if ((string)row["status"] == "connected") serviceInstance = latest;
                    }
                heartbeat.Observe(row, updated.Ticks, clock.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                heartbeat.Observe(null, 0, clock.ElapsedMilliseconds, ex.GetType().Name);
                if (!ExpectedReadError(ex) && !(ex is InvalidCastException)) throw;
            }
        }

        private static void RetireContext(string context, string owned)
        {
            if (owned == null || !File.Exists(context)) return;
            var isolated = context + "." + Guid.NewGuid().ToString("N") + ".old";
            File.Move(context, isolated);
            bool ours = false;
            try
            {
                ours = File.ReadAllText(isolated) == owned;
                if (ours) File.Delete(isolated);
            }
            finally
            {
                if (!ours && File.Exists(isolated)) File.Move(isolated, context);
            }
        }

        internal Task<JObject> RequestEvidence(JObject command)
        {
            if (stopped || Interlocked.CompareExchange(ref evidenceBusy, 1, 0) != 0)
                return Task.FromResult(EvidenceError("busy"));
            return Task.Factory.StartNew(() => ExchangeEvidence(command), CancellationToken.None,
                TaskCreationOptions.None, TaskScheduler.Default);
        }

        private static JObject EvidenceError(string code)
        {
            return new JObject { { "ok", false }, { "error", code } };
        }

        private static void DeleteEvidenceFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private JObject ExchangeEvidence(JObject command)
        {
            string id = Guid.NewGuid().ToString("N");
            string request = Path.Combine(folder, "advisor-evidence.request.json");
            string temporary = Path.Combine(folder, "evidence-" + id + ".tmp");
            string response = Path.Combine(folder, "evidence-" + id + ".result.json");
            bool published = false;
            try
            {
                var payload = new JObject(command);
                payload["id"] = id;
                var elapsed = Stopwatch.StartNew();
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
                    writer.Write(payload.ToString(Formatting.None));
                if (stopped) return EvidenceError("offline");
                File.Move(temporary, request);
                published = true;
                while (!stopped && elapsed.ElapsedMilliseconds < 8000)
                {
                    if (File.Exists(response))
                    {
                        using (var file = new FileStream(response, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete))
                        {
                            if (file.Length > 8192) return EvidenceError("invalid");
                            using (var reader = new StreamReader(file, Encoding.UTF8))
                                return JObject.Parse(reader.ReadToEnd());
                        }
                    }
                    Thread.Sleep(50);
                }
                return EvidenceError(stopped ? "offline" : "timeout");
            }
            catch (IOException) { return EvidenceError("io"); }
            catch (UnauthorizedAccessException) { return EvidenceError("io"); }
            catch (JsonException) { return EvidenceError("invalid"); }
            finally
            {
                if (published) DeleteEvidenceFile(request);
                DeleteEvidenceFile(temporary);
                DeleteEvidenceFile(response);
                Interlocked.Exchange(ref evidenceBusy, 0);
            }
        }

        public void Dispose()
        {
            outgoing = null;
            stopped = true;
            thread.Join(250);
        }
    }
}
