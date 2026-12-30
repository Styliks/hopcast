// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HopCast
{
    // Starts and supervises uxplay.exe (the AirPlay receiver). Its console output is passed on line by line.
    // A Windows "job object" makes sure uxplay.exe is killed even if this program crashes.
    internal sealed class HostProcess
    {
        private Process _p;
        private IntPtr _job = IntPtr.Zero;
        private volatile bool _stopping;

        public event Action<string> Line;
        public event Action Exited;
        public string LastError = "";

        public bool Start(string exe, string args)
        {
            try
            {
                if (!File.Exists(exe))
                {
                    LastError = "Cannot find " + exe;
                    return false;
                }
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                _stopping = false;
                _p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _p.OutputDataReceived += (s, e) => { if (e.Data != null) Raise(e.Data); };
                _p.ErrorDataReceived += (s, e) => { if (e.Data != null) Raise(e.Data); };
                _p.Exited += (s, e) => { if (!_stopping && Exited != null) Exited(); };
                _p.Start();
                _p.BeginOutputReadLine();
                _p.BeginErrorReadLine();
                TryAssignJob();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        private void Raise(string line)
        {
            Action<string> h = Line;
            if (h != null) h(line);
        }

        public void Stop()
        {
            _stopping = true;
            try
            {
                if (_p != null && !_p.HasExited)
                {
                    _p.Kill(true);
                    _p.WaitForExit(2000);
                }
            }
            catch (Exception) { }
            if (_job != IntPtr.Zero)
            {
                CloseHandle(_job);
                _job = IntPtr.Zero;
            }
        }

        // ---- job object plumbing (best effort: if anything fails we simply run without the safety net)
        private void TryAssignJob()
        {
            try
            {
                _job = CreateJobObject(IntPtr.Zero, null);
                if (_job == IntPtr.Zero) return;
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr mem = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, mem, false);
                    SetInformationJobObject(_job, JobObjectExtendedLimitInformation, mem, (uint)size);
                }
                finally
                {
                    Marshal.FreeHGlobal(mem);
                }
                AssignProcessToJobObject(_job, _p.Handle);
            }
            catch (Exception) { }
        }

        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
        private const int JobObjectExtendedLimitInformation = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint size);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
