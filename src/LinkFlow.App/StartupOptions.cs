using System.Globalization;
using LinkFlow.App.Services;

namespace LinkFlow.App;

public sealed class StartupOptions
{
    /// <summary>Inicia escondido na bandeja (usado pelo "iniciar com o Windows").</summary>
    public bool StartInTray { get; private set; }

    /// <summary>Usa hardware simulado (testes/demonstração).</summary>
    public bool Simulate { get; private set; }

    /// <summary>Exporta diagnóstico limitado do envio Logitech, sem confirmar a luz física.</summary>
    internal bool PeripheralRgbDiagnosticsEnabled { get; private set; }

    /// <summary>Renderiza a janela num PNG e encerra (teste visual automatizado).</summary>
    public string? ScreenshotPath { get; private set; }
    public int ScreenshotPage { get; private set; }

    /// <summary>Teste visual: abre o painel de detalhes (cpu, gpu, coolant, fans, ram).</summary>
    public string? ScreenshotDetail { get; private set; }

    /// <summary>Teste visual: abre a ficha de um componente na tela Hardware (processor, graphics, storage…).</summary>
    public string? ScreenshotHardwareDetail { get; private set; }

    /// <summary>Idioma da interface só nesta execução ("pt-BR", "en"), sem alterar o salvo (testes e revisão da tradução).</summary>
    public string? Language { get; private set; }

    /// <summary>Teste visual: seleciona as N primeiras ventoinhas.</summary>
    public int ScreenshotSelect { get; private set; }
    public string? ScreenshotGroupName { get; private set; }
    public int? ScreenshotWidth { get; private set; }
    public int? ScreenshotHeight { get; private set; }

    public string? ServiceCommand { get; private set; }
    internal bool InstallDriverRequested { get; private set; }
    internal DriverIdentity? DriverToInstall { get; private set; }
    internal bool AcceptDriverLicense { get; private set; }

    /// <summary>Pede para a instância em execução encerrar de forma controlada (scripts de atualização).</summary>
    public bool ExitRunning { get; private set; }

    /// <summary>Espera este processo encerrar antes de iniciar (troca de modo / elevação).</summary>
    public int? WaitPid { get; private set; }
    internal bool WaitPidRequested { get; private set; }
    internal long? WaitStartFileTime { get; private set; }
    internal bool InvalidWaitIdentity { get; private set; }

    /// <summary>Short-lived helper; never initializes UI ownership, an engine or a native SDK.</summary>
    internal bool ExitGuardianRequested { get; private set; }
    internal AppExitGuardianTarget? ExitGuardian { get; private set; }

    /// <summary>Após o comando de serviço, reabre a interface como usuário comum.</summary>
    public bool LaunchUi { get; private set; }

    public static StartupOptions Parse(string[] args)
    {
        var o = new StartupOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a)
            {
                case "--tray":
                case "--minimized":
                    o.StartInTray = true;
                    break;
                case "--wait-pid":
                    o.WaitPidRequested = true;
                    o.WaitPid = int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0 ? pid : null;
                    if (o.WaitPid == null) o.InvalidWaitIdentity = true;
                    break;
                case "--wait-start-filetime":
                    var waitBirth = Next();
                    if (TryFileTime(waitBirth, out long waitFileTime)) o.WaitStartFileTime = waitFileTime;
                    else o.InvalidWaitIdentity = true;
                    break;
                case "--exit-guardian":
                    o.ExitGuardianRequested = true;
                    var parentPid = Next();
                    var parentBirth = Next();
                    if (int.TryParse(parentPid, NumberStyles.None, CultureInfo.InvariantCulture, out int guardianPid) && guardianPid > 0 &&
                        TryFileTime(parentBirth, out long guardianFileTime))
                        o.ExitGuardian = new(guardianPid, guardianFileTime);
                    break;
                case "--launch-ui":
                    o.LaunchUi = true;
                    break;
                case "--exit":
                    o.ExitRunning = true;
                    break;
                case "--simulate":
                    o.Simulate = true;
                    break;
                case "--peripheral-rgb-diagnostics":
                    o.PeripheralRgbDiagnosticsEnabled = true;
                    break;
                case "--screenshot":
                    o.ScreenshotPath = Next();
                    break;
                case "--page":
                    o.ScreenshotPage = int.TryParse(Next(), out var p) ? p : 0;
                    break;
                case "--detail":
                    o.ScreenshotDetail = Next();
                    break;
                case "--hw-detail":
                    o.ScreenshotHardwareDetail = Next();
                    break;
                case "--lang":
                    o.Language = Next();
                    break;
                case "--select":
                    o.ScreenshotSelect = int.TryParse(Next(), out var sel) ? sel : 0;
                    break;
                case "--screenshot-group":
                    var group = Next();
                    o.ScreenshotGroupName = group == null ? null : group[..Math.Min(group.Length, 80)];
                    break;
                case "--install-driver":
                    o.InstallDriverRequested = true;
                    var updateId = Next();
                    var revisionNumber = Next();
                    o.DriverToInstall = Guid.TryParseExact(updateId, "D", out Guid id) && id != Guid.Empty &&
                                        int.TryParse(revisionNumber, NumberStyles.None, CultureInfo.InvariantCulture, out int revision)
                        ? new DriverIdentity(id, revision) : null;
                    break;
                case "--accept-driver-license":
                    o.AcceptDriverLicense = true;
                    break;
                case "--size":
                    var parts = Next()?.Split('x');
                    if (parts is { Length: 2 } && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h))
                    {
                        o.ScreenshotWidth = w;
                        o.ScreenshotHeight = h;
                    }
                    break;
                case "--install-service":
                case "--uninstall-service":
                case "--start-service":
                case "--stop-service":
                    o.ServiceCommand = a[2..];
                    break;
            }
        }

        if (Environment.GetEnvironmentVariable("LINKFLOW_SIMULATE") == "1") o.Simulate = true;
        if (o.WaitStartFileTime != null && !o.WaitPidRequested) o.InvalidWaitIdentity = true;
        if (o.ExitGuardianRequested && (o.ExitRunning || o.WaitPidRequested || o.ServiceCommand != null || o.InstallDriverRequested || o.ScreenshotPath != null))
            o.ExitGuardian = null;
        if (o.ExitGuardianRequested && !(args.Length is 3 or 4 && args[0].Equals("--exit-guardian", StringComparison.OrdinalIgnoreCase) &&
            (args.Length == 3 || args[3].Equals("--simulate", StringComparison.OrdinalIgnoreCase))))
            o.ExitGuardian = null;
        return o;
    }

    private static bool TryFileTime(string? value, out long fileTime)
    {
        fileTime = 0;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed) || parsed <= 0) return false;
        try { _ = DateTimeOffset.FromFileTime(parsed); }
        catch (ArgumentOutOfRangeException) { return false; }
        fileTime = parsed;
        return true;
    }
}
