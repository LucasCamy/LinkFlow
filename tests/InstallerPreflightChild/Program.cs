using System.Text.Json;

// Only an isolated native-interop test process: no product references, SDK, hardware, SCM or registry.
if (args.Length != 4 || args[0] != "--preflight-child" || !int.TryParse(args[3], out int hold) || hold is < 0 or > 5000)
    return 87;
if (!Environment.Is64BitProcess || !args[1].StartsWith("Local\\LinkFlow.PreflightFixture.", StringComparison.Ordinal))
    return 87;
using var release = EventWaitHandle.OpenExisting(args[1]);
using var mutex = new Mutex(initiallyOwned: true, args[1] + ".Mutex");
mutex.ReleaseMutex(); // Deliberately outlives its already released mutex.
using (var ready = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write, FileShare.Read))
    JsonSerializer.Serialize(ready, new { processId = Environment.ProcessId, is64Bit = Environment.Is64BitProcess, hardwareInitialized = false });
if (!release.WaitOne(TimeSpan.FromSeconds(10))) return 1460;
Thread.Sleep(hold);
return 0;
