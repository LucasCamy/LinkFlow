using LinkFlow.Core.Ipc;
using System.Text.Json;

namespace LinkFlow.Tests;

public sealed class RxIdentifyTests
{
    private static CommandReceipt Identify(LinkFlowEngine engine, params string[] keys) =>
        engine.ExecuteCommand(new() { Kind = PipeProtocol.IdentifyRx, Payload = JsonSerializer.SerializeToNode(keys) });

    [Fact]
    public void Pin_survives_identification_and_only_changes_hub()
    {
        var config = new ControlConfig { Rgb = { R = 0, G = 0, B = 255 } };
        var original = config.Rgb.Clone();
        config.Rgb.RxColors["SIM-RX-02"] = "#00FF00";
        Assert.False(config.Rgb.SameOutputFor(original, RgbTargets.Hub));
        Assert.True(config.Rgb.SameLcdThemeAs(original));
        Assert.True(config.Rgb.SameOutputFor(original, RgbTargets.Gpu));
        using var f = new EngineFixture(config);
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastLeds?[25] == 255);
        Assert.Equal(255, f.Hw.Hub.LastLeds![2]);
        Assert.Equal(255, f.Hw.Hub.LastLeds![50]);
        Identify(f.Engine, "SIM-RX-02");
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastLeds?[24] == 255);
        Identify(f.Engine);
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastLeds?[25] == 255);
        f.Engine.UpdateConfig(c => c.Rgb.RxColors.Clear());
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastRgb is { B: 255 });
    }

    [Fact]
    public void Boost_is_opt_in_and_releases_gradually()
    {
        var curve = new FanCurveConfig();
        Assert.False(curve.ThermalBoost);
        Assert.False(curve.SameAs(new() { ThermalBoost = true }));
        var assist = new ThermalAssist();
        Assert.Equal(100, assist.Sample(null, null, 45, null, 0));
        Assert.Equal(98, assist.Sample(null, null, null, null, 1000));
        Assert.Equal(0, assist.Sample(null, null, null, null, 15000));
        Assert.Equal(75, assist.Sample(null, null, null, 350, 30000));
        Assert.Equal(90, assist.Sample(90, null, null, 0, 45000));
        Assert.Equal(90, assist.Sample(null, 85, null, null, 60000));
    }

    [Theory]
    [InlineData(RgbEffect.Static)]
    [InlineData(RgbEffect.Palette)]
    public void Only_selected_rx_pixels_change_and_cancel_restores_original(RgbEffect effect)
    {
        using var f = new EngineFixture(new ControlConfig
        {
            Rgb = { Effect = effect, R = 0, G = 0, B = 255, Palette = ["#0000FF"], SpreadOnFans = false }
        });
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastRgb is { B: 255 });
        long revision = f.Engine.GetConfig().Revision;
        Assert.Equal(CommandState.NotVerifiable, Identify(f.Engine, "SIM-RX-01", "SIM-RX-02", "SIM-RX-03").State);
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastLeds != null);
        var pixels = f.Hw.Hub.LastLeds!;
        for (int i = 0; i < pixels.Length; i += 3)
            Assert.Equal(i < 72 ? new byte[] { 255, 0, 0 } : new byte[] { 0, 0, 255 }, pixels[i..(i + 3)]);
        Identify(f.Engine);
        EngineFixture.WaitUntil(() => f.Hw.Hub.LastRgb is { B: 255 });
        Assert.Equal(revision, f.Engine.GetConfig().Revision);
        Assert.Equal(CommandState.Rejected, Identify(f.Engine, "SIM-TITAN").State);
        Assert.Equal(CommandState.Rejected, Identify(f.Engine, "unknown").State);
    }
}
