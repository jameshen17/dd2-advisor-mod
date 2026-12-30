using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        private static void TestAutoStart()
        {
            int starts = 0, exits = 0;
            var starter = new AdvisorAutoStart(() => { Interlocked.Increment(ref starts); return 1; },
                message => Interlocked.Increment(ref exits));
            starter.Update(0, false, "disconnected");
            starter.Update(0, true, "connected");
            if (starts != 0 || starter.Status != null) throw new Exception("Disabled or attached launch.");
            long now = 0;
            foreach (int delay in new[] { 1000, 2000, 4000, 0 })
            {
                int expected = starts + 1;
                starter.Update(now, true, "disconnected");
                if (!SpinWait.SpinUntil(() => {
                    starter.Update(now, true, "disconnected");
                    return exits == expected;
                }, 3000) || starts != expected)
                    throw new Exception("Automatic launcher repeated or missed an attempt.");
                if (delay == 0) break;
                starter.Update(now + delay - 1, true, "disconnected");
                if (starts != expected) throw new Exception("Launcher retried too early.");
                now += delay;
            }
            starter.Update(now + 100000, true, "disconnected");
            if (starts != 4 || starter.Status != "auto_start_failed")
                throw new Exception("Unbounded launcher retries.");
            long stable = now + 101000;
            starter.Update(stable, true, "connected");
            starter.Update(stable + 600000, true, "connected");
            starter.Update(stable + 600001, true, "disconnected");
            if (!SpinWait.SpinUntil(() => starts == 5, 3000))
                throw new Exception("Ten-minute stable connection did not restore attempts.");
            if (!SpinWait.SpinUntil(() => {
                starter.Update(stable + 600001, true, "disconnected");
                return exits == 5;
            }, 3000)) throw new Exception("Launcher did not report failure.");
            starter.Update(stable + 600002, false, "disconnected");
            starter.Update(stable + 600003, true, "disconnected");
            if (!SpinWait.SpinUntil(() => starts == 6, 3000))
                throw new Exception("Re-enabling did not clear backoff.");

            foreach (var code in new[] { 2, 3, 4 })
            {
                int done = 0;
                var failed = new AdvisorAutoStart(() => code, message => done++);
                failed.Update(0, true, "disconnected");
                if (!SpinWait.SpinUntil(() => { failed.Update(1, true, "disconnected"); return done == 1; }, 3000) ||
                    (code == 2) != (failed.Failure == UiText.PatchMismatch) ||
                    code == 3 && failed.Failure != null ||
                    code == 4 && (failed.Failure == null || !failed.Failure.Contains("重定向")))
                    throw new Exception("Startup failure classification " + code);
            }
            TestOccupiedLauncherBackoff();
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) TestCancelableLauncherWait();

            try
            {
                AdvisorAutoStart.Command(Path.Combine(Path.GetTempPath(), "DD2Advisor.dll"), 42, 123,
                    Path.GetTempPath(), "off");
                throw new Exception("Accepted a legacy root plugin.");
            }
            catch (InvalidDataException) { }
        }

        private static void TestOccupiedLauncherBackoff()
        {
            Thread launched = null;
            var starter = new AdvisorAutoStart(() => {
                Volatile.Write(ref launched, Thread.CurrentThread);
                return 10;
            }, message => { throw new Exception(message); });
            long now = 0;
            foreach (int delay in new[] { 1000, 2000, 4000, 8000, 16000, 32000, 60000, 60000 })
            {
                starter.Update(now, true, "disconnected");
                if (!SpinWait.SpinUntil(() => Volatile.Read(ref launched) != null, 3000) || !launched.Join(3000))
                    throw new Exception("Manual launcher occupancy consumed a retry.");
                starter.Update(now, true, "disconnected");
                Volatile.Write(ref launched, null);
                starter.Update(now + delay - 1, true, "disconnected");
                if (!SpinWait.SpinUntil(() => launched != null, 25))
                {
                    now += delay;
                    continue;
                }
                throw new Exception("Retried too early while a manual launcher held the lock.");
            }
        }

        private static void TestCancelableLauncherWait()
        {
            var shell = new ProcessStartInfo {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -Command \"[Console]::Error.Write('partial stderr'); Start-Sleep -Seconds 10\"",
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            using (var process = Process.Start(shell))
            using (var quit = new ManualResetEventSlim())
            using (var read = new ManualResetEventSlim())
            {
                var thread = new Thread(() => AdvisorAutoStart.WaitForLauncher(process, () => quit.IsSet,
                    message => { if (message.Contains("partial stderr")) read.Set(); }));
                thread.IsBackground = true;
                thread.Start();
                try
                {
                    if (!read.Wait(5000))
                        throw new Exception("Launcher stderr with no newline was not drained.");
                    quit.Set();
                    if (!thread.Join(1800) || process.HasExited)
                        throw new Exception("The launcher wait was not cancelled independently of the child.");
                }
                finally
                {
                    quit.Set();
                    thread.Join(1800);
                    if (!process.HasExited) process.Kill();
                    process.WaitForExit();
                }
            }
        }
    }
}
