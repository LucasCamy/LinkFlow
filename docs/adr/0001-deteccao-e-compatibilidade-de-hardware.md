# ADR 0001 — Detecção automática e compatibilidade por computador

- Data: 2026-12-06
- Estado: aceito
- Escopo da entrega: relatório automático de compatibilidade do computador local.

## Contexto

O LinkFlow pode ser instalado em outros computadores Windows x64, mas os controles atuais atendem famílias específicas de hardware. O inventário do Windows identifica componentes; isso não demonstra que seus sensores, ventoinhas, iluminação ou displays podem ser controlados. A aba Compatibilidade apresentava um catálogo estático, sem relacioná-lo às capacidades efetivamente observadas naquele computador.

O motor já descobre e reconecta os dispositivos dos adaptadores existentes. A interface recebe snapshots e não deve abrir outro controlador, consultar SDKs na thread visual ou tentar uma escrita para descobrir se um equipamento é compatível. Ausência de leitura, falha de driver e ausência física são situações diferentes.

## Decisão

Combinar duas fontes independentes, preservando a origem de cada evidência:

1. **Inventário local**: consultas existentes do Windows em segundo plano, iniciadas automaticamente na primeira abertura de Hardware e atualizáveis pelo usuário. Identifica componentes e especificações; falhas parciais permanecem explícitas.
2. **Capacidades operacionais**: snapshots do motor proprietário do hardware e estado do SDK Logitech já aberto na sessão interativa. Informam leituras atuais, conexão com adaptadores e interfaces de controle disponibilizadas pelo provedor.

O relatório é uma projeção de leitura dessas fontes. Não persiste nem modifica perfis, curvas, limites, prioridades, drivers ou configuração de RGB. A detecção não executa testes de velocidade, calibração, mudanças de cor ou envio ao LCD. O funcionamento normal do motor continua independente da tela.

### Evidência e estados

- Identificação pelo Windows não implica disponibilidade de monitoramento ou de controle.
- Cada capacidade tem identificador estável, tipo (inventário, monitoramento ou controle), estado e explicação traduzida.
- Estados: disponível, indisponível agora, sem integração, não se aplica, verificando, sob demanda e desconhecido. Funções que não se aplicam a um módulo conhecido não são classificadas como falhas que exigem atenção.
- Leituras só são disponíveis quando existem e a qualidade publicada permite usá-las. Leituras vencidas, inválidas ou ausentes não são promovidas a compatibilidade confirmada.
- O controle da ventoinha da GPU recebe evidência explícita do provedor: presença de um `ISensor.Control`. RPM ou porcentagem lidos não comprovam capacidade de escrita. Campo ausente em serviços antigos significa desconhecido.
- Disponibilidade de um canal de controle significa que a integração oferece essa operação; não certifica a resposta física. Falhas e recusas conhecidas continuam visíveis.
- Sensores e RGB da GPU escolhem adaptadores independentemente. O controlador RGB aparece em um cartão próprio; sem identidade física compartilhada, o relatório não o atribui à GPU monitorada, inclusive em PCs com múltiplas placas.
- Dados de um motor desconectado ou snapshots vencidos não são apresentados como disponibilidade atual. Permissão de escrita é separada da capacidade do hardware.
- Discos continuam sob demanda. Ausência de coleta é apresentada como tal, sem ativar leituras caras apenas para preencher o relatório.
- RGB de RAM mantém o escopo Corsair DDR5/AMD AM5/PawnIO; placa-mãe mantém o escopo do controlador MSI implementado; RGB da GPU mantém o escopo ASUS/NVIDIA/Aura compatível. Marca ou nome não ampliam esse escopo.
- Logitech combina evidência do SDK na sessão local com o inventário. Serviço SYSTEM e interface têm contextos diferentes; ausência de SDK no serviço não significa periférico ausente.
- Simulação recebe identificação visível e não comprova compatibilidade física.
- Identificadores de dispositivos LINK e papéis do catálogo determinam as funções. Módulos LCD, blocos e dispositivos desconhecidos não recebem controle de rotação por ocuparem um canal do hub.

### Interface

Em **Hardware → Compatibilidade**, substituir o catálogo principal pelo relatório deste PC, com:

- resumo de identificação, monitoramento e controle;
- cartões por componente/integração com funções, estado, origem e motivo;
- busca e filtros por controle disponível ou itens que requerem atenção;
- atualização automática a partir dos snapshots, inclusive desconexões e reconexões;
- atualização manual do inventário, separada da reenumeração de controladores do motor;
- indicação de detecção incompleta, dados antigos, simulação e restrição de escrita;
- catálogo de integrações mantido como referência secundária, claramente distinto do que foi detectado.

Os textos devem existir em português e inglês e os estados precisam ser legíveis sem depender de cor. A atualização não deve reconstruir a lista visual quando o relatório não mudou.

## Escopo completo e evolução

### Nesta entrega

1. Evidência explícita e aditiva de controle da ventoinha da GPU no snapshot.
2. Projeção testável de inventário + sensores + adaptadores existentes, sem I/O próprio.
3. Tela contextual de compatibilidade, estados parciais e atualização automática.
4. Integração da evidência do SDK Logitech da sessão local.
5. Documentação, testes de classificação/IPC e inspeção visual simulada.

