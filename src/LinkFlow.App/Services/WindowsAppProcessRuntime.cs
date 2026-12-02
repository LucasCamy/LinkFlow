using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LinkFlow.App.Services;

/// <summary>
/// Direct kernel handles plus Win32_Process deliberately avoid Process.GetProcessById, which can omit a
/// process still reported by Restart Manager/WMI. No SDK, privilege adjustment, process-tree kill or PID file.
/// </summary>
internal sealed class WindowsAppProcessRuntime : IAppProcessRuntime
{
    private const uint QueryLimitedInformation = 0x1000, Synchronize = 0x100000, Terminate = 1;
    private const uint WaitObject0 = 0, WaitTimeout = 258;
    private const int MaximumRows = 64, MaximumCommandLineBytes = 131072;
    private readonly string _query;

    public WindowsAppProcessRuntime(bool simulated)
    {
        using var self = Process.GetCurrentProcess();
        string image = Environment.ProcessPath ?? throw new InvalidOperationException("The application image path is unavailable.");
        if (!Path.GetFileName(image).Equals("LinkFlow.App.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Process-exit recovery is restricted to LinkFlow.App.exe.");
        int? parent = NtQueryInformationProcess(self.SafeHandle, 0, out var basic, Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0 &&
            basic.ParentId.ToInt64() is > 0 and <= int.MaxValue ? (int)basic.ParentId.ToInt64() : null;
        Scope = new AppProcessScope(Environment.ProcessId, Path.GetFullPath(image), self.SessionId,
            new DateTimeOffset(self.StartTime.ToUniversalTime()), simulated, parent);
        _query = "SELECT ProcessId, ExecutablePath, SessionId, CreationDate, CommandLine FROM Win32_Process WHERE Name='LinkFlow.App.exe'";
    }

    public AppProcessScope Scope { get; }
    public long Timestamp => Stopwatch.GetTimestamp();
    public TimeSpan Elapsed(long since) => Stopwatch.GetElapsedTime(since);
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);

    public Task<IReadOnlyList<AppProcessIdentity>> QueryAsync(int? processId, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var search = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\cimv2"),
            new ObjectQuery(processId.HasValue
                ? "SELECT ProcessId, ExecutablePath, SessionId, CreationDate, CommandLine FROM Win32_Process WHERE ProcessId=" + processId.Value.ToString(CultureInfo.InvariantCulture)
                : _query), new System.Management.EnumerationOptions
            {
                ReturnImmediately = false, Rewindable = false, Timeout = TimeSpan.FromSeconds(2)
            });
        using var rows = search.Get();
        var result = new List<AppProcessIdentity>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Count == MaximumRows) throw new InvalidDataException("Application enumeration exceeds its limit.");
                result.Add(ReadRow(row));
            }
        }
        return (IReadOnlyList<AppProcessIdentity>)Array.AsReadOnly(result.ToArray());
    }, cancellationToken);

    public Task<IAppProcessLease> BindAsync(AppProcessIdentity identity, CancellationToken cancellationToken) => Task.Run<IAppProcessLease>(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!AppProcessExit.Complete(identity)) throw new InvalidDataException("Incomplete application identity.");
        SafeProcessHandle handle = OpenProcess(QueryLimitedInformation | Synchronize, false, identity.ProcessId);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "Cannot bind the application process; absence is not established.");
        }
        try
        {
            var actual = ReadHandle(handle, identity.ProcessId);
            if (!AppProcessExit.SameIdentity(actual, identity))
                throw new InvalidDataException("The application process identity changed before its handle was opened.");
            cancellationToken.ThrowIfCancellationRequested();
            return new ProcessLease(handle, actual);
        }
        catch { handle.Dispose(); throw; }
    });

    public Task TerminateAsync(IAppProcessLease lease, CancellationToken cancellationToken)
    {
        if (lease is not ProcessLease native) throw new InvalidOperationException("An authenticated native process handle is required.");
        // A private duplicate pins the PID even if the caller times out and releases its original lease.
        SafeProcessHandle held = native.Duplicate();
        return Task.Run(() =>
        {
            using (held)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = ReadHandle(held, native.Identity.ProcessId);
                if (!AppProcessExit.SameIdentity(current, native.Identity) || current.ProcessId == Scope.SelfProcessId ||
                    current.SessionId != Scope.SessionId || !string.Equals(current.ImagePath, Scope.ImagePath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The force-target identity is not this application's captured process.");

                using var process = new ManagementObject(@$"\\.\root\cimv2:Win32_Process.Handle='{current.ProcessId.ToString(CultureInfo.InvariantCulture)}'");
                process.Options.Timeout = TimeSpan.FromSeconds(2);
                process.Get();
                var observed = ReadRow(process);
                if (!AppProcessExit.SameIdentity(current, observed))
                    throw new InvalidDataException("The WMI process identity changed before termination.");
                cancellationToken.ThrowIfCancellationRequested();

                // Open only this pinned PID for termination, and compare again before acting.
                using SafeProcessHandle terminate = OpenProcess(QueryLimitedInformation | Synchronize | Terminate, false, current.ProcessId);
                if (!terminate.IsInvalid && AppProcessExit.SameIdentity(ReadHandle(terminate, current.ProcessId), current) &&
                    !ExitSignaled(held))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (TerminateProcess(terminate, 1460)) return;
                }

                // A stale Win32_Process can outlive .NET enumeration and a signaled kernel handle.
                // The pinned handle prevents PID reuse while the exact WMI identity is revalidated and invoked.
                process.Get();
                if (!AppProcessExit.SameIdentity(ReadRow(process), current))
                    throw new InvalidDataException("The WMI process identity changed before guarded recovery.");
                cancellationToken.ThrowIfCancellationRequested();
                using var parameters = process.GetMethodParameters("Terminate");
                parameters["Reason"] = 1460u;
                using var output = process.InvokeMethod("Terminate", parameters, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(2) });
                if (output == null || Convert.ToUInt32(output["ReturnValue"], CultureInfo.InvariantCulture) != 0)
                    throw new InvalidOperationException("Guarded WMI termination did not report success; process exit remains unconfirmed.");
            }
        });
    }

    private static AppProcessIdentity ReadRow(ManagementBaseObject row)
    {
        int pid = checked(Convert.ToInt32(row["ProcessId"], CultureInfo.InvariantCulture));
        int? session = row["SessionId"] == null ? null : checked(Convert.ToInt32(row["SessionId"], CultureInfo.InvariantCulture));
        DateTimeOffset? birth = row["CreationDate"] is string raw && raw.Length <= 32
            ? new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(raw).ToUniversalTime()) : null;
        string? image = row["ExecutablePath"] as string;
        string? command = row["CommandLine"] as string;
        return new AppProcessIdentity(pid, image, session, birth, ParseArguments(command));
    }

    private static AppProcessIdentity ReadHandle(SafeProcessHandle handle, int processId)
    {
        var path = new StringBuilder(32768);
        int size = path.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref size) ||
            !GetProcessTimes(handle, out long birth, out _, out _, out _) ||
            !ProcessIdToSessionId(processId, out int session))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot verify the bound application identity.");
        return new AppProcessIdentity(processId, path.ToString(), session,
            new DateTimeOffset(DateTime.FromFileTimeUtc(birth)), ParseArguments(ReadCommandLine(handle)));
    }

    private static string ReadCommandLine(SafeProcessHandle handle)
    {
        _ = NtQueryInformationProcess(handle, 60, IntPtr.Zero, 0, out int size);
        if (size < Marshal.SizeOf<UnicodeString>() || size > MaximumCommandLineBytes)
            throw new InvalidDataException("The process command line cannot be verified within its limit.");
        IntPtr memory = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(handle, 60, memory, size, out int returned) != 0 || returned < 0 || returned > size)
                throw new UnauthorizedAccessException("Cannot verify the bound process command line.");
            var text = Marshal.PtrToStructure<UnicodeString>(memory);
            long offset = text.Buffer.ToInt64() - memory.ToInt64();
            if ((text.Length & 1) != 0 || offset < 0 || offset > size || text.Length > size - offset)
                throw new InvalidDataException("The native process command line is invalid.");
            return Marshal.PtrToStringUni(text.Buffer, text.Length / 2) ?? string.Empty;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static IReadOnlyList<string>? ParseArguments(string? command)
    {
        if (command == null) return null;
        if (command.Length is 0 or > 32767) throw new InvalidDataException("Invalid application command-line length.");
        IntPtr argv = CommandLineToArgvW(command, out int count);
        if (argv == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (count is < 1 or > 256) throw new InvalidDataException("Too many application arguments.");
            var args = new string[count];
            for (int i = 0; i < count; i++) args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? string.Empty;
            return Array.AsReadOnly(args);
        }
        finally { LocalFree(argv); }
    }

    private static bool ExitSignaled(SafeProcessHandle handle) => WaitForSingleObject(handle, 0) switch
    {
        WaitObject0 => true,
        WaitTimeout => false,
        _ => throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot verify kernel process-exit state.")
    };

    private sealed class ProcessLease(SafeProcessHandle handle, AppProcessIdentity identity) : IAppProcessLease
    {
        private readonly object _gate = new();
        private bool _disposed;
        public AppProcessIdentity Identity { get; } = identity;
        public bool ExitSignaled { get { lock (_gate) { ObjectDisposedException.ThrowIf(_disposed, this); return WindowsAppProcessRuntime.ExitSignaled(handle); } } }
        public SafeProcessHandle Duplicate()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!DuplicateHandle(GetCurrentProcess(), handle, GetCurrentProcess(), out SafeProcessHandle duplicate, 0, false, 2))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return duplicate;
            }
        }
        public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; handle.Dispose(); } }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation { public IntPtr Reserved, Peb, Reserved2, Reserved3, ProcessId, ParentId; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long birth, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(int pid, out int session);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, SafeProcessHandle source, IntPtr targetProcess,
        out SafeProcessHandle target, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int infoClass, IntPtr information, int size, out int returned);
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int infoClass, out ProcessBasicInformation information, int size, out int returned);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
