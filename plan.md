# Plano incremental de implementação — VerboEmTela

## 1. Objetivo e condições de sucesso

Construir uma aplicação desktop auxiliar que observe passivamente o painel SoulMV, reconheça cada chamada exibida e anuncie, em português brasileiro, a identificação e o destino correspondentes.

O painel visual continua sendo a fonte operacional principal. A aplicação não controla o atendimento, não altera o SoulMV, não acessa prontuário ou banco de dados e não substitui o fluxo visual existente.

Condições gerais de sucesso:

- Executar localmente no Windows 11 Pro 25H2, x64, sem internet durante o uso.
- Funcionar com o painel aberto pelo Firefox específico ou pelo aplicativo desktop, desde que o layout visual seja equivalente.
- Monitorar Classificação, Cadastro e Atendimento Médico em tela cheia.
- Reconhecer nome ou senha e associá-los ao destino da mesma ocorrência.
- Distinguir tela estática de nova chamada e de rechamada observável.
- Não anunciar leitura incompleta, ambígua ou associada ao destino errado.
- Não persistir nomes, senhas, destinos, quadros da tela ou áudio.
- Não manter logs em disco.
- Preservar o funcionamento e a responsividade do SoulMV.

## 2. Escopo e exclusões

### Incluído

- Captura somente em memória do monitor que contém o painel.
- Reconhecimento do layout em 1920×1080 e escala inicialmente tratada como 150%.
- OCR local das regiões de identificação, senha, setor e destino.
- Detecção de chamada nova, rechamada observável e retorno ao painel normal.
- Validação temporal por múltiplos quadros.
- Frase configurável e mapeamento opcional de destinos.
- Fila FIFO de voz com validade de 15 segundos.
- Síntese de voz neural offline em português brasileiro.
- Inicialização automática com o Windows na sessão interativa.
- Ícone na área de notificação e janela de estado sob demanda.
- Pacotes portáteis versionados, preservação de configuração e rollback.

### Excluído

- Integração com banco, prontuário, API ou tráfego de rede do SoulMV.
- Inspeção de acessibilidade do Flash.
- Controle de chamadas, escrita no SoulMV ou alteração de cadastros.
- Serviço Windows, backend, banco de dados, Docker, nuvem ou LLM.
- Correção generativa, inferência ou complementação de nomes e destinos.
- Captura de áudio do SoulMV para detectar o aviso sonoro.
- Suporte inicial a resoluções diferentes de 1920×1080 ou painel fora de tela cheia.
- Atualização automática pela internet.
- Autenticação própria da aplicação ou bloqueio técnico dos controles da TI.
- Prévia visual de calibração.

## 3. Base técnica e arquitetura

### Stack recomendada

- **Plataforma:** .NET 10 LTS, Windows x64, publicação autocontida.
- **Interface:** WPF, por ser nativa do Windows, madura, leve e adequada à área de notificação.
- **Captura:** Desktop Duplication API/DXGI, encapsulada atrás de uma interface substituível.
- **OCR inicial:** Tesseract 5 com dados de idioma português, empacotado localmente.
- **Voz inicial:** sherpa-onnx com modelo pt-BR Faber medium; outras vozes locais poderão ser comparadas sem alterar a fila ou as regras de chamada.
- **Áudio:** reprodução pelo dispositivo padrão do Windows, com volume e velocidade configuráveis quando suportados pelo motor.
- **Configuração:** arquivo JSON local, sem dados de pacientes, armazenado fora da pasta versionada da aplicação.
- **Testes:** xUnit, relógio e áudio simulados, imagens e sequências exclusivamente sintéticas ou anonimizadas.

Todas as versões, origens, hashes e licenças deverão ser fixados antes da primeira distribuição. O pacote incluirá inventário de componentes e avisos de licença. Assinatura digital não é requisito.

### Componentes lógicos

1. **Capture** — seleciona o monitor, captura quadros e libera a memória imediatamente após o processamento.
2. **Layout Recognition** — confirma que o painel conhecido está visível, em tela cheia e sem obstrução relevante.
3. **Extraction** — recorta as regiões e executa OCR específico para setor, identificação, senha e destino.
4. **Call Detection** — mantém a máquina de estados e cria uma ocorrência apenas diante de transição observável.
5. **Validation** — exige estabilidade temporal, campos coerentes e associação entre identificação e destino.
6. **Utterance Formatting** — normaliza o conteúdo e prepara a frase sem inventar informações.
7. **Queue** — ordena, expira, cancela e entrega anúncios ao motor de voz.
8. **Speech/Audio** — sintetiza localmente e reproduz sem bloquear captura ou interface.
9. **Application State/UI** — expõe estado, contadores em memória, controles e erros atuais.
10. **Configuration/Deployment** — valida configuração, garante instância única, inicialização e rollback.

### Interfaces internas estáveis

As implementações concretas poderão mudar, mas os contratos abaixo devem permanecer separados:

- `ICaptureSource`: produz `CapturedFrame` com pixels, monitor e instante monotônico.
- `ILayoutRecognizer`: classifica o quadro como painel normal, chamada em tela cheia, inválido ou ausente.
- `ITextExtractor`: devolve leituras brutas e limites visuais sem aplicar regras de negócio.
- `ICallDetector`: recebe observações ordenadas e produz candidatos de ocorrência.
- `ICallValidator`: transforma candidato estável em chamada válida ou motivo de rejeição.
- `IUtteranceFormatter`: aplica prioridade nome/senha, pronúncia e mapeamento de destino.
- `IAnnouncementQueue`: mantém FIFO, validade de 15 segundos e cancelamento.
- `ISpeechEngine`: sintetiza PCM localmente sem acessar rede.
- `IAudioOutput`: reproduz, informa disponibilidade e permite interrupção imediata.

Modelos centrais:

- `PanelObservation`: modo visual, setor, identificação, senha, destino, estabilidade e timestamp monotônico.
- `CallCandidate`: sequência de observações pertencentes à mesma transição.
- `ValidatedCall`: ocorrência validada, com identidade escolhida e destino associado.
- `Announcement`: texto preparado, instante de criação, validade e estado de reprodução.

Nenhum desses objetos será serializado. Ao pausar, encerrar, perder o painel ou concluir a reprodução, referências a conteúdo reconhecido serão removidas da memória.

## 4. Regras funcionais fixadas

### Evento de chamada

- A fonte primária é a transição do painel normal para a chamada em tela cheia.
- A área de “Últimas Chamadas” é evidência secundária para ressincronização e testes, não prova universal de unicidade.
- Permanecer na mesma tela cheia não cria outro evento.
- Uma chamada idêntica só cria nova ocorrência após retorno observável ao painel normal e nova entrada em tela cheia.
- Se uma chamada diferente substituir outra sem retorno ao painel, a troca completa e estável de conteúdo poderá criar novo evento; leituras durante a transição serão descartadas.
- Nome mais destino nunca será usado isoladamente como identificador único.

**FATO OBSERVADO EM AMBIENTE DE TESTE:** uma chamada produziu a transição `PainelNormal → Chamada em tela cheia → PainelNormal`. Uma rechamada confirmada da mesma pessoa repetiu a transição e acrescentou nova linha idêntica em “Últimas Chamadas”; o histórico confirmou o evento, mas a transição continuou sendo a prova primária.

### Estabilidade do OCR

Parâmetros iniciais da prova, mantidos configuráveis internamente:

