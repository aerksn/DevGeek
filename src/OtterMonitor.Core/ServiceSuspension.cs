using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OtterMonitor.Core;

/// <summary>Retains the exact process handles suspended by this instance, so resuming cannot target a recycled PID.</summary>
public sealed class ServiceSuspension : IDisposable
{
    private readonly Dictionary<string, List<Process>> paused = [];
    public bool IsPaused(string key) => paused.ContainsKey(key);

    public void Pause(string key, LaunchSession? session, PortEntry? entry)
    {
        if (IsPaused(key)) return;
        var targets = new List<Process>();
        try
        {
            if (session is { IsRunning: true })
            {
                foreach (var process in Process.GetProcesses())
                {
                    if (session.Contains(process.Id)) targets.Add(process);
                    else process.Dispose();
                }
            }
            else if (entry is { CanStop: true, IsDocker: false })
            {
                var root = Process.GetProcessById(entry.Pid);
                targets.Add(root);
                _ = root.Handle;
                if (root.StartTime.ToUniversalTime() != entry.StartedUtc || !root.ProcessName.Equals(entry.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(UiText.T("Tjänsten har ändrats. Skicka din förfrågan igen."));
                using var snapshot = CreateToolhelp32Snapshot(2, 0);
                if (snapshot.IsInvalid) throw new Win32Exception();
                var processEntry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
                var rows = new List<(int Pid, int Parent)>();
                if (Process32First(snapshot, ref processEntry))
                    do { rows.Add(((int)processEntry.Pid, (int)processEntry.Parent)); } while (Process32Next(snapshot, ref processEntry));
                var descendants = new HashSet<int> { entry.Pid };
                bool added;
                do
                {
                    added = false;
                    foreach (var row in rows.Where(row => descendants.Contains(row.Parent)))
                        added |= descendants.Add(row.Pid);
                } while (added);
                foreach (var pid in descendants.Where(pid => pid != entry.Pid && pid != Environment.ProcessId && pid > 4))
                {
                    try
                    {
                        var child = Process.GetProcessById(pid);
                        if (child.StartTime.ToUniversalTime() >= root.StartTime.ToUniversalTime()) targets.Add(child);
                        else child.Dispose();
                    }
                    catch (ArgumentException) { }
                }
            }
            if (targets.Count == 0) throw new InvalidOperationException(UiText.T("Tjänsten körs inte längre."));
            // Hold handles for every target before changing state.
            foreach (var target in targets) _ = target.Handle;
            var suspended = new List<Process>();
            try
            {
                foreach (var target in targets)
                {
                    if (target.HasExited) continue;
                    if (NtSuspendProcess(target.Handle) < 0) throw new InvalidOperationException(UiText.T("Tjänsten kunde inte pausas."));
                    suspended.Add(target);
                }
                if (suspended.Count == 0) throw new InvalidOperationException(UiText.T("Tjänsten körs inte längre."));
            }
            catch
            {
                foreach (var target in suspended) NtResumeProcess(target.Handle);
                throw;
            }
            paused.Add(key, targets);
        }
        catch { foreach (var target in targets) target.Dispose(); throw; }
    }

    public void Resume(string key)
    {
        if (!paused.TryGetValue(key, out var targets)) return;
        foreach (var target in targets.ToArray())
        {
            if (!target.HasExited && NtResumeProcess(target.Handle) < 0)
                throw new InvalidOperationException(UiText.T("Tjänsten kunde inte återupptas."));
            targets.Remove(target);
            target.Dispose();
        }
        paused.Remove(key);
    }

    public void Dispose()
    {
        foreach (var key in paused.Keys.ToArray())
            try { Resume(key); } catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);
}
