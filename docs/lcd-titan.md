# Sincronização do LCD e memória do TITAN

## Como comparar as cores

1. Em **LCD**, ative a transmissão contínua e a sincronização com a iluminação. Escolha o painel de métricas com o anel visível.
2. Para comparar a tonalidade, use uma cor fixa, por exemplo `#0047FF`. Alterne **Usar a gama dos LEDs no LCD**. O padrão preserva a cor da tela. Com a opção ativa e gama 2,0, o tema recebe `#0014FF`, como o hub antes do ajuste de brilho. A aparência também depende do painel e dos difusores.
3. Para comparar o movimento, use o arco-íris com a mesma cor em todas as ventoinhas. Com o efeito espalhado, o anel segue a fase inicial da corrente.

O relógio padrão do hub marca um quadro a cada 75 ms, cerca de 13,3 FPS. Os números das métricas são atualizados a cada segundo. O efeito Respirar varia o brilho dos LEDs e mantém o texto legível. Alertas críticos podem mudar a cor do anel.

Após cerca de dois segundos de transmissão, **Envio** mostra os quadros enviados com sucesso por segundo e **USB** mostra o tempo médio de escrita de cada quadro. A taxa cai durante as pausas da paleta porque o LinkFlow evita repetir quadros iguais. Esses valores medem o trabalho do computador. O LCD não confirma quando exibiu cada quadro.

## O que permanece ao fechar o aplicativo

Com o serviço do LinkFlow ativo, o PC continua calculando as cores e enviando os quadros do GIF mesmo com a janela fechada. Os arquivos e os perfis ficam no computador. O LinkFlow ainda não grava perfis na memória do hub ou do LCD.

Para configurar a aparência durante a inicialização, o [manual do TITAN RX LCD](https://www.corsair.com/us/en/explorer/diy-builder/cpu-coolers/icue-link-titan-240-360-rx-lcd/) descreve o **Device Memory Mode** do iCUE nas seções de iluminação e tela. Use um controlador por vez. Fechar a janela do LinkFlow pode manter o serviço no controle do hardware.

1. Com o iCUE no controle exclusivo, selecione o TITAN ou as RX, ative **Device Memory Mode**, escolha um efeito de iluminação disponível e salve pelo ícone de gravação.
2. Para a tela, selecione o TITAN e abra **Screen Setup** nesse modo. Se **Image / GIF** estiver disponível, selecione o arquivo e salve. As opções dependem do firmware. Preserve as configurações de refrigeração.
3. Observe a partida do PC antes de qualquer software assumir o controle. Verifique se as cores permanecem e se a animação avança por vários quadros. A prévia do iCUE sozinha não comprova a reprodução autônoma.