### Próximas entregas independentes

1. Registro de adaptadores selecionados por identificadores e capacidades: registro e seleção automática implementados no [ADR 0002](0002-registro-e-selecao-de-adaptadores.md). Controle simultâneo de múltiplos hubs e seleção manual explícita de GPU implementados no [ADR 0003](0003-multiplos-hubs-e-selecao-de-gpu.md), com limites de identidade e validação física documentados.
2. Novas integrações para ventoinhas da placa-mãe, outros hubs, RGB e displays, cada uma com identificação, limites e validação próprios.
3. Assistente de configuração por máquina e importação com revisão de dispositivos, grupos e sensores implementados no [ADR 0004](0004-assistente-por-computador-e-importacao-revisada.md). A calibração continua optativa em seu assistente existente.
4. Beta com matriz pública de modelos/firmwares testados, procedimentos de instalação, diagnóstico e validação prolongada em equipamentos físicos.
5. Distribuição pública assinada e evolução da experiência de pareamento Fleet. A existência deste relatório não declara nenhuma dessas etapas concluída.

### Fora desta entrega

- Prometer suporte universal por fabricante, trocar drivers ou adicionar protocolos de hardware sem validação.
- Controlar conectores PWM/DC da placa-mãe sem adaptador implementado.
- Abrir novo processo controlador, instalar PawnIO/G HUB, alterar firewall ou habilitar Fleet.
- Migrar automaticamente curvas de outro computador ou reduzir proteções.
- Publicar uma release ou atualizar a instalação em execução do usuário.

## Alternativas consideradas

- **Inferir tudo pelo nome da peça**: rejeitada; confunde identificação, firmware, suporte do driver e controle.
- **Testar compatibilidade escrevendo no hardware**: rejeitada; muda o estado do PC e concorre com as filas existentes.
- **Apenas ampliar o catálogo estático**: insuficiente para dizer o que funciona no computador atual.
- **Reescrever toda a fábrica de adaptadores agora**: adiada; a evidência dos provedores atuais já permite entregar o relatório sem ampliar o risco sobre os controles.

## Consequências

O usuário pode instalar o LinkFlow em uma máquina sem Corsair e compreender quais recursos estão disponíveis e por quê. O relatório permanece útil com inventário parcial e sem conexão com o serviço. A qualidade depende da evidência oferecida pelos provedores; resultados desconhecidos são preservados até uma observação suficiente.

Os campos novos do snapshot são opcionais e compatíveis com a serialização existente. Não mudam a negociação do protocolo nem conferem autorização de escrita. Serviços antigos não passam a declarar capacidades que não informam.

## Critérios de aceitação e validação

- PC sem hub não anuncia controle de ventoinhas LINK, mas mantém monitoramento independente.
- GPU com RPM e sem interface de controle não anuncia controle de rotação.
- Identificação de CPU/GPU não faz temperatura ausente aparecer como disponível.
- Qualidade vencida/indisponível, desconexão e snapshot antigo retiram a indicação de disponibilidade atual.
- Discos sem coleta aparecem sob demanda; métricas ausentes não são inventadas.
- LCD/módulos LINK não anunciam controle de rotação.
- RGB e Logitech distinguem canal disponível, escopo da integração e resultado físico não confirmado.
- Falha parcial de inventário não elimina capacidades observadas pelo motor.
- Mudança de capacidade atualiza a tela mesmo sem alteração da lista de dispositivos.
- Campos opcionais atravessam JSON/IPC; campo ausente preserva estado desconhecido.
- Build Release com avisos como erros, testes automatizados pertinentes e inspeção visual simulada em duas larguras e nos dois idiomas.
- Ensaios físicos em outros PCs continuam necessários para declarar modelos como testados.

## Evidências da implementação

Validação executada em 2026-12-06:

- `dotnet build LinkFlow.slnx --configuration Release -warnaserror`: aprovado, sem avisos ou erros.
- `dotnet test tests/LinkFlow.Tests --configuration Release --no-build`: 1.119 casos aprovados, sem falhas ou casos ignorados. Inclui classificação de capacidades, qualidade das leituras, ausência de hub, módulos sem motor, identidade independente de RGB/GPU, cache da sessão Logitech, expiração e propagação pelo pipe real com hardware simulado.
- Quatro capturas inspecionadas: português e inglês, em 1360×960 e 960×800; logs de binding vazios e controles medidos dentro da janela.
- Capturas e resultado TRX gerados localmente em `artifacts/compatibility-validation` (artefatos de validação, fora do versionamento).

Para reproduzir uma captura, execute a compilação com `--simulate --lang pt-BR --screenshot arquivo.png --page 6 --detail compatibility --size 1360x960`. Ao automatizar execuções, use `LINKFLOW_DATA_DIR` e `LINKFLOW_PIPE` exclusivos. Esses resultados verificam o software e sua apresentação; a matriz de equipamentos fisicamente testados permanece uma etapa independente.
