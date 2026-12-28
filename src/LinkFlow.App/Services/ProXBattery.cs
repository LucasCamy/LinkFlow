namespace LinkFlow.App.Services;

/// <summary>Uma instância por receptor PRO X Wireless (046D:0ABA). Apenas a tensão é medida.</summary>
internal sealed class ProXBattery
{
    // Pontos de calibração do modelo, em mV e %. A fase final da carga é ambígua:
    // a tensão pode diminuir mesmo com a carga aumentando.
    private static readonly (int Mv, double Percent)[] Discharge =
    [
        (3293,0), (3420,4.72), (3533,9.28), (3581,11.4), (3613,12.96), (3635,14.23),
        (3644,15.03), (3648,15.58), (3653,16.65), (3657,18), (3662,20.18), (3665,21.01),
        (3675,22.54), (3681,23.66), (3702,28.75), (3708,30.36), (3722,35.12), (3729,37.31),
        (3734,39.09), (3738,40.76), (3746,44.58), (3756,48.97), (3764,52.2), (3773,55.43),
        (3783,58.44), (3797,62.17), (3809,64.92), (3819,66.91), (3830,68.79), (3846,71.11),
        (3911,79.33), (3944,84.16), (3975,88.21), (3992,89.92), (4025,92.5), (4035,93.59),
        (4052,95.78), (4083,98.6), (4086,98.98), (4098,99.86), (4102,100)
    ];
    private static readonly (int Mv, double Percent)[] Charge =
    [
        (3444,0.19), (3635,0.99), (3749,2.09), (3806,2.94), (3862,4.09), (3895,4.96),
        (3925,7), (3940,10), (3973,15), (3985,17.1), (4001,20), (4018,25), (4029,30),
        (4049,40), (4078,50), (4115,60), (4164,70), (4200,76.08)
    ];

    // Minutos de uso restantes na curva de descarga de referência do PRO X,
    // em passos de 5%. A descarga acelera perto do fim. Não é tempo até carregar.
    private static readonly int[] MinutesLeft =
        [0, 16, 42, 82, 148, 214, 280, 351, 423, 494, 565, 635, 708, 780, 854, 928, 1005, 1080, 1155, 1232, 1312];

    internal static TimeSpan? Runtime(double? percent)
    {
        if (percent is not (> 0 and <= 100)) return null;
        double step = percent.Value / 5;
        int i = Math.Min((int)step, MinutesLeft.Length - 2);
        return TimeSpan.FromMinutes(MinutesLeft[i] + (step - i) * (MinutesLeft[i + 1] - MinutesLeft[i]));
    }

    private double? _floor;
    private int? _lastDischarge;
    private long? _lastTick;

    private void Reset()
    {
        _floor = null;
        _lastDischarge = null;
    }

    private static double? Lookup((int Mv, double Percent)[] points, int mv)
    {
        if (mv < points[0].Mv) return null;
        for (int i = 1; i < points.Length; i++)
        {
            var (x, y) = points[i - 1];
            var (end, value) = points[i];
            if (mv <= end) return y + (mv - x) * (value - y) / (end - x);
        }
        return null;
    }

    // Cada leitura é a mediana de uma nova série. A referência sobrevive ao intervalo
    // de coleta, mas não a uma desconexão ou a um período longo sem confirmação.
    internal PeripheralBattery? Update(int mv, int flags, long tick)
    {
        if (flags is not (1 or 3 or 7))
        {
            Reset();
            return null;
        }
        if (mv is < 3100 or > 4400 || tick <= _lastTick) return null;
        if (tick - _lastTick > 300_000) Reset();
        _lastTick = tick;
        double? percent = null;
        var state = flags switch { 1 => BatteryState.OnBattery, 3 => BatteryState.Charging, _ => BatteryState.Full };
        if (flags == 1)
        {
            _floor = null;
            _lastDischarge = mv;
            percent = Lookup(Discharge, mv);
        }
        else if (flags == 3)
        {
            if (_lastDischarge is int last) _floor = Lookup(Discharge, last);
            _lastDischarge = null;
            if (_floor is double minimum && mv < 4200 && Lookup(Charge, mv) is double estimate)
                percent = Math.Max(minimum, estimate);
        }
        else
        {
            Reset();
            percent = 100;
        }
        return new("Logitech PRO X Wireless", percent is double p ? (int)Math.Round(p) : null,
            state, Estimated: percent.HasValue && flags != 7, Millivolts: mv)
        {
            Runtime = Runtime(percent)
        };
    }
}
