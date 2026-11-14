using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinSticker.Platform;

internal static partial class SearchServiceNativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatus
    {
        public uint Type, State, Controls, ExitCode, ServiceExitCode, CheckPoint, WaitHint, ProcessId, Flags;
    }

    internal static bool ReadServiceStatus(nint service, out ServiceStatus status) =>
        QueryServiceStatusEx(service, 0, out status, 36, out _) != 0;

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint OpenSCManager(string? machine, string? database, uint access);
    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint OpenService(nint manager, string serviceName, uint access);
    [LibraryImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true)]
    private static partial int StartServiceNative(nint service, uint count, nint arguments);
    internal static bool StartService(nint service, uint count, nint arguments) => StartServiceNative(service, count, arguments) != 0;
    [LibraryImport("advapi32.dll")]
    private static partial int QueryServiceStatusEx(nint service, int level, out ServiceStatus status, uint size, out uint needed);
    [LibraryImport("advapi32.dll")]
    internal static partial int CloseServiceHandle(nint handle);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
