using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZorkML.LanguageModel
{
    /// <summary>
    /// Ends the processes that were started here together with this one, however that ends. Only on Windows, where it's a "job"
    /// that the system closes; elsewhere it does nothing.
    /// </summary>
    internal static class ProcessGroup
    {
        private const int ExtendedLimitInformation = 9;
        private const uint KillOnJobClose = 0x2000;

        // never closed: the system does that when this process is gone
        private static readonly Lazy<nint> Job = new(CreateJob);

        public static void Add(Process process)
        {
            if (OperatingSystem.IsWindows() && !AssignProcessToJobObject(Job.Value, process.Handle))
            {
                throw new Win32Exception();
            }
        }

        private static nint CreateJob()
        {
            nint job = CreateJobObjectW(0, null);

            ExtendedLimits limits = new() { Basic = new BasicLimits { LimitFlags = KillOnJobClose } };

            if (job == 0 || !SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()))
            {
                throw new Win32Exception();
            }

            return job;
        }

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern nint CreateJobObjectW(nint attributes, string? name);

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(nint job, int kind, ref ExtendedLimits limits, int size);

        [DllImport("kernel32", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(nint job, nint process);

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperations;
            public ulong WriteOperations;
            public ulong OtherOperations;
            public ulong ReadBytes;
            public ulong WriteBytes;
            public ulong OtherBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }
    }
}