- Captura a 5 quadros por segundo.
- Pelo menos três observações coerentes em uma janela mínima de 600 ms.
- Setor e destino devem permanecer associados na mesma composição visual.
- Valores conflitantes reiniciam a janela de estabilidade.
- Leitura incompleta ou quadro visual transitório descarta o candidato parcial sem desarmar imediatamente o monitoramento; a estabilidade deve ser reconstruída por inteiro.
- Pontuação do OCR é apenas sinal auxiliar; nunca é garantia de correção.
- Texto tocando o limite do recorte, contendo reticências ou caracteres não permitidos é tratado como incompleto.
- Nome reconhecido em múltiplas linhas exige concordância exata entre os dois modelos locais após apenas colapsar whitespace; divergência descarta o nome.
- Destino reconhecido com letra e número adjacentes, sem separador, exige concordância exata entre os dois modelos locais; divergência descarta o destino sem inserir espaço automaticamente.

**HIPÓTESE:** cada senha aceita precisa ter uma leitura com confiança de pelo menos `0,50`. Se a leitura original produzir texto válido abaixo do limite, releia o recorte a 75% do tamanho original e exija o mesmo texto normalizado com confiança suficiente. O limite é um filtro auxiliar. A estabilidade entre quadros continua obrigatória.

**PENDÊNCIA DE VALIDAÇÃO:** recalibrar ou confirmar o limite de confiança de senha com evidência anonimizada do SoulMV, especialmente uma chamada somente por senha. Até essa validação, o valor permanece provisório e não constitui aceite operacional.

**FATO OBSERVADO EM AMBIENTE DE TESTE:** o SoulMV exibiu nomes em duas e três linhas. Depois de corrigir as margens de recorte e aguardar 600 ms, setor, nome multilinha e destino permaneceram idênticos em 5 de 5 quadros, processados somente em memória.

**PENDÊNCIA DE VALIDAÇÃO:** repetir a calibração no computador-alvo de 1920×1080 e confirmar sua escala efetiva. O ensaio observado ocorreu em um computador de teste com 1920×1200 e escala de 125%; ele comprova a abordagem, mas não transfere automaticamente a geometria. A fixture com fontes reduzidas a 85% produziu uma perda segura de destino, portanto variações não calibradas continuam fora da condição operacional aceita.

### Identificação e frase

- Quando houver nome e senha, anunciar somente o nome.
- Na fala, usar a primeira e a última palavra de nomes com mais de duas partes principais. Preservar nomes com até duas partes principais por inteiro, incluindo partículas como “da” ou “de”. O detector continua usando o texto completo.
- Quando houver apenas senha, anunciar cada caractere separadamente.
- Não corrigir, completar ou normalizar nomes por plausibilidade.
- Preservar acentos reconhecidos; unir apenas quebras de linha visuais do mesmo campo.
- Frase padrão: **“{identificação}, dirija-se para {destino}.”**
- Cada ocorrência é anunciada uma vez.
- Mapeamento de destino usa chave exata após padronizar espaços, capitalização e representação Unicode. Acentos, pontuação e zeros à esquerda distinguem destinos.
- Sem mapeamento, usar o texto literal somente depois da validação de estabilidade e caracteres.
- O catálogo abaixo fornece referências canônicas para os destinos conhecidos, mas não é uma lista fechada e não bloqueia outros destinos válidos.
- Nome, senha ou destino incompleto bloqueia o anúncio e coloca o aplicativo em aviso atual, sem persistência.

#### Catálogo de referência confirmado para destinos falados

- **Classificação:** Sala 1; Sala 2; Sala Extra.
- **Cadastro:** Recepção 1; Recepção 2; Recepção 3.
- **Atendimento Médico:** Sala 3; Sala 4; Sala 5; Sala 6; Sala 7; Sala 8; Odontologia; Sala Extra.

O catálogo registra as combinações conhecidas entre o campo do painel e o destino canônico que deverá ser falado. Ele serve como referência para pronúncia, mapeamentos e cobertura de testes; uma combinação fora da lista não deve ser rejeitada somente por não constar no catálogo.

**PENDÊNCIA DE VALIDAÇÃO:** confirmar, em evidência anonimizada do SoulMV, o texto bruto exibido para cada destino e eventuais abreviações, zeros à esquerda ou aliases. Até essa confirmação, não presumir que o texto visual seja idêntico ao destino falado e não criar conversões por semelhança.

### Som, fila e retomada

- Como o som nativo não será capturado, a voz usará atraso configurável medido a partir do início visual da chamada.
- O atraso inicial será ajustado na prova para que a voz comece depois do som nativo.
- Meta: início da voz até 2 segundos após o fim do som nativo em pelo menos 95% dos eventos medidos.
- A fila é FIFO e cada item expira 15 segundos após sua detecção.
- Se o dispositivo estiver indisponível na abertura, tentar novamente dentro da validade. Se a falha ocorrer após o início da reprodução, informar o erro ao chamador para evitar repetir uma fala que pode ter sido ouvida em parte.
- Ao iniciar, retomar ou recuperar o painel, ignorar o conteúdo já existente e aguardar nova transição.
- Ao perder o painel, pausar anúncios, interromper a voz e limpar a fila.
- Rearmar em até 10 segundos depois de reconhecer o painel válido e estável.

### Estado e interface

Estados visíveis: `Iniciando`, `Armando`, `Monitorando`, `Falando`, `Pausado` e `Erro`.

A janela sob demanda exibirá somente:

- Estado atual e motivo de erro.
- Contadores temporários de eventos aceitos, rejeitados e expirados.
- Monitor selecionado e presença do painel.
- Estado do dispositivo de áudio.
- Pausar, retomar e encerrar.
- Teste de áudio com conteúdo fictício, habilitado apenas no perfil de teste.
- Seleção de voz, velocidade, volume e mapeamentos de destino.

Não haverá histórico de chamadas. Todos os contadores zeram ao encerrar.

## 5. Plano incremental de entregas

Cada etapa só começa após a anterior cumprir seu critério de passagem. Falha em um critério fundamental interrompe a progressão e gera relatório de bloqueio; não deve ser mascarada por ajuste de aceitação.

**Ordem de implementação:** a taxa mínima de 95% de detecção de chamadas será tratada após a implementação completa do software. Até lá, os testes registram a taxa observada e o desenvolvimento segue na ordem das etapas, em fatias pequenas. Os demais critérios continuam aplicáveis.

### Etapa 0 — Congelamento de evidências e matriz de teste

**Objetivo:** preparar material reproduzível sem iniciar ainda o produto operacional.

Entregas:

- Registrar metadados do vídeo recebido e os estados visuais relevantes, sem copiar nomes reais para o repositório.
- Criar especificação de layout com as três faixas, tela normal e tela cheia.
- Criar conjunto sintético de nomes, senhas e destinos, incluindo nomes longos e acentuados.
- Definir matriz de 100 eventos: chamadas, rechamadas, destinos mapeados e literais, senha isolada, rajadas, transições incompletas e telas inválidas.
- Obter evidência anonimizada de chamada somente por senha; enquanto ausente, marcar esse caso como pendência impeditiva do aceite completo.
- Confirmar escala real do monitor e duração aproximada do som nativo.

Testes e aceite:

- Nenhum arquivo de fixture contém identificação real.
- Cada evento sintético possui resultado esperado revisável.
- A matriz cobre as três áreas e todas as regras funcionais.

### Etapa 1 — Esqueleto técnico e contratos

**Objetivo:** criar uma base executável sem OCR nem voz real.

Entregas:

- Solução .NET 10 separando Core, Windows Host, infraestrutura de OCR/voz e testes.
- Máquina de estados da aplicação.
- Relógio monotônico e abstrações de captura, OCR, voz e áudio.
- Instância única por mutex.
- Configuração JSON validada e valores padrão seguros.
- Política de descarte de memória e ausência de logs persistentes.

Testes automatizados:

