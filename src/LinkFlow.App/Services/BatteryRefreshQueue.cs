namespace LinkFlow.App.Services;

/// <summary>Uma única coleta por vez. Eventos durante uma leitura acordam a próxima.</summary>
internal sealed class BatteryRefreshQueue
{
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly object _gate = new();
    private bool _devicesChanged;
    private bool _confirm;

    internal TimeSpan NextInterval(bool visible) =>
        TimeSpan.FromSeconds(_confirm ? 3 : visible ? 10 : 30);

    internal void Request(bool devicesChanged = false)
    {
        lock (_gate)
        {
            _devicesChanged |= devicesChanged;
            if (_wake.CurrentCount == 0) _wake.Release();
        }
    }

    internal async Task WaitAsync(bool visible, CancellationToken token)
    {
        await _wake.WaitAsync(NextInterval(visible), token).ConfigureAwait(false);
        // O Windows pode anunciar várias interfaces para uma única conexão.
        // Aguardar a enumeração sem adiar indefinidamente se os eventos continuarem.
        lock (_gate)
        {
            _confirm = _devicesChanged;
            if (!_confirm) return;
        }

        await Task.Delay(500, token).ConfigureAwait(false);
        lock (_gate)
        {
            // Os eventos até aqui serão contemplados pela leitura que vai começar.
            _wake.Wait(0);
            _devicesChanged = false;
        }
        // Uma segunda leitura cobre controles Bluetooth ainda inicializando.
    }
}
