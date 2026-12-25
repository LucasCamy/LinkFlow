using System.IO;
using Microsoft.Win32;
using LinkFlow.App.Resources;

namespace LinkFlow.App.Services;

internal sealed record StartupItem(string Name, bool Disabled, bool Missing);
internal sealed record StartupReview(IReadOnlyList<StartupItem> Entries, int Running, int Automatic,
    IReadOnlyList<string> ExternalServices, bool Partial);

internal static class WindowsStartupReview
{
    private const string Current = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";
    private const string Approved = Current + @"Explorer\StartupApproved\";

    // Never invoke shell parsing, resolve network paths or treat inaccessible files as missing.
    internal static string? DirectProgram(string command)
    {
        string value = Environment.ExpandEnvironmentVariables(command.Trim());
        int end = value.StartsWith('"') ? value.IndexOf('"', 1) : value.IndexOfAny([' ', '\t']);
        if (value.StartsWith('"') && end < 2) return null;
        string path = (end < 0 ? value : value[..end]).TrimStart('"');
        if (path.Length < 7 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.Contains('%')) return null;
        return path;
    }

    private static bool Missing(string command)
    {
        if (DirectProgram(command) is not { } path) return false;
        try
        {
            if (new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
            File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return false;
    }

    public static StartupReview Read()
    {
        var entries = new List<StartupItem>();
        var external = new List<string>();
        int running = 0, automatic = 0;
        bool partial = false;
        foreach (var (hive, sub, approval) in new[]
        {
            (Registry.CurrentUser, Current + "Run", "Run"),
            (Registry.LocalMachine, Current + "Run", "Run"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32")
        })
        {
            try
            {
                using var run = hive.OpenSubKey(sub);
                using var state = hive.OpenSubKey(Approved + approval);
                if (run == null) continue;
                foreach (string name in run.GetValueNames())
                {
                    if (run.GetValue(name) is not string command) continue;
                    bool disabled = state?.GetValue(name) is byte[] { Length: > 0 } value && value[0] is 3 or 7;
                    entries.Add(new(name, disabled, Missing(command)));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            { partial = true; }
        }
        foreach (var location in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
        {
            try
            {
                var dir = Environment.GetFolderPath(location);
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                using var state = (location == Environment.SpecialFolder.Startup ? Registry.CurrentUser : Registry.LocalMachine)
                    .OpenSubKey(Approved + "StartupFolder");
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var name = Path.GetFileName(file);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    bool disabled = state?.GetValue(name) is byte[] { Length: > 0 } value && value[0] is 3 or 7;
                    entries.Add(new(name, disabled, false));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            { partial = true; }
        }
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
            foreach (var row in HardwareInventory.Query(
                "SELECT Name,StartMode,PathName FROM Win32_Service WHERE State='Running'",
                item => (Name: item["Name"] as string, Mode: item["StartMode"] as string, Path: item["PathName"] as string)))
            {
                running++;
                if (row.Mode != "Auto") continue;
                automatic++;
                if (row.Name != null && row.Path is { } path && DirectProgram(path) is { } exe
                    && !exe.StartsWith(windows, StringComparison.OrdinalIgnoreCase))
                    external.Add(row.Name);
            }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or TimeoutException)
        { partial = true; running = automatic = -1; external.Clear(); }
        return new(entries.OrderByDescending(x => x.Missing).ThenBy(x => x.Name).ToArray(),
            running, automatic, external.Order().ToArray(), partial);
    }

    internal static IEnumerable<WindowsDiagnosticEntry> Describe(StartupReview review)
    {
        var missing = review.Entries.Where(x => x.Missing).Select(x => x.Name).ToArray();
        if (missing.Length > 0)
            yield return new(Strings.Health_Missing, string.Join(", ", missing), Strings.Health_MissingHint);
        yield return new(Strings.Health_Startup, string.Format(Strings.Health_StartupCount, review.Entries.Count,
            review.Entries.Count(x => x.Disabled)), Strings.Health_StartupHint);
        yield return new(Strings.Health_Services, review.Running < 0 ? Strings.Win_Indisponivel :
            string.Format(Strings.Health_ServiceCount, review.Running, review.Automatic), Strings.Health_ServiceHint);
        if (review.ExternalServices.Count > 0)
            yield return new(Strings.Health_External, string.Join(", ", review.ExternalServices));
        foreach (var item in review.Entries)
            yield return new(item.Name, item.Disabled ? Strings.Health_Disabled : Strings.Health_Registered);
    }
}
