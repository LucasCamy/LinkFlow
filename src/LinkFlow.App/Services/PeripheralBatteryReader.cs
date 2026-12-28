using System.IO;
using System.Security.Cryptography;
using System.Text;
using HidSharp;

namespace LinkFlow.App.Services;

/// <summary>Consultas locais independentes do SDK de iluminação. Nunca abre hubs RGB ou interfaces de teclado/mouse.</summary>
internal sealed class PeripheralBatteryReader
{
    private readonly Dictionary<string, (PeripheralBattery Reading, DateTimeOffset At)> _lastReadings = new(StringComparer.OrdinalIgnoreCase);
    private readonly BatteryRuntimeEstimator _runtime = new();
    private Pro3DockEstimator? _dock;
    private readonly Dictionary<string, ProXBattery> _headsets = new(StringComparer.OrdinalIgnoreCase);

    // O caminho distingue receptores iguais. Não guardar endereço Bluetooth nem série no ui.json.
    internal static string DeviceKey(string path, string model) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant() + "|" + model)));

    internal IReadOnlyList<PeripheralBattery> Read(CancellationToken token)
    {
        var result = new List<PeripheralBattery>();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var receivers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DeviceList.Local.GetHidDevices())
        {
            token.ThrowIfCancellationRequested();
            void Add(PeripheralBattery b) => result.Add(b with { DeviceId = DeviceKey(d.DevicePath, b.Name) });
            try
            {
                if (d.VendorID == 0x046D && d.ProductID is 0xC547 or 0x0ABA && d.GetMaxOutputReportLength() == 20)
                {
                    if (d.ProductID == 0x0ABA)
                    {
                        using var stream = Open(d);
                        string path = d.DevicePath;
                        if (!_headsets.TryGetValue(path, out var battery)) _headsets[path] = battery = new();
                        if (ReadHeadset(stream, battery, token) is { } item)
                        {
                            present.Add(path);
                            Add(item);
                        }
                    }
                    else
                    {
                        receivers.Add(d.DevicePath);
                        if (ReadLightspeed(d, token) is { } peripheral) Add(peripheral);
                    }
                }
                else if (d.VendorID == 0x2DC8 && d.ProductID is 0x310B or 0x3109)
                {
                    int length = d.GetMaxInputReportLength();
                    if (length != 64 || PeripheralBattery.Pro3Receiver(d.ProductID, length, d.GetProductName()) is not { } pad)
                        continue;
                    string path = d.DevicePath;
                    var port = NativeDevices.UsbPort(path);
                    if (port is { } usb)
                    {
                        path = $"{usb.Hub}|{usb.Port}";
                        pad = pad with { Name = $"{pad.Name} · USB #{usb.Port}" };
                    }
                    pad = pad with { DeviceId = DeviceKey(path, pad.Name) };
                    var reading = ReadPro3(d, pad, token);
                    // Sem uma porta estável, não associar históricos entre os modos HID.
                    if (port.HasValue)
                        reading = (_dock ??= new()).Update(reading, DateTimeOffset.UtcNow);
                    result.Add(reading);
                }
                else if (PeripheralBattery.ControllerName(d.VendorID, d.ProductID) is string name &&
                         (d.VendorID == 0x054C ? d.GetMaxInputReportLength() is 64 or 78
                             : d.GetMaxInputReportLength() is 32 or 34))
                {
                    PeripheralBattery? reading = null;
                    try
                    {
                        using var stream = Open(d);
                        reading = ReadController(stream, d, token);
                    }
                    catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
                    {
                        // Mesmo quando o jogo ocupa a interface, o controle continua presente.
                    }
                    Add(reading ?? new(name, null, BatteryState.Connected));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Dispositivo em repouso, ocupado por um jogo ou removido durante a leitura.
                // Não reaproveitar percentuais anteriores.
            }
        }
        foreach (string path in _headsets.Keys.Where(key => !present.Contains(key)).ToArray())
            _headsets.Remove(path);
        foreach (string path in _lastReadings.Keys.Where(key => !receivers.Contains(key)).ToArray())
            _lastReadings.Remove(path);
        _runtime.Update(result, Environment.TickCount64);
        return result.OrderBy(b => b.Name, StringComparer.Ordinal)
            .ThenBy(b => b.State == BatteryState.ReceiverOnly)
            .ThenBy(b => b.DeviceId, StringComparer.Ordinal).ToArray();
    }

    private static PeripheralBattery ReadPro3(HidDevice device, PeripheralBattery pad, CancellationToken token)
    {
        try
        {
            uint usage = device.ProductID == 0x310B ? 0xFF7A0001u : 0x008C0001u;
            if (device.GetMaxOutputReportLength() != 64 ||
                !device.GetReportDescriptor().DeviceItems.Any(item => item.Usages.GetAllValues().Contains(usage)))
                return pad;

            // Uma consulta de estado sem alterar o modo, suspender os controles
            // ou escrever configuração. Ignorar respostas de outros clientes.
            using var stream = Open(device);
            var request = new byte[64];
            request[0] = 0x81;
            request[1] = 0x04;
            request[2] = 0x03;
            request[4] = 0x23;
            request[5] = 0x01;
            token.ThrowIfCancellationRequested();
            stream.WriteTimeout = 200;
            stream.Write(request);
            long deadline = Environment.TickCount64 + 200;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) break;
                stream.ReadTimeout = (int)remaining;
                if (pad.Pro3Status(stream.Read()) is { } status) return status;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // Preservar a presença do receptor quando o canal não estiver disponível.
        }
        return pad;
    }

    private PeripheralBattery? ReadLightspeed(HidDevice device, CancellationToken token)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                using var stream = Open(device);
                if (attempt > 0) stream.ReadTimeout = 900;
                if (ReadReceiver(stream, token) is { } reading)
                {
                    _lastReadings[device.DevicePath] = (reading, DateTimeOffset.Now);
                    return reading;
                }
            }
            catch (TimeoutException) { token.ThrowIfCancellationRequested(); }
        }
        // O receptor continua conectado mesmo quando o dispositivo dorme.
        return _lastReadings.TryGetValue(device.DevicePath, out var last)
            ? Unavailable(last.Reading, last.At, DateTimeOffset.Now) : null;
    }

    internal static PeripheralBattery Unavailable(PeripheralBattery reading, DateTimeOffset at, DateTimeOffset now)
    {
        var age = now - at;
        return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(5)
            ? reading with { State = BatteryState.Unknown, LastSeen = at, Runtime = null }
            : new(reading.Name, null, BatteryState.Unknown);
    }

    private static HidStream Open(HidDevice d)
    {
        var stream = d.Open();
        stream.ReadTimeout = 450;
        stream.WriteTimeout = 450;
        return stream;
    }

    private static PeripheralBattery? ReadController(HidStream stream, HidDevice d, CancellationToken token)
    {
        // A leitura da calibração ativa o relatório completo do DualSense em Bluetooth básico.
        bool requested = false;
        long end = Environment.TickCount64 + 500;
        while (Environment.TickCount64 < end)
        {
            token.ThrowIfCancellationRequested();
            byte[] report = stream.Read();
            if (PeripheralBattery.Controller(d.VendorID, d.ProductID, report) is { } reading)
                return reading;
            if (d.VendorID != 0x054C) continue;
            if (report.Length != 78 || report[0] != 1) break;
            if (!requested)
            {
                int length = d.GetMaxFeatureReportLength();
                if (length is < 41 or > 1024) break;
                var calibration = new byte[length];
                calibration[0] = 0x05;
                stream.GetFeature(calibration);
                requested = true;
            }
        }
        return null;
    }

    private static PeripheralBattery? ReadReceiver(HidStream stream, CancellationToken token)
    {
        const byte slot = 1; // LIGHTSPEED C547 dos dois modelos validados
        byte feature = Feature(stream, slot, 0x1004, token);
        if (feature == 0 || Query(stream, slot, feature, 0, token) is not { } capabilities ||
            (capabilities[5] & 2) == 0 || Query(stream, slot, feature, 1, token) is not { } status)
            return null;

        byte names = Feature(stream, slot, 5, token);
        if (names == 0 || Query(stream, slot, names, 0, token) is not { } info || info[4] is 0 or > 64)
            return null;
        var bytes = new byte[info[4]];
        for (int i = 0; i < bytes.Length; i += 16)
        {
            var part = Query(stream, slot, names, 1, token, (byte)i);
            if (part == null) return null;
            part.AsSpan(4, Math.Min(16, bytes.Length - i)).CopyTo(bytes.AsSpan(i));
        }
        string model = Encoding.UTF8.GetString(bytes).TrimEnd('\0').Trim();
        if (model.Length == 0 || model.Any(char.IsControl)) return null;
        if (model == "G915 X LS TKL") model = "G915 X LIGHTSPEED TKL";
        return PeripheralBattery.Unified("Logitech " + model, status.AsSpan(4));
    }

    private static PeripheralBattery? ReadHeadset(HidStream stream, ProXBattery battery, CancellationToken token)
    {
        const byte slot = 255;
        byte feature = Feature(stream, slot, 0x1F20, token);
        if (feature == 0) return null;
        Span<int> samples = stackalloc int[3];
        int flags = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            if (i > 0 && token.WaitHandle.WaitOne(120)) token.ThrowIfCancellationRequested();
            if (Query(stream, slot, feature, 0, token) is not { } r) return null;
            if (i > 0 && r[6] != flags) return null;
            flags = r[6];
            samples[i] = r[4] * 256 + r[5];
            if (samples[i] is < 3100 or > 4400) return null;
        }
        samples.Sort();
        return battery.Update(samples[1], flags, Environment.TickCount64);
    }

    private static byte Feature(HidStream stream, byte slot, ushort id, CancellationToken token)
        => Query(stream, slot, 0, 0, token, (byte)(id >> 8), (byte)id)?[4] ?? 0;

    // HID++ 2.0, relatório longo. Filtra eventos e respostas de outros clientes.
    private static byte[]? Query(HidStream stream, byte slot, byte feature, int function,
        CancellationToken token, byte arg0 = 0, byte arg1 = 0)
    {
        token.ThrowIfCancellationRequested();
        var request = new byte[20];
        request[0] = 0x11;
        request[1] = slot;
        request[2] = feature;
        request[3] = (byte)((function << 4) | 0x0D);
        request[4] = arg0;
        request[5] = arg1;
        stream.Write(request);
        long end = Environment.TickCount64 + 600;
        while (Environment.TickCount64 < end)
        {
            token.ThrowIfCancellationRequested();
            byte[] reply = stream.Read();
            if (reply.Length != 20 || reply[0] != 0x11 || reply[1] != slot) continue;
            if (reply[2] == feature && reply[3] == request[3]) return reply;
            if (reply[2] == 0xFF && reply[3] == feature && reply[4] == request[3]) break;
        }
        return null;
    }
}
