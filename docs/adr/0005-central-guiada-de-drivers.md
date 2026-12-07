# ADR 0005 — Central guiada de drivers e fontes oficiais

- Data: 2026-12-06
- Estado: aceito
- Escolha de interface: **Central guiada**, revisada com o usuário.

## Contexto

A página exigia ações independentes para fabricantes, Windows Update e inventário. O mesmo botão “Baixar e instalar” podia apenas abrir um executável externo; o término desse processo não confirmava a instalação. As categorias dos instalados não formavam grupos visuais, e uma busca vazia no Windows Update podia exibir “Todos os drivers estão atualizados”, mesmo sem consultar os fabricantes.

O LinkFlow já possui inventário WMI, instalação por identidade/revisão do Windows Update, download de executáveis oficiais, validação Authenticode e registro de operações. Essas capacidades serão preservadas.

## Decisão

Adotar três abas: **Atualizações**, **Instalados** e **Fabricantes**. Uma ação **Verificar atualizações** consulta os catálogos suportados e o Windows Update de forma independente. A leitura local dos instalados não exige consulta à internet nem inicia instalações. Falhas de uma fonte preservam os resultados das outras e aparecem como consulta incompleta/indisponível, nunca como equipamento atualizado.

As capacidades e os resultados são dados tipados, separados dos textos da interface:

| Caminho | Ação | Evidência de conclusão |
| --- | --- | --- |
| Windows Update | Revisar e instalar | Resultado da API para a identidade e a revisão selecionadas; reinício apresentado separadamente. |
| Executável oficial NVIDIA/AMD | Baixar e abrir instalador | Versão esperada observada novamente no dispositivo identificado ou no pacote de chipset instalado. |
| Assistente oficial ou suporte | Acessar assistente / Abrir suporte | Apenas encaminhamento; não afirma que há atualização nem que houve instalação. |

Versões desconhecidas permanecem desconhecidas. Um pacote disponível sem versão instalada não é classificado automaticamente como atualização necessária. A comparação de versões usa o formato do respectivo fabricante; a versão comercial NVIDIA não é comparada diretamente à versão de quatro partes do Windows.

## Inventário e fabricantes

Enumerar dispositivos físicos presentes, incluindo HID, Bluetooth, monitores, câmeras e impressoras, com identidade de instância e código de problema quando fornecidos pelo Windows. O código 28 identifica ausência de driver; ausência de versão, sozinha, indica informação indisponível. Falhas na leitura dos drivers assinados não transformam todos os dispositivos em “sem driver”.

Os instalados são agrupados por categoria ou fornecedor do driver, com busca que preserva os grupos e suas contagens. Detalhes de INF, data e ID de hardware ficam dentro do dispositivo. A lista mantém rolagem e virtualização, inclusive ao agrupar. Categorias desconhecidas vão para **Outros**, sem presumir que sejam dispositivos de rede.

Separar fabricante do computador/placa-mãe, fornecedor do componente e editor do driver. Usar suporte do fabricante do computador para componentes personalizados quando disponível; usar o fornecedor correto para GPUs e periféricos reconhecidos. Um processador Intel, sozinho, não comprova a presença de dispositivo atualizável pelo Intel DSA. Links permanecem em domínios oficiais; modelo e origem são mostrados e podem ser copiados. Quando não existe uma página específica conhecida, abrir o centro oficial e apresentar o modelo, sem inventar uma URL.

## Revisão, progresso e confirmação

A revisão mostra dispositivo/pacote, origem, versões conhecidas e onde a instalação será concluída. Download e validação de assinatura têm progresso próprio. O usuário pode cancelar o download; o LinkFlow não encerra à força o instalador do fabricante.

Uma operação de driver por vez dentro do aplicativo. Durante um instalador externo, manter acompanhamento do processo e uma ação explícita para reler as versões. Um lançador pode terminar antes do instalador real: nesse caso o resultado é **Verificação pendente** e a releitura continua disponível. Encerramento do processo, código zero e desaparecimento de uma oferta não são usados como prova de alteração da versão. Reinício requerido mantém seu estado próprio.

Downloads continuam limitados aos domínios oficiais e aos editores esperados, preservando validação dos redirecionamentos, assinatura e origem da internet. Auto-Detect sem versão-alvo conhecida permanece sem confirmação automática. A consulta após a instalação também atualiza o inventário. O histórico reutiliza `SystemOperationJournal`; reabrir o aplicativo não converte operações interrompidas em sucesso.

O arquivo baixado permanece disponível enquanto o acompanhamento está pendente. Sua limpeza só é solicitada após confirmação ou encerramento explícito do acompanhamento e aguarda a saída do processo observado; o término antecipado de um lançador não remove sozinho o download.

## Limites e alternativas

- Não construir um repositório próprio de drivers nem reutilizar pacotes de agregadores. Driver Booster serve como referência de fluxo visual.
- Não automatizar cliques em assistentes externos, aceitar licenças em nome do usuário ou presumir argumentos silenciosos universais.
- Não misturar BIOS, firmware e utilitários promocionais à instalação de drivers. Firmware continua excluído das ofertas instaláveis do Windows Update.
- A primeira implementação instala um item revisado por vez. Seleção em lote depende de tratamento de conflitos e de resultados por pacote e não faz parte desta decisão.
- Novos catálogos precisam de identificação, validação e confirmação próprias. Os demais fabricantes continuam utilizáveis através do suporte oficial, sem promessa de comparação automática.

