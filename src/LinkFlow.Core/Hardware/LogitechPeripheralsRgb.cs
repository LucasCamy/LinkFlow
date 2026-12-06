using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace LinkFlow.Core;

/// <summary>Controla periféricos LIGHTSYNC pelo SDK instalado pelo Logitech G HUB.</summary>
public sealed class LogitechPeripheralsRgb : IInteractiveRgbDevice
{
    private const int AllDeviceTypes = 0x07;
    private const int ConnectionSettleMs = 1000;
    // Conservative application warm-up, not a vendor requirement or a timeout on a native SDK call.
    private const int AgentStartupSettleMs = 5000;
    private static readonly int[] ResendDelaysMs = [0, 300, 900];
    private readonly object _syncLock = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly ILogitechRgbRuntime _runtime;
    private ILogitechRgbSdk? _native;
    private bool _initialized;
    private bool _sdkTouched;
    private bool _cleanupFailed;
    private int _automaticInitializationStep;
    private LogitechRgbContext? _lastAgentContext;
    private bool _disposed;

    public bool IsAvailable { get; private set; }
    public EngineText? DiagnosticText { get; private set; }
    public string? Diagnostic => DiagnosticText?.ToPortuguese();
    public string Name => "Periféricos Logitech G";

    public LogitechPeripheralsRgb() : this(default) { }

    public LogitechPeripheralsRgb(CancellationToken lifetimeToken) : this(lifetimeToken, new LogitechSystemRgbRuntime()) { }

