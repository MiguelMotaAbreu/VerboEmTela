# VerboEmTela

Aplicação auxiliar de chamadas por voz para o painel SoulMV.

## Fatia implementada

O núcleo recebe observações visuais já interpretadas e detecta limites de ocorrência:

- ignora chamada que já estava visível ao iniciar;
- arma somente depois de observar o painel normal;
- exige três leituras coerentes durante pelo menos 600 ms;
- emite uma única ocorrência enquanto a tela permanece igual;
- aceita uma chamada idêntica como rechamada depois do retorno ao painel;
- desarma quando o painel fica inválido;
- aceita uma chamada diferente que substitua outra após estabilização.

O reconhecedor estrutural também recebe um quadro RGB24 em memória e classifica:

- painel normal com três faixas de seção;
- chamada em tela cheia com uma faixa de seção;
- tela inválida por dimensão, estrutura incompleta, banner estreito ou obstrução relevante.

Faixas verdes fragmentadas por pequenas lacunas internas são reunidas antes da contagem. A tolerância padrão é de 1,5% da altura — 16 pixels em 1080p — validada contra a gravação fornecida; as separações reais entre as três áreas continuam muito maiores e não são fundidas.

Os testes atuais usam imagens sintéticas sem dados pessoais. A reprodução do vídeo real, OCR, fila e voz ainda não fazem parte desta fatia.

O processador de quadros conecta essas duas partes e garante que:

- texto só seja extraído quando o layout for uma chamada em tela cheia;
- conteúdo já visível ao iniciar não seja enviado ao extrator;
- nome tenha prioridade sobre senha;
- senha seja preservada como tipo próprio quando não houver nome;
- setor, identidade e destino venham da mesma leitura;
- leitura incompleta não produza ocorrência nem desarme uma chamada potencialmente válida;
- layout inválido desarme o pipeline até um novo painel normal.

Para não perder uma chamada durante a animação observada na gravação, o primeiro quadro inválido abre uma transição de até 800 ms. Durante essa janela não há OCR nem aceitação de conteúdo. Se painel ou chamada válidos retornarem antes do limite, o estado armado é preservado; se a invalidez persistir ou o próximo quadro chegar depois do limite, a perda é confirmada, o detector desarma e volta a exigir painel normal.

A fonte de sequência e o executor assíncrono permitem reproduzir quadros temporizados sem espera artificial:

- a sequência é validada antes da execução e deve estar em ordem cronológica;
- cada quadro produz um resultado na mesma ordem;
- somente uma execução pode usar o mesmo executor por vez;
- conclusão, cancelamento ou falha limpam o estado do processador;
- o tempo vem do quadro, preparando a troca futura pela captura real.

O adaptador Windows adiciona uma primeira captura real de região de tela:

- recebe coordenadas explícitas, inclusive negativas para monitores à esquerda;
- captura no ritmo configurado, com padrão de 5 FPS;
- converte o bitmap BGR do Windows para RGB24 em memória;
- não grava imagens nem mantém histórico de quadros;
- usa GDI/`BitBlt` como prova mínima sem dependências externas.

A seleção inicial de monitor também é baseada na aparência do painel:

- enumera os monitores informados pelo Windows, incluindo posição e dimensão;
- captura um único quadro de cada monitor e aplica o reconhecedor de layout;
- seleciona somente quando exatamente um monitor contém um painel válido;
- zero ou múltiplos candidatos retornam estados de erro, sem escolha silenciosa;
- não retém os quadros usados durante a seleção.

O adaptador GDI é provisório. A versão candidata à produção continuará prevendo Desktop Duplication/DXGI, atrás do mesmo `IFrameSource`, após comparação de desempenho e confiabilidade.

## Executar o diagnóstico visual

O diagnóstico visual conecta seleção de monitor, captura e reconhecimento de layout:

```powershell
dotnet run --project src/VerboEmTela.Diagnostic
```

Antes de iniciar, mantenha o painel em tela cheia no monitor de 1920x1080 e deixe o terminal no outro monitor. O programa:

- encerra se encontrar zero ou mais de um painel válido;
- captura a 5 FPS e imprime apenas mudanças entre painel normal, chamada em tela cheia e painel inválido;
- não mostra textos do painel, não grava imagens e não cria logs;
- recusa uma segunda instância na mesma sessão do Windows antes de capturar a tela;
- aceita `P` para pausar, `R` para retomar e `Q` para encerrar, sempre seguidos de `Enter`; `Ctrl+C` continua disponível.

O estado da aplicação é controlado separadamente do estado visual do painel:

- inicia em `Iniciando` e passa a `Armando` depois da configuração e seleção do monitor;
- só entra em `Monitorando` após observar o painel normal;
- uma chamada já visível durante a inicialização não conclui o armamento;
- perder o painel durante o monitoramento retorna a `Armando` e limpa conteúdo transitório;
- a pausa interrompe novas capturas; a retomada volta a `Armando` antes de liberar a captura;
- pausa, retomada, erro, recuperação e encerramento também exigem limpeza;
- transições incoerentes são recusadas pela máquina de estados.

Este executável é uma ferramenta de diagnóstico, não uma versão operacional para atendimento. A primeira execução no computador da unidade ainda precisa ser acompanhada e validada.

### Configuração externa opcional

O pacote portátil inclui `monitoring.example.json` para uma instalação nova. O modelo começa no perfil Produção e deixa `ocrRegions` como `null` até a calibração. Para usar OCR ou preparar o atalho, preencha os quatro recortes na cópia externa. Para rodar os ensaios fictícios com esse arquivo, ajuste o perfil da cópia de teste para `test`.

