# ADR 0002 — Registro e seleção automática de adaptadores

- Data: 2026-12-06
- Estado: aceito
- Continuação do ADR 0001: registro e seleção automática das integrações existentes.

## Contexto e escopo

A fábrica real instanciava diretamente Corsair LINK/LCD, ASUS Aura, MSI Mystic Light e Corsair DDR5, mesmo em PCs sem esses equipamentos. O objetivo desta entrega é substituir essa escolha fixa por um registro extensível, com regras explícitas e verificáveis por identificadores, plataforma, dependências e contexto da sessão.

O registro seleciona integrações; o adaptador selecionado continua responsável por validar o protocolo e informar sua disponibilidade real. Uma correspondência no inventário não declara que um comando foi aplicado nem que houve resposta física.

## Decisões

1. Cada registro tem ID estável, função, prioridade, capacidades declaradas, domínio de descoberta, regra de correspondência e fábrica adiada. IDs duplicados são rejeitados. Adicionar um provedor não exige alterar o motor.
2. A descoberta é somente de metadados: interfaces HID e descritores, IDs PCI do Windows, socket/geração/fabricante de memória e presença das bibliotecas auxiliares. Não abre controladores nem escreve para testar compatibilidade.
3. Consultas são limitadas e agrupadas por domínio, com cache monotônico e invalidação explícita. Descoberta HID não espera consultas WMI de GPU ou memória. Construtores e getters de estado não executam descoberta.
4. A resolução ocorre nos caminhos de `Connect`, `Open` ou `Initialize`, já executados pelas filas proprietárias. O SDK Logitech mantém seu único proprietário na sessão interativa e seu token de cancelamento.
5. Falha de descoberta não é ausência física. As decisões distinguem pendência, seleção, ausência de correspondência, descoberta indisponível, dependência ausente e sessão interativa necessária.
6. HID usa VID/PID e tamanho de relatório compatível; a instância criada recebe o caminho exato selecionado. A ordem de enumeração não define o dispositivo. Uma seleção existente é mantida enquanto permanecer elegível.
7. Sensores usam o provedor genérico existente. ASUS Aura exige identificação PCI NVIDIA com subfabricante ASUS; o isolamento por processo do serviço continua sendo escolhido pelo host, mas só é criado após uma correspondência.
8. A integração de RAM só é candidata quando a plataforma é AMD AM5 e há memória Corsair DDR5; PawnIO permanece uma dependência obrigatória. O protocolo real ainda verifica os módulos. Informação insuficiente não autoriza sondar outro barramento.
9. Logitech depende da biblioteca SDK instalada e da sessão interativa. O serviço publica a necessidade da sessão, sem abrir um segundo SDK. Sincronização desligada não inicializa o SDK só para preencher a tela.
10. Snapshots transportam decisões imutáveis e limitadas, com IDs públicos opacos para alvos HID. Caminhos nativos ficam apenas no processo proprietário. A tela mostra a escolha e o motivo, separadamente da disponibilidade operacional.
11. Rebuscar dispositivos, retomar após suspensão e avisos USB invalidam o cache; nenhuma consulta ocorre no callback de USB. Os próximos ciclos das filas fazem a resolução.

## Limites deliberados e sequência do ADR 0001

Esta entrega conclui o registro e a seleção automática por integração. O contrato atual do motor continua com um hub, um LCD e uma fonte principal de sensores. Havendo múltiplos alvos HID, a escolha é determinística e identificada; os demais são contados como candidatos, sem anunciar que estão sendo controlados.

Controle simultâneo de vários hubs exige roteamento de comandos, identidade de canais, composição das leituras e proteção por controlador. Seleção manual da GPU exige um vínculo estável entre inventário, sensores e o processo RGB. Essas subetapas foram implementadas posteriormente no [ADR 0003](0003-multiplos-hubs-e-selecao-de-gpu.md). O RGB da GPU permanece separado dos sensores na tela.

Não são adicionados novos protocolos, drivers, instalação automática de dependências, mudanças de configuração ou alterações em limites térmicos. Backups e perfis continuam usando suas identidades atuais de dispositivos LINK.

## Alternativas

- Seleção pelo nome comercial ou fabricante da placa-mãe: insuficiente para decidir protocolos USB/PCI ou plataforma de memória.
- Construir todos os provedores e deixar cada um falhar: mantém sondagens desnecessárias e mistura seleção com disponibilidade.
- Descobrir na thread da interface ou no construtor do motor: rejeitado por bloquear a abertura e poder preceder a aquisição da posse exclusiva.
- Trocar imediatamente o motor por um controlador de múltiplos hubs: exige outra unidade de entrega para validar endereçamento e proteção sem misturar esse risco com o registro.

## Critérios de aceitação

- PC sem Corsair/MSI/ASUS correspondente não instancia esses controladores.
- Mudanças na ordem de enumeração não trocam o alvo selecionado.
- Uma falha parcial de WMI não impede sensores genéricos ou descoberta HID.
- RAM em Intel/AMD fora do AM5, DDR4 ou sem evidência suficiente não abre PawnIO/SMBus.
- O host isolado RGB só é construído quando elegível; seus relatórios continuam sendo lidos sem bloquear em SDK ou IPC.
- Construtores, snapshots e a tela não enumeram hardware.
- Invalidação e nova descoberta funcionam sem reescrever perfis.
- SDK Logitech mantém um único proprietário e o mesmo cancelamento/encerramento.
- Decisões atravessam JSON/pipe e aparecem traduzidas em Hardware → Compatibilidade; serviços antigos permanecem sem essa evidência.
- Build com avisos como erros, testes determinísticos com inventários e provedores falsos, testes de integração existentes e inspeção da tela em simulação.

## Validação executada

- `dotnet build LinkFlow.slnx --configuration Release -warnaserror`: aprovado, sem avisos ou erros.
- `dotnet test tests/LinkFlow.Tests --configuration Release --no-build`: 1.154 testes aprovados, sem falhas ou casos ignorados. São 35 casos do registro, incluindo um motor com os provedores registrados simulados: controle normal, reenumeração sem alteração da configuração e velocidade de proteção sob temperatura crítica.
- Os testes verificam também seleção por identificadores, dependências, cache por domínio, estabilidade do alvo, fontes parciais/indisponíveis, getters sem descoberta bloqueante, recuperação de sensores, recusa de um segundo controlador antes da liberação do anterior e transporte das decisões pelo pipe.
- Quatro capturas inspecionadas em português/inglês, em 1360×960 e 960×800: nenhum erro de binding e controles medidos dentro da janela. Artefatos em `artifacts/adapter-registry-validation`.
- Uma consulta local apenas de metadados encontrou os candidatos esperados para LINK, LCD, ASUS/NVIDIA Aura, MSI Mystic Light, Corsair DDR5/AM5 e SDK Logitech. O programa de consulta não invoca fábricas de controladores, abre streams ou inicializa SDKs; esse resultado confirma correspondências, não a resposta física.
- A instalação local foi atualizada com pacote autossuficiente e backup. Após reiniciar, o serviço publicou sete decisões: seis integrações selecionadas no serviço e Logitech reservado à sessão do usuário. Os mesmos 12 dispositivos LINK, sensores e LCD foram reencontrados, com RGB de GPU/placa-mãe/RAM disponível e processo RGB isolado ativo. Configuração (exceto revisão operacional) e chaves dos dispositivos foram preservadas. A interface foi reaberta em Hardware → Compatibilidade para teste local. Essa verificação não certifica outros modelos nem confirma fisicamente emissão de luz.
