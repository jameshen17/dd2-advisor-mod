using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class AdvisorAutoStart
    {
        // One initial start and at most three retries per recovery period.
        private static readonly long[] RetryDelay = { 1000, 2000, 4000 };
        private const long MaxOccupiedDelayMs = 60000;
        private const long StableConnectionMs = 600000;
        private readonly Func<int> launch;
        private readonly Action<string> warn;
        private const int Running = Int32.MinValue, Idle = Int32.MaxValue;
        private int result = Idle, attempts;
        private long retryAt, connectedSince = -1, occupiedDelay;
        private bool wasEnabled;
        internal string Status { get; private set; }
        internal volatile string Failure;

        internal AdvisorAutoStart(Func<int> launch, Action<string> warn)
        {
            this.launch = launch;
            this.warn = warn;
        }

        internal void Update(long now, bool enabled, string connection)
        {
            int previous = Volatile.Read(ref result);
            if (previous != Running && previous != Idle)
            {
                Volatile.Write(ref result, Idle);
                if (previous == 10)
                {
                    attempts = Math.Max(0, attempts - 1);
                    occupiedDelay = occupiedDelay == 0 ? RetryDelay[0] : Math.Min(occupiedDelay * 2, MaxOccupiedDelayMs);
                    retryAt = now + occupiedDelay;
                }
                else
                {
                    occupiedDelay = 0;
                    if (attempts > 0 && attempts <= RetryDelay.Length)
                        retryAt = now + RetryDelay[attempts - 1];
                }
                if (previous != 0 && previous != 10)
                    warn("Advisor launcher exited with code " + previous);
            }
            if (enabled && !wasEnabled) ResetBudget();
            wasEnabled = enabled;
            if (enabled && connection == "connected")
            {
                if (connectedSince < 0) connectedSince = now;
                if (now - connectedSince >= StableConnectionMs) ResetBudget();
            }
            else connectedSince = -1;
            Status = null;
            if (Failure != null || !enabled || connection == "connected" ||
                connection == "runtime_mismatch" || connection == "service_version") return;
            if (previous == Running || connection == "connecting" || now < retryAt)
            {
                Status = "auto_starting";
                return;
            }
            if (attempts > RetryDelay.Length)
            {
                Status = "auto_start_failed";
                return;
            }
            Status = "auto_starting";
            attempts++;
            Volatile.Write(ref result, Running);
            new Thread(() => {
                int exit = -1;
                try
                {
                    exit = launch();
                    if (exit == 2) Failure = UiText.PatchMismatch;
                    if (exit == 4) Failure = UiText.Redirected;
                }
                catch (InvalidDataException error) { Failure = error.Message; }
                catch (PathTooLongException) { Failure = "游戏路径过长，请移至较短的 Steam 库"; }
                catch (UnauthorizedAccessException) { Failure = "读取受限，请检查顾问目录权限和防护历史"; }
                catch (FileNotFoundException) { Failure = "缺少运行文件，请检查防护历史并重新解压"; }
                catch (Exception error) { warn("Advisor launcher: " + error.GetType().Name); }
                finally { Volatile.Write(ref result, exit); }
            }) { IsBackground = true, Name = "DD2 Advisor launcher" }.Start();
        }

        private void ResetBudget()
        {
            attempts = 0;
            retryAt = 0;
            occupiedDelay = 0;
        }

        [DllImport("kernel32.dll")]
        private static extern bool PeekNamedPipe(SafeFileHandle pipe, IntPtr buffer, int size,
            IntPtr read, out int available, IntPtr remaining);

        [DllImport("kernel32.dll")]
        private static extern bool ReadFile(SafeFileHandle pipe, [Out] byte[] buffer, int size,
            out int read, IntPtr overlapped);

        internal static int WaitForLauncher(Process process, Func<bool> quitting, Action<string> warn)
        {
            var reader = process.StandardError;
            var pipe = ((FileStream)reader.BaseStream).SafeFileHandle;
            var decoder = reader.CurrentEncoding.GetDecoder();
            var bytes = new byte[4096];
            var chars = new char[reader.CurrentEncoding.GetMaxCharCount(bytes.Length)];
            while (!quitting())
            {
                // No pending read or callback can survive shutdown. This is the pipe's only reader.
                bool exited = process.HasExited;
                int available, count;
                if (PeekNamedPipe(pipe, IntPtr.Zero, 0, IntPtr.Zero, out available, IntPtr.Zero) && available > 0 &&
                    ReadFile(pipe, bytes, Math.Min(available, bytes.Length), out count, IntPtr.Zero) && count > 0)
                {
                    string message = new string(chars, 0, decoder.GetChars(bytes, 0, count, chars, 0)).Trim();
                    if (message.Length > 0 && !quitting()) warn(message);
                    continue;
                }
                if (exited) return process.ExitCode;
                process.WaitForExit(500);
            }
            return 0;
        }

        private static readonly string[] Plugins = {
            "DD2CombatProbe.dll", "DD2NativeCombatAction.dll", "DD2Advisor.dll", "DD2Suite.sha256"
        };

        // Enumerate one level at a time so a junction cannot redirect validation outside this tree.
        private static IEnumerable<string> Entries(string path)
        {
            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count != 0)
            {
                var dir = stack.Pop();
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("插件目录含链接，请改用普通文件夹");
                foreach (var name in Directory.GetFileSystemEntries(dir))
                {
                    var attributes = File.GetAttributes(name);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("插件目录含链接，请改用普通文件夹");
                    if ((attributes & FileAttributes.Directory) != 0) stack.Push(name);
                    else yield return name;
                }
            }
        }

        internal static void Validate(string root)
        {
            if (!String.Equals(Path.GetFileName(root), "DD2Advisor", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(Path.GetDirectoryName(root)), "plugins", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请把整包解压至游戏目录，保留 DD2Advisor 子目录");
            var reserved = new HashSet<string>(Plugins, StringComparer.OrdinalIgnoreCase);
            reserved.Add(".dd2-advisor-install.json");
            var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Entries(Path.GetDirectoryName(root)))
            {
                var leaf = Path.GetFileName(file);
                if (reserved.Contains(leaf) && (!String.Equals(Path.GetDirectoryName(file), root,
                        StringComparison.OrdinalIgnoreCase) || leaf.StartsWith(".", StringComparison.Ordinal)))
                    throw new InvalidDataException("发现旧版顾问文件，请移出 plugins 后重启");
                if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                var name = file.Substring(root.Length + 1).Replace('\\', '/');
                if (!name.StartsWith("strategies/", StringComparison.Ordinal) && !actual.Add(name))
                    throw new InvalidDataException("顾问文件重名，请清空旧版后重新解压");
            }
            const string bad = "文件版本不一致，请重新解压完整安装包并重启游戏";
            if (!actual.Remove("manifest.json")) throw new InvalidDataException(bad);
            var info = JObject.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
            var files = info["files"] as JObject;
            if ((string)info["layout"] != "portable-v1" || files == null) throw new InvalidDataException(bad);
            foreach (string n in Plugins) if (files[n] == null) throw new InvalidDataException(bad);
            foreach (string n in new[] { "runtime/python.exe", "runtime/python3.dll", "runtime/python314.dll",
                    "runtime/python314._pth", "runtime/python314.zip", "runtime/strategy_contract.py",
                    "runtime/vcruntime140.dll", "advisor-service/broker.py", "advisor-service/worker.py" })
                if (files[n] == null) throw new InvalidDataException(bad);
            foreach (var pair in files.Properties())
            {
                if (!actual.Remove(pair.Name) ||
                    !String.Equals(Digest(Path.Combine(root, pair.Name)), (string)pair.Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(bad);
            }
            if (actual.Count != 0) throw new InvalidDataException("顾问目录有残留文件，请删除旧版后重新解压");
            var rows = File.ReadAllLines(Path.Combine(root, Plugins[3]));
            if (rows.Length != 4 || rows[0] != "suite|" + (string)info["suite"]) throw new InvalidDataException(bad);
            for (int i = 0; i < 3; ++i)
                if (rows[i + 1] != Plugins[i] + "|" + (string)files[Plugins[i]] + "|" +
                    (string)info["modules"][Plugins[i]]) throw new InvalidDataException(bad);
        }

        internal static ProcessStartInfo Command(string dll, int gamePid, long gameStarted,
            string userDirectory, string recordingMode)
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(dll));
            try { Validate(root); }
            catch (Newtonsoft.Json.JsonException) { throw new InvalidDataException("顾问清单损坏，请重新解压整包"); }
            var game = Directory.GetParent(root).Parent.Parent.FullName;
            var assets = Path.Combine(game, "Darkest Dungeon II_Data", "StreamingAssets");
            var instance = String.Format(CultureInfo.InvariantCulture, "{0}-{1}", gamePid, gameStarted);
            var folder = Path.Combine(userDirectory, "live", instance);
            var runtime = Path.Combine(root, "runtime");
            string mode = recordingMode == "summary" || recordingMode == "detailed" ? recordingMode : "off";
            var arguments = new List<string> {
                "-I", "-B", "-u", "-X", "utf8", Path.Combine(root, "advisor-service", "broker.py"),
                "--standalone", "--portable", "--supervised", "--own-probe",
                "--game-pid", gamePid.ToString(CultureInfo.InvariantCulture), "--game-dir", game,
                "--rules", Path.Combine(assets, "Excel"), "--localization", Path.Combine(assets, "Localization", "Poedit"),
                "--folder", folder, "--record-mode", mode
            };
            if (mode != "off")
            {
                var records = Path.Combine(userDirectory, "recordings", mode, instance);
                Directory.CreateDirectory(records);
                arguments.Add("--record");
                arguments.Add(Path.Combine(records, Guid.NewGuid().ToString("N") + ".events.jsonl"));
            }
            var command = new ProcessStartInfo {
                FileName = Path.Combine(runtime, "python.exe"),
                Arguments = String.Join(" ", arguments.ConvertAll(value => "\"" + value + "\"").ToArray()),
                WorkingDirectory = runtime, UseShellExecute = false,
                RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            command.EnvironmentVariables["PATH"] = Environment.SystemDirectory;
            command.EnvironmentVariables["LOCALAPPDATA"] = Path.GetDirectoryName(userDirectory);
            foreach (string key in new[] { "PYTHONPATH", "PYTHONHOME", "PYTHONUSERBASE", "PYTHONSTARTUP" })
                command.EnvironmentVariables.Remove(key);
            return command;
        }

        private static string Digest(string file)
        {
            using (var stream = File.OpenRead(file))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }
    }
}
