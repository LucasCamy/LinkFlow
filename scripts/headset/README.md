# Diagnóstico de bateria do PRO X Wireless

O analisador usa Python 3.11 ou superior, apenas com a biblioteca padrão.
Ele processa o histórico local do diagnóstico experimental. Não acessa o
hardware, o serviço ou o banco do G HUB.

```powershell
python -B scripts/headset/analyze.py "C:\pasta\do\diagnostico"
python -B -m unittest discover -s scripts/headset -v
```

A pasta deve conter os três arquivos CSV do diagnóstico, sem cabeçalho.
Mantenha os arquivos locais fora do Git.

- `curve.csv` contém a curva de descarga em milivolts e percentual.
- `ascending.csv` contém o trecho ascendente da curva de carga no mesmo formato.
  Ambas usam tensão crescente e ponto decimal.
- `readings.csv` contém um receptor por arquivo, em ordem cronológica.
  Cada linha tem data ISO 8601 com fuso, milivolts, estado HID++ e, opcionalmente,
  o identificador da sessão de conexão. Exemplo de linha com identificador
  `2026-01-01T12:00:00Z,3650,1,conexao-1`.

Use o mesmo identificador durante a pausa e troque-o em cada reconexão
ou troca de dispositivo. Uma nova carga observada passa pelo estado 1
(descarga) antes do 3 (carga). O estado 7 indica carga completa. Outro
estado numérico, inclusive 0 para desconexão explícita, invalida a referência.
Para retomar, processe o arquivo completo incluindo a transição de carga.

A cada cinco amostras válidas, o analisador calcula a mediana das últimas
15. Após mais de 12 segundos, começa uma janela nova. A referência de
descarga só é criada com pelo menos três amostras recentes antes da carga.
Ela limita a estimativa por baixo enquanto o fone carrega. Sem referência,
fora da curva ou a partir de 4200 mV em carga, o resultado fica indisponível.

Nos registros antigos sem identificador, o diagnóstico presume continuidade
por até cinco minutos entre amostras válidas em carga. Esse limite é uma
heurística. Uma desconexão e reconexão não registradas nesse intervalo
podem passar despercebidas. A estimativa não mede diretamente o percentual.
