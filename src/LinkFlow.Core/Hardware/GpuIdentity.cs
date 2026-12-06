using LibreHardwareMonitor.Hardware;

namespace LinkFlow.Core;

internal static class GpuIdentity
{
    // In the pinned provider this is cached Windows/D3D identity, not an SDK acquisition or an enumeration index.
    public static string? For(IHardware hardware)
    {
        try
        {
            string? deviceId = hardware.GetType().GetProperty("DeviceId")?.GetValue(hardware) as string;
            return string.IsNullOrWhiteSpace(deviceId) ? null : HardwareAdapterRegistry.PublicTargetId(deviceId);
        }
        catch { return null; }
    }
}
