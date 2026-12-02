using System.IO;
using System.Text.Json;
using LinkFlow.App.Services;

namespace LinkFlow.Tests;

public sealed class UiSettingsShutdownTests
{
    [Fact]
    public async Task Final_settings_are_snapshotted_and_the_save_timer_stops_once()
    {
        string directory = Path.Combine(Path.GetTempPath(), "LinkFlow-settings-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "ui.json");
            var settings = new UiSettingsService(path);
            settings.Update(value => { value.CloseToTray = false; value.WindowWidth = 1234; });
            Task<bool> first = settings.StopAndFlushAsync();
            Assert.Same(first, settings.StopAndFlushAsync());
            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(5)));
            var saved = JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(path), Json.Compact)!;
            Assert.False(saved.CloseToTray);
            Assert.Equal(1234, saved.WindowWidth);
            Assert.Throws<ObjectDisposedException>(() => settings.Update(value => value.CloseToTray = true));
            settings.Flush(); // An emergency fallback cannot schedule another save after stopping.
            Assert.Equal(saved.WindowWidth, JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(path), Json.Compact)!.WindowWidth);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
