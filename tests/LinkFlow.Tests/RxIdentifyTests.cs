using LinkFlow.Core.Ipc;
using System.Text.Json;

namespace LinkFlow.Tests;

public sealed class RxIdentifyTests
{
    private static CommandReceipt Identify(LinkFlowEngine engine, params string[] keys) =>
        engine.ExecuteCommand(new() { Kind = PipeProtocol.IdentifyRx, Payload = JsonSerializer.SerializeToNode(keys) });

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
