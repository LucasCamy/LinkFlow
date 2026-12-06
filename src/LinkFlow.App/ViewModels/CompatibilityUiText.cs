using LinkFlow.App.Services;

namespace LinkFlow.App.ViewModels;

/// <summary>Presentation only. Capability identifiers and decisions never depend on translated text.</summary>
public static class CompatibilityUiText
{
    private static string T(string pt, string en) => UiLanguage.Culture.TwoLetterISOLanguageName == "pt" ? pt : en;
    public static string Title => T("O que funciona neste PC", "What works on this PC");
    public static string Intro => T("Identificação, leituras e controle são verificados separadamente. As funções acompanham o estado dos dispositivos.", "Identification, readings and control are checked separately. Features follow the current device state.");
    public static string EvidenceHelp => T("Controle disponível indica uma interface oferecida pela integração; a resposta física depende do equipamento. Identificar uma peça não garante acesso aos seus sensores ou controles.", "Available control means the integration exposes an interface; physical response depends on the hardware. Identifying a component does not guarantee access to its sensors or controls.");
    public static string DetectedCount => T("Itens identificados", "Identified items");
    public static string MonitoringCount => T("Com monitoramento disponível", "With monitoring available");
    public static string ControlCount => T("Com controle disponível", "With control available");
    public static string Search => T("Buscar componente ou função", "Search components or features");
    public static string All => T("Todos", "All");
    public static string Controllable => T("Com controle", "With control");
    public static string Attention => T("Requer atenção", "Needs attention");
    public static string RefreshInventory => T("Atualizar inventário", "Refresh inventory");
    public static string RefreshControllers => T("Rebuscar controladores", "Rescan controllers");
    public static string RefreshHelp => T("Atualizar inventário relê as peças no Windows. Rebuscar controladores usa a descoberta do motor e pode restabelecer o controle normal dos dispositivos.", "Refresh inventory reads components from Windows again. Rescan controllers uses the engine discovery and may restore normal device control.");
    public static string Catalog => T("Integrações implementadas (referência)", "Implemented integrations (reference)");
    public static string CatalogHelp => T("Este catálogo descreve o escopo dos adaptadores. A disponibilidade neste computador aparece no relatório acima.", "This catalog describes adapter scope. Availability on this computer is shown in the report above.");
    public static string Empty => T("Nenhum componente corresponde ao filtro.", "No components match this filter.");
    public static string WaitingInventory => T("Lendo o inventário do Windows em segundo plano…", "Reading Windows inventory in the background…");
    public static string InventoryFailed => T("Não foi possível ler o inventário. As capacidades informadas pelo motor continuam disponíveis abaixo.", "Inventory could not be read. Capabilities reported by the engine remain available below.");
    public static string InventoryPartial => T("Inventário parcial: algumas categorias não puderam ser lidas. Isso não comprova ausência das peças.", "Partial inventory: some categories could not be read. This does not prove that components are absent.");
    public static string InventoryComplete => T("Inventário atualizado", "Inventory updated");
    public static string Simulation => T("SIMULAÇÃO · Este relatório não comprova compatibilidade com hardware físico.", "SIMULATION · This report does not prove compatibility with physical hardware.");
    public static string Disconnected => T("Sem conexão atual com o motor. As peças do inventário permanecem identificadas; leituras e controles precisam de nova confirmação.", "No current engine connection. Inventory components remain identified; readings and controls need fresh confirmation.");
    public static string ReadOnly => T("Sessão somente leitura. As capacidades do hardware são exibidas, mas alterações estão bloqueadas.", "Read-only session. Hardware capabilities are shown, but changes are blocked.");
    public static string Detected => T("Identificado", "Identified");
    public static string NotDetected => T("Não identificado", "Not identified");
    public static string DetectionUnknown => T("Identificação não confirmada", "Identification unconfirmed");
    public static string Available => T("Disponível", "Available");
    public static string OutputFailed => T("Envio falhou", "Output failed");
    public static string Unavailable => T("Indisponível agora", "Unavailable now");
    public static string Unsupported => T("Sem integração", "No integration");
    public static string NotApplicable => T("Não se aplica", "Not applicable");
    public static string Checking => T("Verificando", "Checking");
    public static string OnDemand => T("Sob demanda", "On demand");
    public static string Unknown => T("Não confirmado", "Unconfirmed");
    public static string FreshReading => T("Leitura atual fornecida pelo motor.", "Current reading provided by the engine.");
    public static string MissingReading => T("O provedor não forneceu uma leitura válida atual. Modelo, driver ou permissões podem limitar esta função.", "The provider has not supplied a current valid reading. Model, driver or permissions may limit this feature.");
    public static string ExpiredReading => T("A última leitura está vencida ou inválida; aguardando uma nova aquisição válida.", "The last reading is stale or invalid; waiting for a new valid acquisition.");
    public static string ProviderChecking => T("Aguardando a primeira verificação do provedor.", "Waiting for the provider's first check.");
    public static string EngineMissing => T("Aguardando uma conexão e um snapshot atual do motor.", "Waiting for an engine connection and a current snapshot.");
    public static string InventoryOnly => T("Identificação e especificações do Windows; isso não comprova controle do dispositivo.", "Windows identification and specifications; this does not establish device control.");
    public static string InventoryUnknown => T("A leitura desta categoria está pendente ou falhou.", "Reading this category is pending or failed.");
    public static string InventoryAbsent => T("Nenhum componente desta categoria foi informado pelo Windows.", "Windows did not report a component in this category.");
    public static string GpuControl => T("O provedor oferece uma interface de controle de rotação. A aceitação de comandos não comprova a resposta física.", "The provider exposes a fan speed control interface. Command acceptance does not prove physical response.");
    public static string GpuNoControl => T("O provedor não oferece controle de rotação para a GPU selecionada. Ler RPM não significa poder alterar a velocidade.", "The provider does not expose fan control for the selected GPU. Reading RPM does not imply speed control.");
    public static string GpuControlUnknown => T("O motor não informou evidência de controle. Serviços antigos precisam ser atualizados para reportar esta capacidade.", "The engine did not report control evidence. Older services need updating to report this capability.");
    public static string GpuScope => T("Sensores e rotação correspondem à GPU selecionada pelo motor; outras GPUs podem constar apenas no inventário.", "Sensors and fan control refer to the GPU selected by the engine; other GPUs may appear only in inventory.");
    public static string BoardFanScope => T("Conectores de ventoinha da placa-mãe ainda não têm um adaptador de controle implementado.", "Motherboard fan headers do not yet have an implemented control adapter.");
    public static string BoardRgbScope => T("Somente o controlador MSI Mystic Light compatível com a integração HID implementada. Outras placas ou revisões exigem suporte próprio.", "Only MSI Mystic Light controllers compatible with the implemented HID integration. Other boards or revisions require their own support.");
    public static string RamRgbScope => T("Integração para Corsair Vengeance RGB DDR5 em AMD AM5; requer PawnIO. Marca e geração, isoladamente, não confirmam compatibilidade.", "Integration for Corsair Vengeance RGB DDR5 on AMD AM5; requires PawnIO. Brand and generation alone do not confirm compatibility.");
    public static string GpuRgbScope => T("Canal de iluminação ASUS/NVIDIA Aura compatível; disponibilidade não comprova luz emitida.", "Compatible ASUS/NVIDIA Aura lighting channel; availability does not prove emitted light.");
    public static string GpuRgb => T("RGB da placa de vídeo", "Graphics card RGB");
    public static string GpuRgbIdentity => T("Em PCs com várias GPUs, este controlador pode pertencer a outra placa além da monitorada. A associação física entre as duas integrações não está confirmada.", "On PCs with multiple GPUs, this controller may belong to a different card than the monitored one. The physical association between the two integrations is unconfirmed.");
    public static string LogitechScope => T("Requer G HUB na sessão do usuário, com controle de iluminação por aplicativos permitido. O SDK não comprova a resposta de cada periférico.", "Requires G HUB in the user session with application lighting control allowed. The SDK does not prove the response of each peripheral.");
    public static string LogitechSession => T("Aguardando evidência do SDK na sessão local; o serviço do Windows não pode confirmar esta capacidade sozinho.", "Waiting for SDK evidence in the local session; the Windows service cannot confirm this capability alone.");
    public static string LogitechDisabled => T("A integração está desativada em Iluminação; o SDK não é inicializado apenas para verificar compatibilidade.", "The integration is disabled in Lighting; the SDK is not initialized just to check compatibility.");
    public static string HubScope => T("Controle das ventoinhas e bombas reconhecidas no Corsair iCUE LINK System Hub. Outros hubs exigem um adaptador próprio.", "Control of recognized fans and pumps on the Corsair iCUE LINK System Hub. Other hubs require their own adapter.");
    public static string HubMissing => T("O adaptador não está conectado a um hub compatível. Isso não comprova ausência física; outro programa pode estar usando o dispositivo.", "The adapter is not connected to a compatible hub. This does not prove physical absence; another program may be using the device.");
    public static string LcdScope => T("Display Corsair iCUE LINK LCD compatível com a integração atual. Outros displays não são controlados por este adaptador.", "Corsair iCUE LINK LCD display compatible with the current integration. Other displays are not controlled by this adapter.");
    public static string ModuleNoSpeed => T("Este módulo não é uma ventoinha ou bomba reconhecida; ocupar um canal LINK não oferece controle de rotação.", "This module is not a recognized fan or pump; occupying a LINK channel does not provide speed control.");
    public static string DiskDemand => T("A coleta de sensores dos discos está inativa. Abra o painel ou detalhes de armazenamento para verificar as métricas fornecidas pelo seu equipamento.", "Disk sensor collection is inactive. Open the dashboard or storage details to check metrics provided by your hardware.");
    public static string ControlRejected => T("A integração está disponível, mas o último envio foi recusado ou falhou. Consulte Controle e histórico para os resultados dos comandos.", "The integration is available, but the last output was rejected or failed. See Control and history for command results.");
    public static string ServicePermissions => T("Para sensores restritos, use o serviço do LinkFlow instalado. Verifique também drivers e programas que disputam o hardware.", "For restricted sensors, use the installed LinkFlow service. Also check drivers and programs competing for hardware access.");
    public static string Inventory => T("Identificação e especificações", "Identification and specifications");
    public static string Temperature => T("Temperatura", "Temperature");
    public static string Load => T("Utilização", "Utilization");
    public static string Power => T("Potência", "Power");
    public static string Clock => T("Frequência", "Clock");
    public static string MemoryUsage => T("Uso de memória", "Memory usage");
    public static string Vram => T("Memória de vídeo", "Video memory");
    public static string FanReadings => T("Leitura de rotação", "Fan speed readings");
    public static string FanControl => T("Controle de rotação", "Fan speed control");
    public static string Rgb => T("Iluminação RGB", "RGB lighting");
    public static string Capacity => T("Espaço dos volumes", "Volume capacity");
    public static string DiskActivity => T("Atividade e leitura/escrita", "Activity and read/write");
    public static string NetworkTraffic => T("Download e upload", "Download and upload");
    public static string Coolant => T("Temperatura do líquido", "Coolant temperature");
    public static string Display => T("Métricas, imagens e GIFs", "Metrics, images and GIFs");
    public static string Hub => T("Hub e dispositivos LINK", "LINK hub and devices");
    public static string Registry => T("Registro de adaptadores", "Adapter registry");
    public static string AdapterDecision(LinkFlow.Core.HardwareAdapterSelection selection)
    {
        string name = selection.AdapterName ?? Registry;
        string state = selection.State switch
        {
            LinkFlow.Core.HardwareAdapterSelectionState.Selected => T("Integração selecionada", "Selected integration"),
            LinkFlow.Core.HardwareAdapterSelectionState.NoMatch => T("Sem correspondência", "No match"),
            LinkFlow.Core.HardwareAdapterSelectionState.DiscoveryUnavailable => T("Descoberta não confirmada", "Discovery unconfirmed"),
            LinkFlow.Core.HardwareAdapterSelectionState.MissingDependency => T("Dependência ausente", "Missing dependency"),
            LinkFlow.Core.HardwareAdapterSelectionState.SessionRequired => T("Sessão local necessária", "Local session required"),
            _ => Checking
        };
        string reason = selection.Reason switch
        {
            "generic-sensor-provider" => T("Provedor geral de sensores; cada leitura continua dependendo do hardware e driver.", "General sensor provider; each reading still depends on hardware and drivers."),
            "usb-identifiers-and-report-match" => T("Identificadores USB e descritor compatíveis.", "Matching USB identifiers and descriptor."),
            "all-matching-hubs-selected" => T($"{selection.CandidateCount} hubs selecionados; leitura e controle independentes por controlador.", $"{selection.CandidateCount} hubs selected; independent readings and control per controller."),
            "manual-gpu-selected" => T("GPU escolhida manualmente; barramento PCI associado ao controlador.", "Manually selected GPU; PCI bus associated with the controller."),
            "manual-gpu-unavailable" => T("A GPU escolhida está ausente ou não tem associação PCI inequívoca. Outra placa não será usada em seu lugar.", "The selected GPU is absent or lacks an unambiguous PCI association. Another card will not be used in its place."),
            "pci-vendor-and-subvendor-match" => T("Fabricante e subfabricante PCI compatíveis; o protocolo ainda precisa responder.", "Matching PCI vendor and subvendor; the protocol still needs to respond."),
            "amd-am5-corsair-ddr5-candidate" => T("Plataforma AMD AM5 e memória Corsair DDR5 identificadas; módulos confirmados pela integração.", "AMD AM5 platform and Corsair DDR5 identified; modules are verified by the integration."),
            "hardware-identifiers-not-matched" => T("Os identificadores ou a plataforma não correspondem a esta integração.", "The identifiers or platform do not match this integration."),
            "discovery-unavailable" or "matching-failed" => T("Não foi possível confirmar os metadados; isso não comprova ausência física.", "Metadata could not be confirmed; this does not prove physical absence."),
            "adapter-construction-failed" => T("A integração correspondente não pôde ser carregada.", "The matching integration could not be loaded."),
            "adapter-release-failed" => T("A integração anterior ainda não foi liberada; outro controlador não será aberto em paralelo.", "The previous integration has not been released; another controller will not be opened in parallel."),
            "pawnio-missing" => T("PawnIO não foi encontrado. A integração SMBus não foi aberta.", "PawnIO was not found. The SMBus integration was not opened."),
            "ghub-sdk-missing" => T("Biblioteca do SDK G HUB não encontrada.", "G HUB SDK library not found."),
            "interactive-session-required" => T("O SDK Logitech pertence à sessão do usuário, não ao serviço SYSTEM.", "The Logitech SDK belongs to the user session, not the SYSTEM service."),
            "interactive-sdk-installed" => T("SDK instalado na sessão local; a inicialização ainda confirma sua disponibilidade.", "SDK installed in the local session; initialization still verifies availability."),
            "multiple-candidates-one-selected" => T($"{selection.CandidateCount} candidatos; somente um alvo é selecionado nesta versão.", $"{selection.CandidateCount} candidates; only one target is selected in this version."),
            "multiple-candidates-one-integration" => T($"{selection.CandidateCount} GPUs candidatas; a integração faz sua própria seleção, separada dos sensores.", $"{selection.CandidateCount} candidate GPUs; the integration performs its own selection, separately from sensors."),
            "simulated-provider" => T("Escolha simulada para demonstração; não verifica hardware físico.", "Simulated selection for demonstration; does not verify physical hardware."),
            _ => T("Aguardando resolução pela fila de hardware.", "Waiting for resolution by the hardware lane.")
        };
        return state + ": " + name + ". " + reason + (selection.TargetId == null ? string.Empty : T(" Alvo: ", " Target: ") + selection.TargetId);
    }
}
