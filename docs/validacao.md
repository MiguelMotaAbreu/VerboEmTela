# Validação e diagnóstico

Este guia complementa a [instalação do VerboEmTela](../README.md). Os comandos com `tools` e `dotnet run --project` partem da raiz do repositório. Nos comandos do pacote, `$pacote` é a pasta que contém `VerboEmTela.Diagnostic.exe`.

```powershell
$exe = Join-Path $pacote 'VerboEmTela.Diagnostic.exe'
$voz = Join-Path $pacote 'vits-piper-pt_BR-faber-medium'
```

## Verificar a abertura do pacote

```powershell
.\tools\Test-PackageIntegrity.ps1 -PackageDirectory $pacote
.\tools\Test-PackageSmoke.ps1 -PackageDirectory $pacote
```

A integridade verifica a pasta inteira pelo manifesto SHA-256. O teste de abertura roda uma chamada fictícia a volume zero, confere a saída de áudio padrão e verifica se o pacote e a pasta de ensaio foram preservados. Para levar os scripts a outro computador, copie os dois arquivos `.ps1` juntos e mantenha-os fora da pasta do pacote.

## Diagnosticar a captura

Rode o diagnóstico visual quando houver dúvida se o programa encontrou o painel certo. Informe um JSON com a resolução do monitor. Nesta etapa, `ocrRegions` pode ser `null`. Em monitor único, use a espera para voltar ao SoulMV.

```powershell
Start-Sleep -Seconds 8
& $exe --config $piloto
```

O terminal mostra as mudanças entre painel normal, chamada em tela cheia e tela inválida. O modo visual lê comandos por linha. Use **P**, **R** ou **Q** seguidos de **Enter**, ou **Ctrl+C** para encerrar.

### Conferir os totais no modo sombra

O modo sombra executa o OCR e a detecção em um painel visível. Ele usa a configuração calibrada e termina com um resumo para comparar com as chamadas observadas.

```powershell
Start-Sleep -Seconds 8
& $exe --diagnose-ocr $piloto
```

Aguarde **Monitorando**. Em um teste controlado, observe uma chamada nova, a mesma chamada permanecendo na tela e uma rechamada depois do retorno à tela normal. Cubra o painel por alguns segundos, volte à tela normal e confirme que uma chamada antiga ficou sem anúncio e uma nova voltou a ser detectada. Termine com **Ctrl+C** e compare as contagens de chamadas confirmadas, períodos de leitura incompleta, perdas e rearmes.

Um período de leitura incompleta pode terminar numa confirmação. No caso de chamada perdida, confira primeiro se o programa estava armado e se todos os campos apareciam inteiros. A duração mínima da leitura estável é de 600 ms e são exigidas pelo menos três observações coerentes.

### Ensaio silencioso de uma hora

1. Confira a abertura do pacote e inicie `--test-panel` com a configuração no perfil `test` e os recortes do monitor.
2. Quando entrar em **Monitorando**, use **C**. Anote os contadores e recursos no início, aos 15, 30 e 45 minutos e no fim.
3. Alterne períodos sem atividade com chamadas controladas e rechamadas. Compare ocorrências observadas e reproduções silenciosas. Confira perdas, duplicações, expiração e pico de fila.
4. Cubra o painel até a aplicação voltar a **Armando**. Descubra-o, espere **Monitorando** e observe a próxima chamada. Confira se o conteúdo antigo permaneceu sem reprodução.
5. Termine com **Q**. Registre apenas horários, estados, contadores e categorias técnicas de falha.

