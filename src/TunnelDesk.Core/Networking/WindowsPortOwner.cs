using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace TunnelDesk.Core.Networking;

public sealed record PortOwner(int ProcessId, string ProcessName, string? Path);
public sealed record PortReleaseResult(bool Released, string Message);

public static class WindowsPortOwner
{
    private const int ListenState = 2;
    private const int OwnerPidTableClass = 5;
    private const int ErrorInsufficientBuffer = 122;

    public static PortOwner? Find(int port)
    {
        if (!OperatingSystem.IsWindows()) return null;

        int? pid = FindListenerPid(port, (int)AddressFamily.InterNetwork)
                   ?? FindListenerPid(port, (int)AddressFamily.InterNetworkV6);
        if (pid is null or 0) return null;

        try
        {
            using var process = Process.GetProcessById(pid.Value);
            string name = TryGetName(process);
            string? path = TryGetPath(process);
            return new PortOwner(pid.Value, name, path);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static int? FindListenerPid(int port, int addressFamily)
    {
        int size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, OwnerPidTableClass, 0);
        if (size <= 0) return null;

        IntPtr table = Marshal.AllocHGlobal(size);
        try
        {
            int result = GetExtendedTcpTable(table, ref size, false, addressFamily, OwnerPidTableClass, 0);
            if (result == ErrorInsufficientBuffer) return FindListenerPid(port, addressFamily);
            if (result != 0) return null;

            int stride = addressFamily == (int)AddressFamily.InterNetwork ? 24 : 56;
            IntPtr row = IntPtr.Add(table, 4);
            int count = Marshal.ReadInt32(table);
            for (int i = 0; i < count; i++)
            {
                int localPort = Marshal.ReadInt32(IntPtr.Add(row, addressFamily == (int)AddressFamily.InterNetwork ? 8 : 20));
                int state = Marshal.ReadInt32(IntPtr.Add(row, addressFamily == (int)AddressFamily.InterNetwork ? 0 : 48));
                int pid = Marshal.ReadInt32(IntPtr.Add(row, addressFamily == (int)AddressFamily.InterNetwork ? 20 : 52));
                if (state == ListenState && NetworkPort(localPort) == port) return pid;
                row = IntPtr.Add(row, stride);
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(table);
        }
    }

    private static int NetworkPort(int value) => ((value & 0xFF) << 8) | ((value >> 8) & 0xFF);

    private static string TryGetName(Process process)
    {
        try { return process.ProcessName ?? "unknown"; }
        catch { return "unknown"; }
    }

    private static string? TryGetPath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch { return null; }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetExtendedTcpTable(
        IntPtr table, ref int size, bool order, int addressFamily, int tableClass, int reserved);
}

public static class PortReleaser
{
    private static readonly string[] ProtectedNames =
        ["system", "system idle process", "smss", "csrss", "wininit", "services", "lsass", "winlogon", "svchost", "explorer"];

    public static PortReleaseResult Release(PortOwner owner)
    {
        if (owner.ProcessId <= 0 || owner.ProcessId == Environment.ProcessId ||
            ProtectedNames.Contains(owner.ProcessName, StringComparer.OrdinalIgnoreCase))
        {
            return new PortReleaseResult(false,
                $"'{owner.ProcessName}' (PID {owner.ProcessId}) is protected and cannot be stopped safely.");
        }

        try
        {
            using var process = Process.GetProcessById(owner.ProcessId);
            process.Kill(entireProcessTree: true);
            if (!process.WaitForExit(5000))
                return new PortReleaseResult(false, $"'{owner.ProcessName}' (PID {owner.ProcessId}) did not stop in time.");
            return new PortReleaseResult(true, $"Stopped '{owner.ProcessName}' (PID {owner.ProcessId}) to free port 443.");
        }
        catch (Exception ex)
        {
            return new PortReleaseResult(false, $"Could not stop '{owner.ProcessName}' (PID {owner.ProcessId}): {ex.Message}");
        }
    }
}
