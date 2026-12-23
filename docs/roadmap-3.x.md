# Plano de entrega do LinkFlow 3.x

| Etapa | Escopo | Critério de validação |
| --- | --- | --- |
| 3.4.0 | Sincronização do LCD, diagnóstico USB, identificação RX e central de drivers | Testes do motor e da interface, verificação do instalador e hashes dos pacotes |
| 3.5.0 | Cor individual, reforço opcional e cópia do GIF | Confirmar isolamento de canais, retorno após identificação, compatibilidade das configurações, rampas térmicas e exportação |
| Próxima etapa experimental | Memória interna do hub e LCD TITAN | Liberar apenas em combinações de dispositivo e firmware verificadas |

## Validação em bancada

1. Medir temperatura ambiente, potência de CPU e GPU, RPM e líquido sob cargas equivalentes, primeiro com a curva original e depois com reforço. Comparar o período estabilizado e o ruído. Manter os padrões até comprovar benefício.
2. Para a memória, identificar por modelo e firmware as capacidades, formato de imagem, limites, área de perfil e comandos de leitura documentados ou validados. Tratar hub e LCD separadamente.
3. Exigir cópia recuperável do perfil, gravação confirmada e leitura de volta. Bloquear escrita se o perfil de refrigeração puder ser afetado ou se não houver recuperação em caso de falha.
4. Validar em bancada após partida a frio sem serviço, incluindo a sequência de quadros do GIF. Só então expor gravação explícita na interface. Nunca gravar a cada quadro.

Até lá, o serviço mantém a iluminação pelo PC. O modo de memória do fabricante é descrito no [guia do TITAN](lcd-titan.md).
