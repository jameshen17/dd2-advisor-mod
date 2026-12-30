using System;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DD2CombatProbe
{
    internal sealed class PipePublisher : IDisposable
    {
        private const string PipeName = @"\\.\pipe\dd2trainer-combat-v1";
        private const uint OutboundFirstInstance = 0x00080002;
        private const uint NonblockingLocal = 0x00000009;
        private const int ErrorPipeConnected = 535;
        private const int ErrorPipeListening = 536;
        private const int ErrorBrokenPipe = 109;
        private const int ErrorNoData = 232;
        internal const int MaxLine = 512 * 1024;
        private static readonly byte[] Empty = new byte[0];
        private readonly string name;
        private readonly Thread thread;
        private Func<byte[]> latest, terminal;
        private long overwritten, oversized, disconnects, shutdownTimeouts;
        private volatile string failure;
        internal string Failure => failure;
        internal long Disconnects => Interlocked.Read(ref disconnects);
        private int stopRequested;
        private bool Stopped => Volatile.Read(ref stopRequested) != 0;

        internal PipePublisher(string name = PipeName)
        {
            this.name = name;
            thread = new Thread(Run) { IsBackground = true, Name = "DD2 combat probe pipe" };
            thread.Start();
        }

        internal void Publish(JObject snapshot) => Schedule(() => Encode(snapshot), false);

        internal void Schedule(Func<byte[]> encode, bool end)
        {
            if (Stopped) return;
            var displaced = end ? Interlocked.Exchange(ref terminal, encode) : Interlocked.Exchange(ref latest, encode);
            if (displaced != null) Interlocked.Increment(ref overwritten);
        }

        internal JObject ReadStats() => new JObject
        {
            ["overwritten"] = Interlocked.Read(ref overwritten),
            ["oversized"] = Interlocked.Read(ref oversized),
            ["disconnects"] = Disconnects,
            ["shutdown_timeouts"] = Interlocked.Read(ref shutdownTimeouts)
        };

        internal static byte[] Encode(JObject snapshot) =>
            Encoding.UTF8.GetBytes(snapshot.ToString(Formatting.None) + "\n");

        public void Dispose()
        {
            if (Interlocked.Exchange(ref stopRequested, 1) != 0) return;
            Interlocked.Exchange(ref latest, null);
            Interlocked.Exchange(ref terminal, null);
            if (Thread.CurrentThread != thread && !thread.Join(30))
                Interlocked.Increment(ref shutdownTimeouts);
        }

        // Use the owner of the process even on impersonating threads. Read its
        // token directly, and fail closed if any step of the protected DACL fails.
        private static string ProcessUserSid(ref string step)
        {
            const uint Query = 8;
            const int TokenUser = 1, InsufficientBuffer = 122;
            step = "OpenProcessToken";
            if (!OpenProcessToken(GetCurrentProcess(), Query, out var token))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using (token)
            {
                step = "GetTokenInformation(size)";
                GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int size);
                int error = Marshal.GetLastWin32Error();
                if (error != InsufficientBuffer || size < IntPtr.Size)
                    throw new Win32Exception(error);
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    step = "GetTokenInformation(user)";
                    if (!GetTokenInformation(token, TokenUser, buffer, size, out _))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    // Read the account pointer from the first field.
                    step = "ConvertSidToStringSid";
                    if (!ConvertSidToStringSid(Marshal.ReadIntPtr(buffer), out var text))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    try { return Marshal.PtrToStringUni(text); }
                    finally { LocalFree(text); }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }

        private void Run()
        {
            IntPtr descriptor = IntPtr.Zero;
            string step = "process identity";
            try
            {
                var sid = ProcessUserSid(ref step);
                if (String.IsNullOrEmpty(sid)) throw new InvalidOperationException();
                step = "ConvertStringSecurityDescriptorToSecurityDescriptor";
                if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:P(A;;GA;;;" + sid + ")",
                        1, out descriptor, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                step = "CreateNamedPipe";
                var security = new SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    Descriptor = descriptor,
                    InheritHandle = false
                };
                using (var pipe = CreateNamedPipe(name, OutboundFirstInstance, NonblockingLocal, 1,
                    MaxLine, 0, 0, ref security))
                {
                    if (pipe.IsInvalid)
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    while (!Stopped)
                    {
                        step = "ConnectNamedPipe";
                        var connected = ConnectNamedPipe(pipe, IntPtr.Zero);
                        var error = connected ? 0 : Marshal.GetLastWin32Error();
                        if (connected || error == ErrorPipeConnected)
                        {
                            step = "Serve";
                            Serve(pipe);
                        }
                        else if (error == ErrorNoData)
                        {
                            Interlocked.Increment(ref disconnects);
                            DisconnectNamedPipe(pipe);
                        }
                        else if (error != ErrorPipeListening)
                            throw new Win32Exception(error);
                        Thread.Sleep(15);
                    }
                }
            }
            catch (Exception error)
            {
                failure = "Combat probe pipe unavailable: " + step + " " + error.GetType().Name +
                    (error is Win32Exception native ? " (" + native.NativeErrorCode + ")" : "");
            }
            finally
            {
                if (descriptor != IntPtr.Zero)
                    LocalFree(descriptor);
            }
        }

        private void Serve(SafeFileHandle pipe)
        {
            while (!Stopped)
            {
                var encode = Interlocked.Exchange(ref terminal, null);
                bool end = encode != null;
                if (!end) encode = Interlocked.Exchange(ref latest, null);
                if (encode == null)
                {
                    // Detect a reader that detached while no frames were available.
                    if (!WriteFile(pipe, Empty, 0, out _, IntPtr.Zero))
                        break;
                    Thread.Sleep(15);
                    continue;
                }
                var bytes = encode();
                if (Stopped) break;
                if (bytes.Length > MaxLine)
                {
                    Interlocked.Increment(ref oversized);
                    continue;
                }
                var ok = WriteFile(pipe, bytes, bytes.Length, out var written, IntPtr.Zero);
                var error = Marshal.GetLastWin32Error();
                if (ok && written == bytes.Length)
                    continue;
                if (end)
                    Interlocked.CompareExchange(ref terminal, encode, null);
                else if (written == 0 && (ok || error == ErrorBrokenPipe || error == ErrorNoData))
                    Interlocked.CompareExchange(ref latest, encode, null);
                // A partial write closes the stream so the client discards the fragment.
                break;
            }
            if (!Stopped) Interlocked.Increment(ref disconnects);
            DisconnectNamedPipe(pipe);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr Descriptor;
            [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(SafeFileHandle token, int kind, IntPtr buffer,
            int size, out int required);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr text);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
            string sddl, uint revision, out IntPtr descriptor, IntPtr size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateNamedPipe(string name, uint openMode, uint pipeMode,
            uint instances, uint outBufferSize, uint inBufferSize, uint defaultTimeout, ref SecurityAttributes security);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ConnectNamedPipe(SafeFileHandle pipe, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DisconnectNamedPipe(SafeFileHandle pipe);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle pipe, byte[] buffer, int length, out int written, IntPtr overlapped);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