- Transições válidas e inválidas da máquina de estados.
- Segunda instância recusada.
- Configuração inválida impede monitoramento e informa erro.
- Pausa, erro e encerramento limpam fila e conteúdo em memória.

Critério de passagem:

- Testes unitários aprovados e aplicativo inicia sem rede, banco ou escrita de logs.

### Etapa 2 — Reprodutor de evidências e reconhecedor de layout

**Objetivo:** provar que o painel e seus modos podem ser distinguidos antes do OCR.

Entregas:

- Fonte de captura de teste que reproduz sequências derivadas do vídeo e fixtures sintéticas.
- Reconhecimento de painel normal, chamada em tela cheia, painel ausente, janela errada e obstrução.
- Detecção das três áreas e dos hosts Firefox/aplicativo pela aparência, não pelo nome do processo.
- Seleção automática do único monitor que contém o layout; zero ou múltiplos candidatos geram erro.

Testes automatizados:

- Variações pequenas de brilho e compressão.
- Tela de login, área de trabalho, outra janela e painel parcialmente coberto.
- Painel normal e chamada em cada setor.
- Resolução diferente ou painel fora de tela cheia devem pausar, não tentar adaptar silenciosamente.

Critério de passagem:

- 100% dos quadros de layout da matriz classificados corretamente e zero painel falso.

### Etapa 3 — Prova de OCR local

**Objetivo:** resolver a principal incerteza técnica: leitura correta e associada de identificação e destino.

Entregas:

- Pré-processamento por região, preservando caracteres e acentos.
- Perfis de OCR para nome, senha, setor e destino.
- Normalização determinística e validação de caracteres.
- Resultado por quadro apenas em memória.
- Comparação controlada com alternativa nativa do Windows somente se Tesseract não atingir o critério; a troca ocorre atrás de `ITextExtractor`.

Testes automatizados:

- Nomes curtos, longos, compostos, acentuados e quebrados em linhas.
- Senhas alfanuméricas e zeros iniciais.
- Sala, consultório, recepção, guichê, classificação e odontologia.
- Texto cortado, reticências, ruído, animação e associação cruzada proposital.
- Destino livre sem mapeamento.

Critério de passagem:

- Nos eventos estáveis da matriz: pelo menos 95 de 100 detectados, zero associação errada e zero texto incompleto aceito.
- Se houver qualquer associação errada, a etapa falha independentemente da taxa agregada.
- Registrar a taxa observada. A meta quantitativa será tratada após a implementação completa, conforme a ordem de implementação acima.

**PROGRESSO ATUAL:** os 100 casos sintéticos atravessam o Tesseract português empacotado em dez ciclos distintos. O sétimo cobre nomes em três linhas, o oitavo varia alinhamento e rasterização, o nono amplia as fontes para 115% e o décimo usa três quadros com pequenos deslocamentos temporais. A releitura de senha recuperou o caso `SYN-092` nesse último ciclo. O reconhecimento exato passou de 73 para 74 das 80 chamadas esperadas (`92,50%`). Os 20 casos inválidos ou incompletos permaneceram rejeitados e nenhuma associação incorreta foi aceita. A Etapa 3 segue abaixo da meta de 95%.

**Comparação diagnóstica com Windows OCR:** os motores receberam os mesmos recortes sintéticos em memória e passaram pela mesma normalização. O Tesseract acertou os dez campos da amostra de referência. O OCR nativo em `pt-BR` acertou nove e devolveu uma senha incorreta que passou pela normalização em `OCR-005`. Ambos rejeitaram o recorte vazio e o recorte cortado. Nos três recortes de senha de `SYN-092`, o OCR nativo acertou os três e o Tesseract rejeitou todos. A comparação mediu campos individuais. O caso errado impede adotar o OCR nativo como substituição direta ou ativá-lo por padrão. O Tesseract segue como motor padrão enquanto a Etapa 3 estiver aberta.

A comparação roda com `dotnet run --project tests/VerboEmTela.Core.Specs -c Release -p:CompareWindowsOcr=true -- --compare-windows-ocr`. O modo opcional exige o reconhecedor `pt-BR` instalado e retorna código 1 ao encontrar leitura incorreta. O suporte oficial de [Windows.Media.Ocr em aplicativos desktop](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr?view=winrt-26100) exige identidade de pacote. A execução diagnóstica local no Windows de teste não comprova suporte para o pacote portátil planejado.

### Etapa 4 — Detecção de ocorrência e rechamada

**Objetivo:** transformar observações corretas em eventos únicos.

Entregas:

- Máquina de estados visual `PainelNormal → Transição → ChamadaEstável → Retorno`.
- Supressão de repetição enquanto a mesma chamada permanece na tela.
- Nova emissão após retorno e nova apresentação idêntica.
- Suporte a troca estável para chamada distinta sem retorno, mantendo associação segura.
- Ressincronização sem anunciar conteúdo existente.

Testes automatizados:

- Tela parada por longos períodos.
- Chamada nova e retorno.
- Rechamada idêntica com retorno entre ocorrências.
- Duas chamadas distintas em sequência.
- Mudanças transitórias de OCR que não podem virar evento.
- Pausa, reinício e recuperação com conteúdo antigo visível.

Critério de passagem:

- Todas as rechamadas observáveis da matriz detectadas.
- Zero duplicação sem nova transição e zero anúncio ao armar ou rearmar.

### Etapa 5 — Voz offline isolada

**Objetivo:** validar inteligibilidade e desempenho antes de associar voz a chamadas.

Entregas:

- Integração do sherpa-onnx e primeiro modelo pt-BR.
- Comparação de vozes locais disponíveis com frases exclusivamente fictícias.
- Pronúncia de senha caractere por caractere.
- Ajuste de velocidade e volume.
- Pré-aquecimento do modelo para evitar atraso da primeira fala.
- Reprodução interrompível e detecção de dispositivo indisponível.

Testes automatizados:

- Formação exata da frase.
- Normalização de senha e destino.
- Falha e recuperação simuladas do áudio.
- Cancelamento imediato e descarte após 15 segundos.
- Garantia de que o motor não realiza requisições de rede.