## Referências

- [Dell Command Update: verificar, revisar e instalar](https://www.dell.com/support/kbdoc/en-us/000108963/how-to-use-and-troubleshoot-dell-command-update-to-update-all-drivers-bios-and-firmware-for-your-system).
- [MSI Center: Live Update e instalação assistida](https://www.msi.com/support/technical_details/DT_Driver_Update).
- [NVIDIA App: download, instalação e informações do driver](https://www.nvidia.com/en-us/geforce/news/nvidia-app-download-and-features/).
- [AMD Auto-Detect: identificação e instalador oficial](https://www.amd.com/en/resources/support-articles/faqs/GPU-131.html).
- [Intel DSA](https://www.intel.com/content/www/us/en/support/detect.html) e [drivers personalizados pelo fabricante](https://www.intel.com/content/www/us/en/support/articles/000058958/graphics.html).
- [Inventário Plug and Play e códigos de problema do Windows](https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-pnpentity).

## Validação

Testar isolamento de falhas de fontes, ausência de versão, seleção de suporte por fabricante/modelo, classificação e filtros, identidade do alvo, normalização NVIDIA, chipset como pacote, confirmação pendente, reinício e bloqueio de operações concorrentes. Compilar com avisos como erros e executar a suíte existente. Inspecionar as três abas e o assistente nos dois idiomas e em larguras diferentes, usando simulação. A validação não instala drivers no computador de desenvolvimento.

## Evidências da implementação

- `dotnet build LinkFlow.slnx -c Release --no-restore -warnaserror`: aprovado sem avisos nem erros.
- Suíte completa: **1.287 testes aprovados**, incluindo **50 novos casos** de consulta independente, dados incompletos, classificação, busca, roteamento de suporte, comparação por identidade/versão, reinício, exclusão mútua e retenção do download. Inclui regressão para periféricos cujo fornecedor de driver é Microsoft ou cujo fabricante WMI está vazio: o suporte usa a marca identificada pela rota oficial, sem trocar o fornecedor mostrado no inventário. Resultado em `artifacts/drivers-validation/drivers-full.trx`.
- Dez capturas inspecionadas em português/inglês, nas janelas 1000×860 e 760×760: estado inicial, atualizações, categorias, fornecedores, driver ausente, fabricantes, revisão do executável oficial, revisão da licença, acompanhamento pendente e consulta parcial. Os dez logs de binding estão vazios. Capturas e medidas em `artifacts/drivers-validation/ui`.
- A lista de instalados recorta seu conteúdo pelo raio interno do painel, acompanhando o redimensionamento, para que o realce dos grupos preserve a borda arredondada. Quatro capturas adicionais em português/inglês, com grupos abertos/fechados e janela estreita, foram inspecionadas em `artifacts/drivers-validation/border-final`, todas sem erros de binding. A compilação e os **1.287 testes** foram repetidos após o ajuste (`artifacts/drivers-validation/drivers-final.trx`); o preflight isolado do instalador aprovou **28/28 casos**.
- A prévia de acompanhamento pendente mantém habilitadas a consulta e a releitura, bloqueia os botões de uma segunda instalação e permite encerrar explicitamente o acompanhamento. Os testes verificam que sair do lançador não apaga o arquivo, que a limpeza espera o processo e que perder o acompanhamento preserva os arquivos.
- A revisão não inicia operações. A simulação não consulta os catálogos reais, não abre executáveis externos e não aceita licenças reais. Nenhum driver foi instalado no computador de desenvolvimento durante esta validação.

A comparação automática continua limitada a GeForce e aos chipsets AMD reconhecidos. Assistentes e suporte manual são caminhos explícitos para os demais casos. Essas evidências verificam o comportamento do aplicativo e não certificam a instalação física de cada pacote em outros equipamentos.

## Instalação local para análise

Atendendo à solicitação de instalação, a cópia em `C:\Program Files\LinkFlow` foi atualizada de 3.2.8 para 3.3.0 com o instalador Development local. O instalador encerrou a interface e reiniciou o serviço de forma controlada, sem solicitar reinício do Windows. Foi criado backup dos binários, configuração, preferências e registro de desinstalação em `artifacts/local-update/drivers-20261206/backup-before-install`.

Os **527 arquivos publicados** foram conferidos por SHA-256. O arquivo principal de configuração permaneceu **idêntico ao backup**, incluindo curva ativa e as 12 entradas de dispositivos. O serviço reencontrou os 12 dispositivos LINK e informou RGB de GPU, placa-mãe e memória disponível.

A inspeção da interface instalada encontrou **226 dispositivos em sete grupos** e confirmou os caminhos de suporte de AMD, Corsair, Logitech, MSI e NVIDIA. Os ajustes dos títulos dos fabricantes e da borda foram aplicados somente à interface, com backups próprios e sem parar novamente o serviço. Após o ajuste da borda, o realce sob o mouse foi conferido com o primeiro grupo aberto e fechado. A interface foi reaberta na sessão normal do usuário e deixada em Drivers → Instalados. A configuração permaneceu idêntica ao backup feito imediatamente antes dessa atualização. Nenhuma instalação de driver foi iniciada nesta conferência. Evidências e manifests finais em `artifacts/local-update/drivers-20261206`.
