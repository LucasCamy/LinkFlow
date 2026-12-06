using LinkFlow.App.Services;

namespace LinkFlow.App.ViewModels;

public static class HardwareRoutingText
{
    private static string T(string pt, string en) => UiLanguage.Culture.TwoLetterISOLanguageName == "pt" ? pt : en;
    public static string Tab => T("Controladores", "Controllers");
    public static string Title => T("Controladores e GPUs", "Controllers and GPUs");
    public static string Intro => T("Todos os hubs LINK detectados são controlados juntos. Escolha as GPUs usadas em cada integração.", "All detected LINK hubs are controlled together. Choose the GPUs used by each integration.");
    public static string Sensors => T("GPU · sensores e ventoinhas", "GPU · sensors and fans");
    public static string Rgb => T("GPU · iluminação", "GPU · lighting");
    public static string Auto => T("Automático", "Automatic");
    public static string Apply => T("Aplicar seleção", "Apply selection");
    public static string Reset => T("Descartar alterações", "Discard changes");
    public static string Hubs => T("Hubs iCUE LINK", "iCUE LINK hubs");
    public static string HubHelp => T("Cada hub tem canais, leitura e reconexão próprios. As curvas, os grupos e os ajustes individuais continuam na tela Ventoinhas. O líquido global usa a maior temperatura válida entre as bombas.", "Each hub has its own channels, readings and reconnection. Curves, groups and individual settings remain on the Fans page. Global coolant uses the highest valid pump temperature.");
    public static string SensorHelp => T("A escolha vale para as leituras e o controle de rotação. Ao trocar, a GPU anterior volta ao controle automático.", "This choice applies to readings and fan control. Switching restores automatic fan control on the previous GPU.");
    public static string RgbHelp => T("ASUS/NVIDIA Aura compatível. A escolha manual exige uma associação PCI confirmada; uma opção indisponível não permite essa associação.", "Compatible ASUS/NVIDIA Aura. Manual selection requires a confirmed PCI association; an unavailable option does not provide that association.");
    public static string Missing => T("Preferência salva · indisponível", "Saved preference · unavailable");
    public static string Unselectable => T("associação indisponível", "association unavailable");
    public static string Dirty => T("Alterações ainda não enviadas.", "Changes have not been sent yet.");
    public static string Saved => T("A aplicação da preferência depende da resposta de cada integração. Um alvo ausente não será substituído por outra GPU.", "Applying the preference depends on each integration's response. A missing target will not be replaced by another GPU.");
    public static string Review => T("Há ajustes antigos com mapeamento pendente ou ambíguo. Revise os dispositivos na tela Ventoinhas antes de reaplicá-los.", "Some previous settings have pending or ambiguous mappings. Review devices on the Fans page before reapplying them.");
    public static string Active => T("Sensores ativos: ", "Active sensors: ");
    public static string RgbState => T("Iluminação: ", "Lighting: ");
    public static string Waiting => T("Aguardando confirmação", "Waiting for confirmation");
    public static string Connected => T("Conectado", "Connected");
    public static string Disconnected => T("Desconectado", "Disconnected");
    public static string Protecting => T("Proteção local ativa", "Local protection active");
    public static string Accepted => T("Velocidades aceitas", "Speeds accepted");
    public static string Pending => T("Velocidades pendentes", "Speeds pending");
    public static string Stale => T("Leitura atrasada", "Reading overdue");
    public static string NoHubs => T("Nenhum hub foi publicado pelo motor. A descoberta continua em segundo plano.", "No hubs have been published by the engine. Discovery continues in the background.");
    public static string Devices => T("dispositivos", "devices");
    public static string Channel => T("canal", "channel");
}