**ENTREGA INCREMENTAL:** o formatador gera a frase padrão, preserva o nome, soletra a senha e aceita um mapa opcional de pronúncia de destinos. O motor local Faber medium usa o pacote [Sherpa-ONNX 1.13.8](https://www.nuget.org/packages/org.k2fsa.sherpa.onnx/1.13.8) para sintetizar em CPU e entregar amostras PCM em memória. Essa versão aceita os dados do eSpeak NG fornecidos com o modelo.

Para repetir a validação, use o [arquivo oficial Faber medium do Sherpa-ONNX](https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/vits-piper-pt_BR-faber-medium.tar.bz2) com SHA-256 `7ADD3F923AD6BC25CA8A192805FD1A64D1B3893E4611C4A9719545A825039A83`. Extraia a pasta do modelo em `.tts-assets` na raiz do projeto, mantendo `tokens.txt` e `espeak-ng-data` junto do arquivo ONNX. Execute `dotnet run --project tests/VerboEmTela.Core.Specs -c Release -- --synthesize-faber .tts-assets/vits-piper-pt_BR-faber-medium`. O teste gera uma frase fictícia, confere o sinal de áudio e imprime os tempos. O download do modelo e a restauração do NuGet são etapas de preparação.

O Faber já oferece pré-aquecimento explícito. A integração poderá executá-lo antes de habilitar a voz. O motor sintetiza uma frase fictícia uma vez por instância, descarta o áudio e aceita novas chamadas de aquecimento sem repetir a síntese. Para medir esse caminho no teste isolado, troque `--synthesize-faber` por `--warm-up-faber` no comando anterior.

No primeiro ensaio, o modelo carregou em 2,71 s e a síntese levou 2,42 s. Em uma rodada posterior com dois processos novos e a mesma frase de teste, a síntese levou 444 ms sem pré-aquecimento e 321 ms após um pré-aquecimento de 318 ms. São medições isoladas neste computador. O ensaio com reprodução e o desempenho no computador-alvo ainda precisam ser medidos.

O motor já aceita um multiplicador de velocidade entre 0,5× e 2×, com padrão de 1×. O ajuste ocorre durante a síntese e preserva a taxa de amostragem. No teste isolado com `--warm-up-faber`, a mesma frase durou 3,41 s a 0,75×, 2,91 s a 1× e 2,57 s a 1,25×. A escolha auditiva do ritmo e o volume serão avaliados com a reprodução.

O adaptador de reprodução usa o dispositivo padrão do Windows via [NAudio.WinMM 2.4.0](https://www.nuget.org/packages/NAudio.WinMM/2.4.0), com áudio mono PCM16 em memória. O cancelamento aguarda o dispositivo confirmar a parada antes de liberar os recursos. Uma falha ao abrir ou usar o dispositivo é devolvida ao chamador, que pode tentar uma nova reprodução. Use `dotnet run --project tests/VerboEmTela.Core.Specs -c Release -- --check-audio-device` para verificar o dispositivo com silêncio. Para ouvir a frase fictícia, use `--play-faber .tts-assets/vits-piper-pt_BR-faber-medium` no lugar de `--check-audio-device`. O comando de voz é isolado do painel e pode ser interrompido com Ctrl+C.

O volume do anúncio é aplicado às amostras em memória durante a reprodução. A faixa vai de 0% (silêncio) a 100% (amplitude original e valor padrão), preservando o volume do Windows. Acrescente `--volume 50` ao comando `--play-faber` para testar metade da amplitude. A confirmação auditiva do nível apropriado fica para o ensaio no ambiente-alvo.

O fluxo isolado de voz aplica a validade de 15 s antes de sintetizar e novamente antes de entregar as amostras à saída. O relógio monotônico mede o prazo desde o instante de detecção informado pelo chamador. Se o prazo vencer ou houver cancelamento durante a síntese síncrona, as amostras são descartadas quando o motor retorna. O comando `--play-faber` já usa essa proteção com uma chamada fictícia.

Validação manual no computador de teste:

- A TI escuta nomes e destinos fictícios e escolhe a voz mais clara e natural.
- Se nenhuma for ideal, adotar a melhor voz local, conforme decisão registrada.

Critério de passagem:

- Voz compreensível no computador de teste e síntese rápida o suficiente para a meta integrada.

### Etapa 6 — Integração, fila e interface mínima

**Objetivo:** formar o primeiro protótipo completo, ainda fora da produção.

Entregas:

- Pipeline contínuo de captura, layout, OCR, evento, validação, frase, fila e voz.
- Fila FIFO com validade de 15 segundos e relógio monotônico.
- Atraso configurável para falar depois do som nativo.
- Ícone e janela de estado.
- Inicialização automática na sessão do usuário por atalho na pasta Inicializar; não usar serviço Windows.
- Perfil `Teste`, com áudio fictício, e perfil `Produção`, sem teste de áudio.
- Mutex de instância única.

**ENTREGA INCREMENTAL:** a fila FIFO em memória tem capacidade definida na criação. Ao inserir ou retirar um item, remove os que completaram 15 s desde a detecção. Quando todos os espaços estão ocupados por itens válidos, uma nova entrada é recusada e a ordem das anteriores é preservada.

O consumidor da fila entrega um anúncio por vez ao fluxo de voz usando o mesmo relógio da fila. Durante a reprodução ou retentativa, uma nova tentativa de consumo retorna ocupado e preserva os itens pendentes. Se a abertura falhar com um código de dispositivo inválido, ocupado ou sem driver, o fluxo reutiliza o PCM já sintetizado e tenta novamente a cada 500 ms, limitado ao tempo restante e sujeito a cancelamento. Os demais erros chegam ao chamador. A classificação usa os retornos documentados de [waveOutOpen](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveoutopen). O comando `--play-faber` exercita esse percurso com uma frase fictícia.

O consumidor aceita um atraso mínimo contado desde o início visual informado na fila. O tempo já usado na detecção, na espera e na síntese reduz o que falta aguardar. A validade continua sendo de 15 s desde a detecção confirmada. Uma espera que só permitiria falar no vencimento ou depois dele faz o item ser descartado. O atraso padrão é zero no teste isolado. Para experimentar, acrescente `--delay-ms 1500` ao comando `--play-faber`.

O pipeline agora expõe o primeiro quadro visual associado à chamada separadamente do instante de confirmação pelo OCR. Um quadro inicial em tela cheia com leitura incompleta pode marcar a aparição. Uma troca de conteúdo completo, um retorno ao painel normal ou uma perda confirmada do painel impede reutilizar a referência anterior em uma nova ocorrência.

A captura de tela preserva as marcas monotônicas dos dois quadros até a fila. A fila usa a primeira aparição como referência para o atraso da voz e a confirmação para contar a validade de 15 segundos. Ela exige as duas marcas no mesmo relógio usado pelo reprodutor. As sequências gravadas continuam disponíveis para validação com tempos relativos. O atraso ainda depende de calibração com o som nativo no painel.

O monitoramento encaminha automaticamente as chamadas confirmadas para a fila e expõe apenas o estado do processamento e o resultado da inserção. A sessão começa com a fila vazia e descarta itens pendentes ao encerrar, cancelar ou falhar. Uma transição breve preserva a fila. A perda confirmada do painel a esvazia, inclusive quando o próximo quadro já mostra o retorno do painel.

O reprodutor tem um modo contínuo que aguarda um sinal da fila quando está vazia. Cada inserção aceita disponibiliza trabalho e o reprodutor retira um anúncio por vez, na ordem de entrada, descartando os vencidos. A espera pela próxima chamada pode ser cancelada. O modo de consumo avulso continua disponível para o teste fictício.

A sessão integra captura e reprodução em tarefas concorrentes após reconhecer o painel normal. Quando a perda do painel é confirmada, a fila é limpa e a reprodução é cancelada. O consumidor anterior termina antes de iniciar outro após o retorno do painel normal. Se a síntese síncrona já estiver executando, ela pode terminar, mas suas amostras são descartadas antes de chegar ao áudio. Uma falha definitiva de áudio encerra a captura e é repassada ao chamador.

O diagnóstico Windows executa a sessão com `--test-session <pasta-da-voz>`. Esse modo gera quadros fictícios em memória e exercita o layout, o OCR Tesseract, a detecção de ocorrência, a fila, a voz local (Faber por padrão) e o dispositivo padrão do Windows. A opção `--mute` valida a reprodução com volume zero. A operação com a captura do SoulMV requer recortes calibrados no ambiente-alvo e a medição do som nativo.

A configuração externa aceita um conjunto opcional de quatro recortes `ocrRegions`, em pixels relativos ao monitor capturado. Se o conjunto for informado, o carregador exige todas as coordenadas e rejeita dimensões inválidas ou recortes fora de 1920×1080. O comando `--check-config <arquivo.json>` valida o arquivo sem capturar a tela. A validação geométrica deixa a confirmação da posição dos campos para o ensaio no SoulMV.

O comando `--diagnose-ocr <arquivo.json>` conecta a captura do monitor selecionado ao Tesseract usando os quatro recortes informados. O diagnóstico aguarda o painel normal, exibe mudanças de estado, sinaliza leituras incompletas e conta chamadas confirmadas em memória. A saída contém apenas indicadores técnicos. Esse ensaio da Etapa 6 é silencioso. A calibração real dos campos e o aceite do modo sombra permanecem pendentes.

O campo opcional `announcementDelayMilliseconds` configura o atraso da voz em milissegundos no mesmo JSON. A sessão fictícia já carrega esse valor com `--test-session <pasta-da-voz> --config <arquivo.json>`. O atraso é medido a partir da primeira aparição visual e preserva o vencimento de 15 segundos contado a partir da confirmação. O valor para uso com o SoulMV depende de calibração com o som nativo.

O campo opcional `destinationPronunciations` leva o mapeamento de pronúncias do JSON à sessão fictícia. O carregador rejeita chaves duplicadas ou equivalentes após normalização e pronúncias inválidas. Destinos válidos sem uma chave correspondente continuam sendo falados literalmente. A confirmação das chaves exibidas pelo SoulMV permanece no ensaio do painel.

O campo opcional `announcementTemplate` permite configurar a frase no mesmo JSON e exercitá-la na sessão fictícia. O carregador exige `{identificação}` e `{destino}` e rejeita marcadores desconhecidos ou malformados. O formatador aplica as regras de nome, senha e pronúncia antes de inserir os valores. A frase padrão permanece quando o campo é omitido.

O campo `announcementVolumePercent` ajusta a amplitude do anúncio de 0 a 100 na sessão fictícia e tem valor padrão 100. A opção `--mute` tem precedência e zera a amplitude sem alterar o volume do Windows. O nível adequado para a unidade ainda será avaliado no ensaio acústico.

O campo `announcementSpeed` define o multiplicador de velocidade da sessão fictícia. A configuração aceita de 0,5× a 2× e usa 1× por padrão. O ajuste ocorre na síntese, preservando a contagem do atraso visual e da validade da chamada. A escolha do ritmo para a unidade depende da avaliação auditiva.

O comando `--test-panel <pasta-da-voz> --config <arquivo.json>` integra a captura do monitor ao OCR, à fila e à síntese local para ensaiar chamadas fictícias em um painel de teste. A fila aceita até oito anúncios pendentes. A saída usa o dispositivo padrão com volume zero e o terminal indica quantas reproduções foram concluídas. A calibração dos recortes e a validação com o SoulMV continuam pendentes.

Durante o ensaio integrado, o terminal exibe `Armando` enquanto aguarda o painel normal e `Monitorando` quando a sessão está pronta. Na perda confirmada do painel, a sessão solicita o cancelamento da voz e sinaliza `Armando`. A notificação de retomada ocorre após encerrar o consumidor anterior e observar o painel normal. Transições visuais breves mantêm o estado.

O ensaio integrado também indica `Falando` do início da reprodução no dispositivo até a confirmação de término. A perda do painel mantém `Armando` quando o dispositivo confirma o fim da fala anterior depois dessa transição. Durante a espera, a síntese e as tentativas de abertura do áudio, o estado permanece `Monitorando` enquanto o painel estiver pronto.

O ensaio integrado aceita `P` para pausar, `R` para retomar e `Q` para encerrar no terminal interativo. A pausa cancela e aguarda o encerramento da captura e do áudio antes de mostrar `Pausado`. A fila e o estado de detecção são limpos. A retomada inicia uma nova leitura em `Armando` e exige o painel normal antes de aceitar chamadas novas.

No ensaio integrado, `C` consulta os contadores da fila em memória. O ensaio conta admissões, recusas por fila cheia, descartes pelo prazo de validade e reproduções concluídas. As expirações são registradas tanto na fila quanto no reprodutor, inclusive quando o atraso planejado impediria iniciar a fala dentro do prazo. Os totais permanecem na pausa e zeram ao reiniciar o executável. Os contadores exibem totais sem conteúdo de chamadas.

O ensaio integrado exibe a disponibilidade do dispositivo padrão conforme as tentativas de reprodução. Uma falha recuperável na abertura sinaliza indisponibilidade uma vez, mesmo com retentativas sucessivas. A próxima reprodução bem iniciada sinaliza recuperação. A tecla `C` consulta a última disponibilidade observada, inclusive o estado inicial aguardando a primeira tentativa.

A configuração aceita os perfis Teste (`"profile": "test"`) e Produção (`"profile": "production"`). O perfil Teste preserva os ensaios já disponíveis e é o padrão para arquivos anteriores. O perfil Produção permite os diagnósticos silenciosos e bloqueia `--test-session` e `--test-panel` antes de carregar a voz ou capturar a tela. A ativação de voz para chamadas reais depende do modo sombra e do piloto supervisionado.

O ensaio integrado disponibiliza um ícone na área de notificação do Windows. A dica do ícone acompanha o estado da sessão e a interface roda separada da captura e do áudio. O encerramento remove o ícone.

Um clique no ícone abre a janela de consulta com estado, monitor capturado, disponibilidade observada do áudio e contadores. A abertura depende de um espaço disponível em outro monitor. Durante a exibição, os dados são atualizados a cada 500 ms e permanecem em memória.

Os botões da janela enviam pausa, retomada e encerramento ao mesmo controlador do terminal. A janela habilita cada ação conforme o estado da sessão. Fechar a janela mantém o ensaio ativo.

No perfil Teste, a janela permite testar o áudio com a sessão pausada. O teste sintetiza uma frase fixa com a voz, a velocidade e o volume selecionados, usando o mesmo dispositivo padrão. Encerrar cancela o teste. Depois de ouvir a frase, o operador pode retomar a captura. Os anúncios capturados no ensaio mantêm volume zero e o teste não entra nos contadores da fila. O botão `Salvar ajustes` atualiza os três valores no JSON externo para a próxima execução.

O comando `--prepare-startup <arquivo.json> <pasta-de-destino>` gera um atalho de inicialização em uma pasta escolhida. Ele valida os recortes e aponta para o executável da versão usada e para o JSON externo. O atalho inicia o diagnóstico silencioso e aguarda o painel aparecer, com nova tentativa de seleção a cada dois segundos. A instalação no logon será validada na sessão do usuário da unidade. [Pasta Inicializar do Windows](https://support.microsoft.com/pt-br/windows/experience/startup-boot/configure-startup-applications-in-windows) e [criação de atalhos pelo Windows Script Host](https://learn.microsoft.com/en-us/troubleshoot/windows-client/admin-development/create-desktop-shortcut-with-wsh).

O ensaio `--check-integrated-matrix` executa 100 casos fictícios de 1920 × 1080 com o Tesseract empacotado, a detecção, a fila e a reprodução simulada. Compara o texto entregue à síntese com a identificação e o destino esperados e verifica se cada apresentação gera no máximo um anúncio. Os quadros iniciais das sequências de rechamada e troca rápida preparam o estado e ficam fora da contagem dos 100 casos. O relógio controlado e a saída simulada permitem repetir a medição sem emitir som.

Em condições visuais nominais, a releitura de senha elevou de 76 para 78 das 80 chamadas esperadas que chegaram à saída simulada (`97,50%`). As chamadas somente por senha `SYN-032` e `SYN-072` ficaram sem anúncio. Os 20 casos inválidos ou incompletos permaneceram fora da fila, e as 10 rechamadas após retorno ao painel foram reproduzidas. Nenhuma associação incorreta ou duplicação foi observada nessa rodada. Ainda faltam medições de latência e confiabilidade no painel da unidade.

Testes automatizados:

- Concorrência entre captura e voz.
- Fila cheia, chamadas durante fala, expiração e falha de áudio.
- Perda de painel durante síntese e reprodução.
- Limpeza de memória ao pausar, recuperar ou encerrar.
- Nenhuma gravação de arquivo fora da configuração permitida.

Critério de passagem:

- Matriz integrada de 100 casos com zero associação errada, zero duplicação indevida, rejeição dos casos inválidos ou incompletos e 100% das rechamadas detectáveis. A taxa de detecção é calculada sobre os casos com chamada esperada. A exigência mínima de 95% segue a ordem de implementação definida no início desta seção.

### Etapa 7 — Soak test e orçamento de recursos

**Objetivo:** comprovar estabilidade no computador da gravação antes de tocar a produção.

Entregas:

- Pacote portátil de teste com componentes e hashes fixados.
- Execução contínua de uma hora com painel estável, obstruções simuladas, perda e recuperação.
- Medição temporária de CPU, memória, latência e fila, exibida em memória e coletada externamente pela TI; a aplicação continua sem logs.

**ENTREGA INCREMENTAL.** No ensaio silencioso `--test-panel`, a tecla `C` mostra, junto aos contadores da fila, a CPU média desde o fim do aquecimento da voz, a duração da medição e a memória privada atual em MiB. O cálculo usa o tempo de CPU do processo normalizado pelo tempo decorrido e pela quantidade de processadores lógicos informada pelo .NET. A TI pode anotar leituras sucessivas para acompanhar o consumo ao longo da hora. As consultas não criam arquivos nem guardam histórico. Latência, rearme e o orçamento de recursos ainda dependem do ensaio prolongado no computador-alvo.

O ensaio também mostra em `C` a duração do último rearme após perda confirmada, da captura do primeiro quadro válido de retorno até a retomada da sessão. A medição usa o relógio monotônico da captura, inclui a espera pelo áudio anterior que ocorrer após esse quadro e exclui o tempo com a tela obstruída. A sessão mantém somente a última duração em memória. Inicialização e retomada manual ficam fora da métrica. A meta de 10 segundos ainda precisa ser verificada no computador-alvo.

Em `C`, a latência interna do último anúncio é medida, no mesmo relógio monotônico, do quadro inicial associado à chamada ao acionamento da reprodução no Windows. A leitura inclui espera de fila, síntese, atraso configurado e retentativas. Uma abertura de dispositivo que falha e o teste manual de áudio não atualizam a leitura. A sessão mantém somente a última duração em memória. A meta acústica após o som nativo depende de medição externa no painel.

A consulta `C` também mostra os anúncios válidos que ainda aguardam na fila, sua capacidade e o pico de ocupação da sessão. A consulta usa o relógio da fila e preserva os contadores e a ordem de reprodução. Pausa e perda do painel limpam os pendentes e preservam o pico em memória até o fim da execução.

O script `tools/New-TestPackage.ps1` monta a pasta versionada de teste para Windows x64 com o runtime .NET Desktop, os componentes nativos, os modelos de OCR e a voz local. Ele compara os modelos aos hashes SHA-256 fixados e gera `SHA256SUMS.txt` para conferir os arquivos depois da cópia. O JSON calibrado permanece externo. A pasta concluída só aparece após a montagem e as versões anteriores são preservadas. No computador de desenvolvimento, a primeira pasta produzida completou uma chamada fictícia a volume zero. O inventário de licenças para distribuição, a verificação do runtime do Visual C++ na unidade e o ensaio de uma hora seguem pendentes.

O script `tools/Test-PackageIntegrity.ps1` verifica a cópia do pacote antes de executar o ensaio. Ele compara os arquivos ao manifesto SHA-256 e acusa arquivos ausentes, alterados ou extras. O [roteiro do ensaio silencioso](docs/validacao.md#ensaio-silencioso-de-uma-hora) indica o que observar durante uma hora de painel parado, chamadas fictícias e recuperação após obstrução. As anotações ficam com a TI e só contêm dados técnicos. A validação no computador-alvo continua pendente.

Como preparação para o inventário previsto na Etapa 8, a montagem gera `components.v1.json` a partir dos metadados da publicação. Ele reúne versões, páginas de origem, SHA-256 dos `.nupkg`, licenças declaradas e referências aos modelos OCR e à voz Faber. O inventário entra no manifesto de integridade do pacote. A revisão dos componentes embutidos, incluindo as condições de distribuição da voz e do eSpeak NG, segue pendente. [Nota do mantenedor do Sherpa-ONNX sobre eSpeak NG](https://github.com/k2-fsa/sherpa-onnx/issues/3731).

A montagem preserva em `licenses` os arquivos de licença e avisos fornecidos na raiz dos `.nupkg` utilizados. Cada documento fica associado à versão do pacote no inventário e tem seu SHA-256 no manifesto. A versão de teste `0.1.0-teste.7` inclui três documentos conferidos com seus arquivos de origem. O .NET Runtime forneceu a licença e os avisos de terceiros, e o .NET Desktop Runtime forneceu a licença. A revisão de distribuição continua aberta para os binários e componentes embutidos. [Modelo de licenciamento dos componentes do .NET](https://github.com/dotnet/runtime/blob/main/docs/project/licensing-assets.md).

A versão `0.1.0-teste.9` leva a revisão de licenças vinculada ao inventário. O manifesto passa a cobrir o documento, e o inventário registra o SHA-256 do ONNX separadamente do arquivo de voz compactado. A revisão identificou a base Lessac na cópia empacotada do Faber e as revisões do eSpeak NG e do `piper-phonemize` referenciadas pelo Sherpa-ONNX 1.13.8. As condições de distribuição dessa combinação ainda precisam ser resolvidas. [Revisão de licenças e procedência](tools/Package-Licensing.md).

Orçamento técnico inicial:

- CPU média da aplicação até 15% durante o teste; picos maiores são aceitáveis apenas durante OCR/síntese e não podem congelar o SoulMV.
- Memória privada até 1 GB.
- Nenhum crescimento contínuo de memória durante a hora de teste.
- Início da voz até 2 segundos após o fim do som em 95% dos eventos medidos.
- Rearme em até 10 segundos.

Critério de passagem:

- Zero anúncio falso durante uma hora.
- Metas de latência e recuperação cumpridas.
- Nenhuma degradação perceptível do painel.
- Se o orçamento for excedido, otimizar e repetir; não ajustar silenciosamente os limites.

### Etapa 8 — Pacote candidato e documentação

**Objetivo:** preparar uma versão auditável para modo sombra.

Entregas:

- Pasta de release autocontida e imutável.
- Configuração fora da pasta da versão.
- Inventário de dependências, licenças, hashes e versões.
- Manual curto de instalação, início, pausa, erro, atualização e rollback.
- Checklist de privacidade e confirmação de ausência de logs.
- Roteiro de modo sombra com resultados esperados.
- Versão anterior preservada e procedimento de retorno testado.

O diagnóstico silencioso `--diagnose-ocr` reúne ao encerrar o total de chamadas confirmadas, períodos de leitura incompleta, perdas do painel e rearmes. O resumo inclui apenas contagens técnicas. Um período incompleto pode ser seguido de confirmação e o armamento inicial fica fora dos rearmes. O [roteiro de conferência](docs/validacao.md#conferir-os-totais-no-modo-sombra) prepara a coleta acompanhada sem guardar conteúdo de chamadas. O modo sombra na unidade segue pendente.

O encerramento do diagnóstico exibe a CPU média do processo, a memória privada final e o maior valor de memória amostrado. A coleta periódica ocorre após um quadro processado com intervalo mínimo de cinco segundos. As leituras de abertura e encerramento também entram no máximo observado. O diagnóstico guarda apenas esse máximo e os valores necessários para o cálculo durante a execução.

Critério de passagem:

- Instalação e rollback reproduzidos no computador de teste sem perder configuração.
- Aplicação funciona com rede indisponível.

### Etapa 9 — Modo sombra no computador de produção

**Objetivo:** validar captura e desempenho reais sem emitir voz.

Pré-condições:

- Aprovação de todas as etapas anteriores.
- Acompanhamento presencial da TI.
- Perfil de produção com áudio bloqueado.

Validações:

- Windows 11, resolução, escala, monitor e tela cheia.
- Reconhecimento nos hosts realmente usados.
- Associação visual comparada pela TI com as chamadas observadas.
- Rechamada, quando ocorrer naturalmente.
- CPU, memória, estabilidade e rearmamento.

Critério de passagem:

- Nenhuma associação incorreta observada.
- Taxa de detecção compatível com o mínimo de 95% na amostra acompanhada.
- Nenhum efeito perceptível sobre o SoulMV.
- Qualquer associação incorreta retorna o projeto à Etapa 3; não avançar ao piloto com voz.

### Etapa 10 — Piloto supervisionado com voz

**Objetivo:** realizar a primeira validação acústica real sob controle da TI.

O comando manual `--pilot-panel <pasta-da-voz> --config <arquivo.json>` exige o perfil Produção, recortes calibrados e um terminal interativo. Ele usa a fila, a pausa e a recuperação da sessão integrada, com o volume do JSON. Após identificar o monitor, a sessão inicia pausada e exige `R` antes do monitoramento contínuo. O diagnóstico e o atalho de inicialização padrão seguem silenciosos. A implementação pode ser verificada com testes automatizados nesta fase. O ensaio com chamadas fictícias no computador de teste e o piloto posterior na unidade ficam para sessões acompanhadas.

Procedimento:

- Habilitar voz apenas após aprovação formal do modo sombra.
- Acompanhar presencialmente 20 chamadas reais, cobrindo os setores que ocorrerem e pelo menos uma rechamada quando disponível.
- Manter controle de pausa imediatamente acessível.
- Interromper a voz e limpar a fila diante de qualquer divergência de identidade/destino, repetição indevida, atraso inadequado, volume insuficiente, sobreposição ou pronúncia inaceitável.
- Registrar o resultado manualmente fora da aplicação, sem copiar identificação de pacientes.

Critério de passagem:

- Vinte chamadas supervisionadas sem associação incorreta.
- Voz considerada audível e compreensível pela TI.
- Ausência de interferência no atendimento e no painel.
- Se não ocorrer rechamada durante o piloto, manter a rechamada real como pendência, mesmo que validada sinteticamente.

### Etapa 11 — Liberação controlada e manutenção

**Objetivo:** retirar a supervisão contínua sem perder capacidade de retorno.

Entregas:

- Versão aprovada marcada como release operacional.
- Versão anterior mantida para rollback.
- Checklist periódico de painel, áudio, monitor e estado do aplicativo.
- Processo manual de atualização: validar no computador de teste, modo sombra, piloto reduzido e promoção.
- Processo de incidente sem logs: pausar, registrar externamente o horário e o estado exibido, reproduzir com material sintético e retornar à versão anterior se necessário.

O roteiro no README reúne a resposta a incidentes, a checagem no início do turno, as condições de retomada e a atualização com retorno à versão anterior. A validação acompanhada e a decisão de liberar a versão operacional fazem parte desta etapa. [Incidentes e manutenção](README.md#incidentes-e-manutenção).

## 6. Estratégia de testes

### Testes automatizados obrigatórios

- Unidade: normalização, frase, senha, destino, estabilidade, validade e máquina de estados.
- Sequência: chamada, permanência, retorno, rechamada, rajada, pausa e recuperação.
- Associação: identidade e destino nunca podem vir de quadros ou setores diferentes.
- Fila: FIFO, expiração, falha de áudio, cancelamento e ausência de starvation.
- Privacidade: nenhum modelo central serializável; nenhum log em disco; limpeza em pausa/erro/saída.
- Configuração: validação, migração compatível e preservação no rollback.
- Interface: estados coerentes e nenhuma ação que controle o SoulMV.

### Fixtures

- Somente conteúdo fictício ou anonimizado.
- Nenhum quadro derivado do vídeo real será versionado com identificação visível.
- Cada sequência terá um manifesto com eventos esperados, tempos e resultado de OCR aprovado.
- Variações incluirão compressão, brilho, fonte, quebra de linha, animação e obstrução.

### Critérios globais

- Pelo menos 95 de 100 eventos controlados detectados.
- Zero associação incorreta.
- Zero anúncio falso durante uma hora de soak test.
- Zero duplicação sem nova ocorrência observável.
- Todas as rechamadas detectáveis da amostra reconhecidas.
- Latência de voz dentro da meta em 95% dos eventos medidos.

A taxa de 95% aceita até cinco perdas por 100 chamadas. Por isso, o produto permanece auxiliar e o painel visual não pode ser removido nem desconsiderado.

## 7. Dados, privacidade e segurança

- Capturas existem apenas durante o processamento e são descartadas imediatamente.
- Texto reconhecido permanece apenas no candidato, na chamada validada e na fila vigente.
- A fila é apagada ao pausar, perder o painel, encerrar ou expirar.
- A configuração armazena somente geometria, monitor, voz, volume, velocidade, atraso, modelo da frase e mapeamentos de destino.
- Não armazenar nomes, senhas, destinos observados, screenshots, áudio ou histórico.
- Não emitir telemetria nem realizar chamadas de rede em execução.
- Não adicionar modo diagnóstico persistente sem nova decisão explícita.
- Controles destinados à TI não têm autenticação; a restrição é operacional e deve constar na documentação.

O checklist operacional registra o que fica em memória, quais ações podem gravar a configuração e o atalho, e quais dados técnicos podem ser anotados pela TI. Falhas técnicas inesperadas no diagnóstico e no analisador de evidências passaram a mostrar a categoria do erro, o que evita repetir caminhos ou mensagens brutas. O teste da versão `0.1.0-teste.16` confirmou a supressão de um caminho fictício em um erro de arquivo. O teste de abertura com uma chamada fictícia também preservou o pacote e deixou vazia a pasta de execução. [Checklist de privacidade](README.md#checklist-de-privacidade).

## 8. Distribuição, atualização e rollback

Estrutura recomendada no computador-alvo:

- Uma pasta por release, sem modificação após a instalação.
- Configuração compartilhada fora das pastas de release.
- Atalho de inicialização apontando para a release ativa.
- Atualização instala nova pasta, valida configuração, executa teste de abertura e só então muda o atalho.
- Rollback reponta o atalho para a versão anterior e reutiliza a configuração compatível.
- Antes de qualquer migração incompatível, criar backup somente da configuração não sensível.

O script `tools/Set-PackageShortcut.ps1` prepara o atalho da versão escolhida em uma pasta indicada. Ele confere a integridade do pacote, delega a validação do JSON e a criação do atalho ao executável da própria versão e substitui o `VerboEmTela.lnk` após essa preparação. No computador de desenvolvimento, o ciclo `0.1.0-teste.2 → 0.1.0-teste.3 → 0.1.0-teste.2` preservou o hash do JSON externo. Um JSON incompatível deixou o atalho ativo intacto. O ensaio ocorreu em pasta de teste, com a ativação no logon da unidade ainda pendente. [Roteiro de atualização e rollback](docs/validacao.md#ensaiar-a-atualização-e-o-rollback).

O pacote inclui `monitoring.example.json`, validado pelo executável publicado antes de gerar o manifesto SHA-256. O modelo começa no perfil Produção com os recortes em aberto. A TI usa uma cópia externa para calibrar o OCR e preparar o atalho, preservando o arquivo do pacote e qualquer configuração já instalada.

O script `tools/Test-PackageSmoke.ps1` automatiza o teste de abertura antes da troca do atalho. Ele executa uma chamada fictícia a volume zero e verifica ao final o hash do manifesto, a integridade dos arquivos do pacote e a ausência de arquivos na pasta temporária de execução. O ensaio `tools/Test-PackageFileWrites.ps1` também verifica mudanças em pastas isoladas de perfil, dados de aplicativos e temporários e compara os bytes escritos pelo processo com a saída capturada. O ensaio `tools/Test-PackageOffline.ps1` usa uma cópia do pacote em um AppContainer sem permissões de rede. A operação com o painel real segue pendente. [Ensaio de escritas](docs/validacao.md#verificar-escritas-do-pacote) · [Ensaio sem rede](docs/validacao.md#ensaiar-o-pacote-sem-rede).

O pacote deve conter:

- Executáveis e runtimes necessários.
- Modelo de OCR e voz fixados por hash.
- Arquivo de configuração padrão.
- Licenças e atribuições.
- Inventário de componentes/SBOM.
- Instruções de instalação, operação, atualização e rollback.

## 9. Pendências que bloqueiam o aceite completo

- Evidência anonimizada de chamada somente por senha.
- Confirmação da escala de 150% no monitor de produção.
- Medição do som nativo para ajustar o atraso da voz.
- Prova de OCR no vídeo e na matriz sintética.
- Seleção auditiva da melhor voz local.
- Soak test no computador da gravação.
- Modo sombra no computador real.
- Primeiro teste acústico real durante o piloto de 20 chamadas.
- Rechamada real no piloto, caso não ocorra durante a janela acompanhada.

Nenhuma etapa deve declarar o produto “validado para produção” antes da conclusão do modo sombra e do piloto supervisionado.

## 10. Entregas que dispensam uma sessão do SoulMV

Estas quatro frentes cobrem o trabalho identificado na revisão do plano. Cada frente vale 25% do total deste recorte. Dentro de uma frente, os marcos da tabela têm o mesmo peso. A contagem considera os marcos entregues com verificação local ou automatizada. Licenças de distribuição e sessões acompanhadas do painel têm acompanhamento próprio no plano.

| Ordem | Frente | Marcos | Cumprimento |
| --- | --- | --- | --- |
| 1 | Ajustes pela janela | Entregues — volume e velocidade no teste de frase fictícia, gravação dos ajustes para a próxima execução, seleção da voz local e edição dos mapeamentos de destino. | 4 de 4 |
| 2 | Inicialização da operação com voz | Entregues — modo operacional explícito para a versão aprovada e ensaio de seleção do modo e rollback com áudio simulado. | 2 de 2 |
| 3 | Verificação de associação em gravações | Entregues — processar gravações pelo pipeline de OCR, ler resultados esperados por ocorrência e comparar os pares sem registrar conteúdo. Verificação com vídeo sintético. | 3 de 3 |
| 4 | Privacidade, operação sem rede e manutenção | Entregues — checklist de privacidade, verificação local de escritas, ensaio do pacote sem acesso à rede com áudio simulado e roteiro de incidentes e manutenção. | 4 de 4 |

O operador pode ajustar o volume, a velocidade e a voz local. O perfil Teste permite ouvir uma frase fictícia com a seleção atual. O editor abre com os destinos do JSON externo e permite adicionar, corrigir ou remover mapeamentos. A gravação explícita enquanto o teste ou piloto estiver pausado valida o JSON atualizado antes de substituir o arquivo e preserva os demais campos. O programa lê os valores salvos na próxima execução. Destinos válidos sem mapeamento continuam sendo falados pelo texto reconhecido. Faber é a voz padrão, e os demais modelos Piper em português brasileiro ficam ao lado do JSON externo.

O atalho preparado explicitamente com `-WithVoice` abre `--startup-voice` para ser usado a partir da versão operacional aprovada. O modo exige perfil Produção, os quatro recortes configurados e uma voz local disponível. Ele aguarda o painel e reutiliza o armamento, a fila e os controles da sessão integrada. A preparação padrão do atalho continua selecionando o diagnóstico silencioso.

O ensaio automatizado confirmou o ciclo de atalhos `0.1.0-teste.13` silencioso → `0.1.0-teste.15` com voz → `0.1.0-teste.13` silencioso. Ele verificou o destino do atalho, os argumentos e o hash do JSON externo. Uma troca com perfil incompatível preservou o atalho ativo. O teste simulou o áudio dos modos selecionados e verificou que o modo com voz reproduz apenas a chamada nova, no volume configurado. [Roteiro de execução](docs/validacao.md#ensaiar-a-atualização-e-o-rollback).

O analisador de evidência passou a oferecer `--ocr` para aplicar o OCR e a detecção do monitoramento a gravações fictícias ou anonimizadas. Em um vídeo sintético de 12,4 segundos, a amostragem a 5 FPS processou 62 quadros, confirmou uma chamada por nome e uma por senha e registrou um período de leitura incompleta. O resumo omitiu os textos lidos e a pasta de execução permaneceu vazia. A passagem de OCR em gravação anonimizada do SoulMV permanece pendente. [Uso do analisador](docs/validacao.md#evidência-do-vídeo).

O comando `--check-expected` lê uma referência externa com a janela e o par esperado por ocorrência. Ele valida o SHA-256 do vídeo, a ordem das janelas, o tipo de identificação e os campos de texto. A referência do vídeo sintético foi aceita com duas ocorrências. Um vídeo diferente e um JSON incompatível foram recusados sem expor os valores. [Formato da referência](docs/validacao.md#validar-a-referência-de-chamadas-esperadas).

O modo `--ocr ... --expected` compara cada detecção com a janela esperada pelo início visual. Confere o tipo de identificação, a identificação e o destino em memória. O ensaio sintético confirmou os dois pares. A referência modificada de propósito produziu uma divergência, uma ausência e uma chamada inesperada. A saída mostrou somente contagens e números de ocorrências. [Comparação por ocorrência](docs/validacao.md#comparar-os-pares-detectados-pelo-ocr).

O checklist de privacidade foi revisado e publicado com os ensaios locais já concluídos e os limites da verificação. [Checklist de privacidade](README.md#checklist-de-privacidade).

O ensaio de escritas confirmou o controle com arquivo transitório de 512 bytes. Na chamada fictícia da versão `0.1.0-teste.16`, os 131 bytes contabilizados para o processo corresponderam à saída padrão e de erro. O observador detectou zero mudanças em arquivos das pastas isoladas e registrou separadamente notificações de alteração em diretórios existentes. A pasta de execução ficou vazia e os 861 arquivos do pacote passaram na verificação de integridade. O Windows recusou o rastreamento global de caminhos nesta sessão sem elevação. [Ensaio de escritas](docs/validacao.md#verificar-escritas-do-pacote).

Na versão `0.1.0-teste.17`, o AppContainer bloqueou a conexão local de controle e a chamada fictícia completou o OCR, a detecção, a fila e a síntese com áudio simulado. O ensaio conferiu a integridade dos 861 arquivos da cópia ao final. A reprodução no dispositivo padrão a volume zero passou no teste de abertura fora do AppContainer. [Ensaio sem rede](docs/validacao.md#ensaiar-o-pacote-sem-rede).

O roteiro de incidentes e manutenção foi conferido com o teste de abertura da versão `0.1.0-teste.17` e com o ensaio de volta dessa versão para `0.1.0-teste.13` em modo silencioso. O ensaio preservou o hash do JSON externo e recusou a troca com perfil incompatível. As quatro frentes deste recorte chegaram a 100%. As validações que dependem do SoulMV e a revisão de licenças para distribuição permanecem no plano. [Incidentes e manutenção](README.md#incidentes-e-manutenção).
