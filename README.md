# VerboEmTela

O VerboEmTela lê as chamadas exibidas no painel SoulMV e anuncia a identificação e o destino em português. A leitura da tela e a síntese de voz acontecem no próprio computador.

## Comece por aqui

- Se você recebeu uma pasta com o executável, siga [Instalar o pacote portátil](#instalar-o-pacote-portátil).
- Se você tem apenas o código-fonte, comece em [Montar o pacote a partir do código](#montar-o-pacote-a-partir-do-código).
- Se a instalação de teste deste computador já tem `artifacts\painel-teste\Iniciar-VerboEmTela.cmd`, abra esse arquivo. **S** acompanha chamadas com volume zero. **V** inicia o piloto com voz, que começa pausado e é ativado com **R**.

O pacote é destinado a Windows x64. Use o SoulMV aberto na sessão do operador, com o painel visível em **1920 × 1080** ou **1920 × 1200** e um dispositivo de áudio padrão. Cada combinação de monitor, escala e zoom precisa de recortes próprios. O [plano do projeto](plan.md) acompanha o que já foi ensaiado e o que depende de validação na unidade.

## Instalar o pacote portátil

### 1. Copie a pasta inteira

O pacote inclui o .NET Desktop Runtime, os modelos de OCR e a voz Faber. No computador que recebe o pacote, o SDK do .NET é dispensável. Caso o programa falhe ao carregar uma DLL nativa, confira com a TI o **Microsoft Visual C++ Redistributable v14 x64**. [Download oficial do Visual C++](https://learn.microsoft.com/pt-br/cpp/windows/latest-supported-vc-redist)

Abra o PowerShell na pasta que **contém** o pacote recebido. Ajuste o nome da primeira linha à versão que você tem.

```powershell
$origem = (Resolve-Path '.\VerboEmTela-Teste-0.1.0-teste.23-win-x64').Path
$raiz = Join-Path $env:LOCALAPPDATA 'VerboEmTela'
$pacotes = Join-Path $raiz 'pacotes'
$configs = Join-Path $raiz 'config'
New-Item -ItemType Directory -Path $pacotes, $configs -Force | Out-Null

$pacote = Join-Path $pacotes (Split-Path $origem -Leaf)
if (!(Test-Path -LiteralPath $pacote)) {
    Copy-Item -LiteralPath $origem -Destination $pacote -Recurse
}
$exe = Join-Path $pacote 'VerboEmTela.Diagnostic.exe'
$voz = Join-Path $pacote 'vits-piper-pt_BR-faber-medium'
```

Mantenha os arquivos do pacote juntos. Use uma pasta por versão e guarde a configuração em `config`. Para conferir a integridade da cópia, execute o script abaixo na raiz do repositório, com `$pacote` definido na mesma sessão. [Verificação do pacote](docs/validacao.md#verificar-a-abertura-do-pacote)

```powershell
.\tools\Test-PackageIntegrity.ps1 -PackageDirectory $pacote
```

### 2. Confira o áudio

Com o dispositivo de saída desejado selecionado no Windows, rode uma chamada fictícia. Ela testa o programa e a voz sem precisar do painel do SoulMV.

```powershell
& $exe --test-session $voz
```

Você deve ouvir uma frase de teste em português e ver **Sessão fictícia concluída com reprodução no dispositivo padrão**. Use `--mute` no fim do comando para verificar a reprodução com volume zero.

### 3. Prepare uma configuração para o painel

Crie o JSON fora da pasta do pacote. Se a TI já deixou um arquivo calibrado para este monitor, use-o no lugar da cópia do modelo.

```powershell
$teste = Join-Path $configs 'monitoring.test.json'
if (!(Test-Path -LiteralPath $teste)) {
    Copy-Item -LiteralPath (Join-Path $pacote 'monitoring.example.json') -Destination $teste
}
notepad.exe $teste
```

Use `"profile": "test"` para validar o painel com volume zero. Defina `requiredWidth` e `requiredHeight` com a resolução efetiva do monitor. Comece em `5` FPS. Para o piloto, mantenha uma segunda cópia com `"profile": "production"`.

#### Calibrar os recortes de OCR

1. Deixe o painel do SoulMV visível, no zoom e na escala que serão usados no dia a dia. A tela normal deve mostrar as três áreas. Numa chamada, confira se **o nome e o destino inteiro** cabem na tela, com margem e sem rolagem.
2. Em uma chamada controlada, use uma imagem fictícia ou anonimizada do monitor inteiro e meça os retângulos em pixels, a partir do canto superior esquerdo desse monitor. Use apenas a faixa com o nome do setor em `sector`, o texto da pessoa em `name` e o texto da sala ou do guichê em `destination`. Deixe margem para nomes com várias linhas. Mantenha campos de texto e histórico fora dos recortes dos outros campos.
3. Se a senha tiver uma região própria validada, preencha `password`. Use `null` enquanto ela não estiver calibrada. Nesse caso, uma chamada somente por senha fica sem anúncio.
4. Salve o arquivo e valide. A validação verifica o JSON e os limites dos retângulos. Para confirmar que cada retângulo contém o campo certo, passe pelo teste silencioso.

Este exemplo é uma referência do ensaio em **1920 × 1200**. Adapte os retângulos ao monitor antes de usar.

```json
{
  "schemaVersion": 1,
  "profile": "test",
  "requiredWidth": 1920,
  "requiredHeight": 1200,
  "framesPerSecond": 5,
  "ocrRegions": {
    "sector": { "left": 380, "top": 122, "width": 1160, "height": 113 },
    "name": { "left": 0, "top": 300, "width": 1150, "height": 850 },
    "password": null,
    "destination": { "left": 1100, "top": 600, "width": 815, "height": 300 }
  },
  "announcementVolumePercent": 70,
  "announcementDelayMilliseconds": 2500
}
```

```powershell
& $exe --check-config $teste
```

### 4. Teste primeiro em silêncio

Deixe o SoulMV desobstruído. Com dois monitores, mantenha o PowerShell no outro. Com um só, execute o bloco e volte ao SoulMV durante os oito segundos de espera.

```powershell
Start-Sleep -Seconds 8
& $exe --test-panel $voz --config $teste
```

Espere **Monitorando** antes de começar. Acompanhe chamadas e rechamadas controladas. Para cada chamada aceita, deve aparecer mais uma **Reprodução silenciosa** no terminal. Compare os totais com o que apareceu no SoulMV. Ao abrir, a aplicação aguarda a tela normal e começa a observar as próximas chamadas.

### 5. Ative a voz durante o piloto

Encerre o teste silencioso com **Q**. Prepare a cópia de configuração para voz e ajuste `profile` para `production` no arquivo.

```powershell
$piloto = Join-Path $configs 'monitoring.voz.json'
if (!(Test-Path -LiteralPath $piloto)) {
    Copy-Item -LiteralPath $teste -Destination $piloto
}
notepad.exe $piloto
```

Valide o arquivo e inicie em um terminal interativo. Com um monitor, volte ao SoulMV durante a espera. O modo começa **Pausado**. Pressione **R** no terminal e volte ao SoulMV para a aplicação encontrar novamente o painel normal.

```powershell
& $exe --check-config $piloto
Start-Sleep -Seconds 8
& $exe --pilot-panel $voz --config $piloto
```

Durante o piloto, confira se a voz fala a pessoa e o destino corretos. Ajuste o atraso para a fala começar após o som nativo. Use os roteiros de [validação e diagnóstico](docs/validacao.md) antes de liberar a voz para operação regular.

## Uso diário

Para reabrir em uma nova janela do PowerShell, recupere os caminhos usando a versão instalada. Execute o bloco e volte ao SoulMV durante a espera. Para o piloto, pressione **R** quando o aplicativo informar **Pausado**.

```powershell
$raiz = Join-Path $env:LOCALAPPDATA 'VerboEmTela'
$pacote = Join-Path $raiz 'pacotes\VerboEmTela-Teste-0.1.0-teste.23-win-x64'
$exe = Join-Path $pacote 'VerboEmTela.Diagnostic.exe'
$voz = Join-Path $pacote 'vits-piper-pt_BR-faber-medium'
$piloto = Join-Path $raiz 'config\monitoring.voz.json'
Start-Sleep -Seconds 8
& $exe --pilot-panel $voz --config $piloto
```

| Controle | Efeito |
| --- | --- |
| **P** | Pausa o monitoramento, interrompe a fala e limpa a fila. |
| **R** | Retoma quando o painel normal voltar a ficar visível. |
| **C** | Mostra total de chamadas aceitas, reproduzidas e expiradas, além da situação da fila e do áudio. |
| **Q** | Encerra o VerboEmTela e libera a sessão para outra execução. |

O ícone perto do relógio mostra o estado da sessão. Procure nos ícones ocultos se necessário. Se houver espaço em outro monitor, clique no ícone para abrir a janela com os controles e ajustes. Em um monitor só, use o terminal brevemente e volte ao SoulMV, pois o VerboEmTela captura o que está visível.

### Ajustar a fala

| Campo no JSON usado na execução | Como usar |
| --- | --- |
| `announcementVolumePercent` | Valor inteiro de 0 a 100 para o volume do VerboEmTela. |
| `announcementSpeed` | Velocidade de 0,5× a 2×. Use ponto no JSON, por exemplo `1.1`. |
| `announcementDelayMilliseconds` | Espera em milissegundos a partir da primeira aparição visual. Comece pelo valor medido com o som nativo. |
| `announcementVoiceId` | Identificador de uma voz local disponível. Sem o campo, o pacote usa Faber. |
| `announcementTemplate` | Use os campos `{identificação}` e `{destino}` na frase. |
| `destinationPronunciations` | Associe o texto exibido à pronúncia. Por exemplo, `"SALA 3": "sala três"`. |

A frase padrão é “{identificação}, dirija-se para {destino}.” A voz encurta nomes longos para a primeira e a última parte, como “Ana Silva” para “Ana Maria da Silva”. Nomes com uma ou duas partes principais são falados por inteiro, como “Ana da Silva”. Quando a senha é a identificação, o programa soletra seus caracteres.

Na janela de estado, pause a sessão e use **Salvar ajustes** para gravar volume, velocidade e voz. Use **Editar destinos** para alterar a pronúncia. Você também pode editar o JSON com a sessão encerrada. Reabra o aplicativo para aplicar os ajustes salvos.

## Incidentes e manutenção

| Sintoma | O que conferir |
| --- | --- |
| **Armando** ou painel não encontrado | Deixe o SoulMV visível, feche os elementos que o cobrem e confira se a resolução bate com o JSON. Aguarde a tela normal. |
| **Leitura incompleta** | Confira se a chamada mostra setor, identificação e destino completos. Veja o zoom, a rolagem e as margens dos recortes. Uma leitura incompleta pode ser seguida por uma leitura válida. |
| **Monitorando** sem fala | Confira o modo em uso e se o piloto recebeu **R**. Use **C** para ver se uma chamada foi aceita e se o áudio foi acionado. Confira o dispositivo padrão e o volume. |
| O VerboEmTela já está em execução | Encerre a sessão anterior com **Q** antes de abrir outra. |
| Anúncio errado, duplicado ou fora de hora | Pause com **P** e acompanhe o atendimento pelo painel visual. Confira a causa em teste silencioso antes de retomar a voz. |

Registre a versão, o estado do aplicativo, horário, categoria da falha e contadores técnicos. O [guia de validação](docs/validacao.md) explica como isolar a origem do problema e acompanhar as medições.

### Iniciar com o Windows

Na versão validada para a unidade, use o script da pasta `tools` para preparar o atalho. O padrão é iniciar em modo silencioso e aguardar o painel. Para uma instalação com voz aprovada, acrescente `-WithVoice` para habilitar a operação com voz ao entrar na sessão do Windows.

```powershell
$atalhos = Join-Path $raiz 'atalhos'
.\tools\Set-PackageShortcut.ps1 -PackageDirectory $pacote -Configuration $piloto -ShortcutDirectory $atalhos
```

Confira o atalho em `$atalhos` e copie `VerboEmTela.lnk` para `shell:startup` na sessão do operador. Retire o atalho dessa pasta para desativar a inicialização automática. [Guia de inicialização do Windows](https://support.microsoft.com/pt-br/windows/experience/startup-boot/configure-startup-applications-in-windows)

### Atualizar e voltar à versão anterior

1. Encerre o VerboEmTela e guarde a pasta da versão em uso e uma cópia do JSON compatível.
2. Copie a nova versão para outra pasta. Verifique a integridade e rode `--check-config`, o teste de áudio e o teste silencioso com a nova cópia.
3. Gere novamente o atalho apontando para a versão escolhida e valide o destino do atalho antes de instalá-lo no logon.
4. Se precisar voltar, encerre a versão nova e gere o atalho apontando para a pasta anterior. Use o JSON aceito por aquela versão e inicie em modo silencioso para conferir o retorno.

Há um [ensaio automatizado de atualização e retorno](docs/validacao.md#ensaiar-a-atualização-e-o-rollback).

### Remover a instalação

Encerre com **Q** e retire o atalho da pasta Inicializar. Depois, remova a pasta da versão instalada. Guarde o JSON de configuração se quiser reaproveitar a calibração em outra instalação.

## Montar o pacote a partir do código

Na máquina de desenvolvimento, tenha Windows x64, PowerShell 7, Git e o **SDK do .NET 10**. A restauração inicial do NuGet e o download da voz precisam de internet. [Download do SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
git clone https://github.com/MiguelMotaAbreu/VerboEmTela.git
Set-Location VerboEmTela
dotnet build VerboEmTela.slnx -c Release
```

Na raiz, baixe o arquivo do modelo e execute o empacotador. Escolha um número de versão que ainda não exista em `artifacts`.

```powershell
$modelo = 'vits-piper-pt_BR-faber-medium'
New-Item -ItemType Directory -Path '.tts-assets' -Force | Out-Null
$arquivo = Join-Path (Resolve-Path '.tts-assets').Path "$modelo.tar.bz2"
curl.exe -fL "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/$modelo.tar.bz2" -o $arquivo
if ($LASTEXITCODE -ne 0) { throw 'Falha ao baixar o modelo de voz.' }

$versao = '0.1.0-teste.23'
.\tools\New-TestPackage.ps1 -Version $versao -VoiceArchive $arquivo
$pacote = (Resolve-Path ".\artifacts\VerboEmTela-Teste-$versao-win-x64").Path
.\tools\Test-PackageSmoke.ps1 -PackageDirectory $pacote
```

O script publica o executável para Windows x64, confere o modelo de voz e os componentes de OCR pelos hashes fixados e gera `SHA256SUMS.txt` e `components.v1.json`. Para instalar o resultado, use a pasta gerada como origem do pacote. Para redistribuição, consulte o [inventário e os avisos de licenças](tools/Package-Licensing.md).

## Onde mexer no código

| Pasta | Responsabilidade |
| --- | --- |
| `src/VerboEmTela.Core` | Reconhecimento do layout, detecção de ocorrências, frase e fila. |
| `src/VerboEmTela.Diagnostic` | Entrada do executável, diagnóstico do painel e sessão com voz. |
| `src/VerboEmTela.Windows` | Captura do monitor, áudio, bandeja do Windows, atalhos e leitura da configuração. |
| `src/VerboEmTela.Ocr.Tesseract` | Leitura dos recortes com Tesseract e modelos locais. |
| `src/VerboEmTela.Speech.SherpaOnnx` | Síntese de voz local. |
| `src/VerboEmTela.EvidenceProbe` | Análise local de vídeos de teste. |
| `tests/VerboEmTela.Core.Specs` | Especificações executáveis com dados fictícios. |
| `tools` | Empacotamento, verificação, atalho e ensaios de instalação. |

O executável começa em [Program.cs](src/VerboEmTela.Diagnostic/Program.cs). A leitura de diagnóstico fica em [PanelDiagnostics.cs](src/VerboEmTela.Diagnostic/PanelDiagnostics.cs) e o piloto com voz em [PanelVoiceMonitoring.cs](src/VerboEmTela.Diagnostic/PanelVoiceMonitoring.cs).

```powershell
dotnet run --project tests/VerboEmTela.Core.Specs -c Release
```

A [documentação de validação](docs/validacao.md) cobre a matriz sintética, o diagnóstico ao vivo, os ensaios de privacidade e a análise de gravações.

## Checklist de privacidade

- Quadros, textos, fila e áudio ficam em memória durante o processamento. A pausa, a perda do painel e o encerramento descartam anúncios pendentes.
- O terminal exibe apenas informações técnicas. Use dados fictícios ou anonimizados nas gravações e guarde-as fora do repositório.
- O JSON contém parâmetros de captura, áudio e destinos. Use nomes de salas e instruções genéricas nos ajustes.
- O VerboEmTela acompanha o painel visual. A operação do atendimento, dos cadastros e do prontuário acontece no SoulMV.