O ensaio ajuda a comparar recursos, estabilidade e tempo de rearme com o [plano de testes](../plan.md#etapa-7--soak-test-e-orçamento-de-recursos). Para medir o tempo acústico em relação ao som nativo, acompanhe a unidade no piloto com voz.

## Investigar a saída de áudio

`--test-session` permite testar o dispositivo padrão e a voz sem o painel. Use uma cópia do JSON com `"profile": "test"` para conferir ajustes de fala na demonstração.

```powershell
& $exe --test-session $voz --config $teste
```

Na janela de estado do perfil Teste, pause a sessão e use **Testar áudio**. O botão usa a voz, a velocidade e o volume exibidos para falar uma frase fictícia. As chamadas capturadas por `--test-panel` passam pela mesma fila e só alimentam o dispositivo com volume zero.

Se a sessão com voz voltar a **Armando**, confira se o SoulMV continua visível. Para verificar se o áudio chegou a ser acionado, consulte **C** e compare as chamadas aceitas, expiradas e reproduzidas. O início de reprodução informado pelo programa usa o primeiro quadro da chamada como referência.

## Ensaiar a atualização e o rollback

Use duas pastas de pacote e uma configuração externa compatível. Para preparar um atalho em uma pasta de teste, use o comando abaixo com `$nova` ou `$anterior`. A instalação no logon é feita separadamente, após a conferência do destino do atalho.

```powershell
.\tools\Set-PackageShortcut.ps1 -PackageDirectory $nova -Configuration $piloto -ShortcutDirectory $atalhos
```

Para testar o ciclo de atualização e retorno com áudio simulado a partir do repositório, execute:

```powershell
.\tools\Test-PackageStartupRollback.ps1 -VoicePackageDirectory $nova -PreviousPackageDirectory $anterior
```

O ensaio confere o executável e o JSON apontados pelo atalho, a preservação da configuração e o comportamento quando o perfil escolhido é incompatível.

## Verificar escritas do pacote

No PowerShell 7, rode a chamada fictícia com as pastas de perfil e temporários isoladas para o processo.

```powershell
.\tools\Test-PackageFileWrites.ps1 -PackageDirectory $pacote
```

O script calibra o observador com um arquivo temporário de controle. Durante o ensaio, compara as escritas observadas com a saída do processo e confere também a integridade do pacote. O resultado descreve as pastas isoladas e o processo em teste. [Checklist de privacidade](../README.md#checklist-de-privacidade)

## Ensaiar o pacote sem rede

```powershell
.\tools\Test-PackageOffline.ps1 -PackageDirectory $pacote
```

O script usa um AppContainer e verifica o bloqueio da conexão de controle local. Em seguida, testa OCR, detecção, fila e síntese com saída de áudio simulada. O teste de abertura exercita o dispositivo padrão separadamente. [Isolamento de rede no AppContainer](https://learn.microsoft.com/windows/win32/secauthz/appcontainer-isolation#network-isolation)

## Rodar a matriz sintética

```powershell
dotnet run --project tests/VerboEmTela.Core.Specs -c Release
dotnet run --project tests/VerboEmTela.Core.Specs -c Release -- --check-integrated-matrix
```

A matriz usa 100 casos fictícios de nome, senha, rechamada, substituição rápida, destino literal e abreviado, nomes longos, transição incompleta e tela inválida. O percurso integrado usa o mesmo OCR, o detector, a fila e áudio simulado. Ele compara a frase e informa perdas, duplicações e anúncios indevidos.

## Evidência do vídeo

Use gravações fictícias ou anonimizadas. Guarde os vídeos fora do repositório. As [evidências técnicas](../evidence/README.md) registram somente metadados e observações estruturais.

O primeiro comando analisa apenas o layout. O segundo executa OCR com recortes calibrados para o vídeo. Ambos processam os quadros em memória e imprimem informações técnicas.

```powershell
$video = 'C:\VerboEmTelaConfig\painel-anonimizado.mp4'
$config = 'C:\VerboEmTelaConfig\monitoring.video.json'
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- $video 500
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- --ocr $video --config $config
```

O intervalo do modo estrutural é em milissegundos, de 100 a 5.000. No modo OCR, a amostragem segue `framesPerSecond` do JSON. Use a referência abaixo para medir também a associação entre identificação e destino.

### Validar a referência de chamadas esperadas

Anote o SHA-256 do vídeo e uma janela de início visual por chamada, em ordem e sem sobreposição. O início da janela é inclusivo e o fim é exclusivo. Informe `name` ou `password` conforme o conteúdo visível. A referência compara o texto exibido antes da formatação da fala, portanto inclua o nome como aparece no painel.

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

```powershell
$referencia = 'C:\VerboEmTelaConfig\painel-esperado.json'
(Get-FileHash -LiteralPath $video -Algorithm SHA256).Hash
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- --check-expected $video $referencia
```

### Comparar os pares detectados pelo OCR

```powershell
dotnet run --project src/VerboEmTela.EvidenceProbe -c Release -- --ocr $video --config $config --expected $referencia
```

O analisador compara a primeira detecção de cada janela com o par esperado após a normalização de espaços e Unicode. Detecções adicionais ou fora da janela são contadas como inesperadas. A saída contém apenas contagens e índices de ocorrências com diferença. O código de saída é `0` para comparação aprovada, `8` para divergências e `6` para configuração ou referência inválida.