    internal LogitechPeripheralsRgb(CancellationToken lifetimeToken, ILogitechRgbRuntime runtime)
    {
        _lifetimeToken = lifetimeToken;
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    public void Initialize() => Initialize(method: null);

    private bool Stopping => _disposed || _lifetimeToken.IsCancellationRequested;

    private void Initialize(LogitechRgbInitialization? method)
    {
        lock (_syncLock)
        {
            if (Stopping || _cleanupFailed) return;
            bool invoked = false, advanced = false;

            try
            {
                var context = _runtime.CaptureContext();
                bool agentChanged = ObserveAgent(context);
                if (!CanConnect(context)) return;
                if (_initialized && !agentChanged) return;
                if (_native != null && !ReleaseSdk()) return;

                int settle = AgentStartupRemaining(context);
                if (settle > 0)
                {
                    Report(EngineText.Of(EngineTexts.GHubAgentStarting));
                    if (_runtime.WaitForCancellation(settle, _lifetimeToken) || Stopping) return;
                    var after = _runtime.CaptureContext();
                    ObserveAgent(after);
                    if (!CanConnect(after)) return;
                    // A replacement agent gets a later retry, never an unbounded series of waits.
                    if (AgentChanged(context, after) || AgentStartupRemaining(after) > 0)
                    {
                        Report(EngineText.Of(EngineTexts.GHubAgentStarting));
                        return;
                    }
                    context = after;
                }
                if (Stopping) return;
                var loaded = _runtime.LoadSdk();
                _native = loaded.Sdk;
                if (_native == null)
                {
                    Report(loaded.Diagnostic ?? EngineText.Of(EngineTexts.GHubSdkMissing));
                    return;
                }
                if (Stopping) { ReleaseSdk(); return; }

                var selected = method ?? (_automaticInitializationStep == 2
                    ? LogitechRgbInitialization.Legacy : LogitechRgbInitialization.Named);
                // One API invocation per automatic retry; missing exports use the available ABI.
                if (selected == LogitechRgbInitialization.Named && !_native.HasNamedInitialization)
                    selected = LogitechRgbInitialization.Legacy;
                else if (selected == LogitechRgbInitialization.Legacy && !_native.HasLegacyInitialization)
                    selected = LogitechRgbInitialization.Named;
                _sdkTouched = invoked = true; // Init may create native state even when it returns false or throws.
                _initialized = _native.Initialize(selected);
                if (!_initialized)
                {
                    AdvanceOnce();
                    if (!ReleaseSdk()) return;
                    if (Stopping) return;
                    var failedContext = _runtime.CaptureContext();
                    ObserveAgent(failedContext);
                    Report(failedContext.AgentPresent switch
                    {
                        true => EngineText.Of(EngineTexts.GHubAgentNoSdk),
                        false => EngineText.Of(EngineTexts.GHubOpenHub),
                        _ => EngineText.Of(EngineTexts.GHubNotStarted)
                    });
                    return;
                }

                if (_runtime.WaitForCancellation(ConnectionSettleMs, _lifetimeToken) || Stopping)
                {
                    ReleaseSdk();
                    return;
                }
                var connectedContext = _runtime.CaptureContext();
                ObserveAgent(connectedContext);
                if (!CanConnect(connectedContext)) return;
                if (AgentChanged(context, connectedContext))
                {
                    if (ReleaseSdk()) Report(EngineText.Of(EngineTexts.GHubAgentStarting));
                    return;
                }
                if (Stopping) { ReleaseSdk(); return; }
                if (!_native!.SelectTarget(AllDeviceTypes))
                {
                    AdvanceOnce();
                    Fail(EngineText.Of(EngineTexts.GHubSelectRefused));
                    return;
                }
                if (Stopping) { ReleaseSdk(); return; }
                DiagnosticText = null;
                IsAvailable = true;
                _automaticInitializationStep = 0;
            }
            catch (BadImageFormatException ex) { InitializationFailed(EngineTexts.GHubIncompatible, ex); }
            catch (DllNotFoundException ex) { InitializationFailed(EngineTexts.GHubDllLoad, ex); }
            catch (EntryPointNotFoundException ex) { InitializationFailed(EngineTexts.GHubEntryPoint, ex); }
            catch (Exception ex) { InitializationFailed(EngineTexts.GHubInitError, ex); }

            void InitializationFailed(string diagnostic, Exception error)
            {
                if (invoked) AdvanceOnce();
                Fail(EngineText.Of(diagnostic), error);
            }

            void AdvanceOnce()
            {
                if (method != null || advanced) return;
                advanced = true;
                AdvanceAutomaticInitialization();
            }
        }
    }

    private bool CanConnect(LogitechRgbContext context)
    {
        EngineText? diagnostic = context.SessionId == 0 ? EngineText.Of(EngineTexts.GHubNeedsSession)
            : IsBlockedByElevation(context.SelfElevated, context.AgentElevated) ? ElevatedDiagnostic
            : context.AgentPresent == false ? EngineText.Of(EngineTexts.GHubOpenHub) : null;
        if (diagnostic == null) return true;
        if (ReleaseSdk()) Report(diagnostic);
        return false;
    }

    private static int AgentStartupRemaining(LogitechRgbContext context)
    {
        if (context.AgentPresent != true || context.AgentStartedUtc == null) return 0;
        double age = Math.Max(0, (context.ObservedUtc - context.AgentStartedUtc.Value).TotalMilliseconds);
        return (int)Math.Clamp(Math.Ceiling(AgentStartupSettleMs - age), 0, AgentStartupSettleMs);
    }

    private static bool AgentChanged(LogitechRgbContext before, LogitechRgbContext after) =>
        before.AgentProcessId != null && after.AgentProcessId != null && before.AgentProcessId != after.AgentProcessId ||
        before.AgentStartedUtc != null && after.AgentStartedUtc != null && before.AgentStartedUtc != after.AgentStartedUtc;

    private bool ObserveAgent(LogitechRgbContext context)
    {
        bool changed = _lastAgentContext != null && AgentChanged(_lastAgentContext, context);
        if (changed || context.AgentPresent == false) _automaticInitializationStep = 0;
        if (context.AgentPresent == false) _lastAgentContext = null;
        else if (context.AgentPresent == true) _lastAgentContext = context;
        return changed;
    }

    private void AdvanceAutomaticInitialization() => _automaticInitializationStep = (_automaticInitializationStep + 1) % 3;

    public bool SetColor(byte r, byte g, byte b, byte brightnessPercent)
    {
        double scale = Math.Min((int)brightnessPercent, 100) / 255.0;
        lock (_syncLock)
        {
            if (_disposed || !IsAvailable || _lifetimeToken.IsCancellationRequested) return false;

            try
            {
                if (_native!.SetLighting((int)Math.Round(r * scale), (int)Math.Round(g * scale), (int)Math.Round(b * scale)))
                    return true;

                Fail(_runtime.CaptureContext().AgentPresent == false
                    ? EngineText.Of(EngineTexts.GHubAgentLeft)
                    : EngineText.Of(EngineTexts.GHubColorRefused));
            }
            catch (Exception ex) { Fail(EngineText.Of(EngineTexts.GHubSendError), ex); }
            return false;
        }
    }

    public (byte R, byte G, byte B, byte Brightness)? Resend(
        Func<(byte R, byte G, byte B, byte Brightness)?> readColor, Action<int, int> onAttempt)
    {
        lock (_syncLock)
        {
            if (Stopping || _cleanupFailed) return null;
            for (int index = 0; index < ResendDelaysMs.Length && !Stopping && !_cleanupFailed; index++)
            {
                if (readColor() == null || Stopping) break;
                onAttempt(index + 1, ResendDelaysMs.Length);
                if (Stopping) break;
                Disconnect();
                if (_cleanupFailed || _runtime.WaitForCancellation(ResendDelaysMs[index], _lifetimeToken) || Stopping) break;

                // A última tentativa também cobre versões do SDK que só aceitam a inicialização padrão.
                Initialize(index == ResendDelaysMs.Length - 1 ? LogitechRgbInitialization.Legacy : LogitechRgbInitialization.Named);
                if (!IsAvailable || Stopping) continue;
                if (readColor() is not { } color || Stopping) break;
                if (SetColor(color.R, color.G, color.B, color.Brightness)) return color;
            }
            return null;
        }
    }

    public void Disconnect()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _automaticInitializationStep = 0;
            if (ReleaseSdk()) DiagnosticText = null;
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseSdk();
        }
    }

    private bool CloseSession()
    {
        IsAvailable = false;
        _initialized = false;
        if (_cleanupFailed) return false;
        if (!_sdkTouched) return true;
        // The official SDK9 sample also shuts down after a failed Init. Own one cleanup attempt per touched session.
        _sdkTouched = false;
        try { _native!.Shutdown(); return true; }
        catch (Exception ex)
        {
            _cleanupFailed = true;
            Report(EngineText.Of(EngineTexts.GHubCleanupFailed), ex);
            return false;
        }
    }

    private void Fail(EngineText diagnostic, Exception? exception = null)
    {
        if (ReleaseSdk()) Report(diagnostic, exception);
    }

    private bool ReleaseSdk()
    {
        if (!CloseSession()) return false;
        if (_native == null) return true;
        try
        {
            _native.Dispose();
            _native = null;
            return true;
        }
        catch (Exception ex)
        {
            // Keep the only owned library if cleanup/unload cannot be confirmed. Never overlap it with a replacement.
            _cleanupFailed = true;
            Report(EngineText.Of(EngineTexts.GHubCleanupFailed), ex);
            return false;
        }
    }

    private void Report(EngineText diagnostic, Exception? exception = null)
    {
        string text = diagnostic.ToPortuguese();
        if (Diagnostic == text) return;
        DiagnosticText = diagnostic;
        try { _runtime.Warn(exception == null ? text : $"{text} {exception.Message}"); }
        catch (Exception) { /* A failed logging sink must not bypass native cleanup or escape Dispose. */ }
    }

    private static string? FindSdk(string file)
    {
        // O wrapper oficial usa o ServerBinary registrado para a arquitetura do processo.
        try
        {
            var view = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? RegistryView.Registry64 : RegistryView.Registry32;
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey(@"SOFTWARE\Classes\CLSID\{A6519E67-7632-4375-AFDF-CAA889744403}\ServerBinary");
            string? registered = key?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (registered != null && Path.IsPathFullyQualified(registered) && !registered.StartsWith(@"\\", StringComparison.Ordinal) &&
                string.Equals(Path.GetFileName(registered), file, StringComparison.OrdinalIgnoreCase) && File.Exists(registered))
                return registered;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            Log.Debug($"Registro do SDK Logitech: {ex.Message}");
        }

        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(folder);
            if (!Path.IsPathFullyQualified(root)) continue;

            string path = Path.Combine(root, "LGHUB", "sdks", file);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    internal static bool HasInstalledSdk => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => FindSdk("sdk_legacy_led_x64.dll") != null,
        Architecture.X86 => FindSdk("sdk_legacy_led_x86.dll") != null,
        _ => false
    };

    internal static LogitechRgbSdkLoad LoadSystemSdk()
    {
        string? file = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "sdk_legacy_led_x64.dll",
            Architecture.X86 => "sdk_legacy_led_x86.dll",
            _ => null
        };
        if (file == null) return new(null, EngineText.Of(EngineTexts.GHubArch));
        string? path = FindSdk(file);
        return path == null ? new(null, EngineText.Of(EngineTexts.GHubSdkMissing)) : new(new NativeSdk(path));
    }

    internal static LogitechRgbContext CaptureSystemContext()
    {
        using var process = Process.GetCurrentProcess();
        int sessionId = process.SessionId;
        bool elevated = Environment.IsPrivilegedProcess;
        var agents = CaptureAgents(sessionId, elevated);
        return new(sessionId, elevated, agents.Elevated, agents.Present, DateTimeOffset.UtcNow, agents.ProcessId, agents.StartedUtc);
    }

    public static EngineText ElevatedDiagnostic => EngineText.Of(EngineTexts.GHubElevated);

    /// <summary>Elevado, o SDK só funciona se o agente do G HUB também estiver elevado.</summary>
    public static bool IsBlockedByElevation(bool selfElevated, bool? agentElevated) => selfElevated && agentElevated != true;

    private static (bool? Present, bool? Elevated, int? ProcessId, DateTimeOffset? StartedUtc) CaptureAgents(int sessionId, bool checkElevation)
    {
        try
        {
            var agents = Process.GetProcessesByName("lghub_agent");
            try
            {
                bool found = false, unknown = false, elevated = false, elevationUnknown = false;
                int? selectedProcess = null;
                DateTimeOffset? selectedStart = null;
                foreach (var agent in agents)
                {
                    try
                    {
                        if (agent.SessionId != sessionId || agent.HasExited) continue;
                        found = true;
                        int id = agent.Id;
                        if (checkElevation)
                        {
                            switch (IsElevated(id))
                            {
                                case true: elevated = true; break;
                                case null: elevationUnknown = true; break;
                            }
                        }
                        DateTimeOffset? started = null;
                        try { started = new DateTimeOffset(agent.StartTime.ToUniversalTime()); }
                        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
                        // During replacement, wait conservatively for the newest observed agent in this session.
                        if (selectedProcess == null || started is { } actualStart && (selectedStart == null || actualStart > selectedStart.Value))
                            (selectedProcess, selectedStart) = (id, started);
                    }
                    catch (InvalidOperationException) { /* O agente encerrou entre a enumeração e a leitura. */ }
                    catch (Win32Exception) { unknown = true; }
                }
                return (found ? true : unknown ? null : false, elevated ? true : elevationUnknown ? null : false,
                    selectedProcess, selectedStart);
            }
            finally { foreach (var agent in agents) agent.Dispose(); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return (null, null, null, null); }
    }

    private static bool? IsElevated(int processId)
    {
        const uint QueryLimitedInformation = 0x1000, TokenQuery = 0x0008;
        const int TokenElevationClass = 20;
        nint process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == 0) return null;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out nint token)) return null;
            try
            {
                return GetTokenInformation(token, TokenElevationClass, out int elevated, sizeof(int), out _) ? elevated != 0 : null;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenProcess(uint access, bool inherit, int processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    private sealed class NativeSdk : ILogitechRgbSdk
    {
        private readonly nint _library;
        private readonly InitWithName? _namedInit;
        private readonly Init? _legacyInit;
        private readonly SetTargetDevice _target;
        private readonly SetColorPercent _color;
        private readonly EndSession _shutdown;

        public NativeSdk(string path)
        {
            _library = NativeLibrary.Load(path);
            try
            {
                if (NativeLibrary.TryGetExport(_library, "LogiLedInitWithName", out var namedInit))
                    _namedInit = Marshal.GetDelegateForFunctionPointer<InitWithName>(namedInit);
                if (NativeLibrary.TryGetExport(_library, "LogiLedInit", out var legacyInit))
                    _legacyInit = Marshal.GetDelegateForFunctionPointer<Init>(legacyInit);
                if (_namedInit == null && _legacyInit == null)
                    throw new EntryPointNotFoundException("LogiLedInitWithName / LogiLedInit");
                _target = GetExport<SetTargetDevice>("LogiLedSetTargetDevice");
                _color = GetExport<SetColorPercent>("LogiLedSetLighting");
                _shutdown = GetExport<EndSession>("LogiLedShutdown");
            }
            catch
            {
                NativeLibrary.Free(_library);
                throw;
            }
        }

        private T GetExport<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

        public bool HasNamedInitialization => _namedInit != null;
        public bool HasLegacyInitialization => _legacyInit != null;
        public bool Initialize(LogitechRgbInitialization method) => (method == LogitechRgbInitialization.Legacy || _namedInit == null) && _legacyInit != null
            ? _legacyInit() : _namedInit!("LinkFlow");
        public bool SelectTarget(int type) => _target(type);
        public bool SetLighting(int r, int g, int b) => _color(r, g, b);
        public void Shutdown() => _shutdown();
        public void Dispose() => NativeLibrary.Free(_library);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool Init();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool InitWithName([MarshalAs(UnmanagedType.LPStr)] string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool SetTargetDevice(int type);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool SetColorPercent(int red, int green, int blue);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void EndSession();
    }
}
