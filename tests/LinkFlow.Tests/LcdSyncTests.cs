namespace LinkFlow.Tests;

public sealed class LcdSyncTests
{
    [Theory]
    [InlineData(RgbEffect.Static)]
    [InlineData(RgbEffect.Rainbow)]
    [InlineData(RgbEffect.Palette)]
    public void Optional_gamma_uses_fan_channels_at_the_same_phase(RgbEffect effect)
    {
        var rgb = new RgbConfig { Effect = effect, R = 0, G = 71, B = 255,
            Palette = ["#0047FF", "#00C2FF", "#00FFB3"] };
        var corrected = rgb.Clone();
        corrected.LcdUseLedGamma = true;
        Assert.False(rgb.SameLcdThemeAs(corrected));
        Assert.True(rgb.SameOutputFor(corrected, RgbTargets.Hub));
        foreach (long frame in new long[] { 0, 1725, 3525, 5400 })
        {
            var fan = rgb.OutputFor(RgbTargets.Hub, frame, 0);
            var lcd = corrected.ForLcd(frame);
            Assert.Equal((fan.R, fan.G, fan.B), (lcd.R, lcd.G, lcd.B));
            var original = rgb.ForLcd(frame);
            var (r, g, b, _) = RgbEffects.ColorAt(rgb, frame);
            Assert.Equal((r, g, b), (original.R, original.G, original.B));
        }
    }

    [Fact]
    public void Transfer_rate_reports_successful_frames_and_clears_on_manual_mode()
    {
        using var fixture = new EngineFixture(new ControlConfig { Rgb = { Effect = RgbEffect.Rainbow } });
        EngineFixture.WaitUntil(() => fixture.Engine.GetSnapshot() is { LcdSendFps: > 1, LcdWriteMs: >= 0 });
        fixture.Engine.UpdateConfig(c => c.Lcd.AutoStream = false);
        EngineFixture.WaitUntil(() => fixture.Engine.GetSnapshot() is { LcdSendFps: null, LcdWriteMs: null });
    }

    [Fact]
    public void Animated_ring_changes_between_sensor_refreshes()
    {
        using var fixture = new EngineFixture(new ControlConfig
        {
            Rgb = { Effect = RgbEffect.Rainbow, EffectSpeed = 10 }
        }, o => { o.LcdFrameInterval = TimeSpan.FromMinutes(1); o.HubRgbMinInterval = TimeSpan.FromMilliseconds(60); });
        EngineFixture.WaitUntil(() => fixture.Hw.Lcd.LastFrame != null);
        var initial = fixture.Hw.Lcd.LastFrame!;
        EngineFixture.WaitUntil(() => fixture.Hw.Lcd.Frames >= 5 && !initial.SequenceEqual(fixture.Hw.Lcd.LastFrame!), 3000);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Manual_or_unsynced_lcd_does_not_stream_rgb(bool auto, bool sync)
    {
        using var fixture = new EngineFixture(new ControlConfig
        {
            Lcd = { AutoStream = auto }, Rgb = { SyncLcd = sync, Effect = RgbEffect.Rainbow }
        }, o => o.LcdFrameInterval = TimeSpan.FromMinutes(1));
        EngineFixture.WaitUntil(() => fixture.Hw.Lcd.Frames > 0);
        var count = fixture.Hw.Lcd.Frames;
        await Task.Delay(300);
        Assert.Equal(count, fixture.Hw.Lcd.Frames);
    }
}
