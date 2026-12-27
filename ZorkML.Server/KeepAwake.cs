using System.Runtime.InteropServices;

namespace ZorkML.Server
{
    /// <summary>
    /// Keeps the PC from going to sleep by itself, until it's disposed: someone who plays with a phone doesn't touch the PC. Its
    /// screen can still turn off. Only on Windows; elsewhere, this does nothing.
    /// </summary>
    public class KeepAwake : IDisposable
    {
        private const uint SimpleReason = 1;
        private const int SystemRequired = 1;
        private const nint InvalidHandle = -1;

        private nint request;

        /// <param name="reason">Shown by "powercfg /requests".</param>
        public KeepAwake(string reason)
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            ReasonContext context = new() { Flags = SimpleReason, Reason = reason };

            request = PowerCreateRequest(ref context);

            if (request == InvalidHandle || !PowerSetRequest(request, SystemRequired))
            {
                Console.WriteLine("The PC can't be kept from going to sleep.");
            }
        }

        public void Dispose()
        {
            if (request is not (0 or InvalidHandle))
            {
                // this also ends the request
                CloseHandle(request);
            }

            request = 0;
        }

        // REASON_CONTEXT. The unused fields make it as large as Windows has it.
        [StructLayout(LayoutKind.Sequential)]
        private struct ReasonContext
        {
            public uint Version;
            public uint Flags;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string Reason;

            public nint Unused1;
            public nint Unused2;
        }

        [DllImport("kernel32.dll")]
        private static extern nint PowerCreateRequest(ref ReasonContext context);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerSetRequest(nint request, int type);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);
    }
}
