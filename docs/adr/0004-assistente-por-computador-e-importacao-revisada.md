# ADR 0004 — Assistente por computador e importação com mapeamento revisado

- Data: 2026-12-06
- Estado: aceito
- Continuação do item 3 do ADR 0001 e das identidades do ADR 0003.

## Decisão

Adicionar um assistente acessível em Hardware, com etapas de detecção, configuração dos dispositivos locais, escolha de perfis, mapeamento e revisão final. Abrir, avançar, voltar ou cancelar não grava configuração nem envia comandos ao hardware. Calibração continua optativa, em seu diálogo existente, após uma ação explícita.

O assistente usa somente os snapshots do motor proprietário do hardware. Permite nome/grupo por dispositivo, GPU de sensores/ventoinhas, GPU de iluminação e destinos de sincronização disponíveis. A conclusão da revisão é registrada por usuário e computador, vinculada à topologia observada; esse registro não é transportado pela importação de preferências.

Backups novos incluem um manifesto opcional de dispositivos (chave, nome, modelo e papel) capturado no snapshot existente. O formato continua legível sem manifesto e nenhum identificador é associado por posição, nome comercial ou ordem de enumeração.

## Importação

O usuário escolhe quais perfis e seções importar. Perfis de mesmo nome recebem um nome novo por padrão; substituição exige escolha explícita. A política ativa só muda se a seção de controle for escolhida.

Cada chave de dispositivo referenciada precisa de um destino local compatível ou da decisão explícita de ignorá-la. Correspondências exatas podem ser sugeridas, mas precisam ser revisadas. O mapeamento é um para um; bombas e ventoinhas com papel conhecido não são intercambiáveis. Backups antigos sem papel conhecido exigem seleção explícita. Fontes de curvas globais e de grupos também são revisadas; uma fonte ausente só pode ser mantida com proteção explícita. Módulos sem controle de rotação não recebem comandos de velocidade.

Calibrações importadas são descartadas; a calibração local permanece. Proteções, alvos de GPU e automações locais não são substituídos pelo backup. Perfis importados usam controle automático da ventoinha da GPU e fallback de curva com proteção. Cores podem ser importadas sem transportar os destinos de sincronização de outro PC. As escolhas de GPU no assistente são independentes dos perfis.

## Concorrência e confirmação

A revisão captura uma revisão de configuração e uma impressão da topologia. Mudança de configuração, desconexão, hardware alterado ou snapshot vencido bloqueia a aplicação e solicita nova revisão. O envio utiliza o comando existente com revisão esperada, sem rebase automático. Preparação de arquivos ocorre fora da thread visual e há uma segunda validação antes do envio.

Aceite da configuração, persistência e confirmação de dispositivos são apresentados separadamente. Não há promessa de resposta física a partir de metadados ou de um ACK. Desfazer continua disponível após aceite. A configuração do usuário não é aplicada automaticamente durante instalação ou ensaio do assistente.

O cliente aguarda a atualização da configuração autoritativa após receber o aceite, antes de registrar Desfazer, preferências ou conclusão. A revisão também vincula fontes de curva à GPU ativa observada; uma troca desse alvo exige nova revisão mesmo com a mesma lista de GPUs. Integrações temporariamente indisponíveis preservam a intenção de sincronização já salva. Os limites são 128 perfis, 512 curvas e 512 identidades de dispositivos por revisão, com nomes de grupo limitados a 80 caracteres e backup a 200 MiB.

## Validação prevista

- Testes de mapas exatos/ambíguos, ignorados, destinos duplicados, papéis incompatíveis e dispositivos desconectados.
- Backups antigos, manifesto opcional, persistência/exportação e perfis com nomes conflitantes.
- Preservação de calibração, proteções, GPUs e automações locais, fontes de curva indisponíveis e cópias independentes.
- Revisão obsoleta, cancelamento, revisão esperada e confirmação do serviço.
- Build com avisos como erros, suíte completa e inspeção do assistente nos dois idiomas e em duas larguras.

## Evidências da implementação

- Revisão para a release 3.3.0: **1.237 testes .NET aprovados**; build Release sem avisos; 28/28 casos do instalador e 40/40 verificações em cinco ciclos de confiabilidade simulada. Inclui regressões para recibo anterior à configuração autoritativa, preferências de integrações indisponíveis, troca da GPU ativa, limites do manifesto/curvas e rejeição de uma curva global marcada como grupo ignorado. Evidências locais em `artifacts/release-3.3.0-validation`.
- `dotnet build LinkFlow.slnx -c Release --no-restore -warnaserror`: aprovado, sem avisos ou erros.
- Suíte completa com **1.228 testes aprovados**, incluindo 37 novos casos de mapeamento e navegação. Um teste adicional de integração passou pelo pipe real com motor simulado: o perfil foi salvo com chaves locais e revisão esperada, sem ativar a política importada. Total de 38 novos casos nesta etapa; artefatos TRX em `artifacts/computer-setup-validation`.
- Os casos cobrem backups antigos, sugestões exatas ainda não confirmadas, destinos repetidos, bombas/ventoinhas/módulos, ignorados, fontes vencidas/ausentes, GPU em mudança, curvas de grupo, cópias de perfis, substituição explícita, calibração/proteções preservadas, revisão obsoleta, navegação sem escrita e conflito no envio final.
- Seis capturas inspecionadas entre português/inglês e janelas de 1000×860/760×760: computador, dispositivos, escolha de backup, mapeamento e revisão final. Logs de binding vazios; conteúdo longo usa rolagem e os cartões de GPU mantêm a mesma altura.
- Aplicativo, serviço e CLI instalados foram atualizados com pacote autossuficiente de 527 arquivos, hashes conferidos e backup de binários/configuração/preferências. O serviço reencontrou os 12 dispositivos LINK, sensores, LCD e RGB da GPU, sem modo de segurança.
- No computador local, abrir o assistente, avançar até a escolha de backup e cancelar preservou integralmente a configuração. O computador não foi marcado como revisado. O assistente foi reaberto na primeira etapa para teste do usuário.

A revisão é por usuário e computador. O manifesto descreve a origem, não certifica compatibilidade física; sugestões continuam dependentes de revisão. Backups sem metadados de papel exigem destinos explícitos. Novas integrações, calibração física automática e validação de modelos em outros computadores continuam fora desta etapa.