Sem argumentos, o diagnóstico usa os padrões seguros de 1920x1080 e 5 FPS. Um arquivo externo pode ser informado sem modificar a pasta da aplicação:

```powershell
dotnet run --project src/VerboEmTela.Diagnostic -- --config C:\VerboEmTelaConfig\monitoring.json
```

Formato aceito nesta versão:

```json
{
  "schemaVersion": 1,
  "requiredWidth": 1920,
  "requiredHeight": 1080,
  "framesPerSecond": 5
}
```

- Campos omitidos recebem os valores seguros acima.
- A frequência pode variar de 5 a 10 FPS.
- Outra versão, resolução diferente, JSON inválido ou campo desconhecido impede o início da captura.
- O programa lê o arquivo ao iniciar. A TI pode gravar ajustes de áudio e pronúncias de destinos pela janela.
- O arquivo contém somente parâmetros técnicos e deve permanecer fora das pastas de release.

### Selecionar o perfil

Use `"profile": "test"` no arquivo para os comandos `--test-session` e `--test-panel`. Arquivos anteriores sem esse campo continuam com o perfil Teste. Para preparar o diagnóstico silencioso, use `"profile": "production"`. Nesse perfil, o executável aceita `--config`, `--check-config` e `--diagnose-ocr` e bloqueia os dois ensaios de áudio ao carregar o arquivo. A autorização de voz para chamadas reais permanece na etapa de piloto.

### Conferir os recortes de OCR

O campo opcional `ocrRegions` recebe as quatro regiões. As coordenadas são em pixels relativos à origem do monitor capturado. Este exemplo usa a geometria do teste fictício.

```json
{
  "ocrRegions": {
    "sector": { "left": 40, "top": 180, "width": 680, "height": 110 },
    "name": { "left": 40, "top": 340, "width": 1300, "height": 130 },
    "password": { "left": 1430, "top": 340, "width": 400, "height": 130 },
    "destination": { "left": 40, "top": 540, "width": 780, "height": 130 }
  }
}
```

```powershell
dotnet run --project src/VerboEmTela.Diagnostic -c Release -- --check-config C:\VerboEmTelaConfig\monitoring.json
```

O comando valida o formato e os limites dos recortes antes da captura. A posição de cada campo do SoulMV ainda deve ser conferida no monitor da unidade.

### Preparar o atalho de inicialização

Com os recortes configurados, gere o atalho em uma pasta de preparação.

```powershell
dotnet run --project src/VerboEmTela.Diagnostic -c Release -- --prepare-startup C:\VerboEmTelaConfig\monitoring.json C:\VerboEmTelaConfig\Atalhos
```

