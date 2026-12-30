using System;
using System.IO;
using Newtonsoft.Json.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DD2Advisor
{
    internal sealed class SettingsState
    {
        internal bool Panel = true, Marks = true, Details, Contrast;
        internal int Scale = 100;
        internal Corner Position = Corner.TopLeft;
        private const string DefaultMarksKey = "F4";
        internal string[] Keys = { DefaultMarksKey, "F7", "F8", "F11" };
        internal string AutoKey = "F10";
        internal bool AutoItems = true, StartWithGame = true;
        internal bool AutoEveryFight, GuideSeen;
        internal string RecordingMode = "summary";
        internal readonly EvidenceActions Evidence = new EvidenceActions();
        private JObject savedRow;

        internal int AutoDwell = 2;
        internal string Warning;
        internal bool SaveFailed;
        internal long SavedUntil;
        private long due;
        private readonly string path;

        internal SettingsState(string path) { this.path = path; }

        internal void Load()
        {
            if (!File.Exists(path)) return;
            try
            {
                var row = JObject.Parse(File.ReadAllText(path));
                var keys = (string[])row["keys"].ToObject(typeof(string[]));
                var corner = (int)row["position"];
                var scale = (int)row["scale"];
                if ((int)row["version"] != 1 || keys.Length != 4 || corner < 0 || corner > 3 ||
                    scale < 80 || scale > 160 || scale % 5 != 0 ||
                    Array.Exists(keys, key => !Hotkeys.Allowed(key, new string[0], keys)))
                    throw new FormatException();
                bool panel = (bool)row["panel"], marks = (bool)row["marks"];
                bool details = (bool)row["details"], contrast = (bool)row["contrast"];
                string autoKey = (string)row["autoKey"] ?? "F10";
                if (autoKey != "F10" && (!Hotkeys.Bindable(autoKey) || Array.IndexOf(keys, autoKey) >= 0))
                    throw new FormatException();
                bool items = (bool?)row["autoItems"] ?? true;
                bool start = (bool?)row["startWithGame"] ?? true;
                bool every = (bool?)row["autoEveryFight"] ?? false;
                int dwell = (int?)row["autoDwell"] ?? 2;
                string mode = (string)row["recordingMode"] ?? "summary";
                GuideSeen = (bool?)row["guideSeen"] ?? false;
                RecordingMode = mode == "summary" || mode == "detailed" ? mode : "off";
                AutoItems = items; StartWithGame = start; AutoEveryFight = every;
                savedRow = row;
                AutoDwell = dwell == 0 || dwell == 4 ? dwell : 2;
                AutoKey = autoKey;
                Panel = panel; Marks = marks; Details = details; Contrast = contrast;
                Position = (Corner)corner; Scale = scale; Keys = keys;
                if (Keys[0] == "F6")
                {
                    foreach (var key in new[] { DefaultMarksKey, "F3", "F2", "F1", "O" })
                    {
                        if (key == AutoKey || Array.IndexOf(Keys, key) >= 0) continue;
                        Keys[0] = key;
                        row["keys"][0] = key;
                        Write(row, 0);
                        SavedUntil = 0;
                        break;
                    }
                }
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is FormatException ||
                    error is Newtonsoft.Json.JsonException || error is InvalidCastException ||
                    error is ArgumentException || error is NullReferenceException || error is OverflowException)) throw;
                Warning = UiStyle.BadConfig;
            }
        }

        internal void Resize(int value, long now, bool delayed)
        {
            int scale = Math.Max(80, Math.Min(160, (value + 2) / 5 * 5));
            if (scale == Scale) return;
            Scale = scale;
            if (delayed) due = now + UiStyle.SaveDelay;
            else Save(now);
        }

        internal void Reset(long now)
        {
            var standard = new SettingsState(path);
            Panel = standard.Panel; Marks = standard.Marks; Details = standard.Details;
            Contrast = standard.Contrast; Position = standard.Position; Scale = standard.Scale; Keys = standard.Keys;
            AutoKey = standard.AutoKey; AutoItems = standard.AutoItems; StartWithGame = standard.StartWithGame;
            AutoEveryFight = standard.AutoEveryFight;
            AutoDwell = standard.AutoDwell;
            RecordingMode = standard.RecordingMode;
            Evidence.Cancel();
            Save(now);
        }

        internal void Tick(long now) { Evidence.Tick(); if (due != 0 && now >= due) Save(now); }
        internal void Flush(long now) { if (due != 0) Save(now); }

        internal void Save(long now)
        {
            due = 0;
            var row = new JObject {
                { "version", 1 }, { "panel", Panel }, { "marks", Marks }, { "details", Details },
                { "autoKey", AutoKey }, { "autoItems", AutoItems }, { "startWithGame", StartWithGame },
                { "autoEveryFight", AutoEveryFight }, { "guideSeen", GuideSeen },
                { "recordingMode", RecordingMode },
                { "autoDwell", AutoDwell },
                { "contrast", Contrast }, { "position", (int)Position }, { "scale", Scale }, { "keys", new JArray(Keys) }
            };
            if (savedRow != null)
                foreach (var field in savedRow.Properties())
                    if (row[field.Name] == null) row.Add(field.Name, field.Value.DeepClone());
            Write(row, now);
        }

        private void Write(JObject row, long now)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    byte[] data = Encoding.UTF8.GetBytes(row.ToString());
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                Warning = null;
                SaveFailed = false;
                SavedUntil = now + UiStyle.SavedMs;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                Warning = UiText.SaveError + (error is UnauthorizedAccessException ? UiText.Permission : UiText.FileError);
                SaveFailed = true;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    // The launcher supplies an asynchronous bridge. Only opaque handles cross the UI boundary.
    internal sealed class EvidenceActions
    {
        internal Func<JObject, Task<JObject>> Request { get; set; }
        private Task<JObject> pending;
        private string operation, ticket;
        private bool deleting;
        internal string Message { get; private set; }
        internal bool Confirming { get { return deleting || ticket != null; } }
        internal bool Busy { get { return pending != null; } }

        internal void Cancel()
        {
            ticket = null;
            deleting = false;
            Message = null;
            // Ignore a late preview after closing settings. A confirmed write may finish.
            if (operation == "preview" && Busy) operation = null;
        }

        internal void Command(string action)
        {
            if (Busy) return;
            if (action == "cancel") { Cancel(); return; }
            if (action == "delete")
            {
                ticket = null;
                deleting = true;
                Message = UiText.DeleteQuestion;
                return;
            }
            if (action != "preview" && (action != "confirm" || !Confirming)) return;
            operation = action == "preview" ? "preview" : deleting ? "delete" : "write";
            var request = new JObject { { "op", operation } };
            if (operation == "preview") request["battle"] = "latest";
            if (operation == "write") request["ticket"] = ticket;
            ticket = null;
            deleting = false;
            if (Request == null) { Message = UiText.Offline; return; }
            Message = UiText.Busy;
            try
            {
                pending = Request(request);
                if (pending == null) Failed();
            }
            catch (Exception) { Failed(); }
        }

        private void Failed() { Message = UiText.RequestError; }

        internal void Tick()
        {
            if (!Busy || !pending.IsCompleted) return;
            var done = pending;
            pending = null;
            try
            {
                var result = done.GetAwaiter().GetResult();
                if (operation == null) return;
                if (result == null || result["ok"] == null || result["ok"].Type != JTokenType.Boolean || !(bool)result["ok"])
                {
                    if (result != null && (string)result["error"] == "empty") Message = UiText.Empty;
                    else Failed();
                    return;
                }
                if (operation == "preview")
                {
                    var files = result["files"] as JObject;
                    var token = result["ticket"];
                    var number = result["number"];
                    if (files == null || files.Count != 1 || files["battle.json"] == null ||
                        token == null || token.Type != JTokenType.String || String.IsNullOrWhiteSpace((string)token) ||
                        number == null || number.Type != JTokenType.Integer || (int)number <= 0)
                    { Failed(); return; }
                    Message = UiText.Ordinal + (int)number + UiText.Manifest;
                    ticket = (string)token;
                }
                else if (operation == "write")
                    Message = (string)result["location"] == "user_logs"
                        ? UiText.ExportedUserLogs : UiText.Exported;
                else Message = UiText.Deleted;
            }
            catch (Exception) { if (operation != null) Failed(); }
        }
    }
}
