# ADR 0003 — Múltiplos hubs e seleção manual de GPU

- Data: 2026-12-06
- Estado: aceito
- Continuação dos ADRs 0001 e 0002.

## Decisão

Controlar simultaneamente até oito hubs reconhecidos pelo registro. Cada hub tem seu próprio proprietário em uma fila de segundo plano, reconexão, cache de aquisições e confirmações de comandos. O motor recebe uma visão composta, sem abrir outro controlador na interface. Um controlador travado não bloqueia leituras ou comandos dos outros.

Os canais globais são endereços internos de roteamento; a interface exibe o hub e o canal físico. As chaves passam a incluir o identificador opaco do hub. Ajustes e perfis antigos são migrados apenas quando a identidade antiga corresponde inequivocamente a um dispositivo descoberto. Colisões não são resolvidas por ordem de enumeração. Hubs desconectados conservam a última topologia conhecida e as leituras ficam indisponíveis, permitindo que a proteção acompanhe a perda de uma bomba.

A idade de RPM/temperatura é a da aquisição física, não a consulta ao cache. Receber um comando na fila não constitui confirmação do controlador. O retorno agregado só confirma envio aceito quando todos os destinos pedidos confirmaram o conteúdo atual. Efeitos RGB são divididos por hub na ordem publicada de dispositivos. O líquido global usa a maior temperatura válida entre as bombas. O desligamento e a retomada respeitam todos os proprietários.

Cada fila de hub usa velocidade de proteção antes da primeira política e se o motor deixar de renovar sua supervisão. Limites de bomba e proteções do motor continuam prioritários. Nenhum trabalhador substitui outro antes da liberação confirmada do controlador anterior.

## Escolha de GPU

Adicionar duas preferências de máquina, independentes dos perfis de ventilação: GPU para sensores/ventoinhas e GPU para RGB. O padrão é Automático. Opções e seleções ativas são publicadas pelo motor; a interface não enumera SDKs.

Sensores usam a identidade de dispositivo Windows publicada pelo provedor, convertida em ID opaco. Identificadores de índice e nomes comerciais não são usados para persistir uma seleção física. Quando o provedor não oferece identidade suficiente, a opção manual é indisponível. Ao trocar, a ventoinha da GPU anterior volta ao controle padrão antes de aplicar política à nova.

RGB continua restrito às GPUs ASUS/NVIDIA suportadas. A associação manual exige um barramento PCI conhecido e não ambíguo, que é verificado pelo backend NVAPI antes de sondar o controlador. O alvo atravessa o protocolo privado do processo RGB isolado. Alvo ausente, sem identidade ou ambíguo não autoriza usar outra GPU. Sensores e iluminação só são associados quando existe evidência suficiente.

As preferências são validadas, clonadas e persistidas com a revisão existente. Comandos remotos Fleet não podem trocar os alvos de hardware. A interface mostra pendência, preferência ausente e a seleção efetivamente ativa, em português e inglês.

## Migração e validação

- Dados anteriores são copiados antes da atualização local; a migração mantém ajustes, nomes, calibração e perfis quando o vínculo é único.
- Testes simulam canais repetidos, IDs repetidos, duas bombas, perda parcial, aquisições vencidas, bloqueio de um controlador, reconexão e confirmações parciais.
- Testes de GPU cobrem preferências ausentes, identidade estável, restauração da GPU anterior, alvo RGB explícito no processo isolado e serialização das preferências.
- Build sem avisos, suíte completa e inspeção da interface precedem o pacote autossuficiente e a atualização local.
- O computador atual valida a regressão com o hardware disponível; controle físico de dois hubs exige uma máquina equipada com dois controladores.

## Referências de implementação

