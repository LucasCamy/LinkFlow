using LinkFlow.App.Services;
using LinkFlow.Core;

namespace LinkFlow.App.ViewModels;

public static class SetupUiText
{
    private static string T(string pt, string en) => OperationalText.Pick(pt, en);
    public static string Title => T("Configurar este computador", "Set up this computer");
    public static string ImportTitle => T("Importar com revisão", "Import with review");
    public static string Intro => T("Confira o hardware, organize os dispositivos e traga perfis com os destinos revisados.", "Review hardware, organize devices and bring profiles with reviewed destinations.");
    public static string Open => T("Assistente de configuração", "Setup assistant");
    public static string NewComputer => T("Este computador ainda não foi revisado no assistente.", "This computer has not been reviewed in the assistant yet.");
    public static string ChangedComputer => T("O hardware mudou desde a última revisão. Confira o mapeamento deste computador.", "Hardware has changed since the last review. Check this computer's mapping.");
    public static string ReviewedComputer => T("Configuração deste computador revisada", "This computer's setup was reviewed");
    public static string ReadOnly => T("Aguardando conexão de controle e um snapshot atual para aplicar.", "Waiting for a control connection and a current snapshot to apply.");
    public static string Stale => T("A configuração ou o hardware mudou. Recomece a revisão para usar o estado atual.", "Configuration or hardware changed. Restart the review to use the current state.");
    public static string Restart => T("Recomeçar revisão", "Restart review");
    public static string Next => T("Continuar", "Continue");
    public static string Back => T("Voltar", "Back");
    public static string Cancel => T("Cancelar", "Cancel");
    public static string Close => T("Fechar", "Close");
    public static string Apply => T("Aplicar configuração revisada", "Apply reviewed configuration");
    public static string Detected => T("Hardware informado pelo motor", "Hardware reported by the engine");
    public static string DetectHelp => T("As leituras e capacidades vêm do controlador já aberto pelo motor. Disponibilidade pode mudar ao conectar ou remover peças.", "Readings and capabilities come from the controller already owned by the engine. Availability can change when components are connected or removed.");
    public static string NoHub => T("Sem hub LINK conectado. O assistente continua útil para sensores e integrações disponíveis.", "No LINK hub connected. The assistant still supports sensors and available integrations.");
    public static string Devices => T("Dispositivos deste computador", "Devices on this computer");
    public static string DeviceHelp => T("Nomes e grupos ficam neste computador. As curvas e velocidades só mudam se você escolher importar o controle ativo.", "Names and groups stay on this computer. Curves and speeds change only if you choose to import active control.");
    public static string Name => T("Nome", "Name");
    public static string Group => T("Grupo (opcional)", "Group (optional)");
    public static string NameLimit => T("Use nomes de até 80 caracteres e grupos de até 40 caracteres.", "Use names of up to 80 characters and groups of up to 40 characters.");
    public static string TargetGroup => T("Grupo de destino", "Destination group");
    public static string Integrations => T("Destinos da iluminação", "Lighting destinations");
    public static string Unavailable => T("Indisponível agora", "Unavailable now");
    public static string Profiles => T("Perfis e backup", "Profiles and backup");
    public static string ImportHelp => T("Você pode configurar este PC sem importar. Escolha um backup .linkflow para revisar os perfis, dispositivos e sensores de origem.", "You can set up this PC without importing. Choose a .linkflow backup to review source profiles, devices and sensors.");
    public static string ChooseFile => T("Escolher backup…", "Choose backup…");
    public static string ClearFile => T("Remover da revisão", "Remove from review");
    public static string NoFile => T("Nenhum backup selecionado.", "No backup selected.");
    public static string ProfilesSection => T("Perfis salvos", "Saved profiles");
    public static string ControlSection => T("Controle ativo e curvas de grupos", "Active control and group curves");
    public static string FansSection => T("Nomes, grupos e ajustes individuais", "Names, groups and individual settings");
    public static string LightingSection => T("Cores e efeitos de iluminação", "Lighting colors and effects");
    public static string LcdSection => T("Conteúdo e mídias do LCD", "LCD content and media");
    public static string UiSection => T("Preferências da interface", "Interface preferences");
    public static string RenameHelp => T("Nome de destino. Marque Substituir somente para trocar um perfil existente; o padrão cria uma cópia com nome distinto.", "Destination name. Check Replace only to replace an existing profile; the default creates a copy with a distinct name.");
    public static string Replace => T("Substituir", "Replace");
    public static string Mapping => T("Revisar dispositivos e sensores", "Review devices and sensors");
    public static string MappingHelp => T("Cada dispositivo precisa de um destino compatível ou da escolha Ignorar. Sugestões usam apenas uma chave exata. Bombas e ventoinhas conhecidas têm destinos separados.", "Each device needs a compatible destination or an explicit Skip choice. Suggestions use exact keys only. Known pumps and fans have separate destinations.");
    public static string Unresolved => T("Escolha um destino…", "Choose a destination…");
    public static string Skip => T("Ignorar neste computador", "Skip on this computer");
    public static string SkipUnmatched => T("Ignorar os que estão sem destino", "Skip unresolved devices");
    public static string Suggestion => T("Correspondência exata sugerida — confirme na revisão.", "Suggested exact match — confirm during review.");
    public static string UnknownRole => T("Tipo não informado no backup: escolha o destino explicitamente.", "Backup has no device type: choose the destination explicitly.");
    public static string ConfirmMaps => T("Revisei os destinos, os dispositivos ignorados e as fontes das curvas.", "I reviewed destinations, skipped devices and curve sources.");
    public static string SensorHelp => T("Uma fonte ausente não é trocada silenciosamente. Você pode escolher outra fonte disponível ou manter a original com velocidade de proteção.", "A missing source is never silently replaced. Choose another available source or retain the original with protective speed.");
    public static string ProtectedSource => T("Manter a fonte original com proteção", "Keep original source with protection");
    public static string NoMapping => T("Nenhum ajuste selecionado precisa de mapeamento de dispositivos ou sensores.", "No selected settings require device or sensor mapping.");
    public static string Review => T("Revisão final", "Final review");
    public static string LocalPreserved => T("Calibrações, proteções, automações e alvos de GPU deste PC são preservados na importação. Perfis importados usam ventoinha da GPU automática e proteção quando a fonte da curva faltar. Os destinos de iluminação continuam sendo os escolhidos para este PC.", "Import preserves this PC's calibration, safety, automation and GPU targets. Imported profiles use automatic GPU fan control and protection if a curve source is missing. Lighting destinations remain those selected for this PC.");
    public static string Linked => T("Segue a política global", "Follows global policy");
    public static string Manual(byte percent) => T($"Manual · {percent}%", $"Manual · {percent}%");
    public static string Policy(FanControlMode mode, byte percent, CurveSource source) => mode == FanControlMode.Curve
        ? T("Curva · ", "Curve · ") + Source(source) : T($"Potência fixa · {percent}%", $"Fixed speed · {percent}%");
    public static string NoWrites => T("Nada será aplicado antes da revisão final. Cancelar descarta esta revisão.", "Nothing is applied before the final review. Cancel discards this review.");
    public static string Applying => T("Enviando a configuração revisada…", "Submitting reviewed configuration…");
    public static string Accepted => T("Configuração aceita pelo motor. Acompanhe persistência e confirmação dos dispositivos em Operações.", "Configuration accepted by the engine. Follow persistence and device confirmation in Operations.");
    public static string Persistence => T("Gravação", "Persistence");
    public static string Confirmation => T("Confirmação", "Confirmation");
    public static string Calibration => T("Calibrar ventoinhas (opcional)", "Calibrate fans (optional)");
    public static string CalibrationHelp => T("A calibração mede as ventoinhas deste PC. Ela tem sua própria confirmação e não é iniciada ao concluir o assistente.", "Calibration measures this PC's fans. It has its own confirmation and does not start when the assistant finishes.");
    public static string Loading => T("Lendo backup…", "Reading backup…");
    public static string Failed => T("Não foi possível concluir. ", "Could not complete. ");
    public static string ConfirmNeeded => T("Escolha os destinos e confirme a revisão dos mapeamentos.", "Choose destinations and confirm the mapping review.");
    public static string Fan => T("Ventoinha", "Fan");
    public static string Pump => T("Bomba", "Pump");
    public static string Unknown => T("Tipo desconhecido", "Unknown type");
    public static string Source(CurveSource source) => source switch { CurveSource.Cpu => "CPU", CurveSource.Gpu => "GPU", CurveSource.Coolant => T("Líquido", "Coolant"), _ => T("Maior entre CPU e GPU", "Maximum of CPU and GPU") };
    public static string Stage(int step) => step switch { 0 => T("1 de 5 · Computador", "1 of 5 · Computer"), 1 => T("2 de 5 · Dispositivos", "2 of 5 · Devices"), 2 => T("3 de 5 · Perfis", "3 of 5 · Profiles"), 3 => T("4 de 5 · Mapeamento", "4 of 5 · Mapping"), 4 => T("5 de 5 · Revisão", "5 of 5 · Review"), _ => T("Concluído", "Completed") };
    public static string ImportStage(int step) => step switch { 2 => T("1 de 3 · Perfis", "1 of 3 · Profiles"), 3 => T("2 de 3 · Mapeamento", "2 of 3 · Mapping"), 4 => T("3 de 3 · Revisão", "3 of 3 · Review"), _ => T("Concluído", "Completed") };
    public static string Error(Exception ex)
    {
        if (UiLanguage.Culture.TwoLetterISOLanguageName == "pt") return ex.Message;
        return ex.Message switch
        {
            "Aguardando uma conexão e leituras atuais do motor." => ReadOnly,
            "Configuração ou hardware mudou. Recomece a revisão." => Stale,
            "Confirme a revisão dos mapeamentos." => ConfirmNeeded,
            "Mapeamento ignorado com destino." => "A skipped device cannot have a destination.",
            "Escolha um destino compatível ou ignore cada dispositivo explicitamente." => "Choose a compatible destination or explicitly skip every device.",
            "Dois dispositivos de origem não podem usar o mesmo destino." => "Two source devices cannot use the same destination.",
            "Revise a fonte da curva ou escolha manter a fonte com proteção." => "Review the curve source or retain the original with protection.",
            "Escolha grupos de destino distintos ou ignore a curva de grupo." => "Choose distinct destination groups or explicitly skip the group curve.",
            "Escolha nomes únicos de até 80 caracteres para os perfis." => "Choose unique profile names of up to 80 characters.",
            "Já existe um perfil com esse nome. Renomeie ou escolha substituí-lo." => "A profile already has this name. Rename it or explicitly choose Replace.",
            _ => ex.Message
        };
    }
}
