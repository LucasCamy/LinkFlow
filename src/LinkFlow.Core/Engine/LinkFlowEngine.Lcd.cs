using System.Diagnostics;
using System.Text.Json;

namespace LinkFlow.Core;

public sealed partial class LinkFlowEngine
{
    private double? _lcdSendFps, _lcdWriteMs;

    // A escrita USB é síncrona. Esta fila nunca acumula JPEGs nem espera por uma chamada à GPU.
    private async Task LcdLoopAsync(CancellationToken ct)
    {
        using var composer = new LcdComposer(_opt.MediaLibraryOnly);
        var clock = new RgbFrameClock();
        int interval = RgbFrameClock.IntervalMs(_opt.HubRgbMinInterval);
        LcdConfig? previous = null;
        RgbConfig? program = null, sent = null;
        EngineSnapshot? snapshot = null;
        long reconnect = 0, metrics = 0, media = 0, lastSend = 0;
        var sample = new LcdTransferSample();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool requested = Interlocked.Exchange(ref _lcdRequested, 0) == 1;
                ControlConfig cfg;
                lock (_configLock) cfg = _config;
                var lcd = cfg.Lcd;
                if (!ReferenceEquals(previous, lcd))
                {
                    if (previous != null) composer.Prune(lcd);
                    requested |= previous == null || JsonSerializer.Serialize(previous, Json.Compact) != JsonSerializer.Serialize(lcd, Json.Compact);
                    previous = lcd;
                }
                requested |= program == null || !program.SameLcdThemeAs(cfg.Rgb);
                program = cfg.Rgb;

                if (Interlocked.Exchange(ref _forceReconnectLcd, 0) == 1)
                {
                    _lcd.Disconnect();
                    reconnect = 0;
                }
                if (Interlocked.Exchange(ref _usbChangedLcd, 0) == 1) reconnect = 0;
                long now = Stopwatch.GetTimestamp();
                if (!_lcd.IsConnected && now >= reconnect)
                {
                    requested |= SafeCall(() => _lcd.Connect());
                    reconnect = now + Ticks(_opt.ReconnectInterval);
                }
                lock (_stateLock)
                {
                    _lcdConnected = _lcd.IsConnected;
                    if (!_lcdConnected || !lcd.AutoStream || requested)
                    {
                        _lcdSendFps = _lcdWriteMs = null;
                        sample.Reset();
                    }
                }

                var wait = _opt.TelemetryInterval;
                if (_lcd.IsConnected && (requested || lcd.AutoStream))
                {
                    bool animate = lcd.HasAnimatedTheme(program);
                    long frame = clock.FrameTime(RgbEffects.Now, interval);
                    bool contentDue = requested || now >= metrics || now >= media;
                    if (contentDue || (animate && clock.IsDue(frame, interval)))
                    {
                        var theme = program.ForLcd(frame);
                        // Nos trechos constantes da paleta, só enviamos se houver conteúdo novo.
                        if (contentDue || sent == null || !sent.SameLcdThemeAs(theme))
                        {
                            if (requested || snapshot == null || now >= metrics)
                            {
                                snapshot = GetSnapshot();
                                metrics = now + Ticks(_opt.LcdFrameInterval);
                            }
                            lastSend = Stopwatch.GetTimestamp();
                            var (jpeg, next) = composer.ComposeJpeg(lcd, snapshot, theme);
                            bool timedMedia = composer.IsAnimating || (lcd.Mode == LcdMode.Media && lcd.Media.Count > 1);
                            media = timedMedia ? lastSend + Ticks(next) : long.MaxValue;
                            long writeStart = Stopwatch.GetTimestamp();
                            bool ok = _lcd.SendJpegFrame(jpeg);
                            long done = Stopwatch.GetTimestamp();
                            sent = ok ? theme : null;
                            clock.RecordFrame(frame, interval, Stopwatch.GetElapsedTime(lastSend, done));
                            ReportDeviceCommandResult("lcd", cfg.Revision, ok);
                            lock (_stateLock)
                            {
                                _lcdConnected = _lcd.IsConnected;
                                _lcdStatus = composer.Status;
                                _rgbLcdOk = program.SyncLcd ? ok : null;
                                if (ok && lcd.AutoStream)
                                {
                                    if (sample.Add(writeStart, done) is { } result)
                                        (_lcdSendFps, _lcdWriteMs) = result;
                                }
                                else
                                {
                                    sample.Reset();
                                    _lcdSendFps = _lcdWriteMs = null;
                                }
                            }
                        }
                        else clock.RecordFrame(frame, interval);
                    }

                    wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), Math.Min(metrics, media));
                    if (animate) wait = Min(wait, clock.UntilNextFrame(RgbEffects.Now, interval));
                    var remaining = TimeSpan.FromMilliseconds(60) - Stopwatch.GetElapsedTime(lastSend);
                    if (wait < remaining) wait = remaining;
                }
                else if (!_lcd.IsConnected)
                    wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), reconnect);
                await WaitAsync(_lcdSignal, Clamp(wait), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Error("Erro na fila do LCD", ex);
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
    }

    private sealed class LcdTransferSample
    {
        private long _start;
        private int _frames;
        private double _writesMs;

        public void Reset() => _start = 0;

        public (double Fps, double WriteMs)? Add(long writeStart, long done)
        {
            if (_start == 0)
            {
                _start = done;
                _frames = 0;
                _writesMs = 0;
                return null;
            }
            _frames++;
            _writesMs += Stopwatch.GetElapsedTime(writeStart, done).TotalMilliseconds;
            double seconds = Stopwatch.GetElapsedTime(_start, done).TotalSeconds;
            if (seconds < 2) return null;
            var result = (Math.Round(_frames / seconds, 1), Math.Round(_writesMs / _frames, 1));
            _start = done;
            _frames = 0;
            _writesMs = 0;
            return result;
        }
    }
}
