namespace LinkFlow.Core;

internal sealed class ThermalAssist
{
    private int _floor;
    private long _last = -20000;
    public int Sample(float? cpu, float? gpu, float? coolant, float? watts, long now)
    {
        static int Ramp(float? value, float start, float end, int cap) =>
            value is float v && float.IsFinite(v)
                ? (int)Math.Round(Math.Clamp((v - start) / (end - start), 0, 1) * cap) : 0;

        int target = Math.Max(Math.Max(Ramp(cpu, 50, 90, 90), Ramp(gpu, 40, 85, 90)),
            Math.Max(Ramp(coolant, 28, 45, 100), Ramp(watts, 50, 350, 75)));
        // Fast response to sustained load, slower release. Discard history after sleep.
        long elapsed = now - _last;
        _last = now;
        if (elapsed <= 0 || elapsed > 10000) return _floor = target;
        int step = Math.Max(1, (int)Math.Round(elapsed * (target > _floor ? 0.008 : 0.002)));
        return _floor += Math.Clamp(target - _floor, -step, step);
    }
}