O provedor 0.9.6 expõe a identidade Windows da GPU em `DeviceId`: [fonte fixada do LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/v0.9.6/LibreHardwareMonitorLib/Hardware/Gpu/NvidiaGpu.cs). O backend usa `NvAPI_GPU_GetBusId` (`0x1BE0B8E5`) da [interface oficial NVAPI](https://github.com/NVIDIA/nvapi/blob/main/nvapi_interface.h), antes de qualquer sondagem I²C no alvo manual.

## Limites e migração

O limite é de oito identidades de hub conhecidas por execução do motor, incluindo controladores temporariamente desconectados. O ID deriva do caminho HID e pode mudar ao trocar de porta USB; esse novo mapeamento precisa ser revisado. Um hub travado conserva a topologia e a idade real da última aquisição. Leituras ausentes ou vencidas não confirmam rotação. Perda parcial de RPM da bomba reinicializa somente o controlador afetado, mantendo a proteção global quando necessária.

Configuração passa ao esquema 3, com IDs de GPU opcionais validados. Clientes com esquema anterior não podem enviar uma substituição completa que apague esses alvos; configurações antigas em disco continuam migráveis. As duas preferências não fazem parte de perfis de ventilação nem podem ser alteradas pelo Fleet. Hubs usam chaves `hub:<id>/<dispositivo>`; somente associações únicas são migradas, preservando valores dos ajustes e perfis. A tela sinaliza mapeamentos legados ainda pendentes ou ambíguos.

A confirmação de velocidade publicada por hub decorre do retorno de sua chamada nativa. A confirmação agregada exige todos os destinos solicitados. Os quadros RGB aguardam confirmação sem tratar a simples espera na fila como falha nativa. Cada trabalhador entra em proteção antes da primeira política e após cinco segundos sem supervisão; confirmações e reconexões não renovam uma leitura física antiga. No encerramento, um proprietário não liberado impede transferir a posse para outro motor.

## Validação executada

Na revisão da release 3.3.0, os alertas e a calibração passaram a consumir somente novas aquisições físicas por canal. O fluxo RGB associa o aceite ao programa/configuração selecionado, exige uma escrita nativa de cada destino e permite que os quadros animados avancem nos trabalhadores saudáveis mesmo com outro hub bloqueado. Uma escrita da configuração anterior não confirma a nova. Encerramentos com espera expirada mantêm a posse e uma nova tentativa aguarda a saída real dos trabalhadores antes de liberar os recursos de sincronização. Regressões cobrem esses cenários; a suíte final passou com 1.237 testes, além dos 28 casos do instalador e 40 verificações de confiabilidade simulada.

- `dotnet build LinkFlow.slnx -c Release --no-restore -warnaserror`: sem avisos ou erros.
- `dotnet test tests/LinkFlow.Tests/LinkFlow.Tests.csproj -c Release --no-restore`: **1.191 testes aprovados**, sem falhas ou casos ignorados. Inclui 37 novos casos para roteamento, comandos bloqueados e parciais, proteção sem supervisão, falha parcial/reconexão, retomada assíncrona após reenumeração/suspensão, preservação de ajustes/perfis, GPU ausente ou ambígua, liberação da GPU anterior, seleção PCI, protocolo isolado, clientes antigos e restrições Fleet.
- Quatro capturas de Hardware → Controladores inspecionadas, em português/inglês e 1360×960/960×800; logs de binding vazios. Cartões de sensores/ventoinhas e iluminação compartilham a altura do conteúdo, mantendo dimensões iguais e os seletores alinhados mesmo com descrições de tamanhos diferentes. A versão estreita oferece rolagem vertical. Artefatos locais em `artifacts/hardware-routing-validation`.
- Aplicativo, serviço e CLI instalados foram atualizados com pacote autossuficiente de 527 arquivos e hashes SHA-256 verificados. Backup de binários, configuração principal, cópia de recuperação e preferências da interface foi criado; rollback restaura também o esquema anterior da configuração.
- No computador disponível, o serviço reencontrou **um hub com 12 dispositivos**, incluindo bomba e módulo LCD, sensores e RTX 4080. Leituras atuais, velocidades aceitas, LCD e RGB da GPU permaneceram disponíveis, sem modo de segurança. Comparação com o backup confirmou preservação semântica da configuração após qualificar as chaves LINK e migrar o esquema.
- A interface instalada aplicou manualmente a RTX 4080 nas duas integrações. O serviço confirmou `gpu.selection` e `rgb.gpu` com estado `Applied`, associação PCI explícita e RGB disponível. As duas preferências voltaram a Automático ao concluir o ensaio. A interface ficou aberta na nova aba para teste.
- Após a atualização final, Rebuscar controladores foi exercitado no hardware local: os 12 dispositivos, os 11 canais com tacômetro, LCD e RGB da GPU voltaram disponíveis, sem modo de segurança. A interface foi reaberta em Controladores com os dois cartões de GPU da mesma altura e seletores alinhados; as capturas mediram 176/176 px na janela larga e 193/193 px na estreita.
- Dois ou mais hubs foram exercitados com provedores gerenciados de teste. **O ensaio físico simultâneo requer um segundo hub**; esta máquina não certifica outros modelos, firmwares ou a emissão física de luz.