O comando cria `VerboEmTela.lnk` apontando para o executável atual e para o JSON externo. Por padrão, o atalho abre o diagnóstico silencioso, que aguarda o painel aparecer. Na instalação aprovada, gere o atalho a partir da versão ativa e copie-o para `shell:startup` do usuário que opera o painel. Para desativar, remova esse atalho da pasta Inicializar. [Inicialização de aplicativos no Windows](https://support.microsoft.com/pt-br/windows/experience/startup-boot/configure-startup-applications-in-windows)

Para preparar a inicialização com voz na versão aprovada, passe `-WithVoice` a `Set-PackageShortcut.ps1`. O atalho usa `--startup-voice` e exige um JSON no perfil Produção com os quatro recortes configurados e a voz local disponível. Ele aguarda um único painel válido e inicia o monitoramento automaticamente, ignorando a chamada que já estiver na tela. Durante a sessão, use **Pausar** na janela ou **P** no terminal interativo para suspender os anúncios.

### Ensaiar a atualização e o rollback

Mantenha as duas pastas de pacote e use o mesmo JSON validado fora delas. Encerre a execução anterior e use uma pasta de preparação para o atalho. A partir da raiz do repositório, ajuste os caminhos para as cópias de teste.

```powershell
$anterior = 'C:\VerboEmTela\artifacts\VerboEmTela-Teste-0.1.0-teste.13-win-x64'
$nova = 'C:\VerboEmTela\artifacts\VerboEmTela-Teste-0.1.0-teste.17-win-x64'
$config = 'C:\VerboEmTelaConfig\monitoring.json'
$atalhos = 'C:\VerboEmTelaConfig\Atalhos'
.\tools\Set-PackageShortcut.ps1 -PackageDirectory $nova -Configuration $config -ShortcutDirectory $atalhos
```

O script confere o pacote e executa a versão escolhida para validar o JSON e preparar um novo `VerboEmTela.lnk`. A troca ocorre na pasta indicada depois dessas verificações. Nas propriedades do atalho, confira o executável da versão escolhida e o caminho do JSON após `--startup-monitor` para diagnóstico ou `--startup-voice` quando usar `-WithVoice`.

Para voltar, encerre a execução da versão nova e rode o mesmo comando com `$anterior`. O resultado esperado é o mesmo atalho apontando para o pacote anterior e para o mesmo JSON.

```powershell
.\tools\Set-PackageShortcut.ps1 -PackageDirectory $anterior -Configuration $config -ShortcutDirectory $atalhos
```

Se a verificação do pacote ou do JSON falhar, o atalho existente continua em uso. O ensaio prepara a troca em uma pasta separada. A ativação no logon da unidade depende da instalação aprovada.

O ensaio automatizado abaixo usa uma pasta temporária para conferir a promoção para voz, a recusa de uma troca inválida e o retorno ao diagnóstico silencioso. Ele lê os argumentos dos atalhos gerados e exercita os modos correspondentes com uma chamada fictícia e uma saída de áudio simulada, preservando o JSON externo.

```powershell
.\tools\Test-PackageStartupRollback.ps1 -VoicePackageDirectory $nova -PreviousPackageDirectory $anterior
```

### Testar OCR em um painel de teste

Com os recortes do ambiente de teste configurados, deixe o painel em tela cheia e rode o comando a partir de outro monitor.

```powershell
dotnet run --project src/VerboEmTela.Diagnostic -c Release -- --diagnose-ocr C:\VerboEmTelaConfig\monitoring.json
```

Use chamadas fictícias. Aguarde o estado `Monitorando` e gere uma chamada nova. O terminal exibe o total de chamadas confirmadas e sinaliza leituras incompletas. Cada chamada estável deve incrementar o contador uma vez. O comando processa os quadros em memória, dispensa modelo de voz e termina com `Ctrl+C`. O contador mede ocorrências detectadas. A conferência da associação entre identidade e destino faz parte da validação acompanhada.

Ao encerrar, o terminal resume chamadas confirmadas, períodos de leitura incompleta, perdas do painel e rearmes. Quadros incompletos consecutivos contam como um período, que pode terminar com uma chamada confirmada. O primeiro armamento fica fora do total de rearmes. O resumo contém apenas números e fica no terminal.

O terminal também mostra a CPU média do VerboEmTela enquanto o diagnóstico esteve ativo, a memória privada final e seu maior valor amostrado. A memória é lida na abertura, no encerramento e após um quadro processado quando passaram pelo menos cinco segundos desde a última leitura. O valor máximo cobre as amostras coletadas. As medições ficam em memória até o encerramento.

#### Conferir os totais no modo sombra

Depois do aceite das etapas anteriores, use o perfil `production` com os quatro recortes calibrados e execute `--diagnose-ocr` no pacote portátil. Acompanhe o painel a partir de outro monitor.

```powershell
& "$pacote\VerboEmTela.Diagnostic.exe" --diagnose-ocr $config
```

1. Aguarde `Monitorando` e conte externamente as novas chamadas observadas. Confira se cada ocorrência incrementa o total de confirmadas uma vez. Se houver uma rechamada após o painel normal, confira o novo incremento.
2. Se o painel ficar indisponível, verifique a passagem para `Armando` e o retorno a `Monitorando` quando o painel normal voltar. Anote perdas e rearmes sem copiar dados de chamadas.
3. Encerre com **Ctrl+C** e compare o resumo com as contagens observadas. Registre CPU média, memória privada final e máxima amostrada, incrementos ausentes ou inesperados, perdas do painel e interferência operacional. A avaliação da associação entre identidade e destino ainda exige a validação acompanhada prevista no plano.

### Testar o fluxo integrado do painel

Com um painel de teste em tela cheia, chamadas fictícias, os quatro recortes configurados e o modelo Faber preparado, execute em outro monitor.

```powershell
dotnet run --project src/VerboEmTela.Diagnostic -c Release -- --test-panel .tts-assets/vits-piper-pt_BR-faber-medium --config C:\VerboEmTelaConfig\monitoring.json
```

Inicie o ensaio e espere o terminal indicar `Monitorando` antes de gerar uma chamada fictícia. O estado `Armando` indica que a sessão aguarda o painel normal, inclusive após uma perda confirmada. As chamadas novas passam pela fila de até oito itens pendentes. O dispositivo padrão recebe o áudio com volume zero em todo o ensaio. O terminal conta as reproduções concluídas e `Ctrl+C` encerra a sessão. A conferência da pronúncia e da sincronia com o som nativo fica para a avaliação acústica.

Passe o mouse sobre o ícone do VerboEmTela na área de notificação para consultar o estado. Se o Windows agrupar o ícone, procure entre os ícones ocultos. O ícone acompanha o ensaio e é removido ao encerrar.

Clique no ícone para abrir a janela de estado. Ela mostra o monitor capturado, o estado da sessão, a última verificação do áudio e os contadores. A janela abre em outro monitor com espaço suficiente. Se esse espaço estiver indisponível, consulte a dica do ícone e os contadores no terminal.

Use **Pausar**, **Retomar** ou **Encerrar** na janela de estado. Os botões acompanham o estado da sessão. Ao fechar a janela pelo **X**, o ensaio continua e pode ser consultado de novo pelo ícone.

No perfil Teste, pressione **Pausar**, ajuste **Volume**, **Velocidade** e **Voz** e clique em **Testar áudio** para ouvir uma frase fictícia. Os valores iniciais vêm do JSON. O botão **Encerrar** cancela um teste em andamento. Depois da reprodução, use **Retomar** para voltar à captura. Os anúncios capturados no ensaio continuam com volume zero e o teste fica fora dos contadores de chamadas.

Com a sessão de teste ou piloto pausada, clique em **Salvar ajustes** para atualizar os três valores no JSON externo. A janela informa se a gravação foi concluída. A voz salva em `announcementVoiceId` é usada na próxima execução com o mesmo arquivo, assim como os demais ajustes. O aplicativo valida o JSON antes de substituir o arquivo e preserva os demais campos.

**Faber (padrão)** vem no pacote e é usada quando `announcementVoiceId` está ausente. Para disponibilizar outra voz Piper em português brasileiro, a TI pode instalar um modelo compatível ao lado do JSON em `vozes/<id>/`, com `<id>` começando por `pt_BR-`. A pasta precisa conter `<id>.onnx`, `tokens.txt` e `espeak-ng-data/`. Reinicie o aplicativo após instalar a voz para incluí-la na lista. Se a voz salva deixar de estar disponível, a execução com voz sinaliza o problema antes de monitorar. Para voltar a Faber nesse caso ou voltar a um pacote anterior a esta opção, remova `announcementVoiceId` do JSON externo. [Modelos VITS do sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/tts/pretrained_models/vits.html)

Com a sessão pausada, clique em **Editar destinos**. Preencha **Texto no painel** com o texto exibido, como `SALA EXTRA`, e **Pronúncia** com o que deve ser falado, como `sala extra`. Use a última linha para adicionar um destino ou selecione uma linha e clique em **Remover linha**. **Salvar destinos** grava as alterações para a próxima execução. **Cancelar** descarta o rascunho. Destinos válidos sem mapeamento continuam sendo falados pelo texto reconhecido.

O estado `Falando` identifica o intervalo de reprodução no dispositivo, inclusive com volume zero. Depois da reprodução, o terminal volta a `Monitorando` se o painel continuar disponível.

No terminal interativo, pressione **P** para pausar, **R** para retomar e **Q** para encerrar, sem precisar de Enter. A pausa interrompe a captura, cancela o áudio e descarta as chamadas pendentes. Na retomada, aguarde `Monitorando` antes de gerar outra chamada. A sessão volta a `Armando` e ignora a chamada que já estiver visível.

Pressione **C** para consultar os totais de anúncios aceitos, recusados por fila cheia, expirados e reproduzidos. Os totais permanecem durante a pausa e zeram na próxima execução. Um anúncio aceito pode expirar antes de ser reproduzido. Descartes por pausa ou perda do painel ficam fora do total de expirados.

O terminal também mostra quantos anúncios válidos aguardam na fila, a capacidade e o maior número de pendentes desde o início do ensaio. Anúncios que o reprodutor já retirou para preparar ou tocar ficam fora da ocupação. O pico continua disponível depois de pausar ou recuperar o painel e zera ao iniciar uma nova execução.

A mesma consulta mostra o tempo decorrido, a CPU média do VerboEmTela desde o fim do aquecimento da voz e a memória privada atual em MiB. Os 100% de CPU correspondem à capacidade dos processadores lógicos informados pelo .NET para o processo. O tempo de pausa entra na média. Durante o teste prolongado, consulte **C** em intervalos regulares e anote os valores externamente para acompanhar a memória. O aplicativo exibe apenas a leitura do momento e não grava histórico. [Contadores de processo do .NET](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process?view=net-10.0) e [processadores disponíveis ao runtime](https://learn.microsoft.com/en-us/dotnet/api/system.environment.processorcount?view=net-10.0).

O ensaio avisa quando o dispositivo padrão fica indisponível na abertura e quando uma tentativa posterior consegue iniciar a reprodução. A tecla **C** mostra também o resultado da última tentativa. Antes de qualquer chamada chegar ao dispositivo, o áudio fica aguardando a primeira verificação.

Após perder e recuperar o painel, consulte **C** para ver o último tempo de rearme automático. A contagem começa na captura do primeiro quadro reconhecido como painel normal após a perda e termina quando a sessão volta a aceitar chamadas. Se o áudio anterior ainda estiver sendo encerrado nesse intervalo, essa espera entra na medição. Ocultar a tela antes desse quadro, iniciar a sessão e retomar uma pausa manual ficam fora da medição.

Depois que uma chamada acionar o áudio, pressione **C** para ver o intervalo entre o quadro inicial associado à chamada e o acionamento da reprodução no Windows. O valor inclui OCR, fila, síntese, atraso configurado e retentativas que ocorrerem antes do acionamento. O teste manual de áudio fica fora dessa leitura. A sincronização com o fim do som nativo e o início audível da voz será medida externamente, pois o acionamento apenas agenda a reprodução. [Implementação do WaveOutEvent no NAudio](https://github.com/naudio/NAudio/blob/v2.4.0/NAudio.WinMM/WaveOutEvent.cs#L114-L124).

### Preparar o piloto supervisionado com voz

Use uma cópia externa do JSON com `"profile": "production"`, os quatro recortes calibrados e o volume, a velocidade e o atraso definidos para o ensaio. No primeiro piloto, use chamadas fictícias neste computador. O piloto com chamadas reais na unidade vem depois das validações e da aprovação do modo sombra.

```powershell
& "$pacote\VerboEmTela.Diagnostic.exe" --pilot-panel $voz --config $config
```

Abra o comando em um terminal interativo, com o painel no monitor configurado. Depois de identificar o monitor e preparar a voz, o piloto inicia pausado. Pressione **R** para começar a monitorar e aguarde `Monitorando`. **P** interrompe a voz e limpa a fila, **C** consulta os indicadores e **Q** encerra. O piloto usa o volume definido no JSON. O atalho padrão de inicialização abre o diagnóstico silencioso.

## Montar o pacote portátil de teste

No computador de desenvolvimento, coloque o [arquivo Faber oficial](https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-pt_BR-faber-medium.tar.bz2) em `.tts-assets` e execute na raiz do repositório.

```powershell
.\tools\New-TestPackage.ps1 -Version 0.1.0-teste.17
```

O script verifica o SHA-256 do arquivo de voz e dos dois modelos de OCR. Ele gera uma pasta por versão em `artifacts`, junto de `SHA256SUMS.txt` com os hashes dos arquivos da pasta. O pacote inclui o runtime .NET Desktop para Windows x64. A preparação pode precisar restaurar dependências pela internet. A execução usa os componentes locais e o Tesseract ainda depende do runtime do Visual C++ no computador de teste. [Publicação autocontida do .NET](https://learn.microsoft.com/en-us/dotnet/core/deploying/) e [pré-requisito do wrapper Tesseract](https://github.com/charlesw/tesseract#dependencies).

O inventário `components.v1.json` acompanha o pacote. Ele lista as versões dos pacotes NuGet e dos runtimes efetivamente publicados, o hash dos arquivos `.nupkg` usados na montagem e a licença declarada por cada fornecedor. Ele aponta para o inventário dos modelos OCR, o arquivo de origem da voz Faber e o `MODEL_CARD` incluído no pacote. O manifesto SHA-256 cobre o inventário e os arquivos publicados. A revisão dos componentes embutidos e dos avisos necessários para distribuição segue pendente.

Os textos de licença e avisos encontrados na raiz dos `.nupkg` publicados são preservados em `licenses`, por pacote e versão. O inventário registra esses caminhos em `licenseDocuments`, e o manifesto SHA-256 inclui as cópias. A revisão dos binários do Windows deve considerar também a documentação que a Microsoft publica para cada componente. [Licenças do .NET para Windows](https://github.com/dotnet/core/blob/main/license-information-windows.md).

O pacote também inclui `licensing-review.md`. O inventário registra o SHA-256 do ONNX Faber e as revisões de origem declaradas pelos pacotes NuGet. Esses dados identificam a cópia avaliada e ajudam a repetir a revisão caso os componentes mudem. A revisão registra as pendências de distribuição do modelo baseado em Lessac e da cadeia de fonemização. [Revisão de licenças e procedência](tools/Package-Licensing.md).

Para o ensaio, copie a pasta inteira e mantenha o JSON calibrado fora dela, com o perfil `test`. Antes de abrir o executável, confira a cópia no PowerShell. Troque `$pacote` pelo caminho da pasta copiada. Se a verificação for feita no computador de teste, copie também o script para fora da pasta do pacote e ajuste o caminho do comando.

```powershell
$pacote = 'C:\VerboEmTela\artifacts\VerboEmTela-Teste-0.1.0-teste.17-win-x64'
$config = 'C:\VerboEmTelaConfig\monitoring.json'
.\tools\Test-PackageIntegrity.ps1 -PackageDirectory $pacote
```

A conferência compara a pasta ao manifesto que veio com o pacote. Se houver arquivo ausente, alterado ou extra, refaça a cópia a partir da origem conhecida.

Se ainda precisar criar a configuração, copie o modelo para fora do pacote. O comando de cópia preserva um JSON que já exista no destino.

```powershell
New-Item -ItemType Directory -Path (Split-Path $config -Parent) -Force | Out-Null
[IO.File]::Copy((Join-Path $pacote 'monitoring.example.json'), $config)
```

Calibre os [quatro recortes de OCR](#conferir-os-recortes-de-ocr) na cópia externa e confira se o executável os aceita.

```powershell
& "$pacote\VerboEmTela.Diagnostic.exe" --check-config $config
```

Antes de trocar o atalho, rode o teste de abertura do pacote no computador de teste.

```powershell
.\tools\Test-PackageSmoke.ps1 -PackageDirectory $pacote
```

O script usa o executável publicado para processar uma chamada fictícia a volume zero em uma pasta temporária vazia. Ele confere o manifesto e os arquivos do pacote antes e depois e verifica se restou algum arquivo na pasta de execução. O resultado cobre essas duas pastas. Para ampliar essa verificação, use o [ensaio de escritas](#verificar-escritas-do-pacote).

Com o teste de abertura concluído, a configuração calibrada e o perfil `test`, abra o ensaio silencioso com o painel.

```powershell
$voz = Join-Path $pacote 'vits-piper-pt_BR-faber-medium'
& "$pacote\VerboEmTela.Diagnostic.exe" --test-panel $voz --config $config
```

Use a versão de teste em ambiente controlado. A revisão de licenças para distribuição e a validação na unidade fazem parte da Etapa 8.

### Ensaio silencioso de uma hora

1. Execute o teste de abertura do pacote para verificar OCR, voz e dispositivo. Em seguida, abra `--test-panel` com o JSON externo no computador de teste. Deixe o SoulMV em tela cheia no monitor configurado e o terminal no outro monitor.
2. Quando aparecer `Monitorando`, comece a contar uma hora de teste. Consulte **C** no início, aos 15, 30 e 45 minutos e no fim. Anote externamente o tempo, CPU média, memória privada, ocupação atual e pico da fila e totais de aceitas, recusadas por fila cheia, expiradas e reproduzidas.
3. Durante a hora, alterne períodos de painel parado com chamadas fictícias isoladas. Faça uma rechamada depois que o painel voltar ao normal. Compare os totais antes e depois de cada sequência. Uma chamada ou rechamada estável deve produzir um único incremento por ocorrência. O painel parado ou uma chamada que permaneça na tela não deve gerar incrementos extras. Anote a latência interna de cada chamada isolada quando o total de reproduções subir.
4. Cubra o painel de teste até o estado mudar para `Armando`. Descubra-o e espere `Monitorando` antes de fazer outra chamada fictícia. Consulte **C** e anote o tempo de rearme. A recuperação deve ocorrer em até 10 segundos após o quadro válido de retorno, e o conteúdo antigo deve ficar sem reprodução. Anote também a latência interna do primeiro anúncio após o rearme.
5. Termine com uma última consulta **C** e encerre com **Q**. Registre externamente se houve reinício, congelamento do SoulMV, incremento inesperado, perda ou degradação. Registre apenas tempos, estados e totais técnicos.

Compare o resultado com os limites da Etapa 7. A CPU média deve ficar em até 15% e a memória privada em até 1 GB, sem crescimento contínuo. Os contadores do ensaio permitem verificar perdas, duplicações e acionamentos fora de hora. A associação por chamada e o intervalo acústico desde o fim do som nativo exigem a validação acompanhada no painel. [Critérios da Etapa 7](plan.md#etapa-7--soak-test-e-orçamento-de-recursos).

## Checklist de privacidade

- **Captura e síntese.** O aplicativo lê os pixels do monitor e usa os modelos de OCR e voz do computador. Os recortes, as identificações, os destinos lidos, a fila e as amostras de áudio são usados em memória durante a sessão.
- **Descarte.** Ao pausar, perder o painel, encerrar ou interromper a sessão por erro, o fluxo limpa os itens pendentes, cancela a reprodução e reinicia a detecção. Na retomada, aguarda o painel normal antes de aceitar outra chamada. Essa limpeza libera referências no processo.
- **Diagnóstico.** A janela e o terminal exibem estados, contagens, tempos e categorias de falhas. Registre externamente apenas dados técnicos. Use gravações e referências fictícias ou anonimizadas nos ensaios de evidência.
- **Gravações intencionais.** **Salvar ajustes** e **Salvar destinos** atualizam apenas os campos técnicos no JSON externo. Use nomes de salas e instruções genéricas no modelo da frase e nos mapeamentos. A preparação de inicialização grava o atalho na pasta indicada pela TI. Mantenha a configuração fora das pastas de pacote.
- **Acesso.** Os controles de configuração estão disponíveis na sessão do Windows que executa o aplicativo. Reserve a alteração dos ajustes à TI pelo procedimento da unidade.

A revisão do código e os testes locais cobrem o descarte da sessão, a saída técnica e as gravações intencionais. O teste de abertura confere o pacote e a pasta de execução. Os ensaios abaixo ampliam essa verificação para escritas e para execução sem acesso à rede.

### Verificar escritas do pacote

Use o PowerShell 7 para executar uma chamada fictícia a volume zero, com o perfil, os dados de aplicativos e os arquivos temporários direcionados a pastas isoladas para o processo de teste.

```powershell
.\tools\Test-PackageFileWrites.ps1 -PackageDirectory $pacote
```

O ensaio primeiro cria e exclui um arquivo temporário de controle para conferir o observador e a contagem de bytes. Na chamada fictícia, o Windows contabiliza os bytes escritos pelo processo e o script compara esse total com as saídas padrão e de erro, lidas em memória. O observador acompanha criação, alteração, exclusão e renomeação nas pastas isoladas. Notificações de alteração em diretórios existentes têm uma contagem própria. A conferência inclui a integridade do pacote e a pasta de execução. [Contadores de E/S por processo](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getprocessiocounters) · [Notificações do sistema de arquivos](https://learn.microsoft.com/dotnet/api/System.IO.FileSystemWatcher)

Na versão `0.1.0-teste.16`, os 131 bytes contabilizados corresponderam à saída capturada e o observador registrou zero mudanças em arquivos. Em duas repetições apareceram notificações de alteração nos diretórios de perfil já existentes. O ensaio cobre o processo testado e as pastas isoladas. O Windows recusou o rastreamento global de caminhos nesta sessão sem elevação. [Permissões de rastreamento do Windows](https://learn.microsoft.com/windows/win32/api/evntrace/nf-evntrace-starttracew)

### Ensaiar o pacote sem rede

No Windows, use o PowerShell 7 para executar o ensaio isolado em uma cópia temporária da pasta publicada.

```powershell
.\tools\Test-PackageOffline.ps1 -PackageDirectory $pacote
```

O script cria um AppContainer temporário sem permissões de rede. Ele abre uma conexão de controle local fora do isolamento e confere que ela é bloqueada dentro dele. A conexão do computador continua disponível para os outros processos. Ao terminar, o script remove a cópia e o perfil temporário. [Isolamento de rede no AppContainer](https://learn.microsoft.com/windows/win32/secauthz/appcontainer-isolation#network-isolation)

No ensaio isolado, `--test-session --simulate-audio` usa os modelos do pacote para completar OCR, detecção, fila e síntese. A saída simulada recebe as amostras em memória. O dispositivo padrão do Windows usa a API WaveOut, cujo fechamento falhou dentro do AppContainer neste computador. O teste de abertura com `--mute` exercita o dispositivo padrão separadamente, fora do isolamento. A execução com o SoulMV permanece reservada ao piloto.

## Testar uma chamada fictícia

Com o modelo Faber preparado conforme a [Etapa 5](plan.md#etapa-5--voz-offline-isolada), execute na raiz do projeto.

```powershell
dotnet run --project src/VerboEmTela.Diagnostic -c Release -- --test-session .tts-assets/vits-piper-pt_BR-faber-medium
```

O modo de teste gera os quadros em memória, confere a leitura do Tesseract e usa a sessão contínua para falar “Pessoa fictícia, dirija-se para sala três” pelo dispositivo padrão do Windows. O comando termina após a reprodução e aceita `Ctrl+C`. Acrescente `--mute` para percorrer o mesmo caminho com volume zero. Esse modo usa apenas os próprios quadros fictícios.

Para testar um atraso, grave um arquivo de configuração com `{ "announcementDelayMilliseconds": 2000 }` e acrescente `--config C:\VerboEmTelaConfig\monitoring.json` após a pasta da voz, antes de `--mute` se usar essa opção. O valor é um inteiro não negativo em milissegundos, medido a partir do primeiro quadro da chamada. Sem o campo, a sessão fictícia usa zero. A validade de 15 segundos a partir da detecção continua aplicável. Os 2.000 ms são um exemplo de teste. O atraso da unidade será ajustado com o som nativo.

### Ajustar a pronúncia dos destinos

No mesmo JSON, `destinationPronunciations` associa o texto reconhecido à forma falada. Para testar a chamada fictícia, use a chave `SALA 3`.

```json
{
  "destinationPronunciations": {
    "SALA 3": "sala número três"
  }
}
```

O mapeamento considera a chave inteira após padronizar espaços, maiúsculas e representação Unicode. Acentos, pontuação e zeros à esquerda continuam distinguindo as chaves. Com um mapa configurado, destinos válidos que ficarem fora dele são falados como foram reconhecidos. Sem o campo, a demonstração usa “sala três”. O comando `--check-config` rejeita chaves duplicadas ou entradas inválidas.

### Ajustar a frase do anúncio

O campo opcional `announcementTemplate` permite alterar a redação e a ordem dos campos no teste fictício.

```json
{
  "announcementTemplate": "Atenção, {identificação}. Seu destino é {destino}."
}
```

Inclua `{identificação}` e `{destino}` na frase. A identificação segue a regra de nome ou senha soletrada, e o destino usa o mapa de pronúncias quando houver correspondência. A frase padrão é `{identificação}, dirija-se para {destino}.` quando o campo é omitido.

### Ajustar o volume do anúncio

Use `{ "announcementVolumePercent": 50 }` no JSON passado com `--config` à sessão fictícia. O valor é um inteiro de 0 a 100. Ele multiplica a amplitude do anúncio e preserva o volume geral do Windows. O padrão é 100. A opção `--mute` força volume zero na sessão, mesmo com outro valor no arquivo.

### Ajustar a velocidade da voz

Use `{ "announcementSpeed": 1.25 }` no mesmo JSON. O Faber aceita multiplicadores de 0,5× a 2×, com padrão de 1×. O valor é aplicado durante a síntese. O atraso antes da fala e o prazo de validade da chamada continuam sendo medidos pelo relógio da sessão.

## Executar as especificações

```powershell
dotnet run --project tests/VerboEmTela.Core.Specs
```

O executável de especificações não usa pacotes externos nem dados de pacientes.

### Matriz sintética

As especificações mantêm uma matriz determinística de 100 casos exclusivamente fictícios. Ela contém dez casos de cada categoria:

- chamada por nome e somente por senha;
- rechamada após retorno ao painel e chamada diferente sem retorno intermediário;
- destino abreviado com mapeamento e destino literal;
- nome longo e nome acentuado;
- transição incompleta e tela inválida.

Todos os nomes começam com `PESSOA FICTÍCIA` e todas as senhas usam o prefixo reservado `TST`. A matriz cobre recepção, classificação e odontologia e é executada integralmente pelas especificações.

Para executar também os 100 casos desde os quadros sintéticos de 1920 × 1080 até a saída de áudio simulada, rode na raiz do repositório:

```powershell
dotnet run --project tests/VerboEmTela.Core.Specs -c Release -- --check-integrated-matrix
```

O ensaio usa o Tesseract empacotado, a detecção de chamadas e a fila reais. Confere o texto apresentado à síntese de voz, rejeita anúncios indevidos e duplicados, e informa as chamadas esperadas que ficaram sem reprodução. Nos casos de rechamada ou troca rápida, a primeira apresentação prepara a sequência e fica fora da contagem dos 100 casos. O relógio é controlado e a reprodução é simulada sem emitir som. O ensaio mede o percurso com imagens sintéticas em condições nominais.

### Evidência do vídeo

Os metadados técnicos e o hash da gravação fornecida estão em [evidence/README.md](evidence/README.md) e [evidence/video-evidence.v1.json](evidence/video-evidence.v1.json). O manifesto é validado pelas especificações e contém apenas duração, dimensões, taxas, identificadores técnicos, tamanho e hash. Nenhum quadro, áudio ou conteúdo do painel foi incluído no repositório.

O analisador de evidência pode amostrar um vídeo local usando o decodificador multimídia do Windows e aplicar o reconhecedor de layout aos quadros mantidos somente em memória:

```powershell
dotnet run --project src/VerboEmTela.EvidenceProbe -- <video.mp4> 500
```

O segundo argumento é o intervalo entre amostras em milissegundos, de 100 a 5000. No modo estrutural, a saída contém intervalos de estado visual, motivos técnicos de rejeição e ocorrências produzidas com texto fictício injetado. O reconhecimento de texto fica reservado ao modo explícito `--ocr`.

Para processar um vídeo fictício ou anonimizado, use um JSON com os quatro recortes calibrados para a gravação. O analisador usa o mesmo leitor Tesseract e o mesmo detector do monitoramento. A amostragem segue `framesPerSecond` do JSON, com 5 FPS por padrão.

```powershell
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- --ocr 'C:\VerboEmTelaConfig\painel-anonimizado.mp4' --config 'C:\VerboEmTelaConfig\monitoring.json'
```

O relatório reúne as amostras, as chamadas confirmadas por tipo de identificação, os períodos de leitura incompleta, as perdas do painel e os rearmes. A análise processa os quadros em memória, mantém o áudio mudo e omite os textos lidos da saída. A contagem de chamadas indica o que o detector aceitou. Para verificar os pares de identidade e destino, acrescente a referência por ocorrência.

#### Validar a referência de chamadas esperadas

Para um vídeo fictício ou anonimizado, prepare um JSON separado com o SHA-256 do vídeo e uma janela para o início visual de cada chamada esperada. Use milissegundos a partir do início do vídeo. O início da janela é inclusivo e o fim é exclusivo. Informe as janelas em ordem, sem sobreposição. Uma rechamada pode repetir os textos em outra janela. Use `name` para nome ou `password` para senha.

```json
{
  "schemaVersion": 1,
  "videoSha256": "SUBSTITUA PELO SHA-256 DO VÍDEO",
  "occurrences": [
    {
      "startMilliseconds": 2600,
      "endMilliseconds": 3400,
      "identityKind": "name",
      "identity": "PESSOA FICTÍCIA VIOLETA",
      "destination": "SALA EXTRA"
    }
  ]
}
```

Informe a identificação e o destino como aparecem no painel. O leitor aplica a mesma normalização de espaços e Unicode do OCR e mantém a grafia. Use `"occurrences": []` para um vídeo sem chamadas esperadas. Mantenha a referência junto da gravação, fora do repositório.

```powershell
$video = 'C:\VerboEmTelaConfig\painel-anonimizado.mp4'
$referencia = 'C:\VerboEmTelaConfig\painel-esperado.json'
(Get-FileHash -LiteralPath $video -Algorithm SHA256).Hash
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- --check-expected $video $referencia
```

`--check-expected` valida o formato e o vínculo com o vídeo, devolvendo apenas a contagem de ocorrências ou o motivo de recusa.

#### Comparar os pares detectados pelo OCR

Use a mesma gravação validada e o JSON com os recortes calibrados.

```powershell
$config = 'C:\VerboEmTelaConfig\monitoring.json'
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- --ocr $video --config $config --expected $referencia
```

O analisador usa o início visual detectado para localizar a janela esperada. A primeira detecção dentro da janela é comparada pelo tipo de identificação, pela identificação e pelo destino, com igualdade exata após a normalização descrita acima. Detecções fora das janelas ou adicionais na mesma janela contam como inesperadas. O resumo mostra as contagens e os números das ocorrências divergentes ou ausentes, sem imprimir ou salvar os textos dos pares.

O comando retorna `0` quando todos os pares esperados conferem e não há ocorrências inesperadas, `8` quando a comparação encontra diferenças e `6` quando a configuração ou a referência é inválida.

### Regiões de imagem

O núcleo permite recortar uma região validada de um quadro RGB24 inteiramente em memória. Regiões vazias, negativas, com estouro numérico ou fora dos limites são rejeitadas. Cada recorte recebe um buffer independente e expõe somente memória de leitura, preparando setor, identidade e destino para pré-processamentos separados sem definir coordenadas do SoulMV antes da validação visual.

Um extrator de regiões agrupa setor, nome, senha e destino a partir do mesmo `CapturedFrame`, preservando um único timestamp. O layout é validado integralmente antes dos recortes; se qualquer região estiver fora do quadro, o lote inteiro é rejeitado. Isso cria uma fronteira explícita contra a associação de identidade e destino provenientes de quadros diferentes.

Os quatro recortes podem ser preparados conjuntamente como luminância de 8 bits, reduzindo cada pixel RGB de três bytes para um byte e preservando dimensões, campo e timestamp. A conversão usa pesos inteiros fixos e não aplica limiar, ampliação, nitidez ou correção de conteúdo; esses ajustes só serão escolhidos depois da comparação com fixtures visuais.

Um contrato de OCR por região recebe explicitamente o tipo do campo e somente seu quadro de luminância. O extrator coordenador lê setor, nome, senha e destino do mesmo `CapturedFrame` e só então devolve o conjunto de textos brutos. A confiança opcional é validada entre zero e um, mas não é tratada como garantia nem usada para completar conteúdo. O motor concreto de OCR ainda não foi escolhido.

Antes das regras de chamada, o texto bruto passa por normalização Unicode Form C e espaços ou quebras de linha consecutivos viram um único espaço. Acentos, caixa e pontuação válida são preservados. Leituras vazias, com reticências, caracteres de controle/invisíveis, caractere de substituição ou texto tocando a borda do recorte são convertidas em campo ausente; nenhuma tentativa de completar ou corrigir o conteúdo é feita.

A validação final considera o tipo do campo: senha aceita somente caracteres alfanuméricos, enquanto setor, nome e destino preservam pontuação textual. Categorias Unicode de símbolos, como emoji, moeda e operadores matemáticos, são rejeitadas em todos os campos. Uma leitura rejeitada sai do extrator como campo ausente e, portanto, não pode formar uma ocorrência.

Uma primeira implementação concreta de `IOcrRegionReader` usa localmente o wrapper Tesseract 5.2.0 e o modelo oficial `tessdata_fast` para português. A imagem de luminância é codificada como BMP somente em memória; nome usa segmentação em bloco, setor e destino usam linha única, e senha usa palavra única. O modelo, a licença, o commit de origem e os hashes estão fixados em `src/VerboEmTela.Ocr.Tesseract/ocr-components.v1.json`.

A restauração inicial do pacote NuGet requer internet, mas a execução do leitor não realiza chamadas de rede e usa o modelo copiado para a pasta `tessdata` da aplicação. O wrapper depende dos runtimes nativos do Visual C++ 2019; funcionou neste computador de desenvolvimento, mas essa pré-condição ainda deverá ser verificada no computador-alvo. A prova automatizada lê apenas uma imagem sintética com `CONSULTÓRIO 03`. O wrapper embute Tesseract 5.2.0 enquanto o upstream observado está em 5.5.4; portanto, a escolha para distribuição permanece pendente e nenhum resultado real do painel foi declarado como validado.

Consulte [plan.md](plan.md) para o plano completo e os critérios de validação.
