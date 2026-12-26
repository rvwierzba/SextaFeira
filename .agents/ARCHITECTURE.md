# Arquitetura — Sexta-Feira v3.1

Documento para agentes (inclusive a própria Sexta-Feira, quando ela se autoprograma). Descreve só o que existe no código.

## Camadas

```
WebApi ──▶ Application ──▶ Domain ◀── Infrastructure
```

- **Domain** (`Agent/AgentContracts.cs`, `Agent/AssistantSettings.cs`): `AgentMessage`, `ToolCall`, `ToolSpec`, `ChatRequest`, eventos de streaming (`TextDelta`, `ToolCallsRequested`, `EngineStateCaptured`, `ChatCompleted`), e as interfaces `IChatEngine`, `ITool`, `IToolProvider`, `IMemoryStore`, `ISpeechToText`, `ITextToSpeech`, `ISettingsStore`.
- **Application**
  - `ConversationAgent`: um turno = até 6 rodadas LLM → ferramentas → LLM. Emite `AgentSentence` assim que cada frase fica pronta (para a fala começar cedo). Se a engine falhar antes de falar, a próxima da fila assume a mesma rodada. Rodada vazia → tenta de novo sem ferramentas.
  - `ConversationGate`: decide por regras (testáveis, sem LLM) se cada fala é ignorada, só um chamado, "para", continuação de frase ou pedido. `IgnoreMarker`: em falas sem o nome, o modelo pode responder `[IGNORAR]`, que nunca é exibido e desfaz o turno.
  - `Conversation`: histórico; `CloseOpenTurn` garante que toda chamada de ferramenta tenha resposta mesmo se interrompida (as APIs recusam o histórico sem isso).
  - `ToolSelector`: quais ferramentas entram no turno (as de serviços com `Topics`, só quando o assunto aparece). `code_*` só quando o USUÁRIO fala do código (nunca por texto vindo da web), e só o que foi oferecido pode ser executado.
  - `SystemPromptBuilder`: prompt **estático** (persona + regras, cacheável) + **nota** (`<nota>`: hora, datas citadas já calculadas, memórias, dica do assunto) no fim de cada fala, guardada em `AgentMessage.Note` e nunca alterada depois.
  - `SkillLibrary` + `Agent/Skills/*.md`: um guia curto por assunto. O texto vai no prompt estático; a `dica` entra na nota quando a fala tem uma palavra de `quando`; `exige` esconde o guia se a ferramenta não existe.
  - `Intents.Computer.cs` + `MakeRequest`: pedidos para o computador (abrir, música, pasta, documento, imagem). O modelo pequeno não vê essas ferramentas (`Hidden`). Abrir, tocar e controlar a música são também `ForCapable`: o modelo da nuvem as recebe, para atender o que o código não entendeu. O resultado já é a resposta (`AnswersDirectly`), então custa um pedido só.
  - `QuickCommands`: hora, data, timer e leitura de lista sem passar pelo modelo. `WeatherTalk` monta a previsão com os números da consulta.
  - `HeardNames`: conserta nomes que o reconhecedor escreve errado ("Gimeil", "e mail" no lugar de Gmail), em toda fala, na web e no celular.
  - `SpokenNames`: o contrário, só para a voz. Troca o nome em inglês pela grafia que a Erinome pronuncia direito ("GitHub" vira "guit râb"); a legenda não muda. Só entra nome medido.
  - `Unavailable`: o que o aparelho não sabe fazer é dito pelo código, sem o modelo prometer. `Parrot.Again` muda a resposta pronta quando a pessoa insiste.
  - `ExternalContent` + `ConversationAgent.Guard`: texto de terceiros e o "sim" obrigatório depois dele (ver SECURITY.md).
  - `SentenceSplitter`, `SpeechText` (remove markdown e, com `SpokenNumbers`, escreve números, horas e valores por extenso só para a voz), `WakeWord` (fonética + tolerância a 1 letra só no nome completo).
  - `Approval`: ação sensível (`ITool.RequiresApproval`) não roda na hora. O código, não o modelo, escreve a pergunta, reconhece o "sim" e executa exatamente os argumentos mostrados. Só vale a fala seguinte (`PendingAction.Mark` = tamanho do histórico). Ferramenta MCP sem `readOnlyHint` é sempre sensível: os outros rótulos não são confiáveis.
  - `WrittenCalls`: o modelo pequeno às vezes escreve `get_weather{}` em vez de chamar. O filtro tira nomes internos do texto enquanto ele chega e a chamada segue pelo caminho normal. `Conversation` limpa as conversas antigas ao abrir, porque ele imita o histórico.
  - `Learning/Learner`: aprende com o uso (ver abaixo). `Learning/Topics` liga assunto a ferramentas.
  - `HouseRules`: orientações (vão no começo da conversa ou junto do resultado da ferramenta) e proibições (`Blocks`, conferidas em `RunToolAsync` e antes da confirmação).
  - `ConversationAgent.Learning.cs`: o que fazer com o assunto entendido, resumo da conversa e respostas em segundo plano. `ITool.Hidden`: ferramenta que só o código chama; o modelo nem a vê.
  - `ToolRegistry` (embutidas + MCP; `code_*` somem se `SelfCode.Enabled=false`), `EngineRouter` (fila de cérebros: `auto` = Groq → Gemma do Google → modelo local, sem serviços pagos; quem falha vai para o fim da fila por 30 a 120 s).
- **Infrastructure**
  - `Engines/OllamaEngine` (`/api/chat` NDJSON + tools; recupera tool call escrita como texto JSON; embeddings na CPU), `LocalEmbedder` (EmbeddingGemma, vetores cortados em 256), `OpenAiCompatibleEngine` (`GroqEngine`, `GeminiEngine`, `OpenAiEngine`; o Gemini 3 exige devolver o `thought_signature`, guardado em `ToolCall.ExtraJson`), `AnthropicEngine` (SDK oficial `Anthropic`, beta messages, streaming, blocos de raciocínio guardados em `EngineState`).
  - **Cota do Gemma:** o plano grátis lê 16 mil tokens por minuto em cada modelo. `MinuteBudget` conta o que já foi e passa para o outro Gemma antes de estourar; se os dois estão cheios, espera até 20 s em vez de acordar o modelo local. Para caber mais conversa, `ToolSelector.Lean` manda só as ferramentas do assunto, `McpTool.Slim` corta as descrições dos serviços, o histórico vai com 14 falas e só a última nota interna vai junto.
  - **Gemma hospedado:** raciocínio desligado com `reasoning_effort: "minimal"` (ele recusa `low` e `none`); `ThoughtFilter` tira o `<thought>` que às vezes vem no começo da resposta. A reserva do Gemma é só o outro Gemma, porque um Gemini poderia ser cobrado. `IChatEngine.MayStudyContent` marca o serviço que pode guardar o que recebe: o que vem de um serviço conectado não vai para ele. Quem conta é `PrivateTalk.Tell`, a partir do resultado inteiro (o modelo recebe cortado em 3.000 letras, e JSON cortado não abre). `Thinks` e `Refers` decidem quando é preciso entender o texto, e aí a web usa o modelo local.
  - `Mcp/McpManager`: lê `data/mcp.json`, conecta stdio/HTTP (SDK `ModelContextProtocol`), OAuth com callback em `/oauth/callback` do próprio servidor (por isso funciona no Docker) e tokens em `data/mcp-tokens`. Ao ligar, nunca abre login sozinho.
  - `Mcp/ServiceCatalog` (receitas; `Direct` = login sem MCP, para Spotify e LinkedIn), `DirectLogins` (OAuth com PKCE e renovação), `ConnectionStore` (`data/connections.json`; o registro sobrevive a desconectar; `ServiceApps:{serviço}:{campo}` traz um já pronto), `ConnectionService` (`connect_service` + `/api/connections`), `GoogleLoginHandler` (contorna dois desvios do login do Google). Todo serviço do Google PRECISA de `Scopes`: sem isso a biblioteca pede todas as permissões. `ServiceUrls:{id}` troca o endereço em testes.
  - `Voice/ParakeetSpeechToText` (cai para o Whisper só se não carregar; não é uma escolha da pessoa), `Voice/Parakeet` (o Parakeet do Brasil direto no ONNX Runtime, o mesmo na web e no celular; `TransducerSplit` e `MappedModel` adaptam os arquivos na primeira vez), `Voice/PhoneEar` (qual ouvido o celular aguenta), `Voice/ErinomeVoice` (a voz em português: Pocket TTS em português, entregue em pedaços WAV enquanto gera) e `Voice/PocketTts` (o modelo, em ONNX), `Voice/WorldVoice` e `Voice/WorldEar` (a voz e o ouvido das outras línguas), `Voice/ChosenVoice` (a do aparelho, se escolhida), `Voice/LightEar` e `Voice/TransducerEar` (o ouvido leve do celular), `Engines/ModelDownloader` (baixa os modelos em `data/models`, com SHA-256), `Voice/WhisperSpeechToText` (Whisper.net, Vulkan → CPU, contexto de áudio por faixa de duração).
  - `Realtime/AssistantSessionService`: a conversa por voz inteira, a mesma na web e no aplicativo. Dispositivos, fala → STT → `ConversationGate` → turno. Um turno por vez: o novo cancela o anterior e espera ele se desfazer antes de mexer no histórico. `AnnounceAsync` fala por iniciativa própria. Fala com as telas por `IScreens`.
  - `Storage/JsonSettingsStore`, `Storage/FileMemoryStore` (JSON + cosseno sobre embeddings do Ollama). `SecretBox`: cifra das chaves; `FileSecretBox` no computador, `PhoneVault` no Android.
  - `Storage/FileConversationStore`, `Storage/ReminderStore` (lembretes e listas).
  - `Tools/PublicOnlyHandler`: cliente HTTP que recusa IPs da rede local (SSRF). Use-o em toda ferramenta que receba URL do modelo.
  - `Tools/BuiltinTools`, `Tools/PersonalTools` (timers, lembretes, listas), `Tools/ComputerTools` (computador da pessoa, pelo ajudante), `Tools/SiteFinder` (do nome ao endereço, igual na web e no aplicativo: lista conhecida, sugestão do modelo se combinar com o nome, site oficial no Wikidata e, por fim, a página de busca), `Tools/SpotifyPlayer` (tocar, controlar e o que está tocando, com 2 s de memória; `/api/player` e o `MiniPlayer` usam isto), `Tools/LinkedInPoster`, `Storage/BackupService`, `Tools/CodeTools` (presos à raiz do repositório; `data/` e `.git` protegidos; build com `--artifacts-path` para não colidir com o processo em execução; `restart_myself` sai com código 42 e o `start.ps1` reinicia).
- **WebApi**
  - `Realtime/AssistantHub` (recebe das telas) e `Realtime/WebSession` (`SignalRScreens` e o que só o servidor tem: ajudante, serviços e transcrição na nuvem).
  - `Controllers/SystemController`: `/api/status`, `/api/settings` (chaves mascaradas), `/api/engines/{id}/test`, `/api/conversations`, `/api/mcp/config`, `/api/memory`.
  - `Hosting/LocalAccessMiddleware` (host conhecido, mesma origem, administração só local), `Hosting/ReminderWorker` (avisa lembretes vencidos), `Hosting/BackgroundTaskWorker` (pesquisas "para depois": a busca é na hora, o modelo só lê o resultado quando ninguém fala).
  - `Hosting/LanCertificate` (HTTPS autoassinado com os IPs da rede), `EngineWarmupService` (carrega o LLM local depois do Whisper, se ele for o primeiro da fila).

## Ajudante (`src/SextaFeira.Companion`)

Programa à parte, fora do container, que se conecta **ao** servidor em `/hubs/companion` (não abre porta no computador). Faz um pedido de código e um documento por vez, e mexe no computador:

- `Desk` (sites, programas, música), `Places` (pastas; nome falado nunca vira caminho), `Maker` (chama quem escreve ou desenha), `Paper` (Markdown → docx, xlsx, pdf, html, csv, md, txt), `SkillShelf` (cópia das skills da pessoa).
- **Google:** Gmail, Agenda e Drive usam um token só (`mcp-tokens/google.json`), com a soma das permissões: um login para os três.
- **Documento para o Drive:** o ajudante devolve o conteúdo em `Made` e o `ProgrammerAnnouncer` envia com `create_file`. Só aceita o que foi pedido (`_making`).


- `ProgrammerTools` (WebApi oferece, Infrastructure define): `code_task`, `code_undo`, `code_save`, `code_apply`, `code_status`. `code_decide` e `code_answer` são `Hidden`: só `ProgrammerAnnouncer` as abre, com `ConversationAgent.Offer`, depois de contar um resultado.
- `ApprovalRequest.Choice`: confirmação com opções. O código reconhece a escolha (`Approval.Pick`) e a põe nos argumentos; na dúvida pergunta de novo uma vez.
- `ProgrammerBridge`: liga ajudante e telas pela chave. O aparelho a envia em `PairCompanion`; ela fica em `DeviceInfo.CompanionKey`, vai em `ToolContext` e nunca é transmitida. Sem a chave certa, `ITool.Refuse` barra antes da pergunta.
- `Programmers`: `ClaudeCli` e `AntigravityCli`, só leitura e edição, com regras de negação por caminho e sem chaves de API no ambiente. Para incluir outro, implemente `IProgrammerCli`.
- `JobRunner`: foto do projeto (`git write-tree` num índice à parte) → programador → restaura o que era proibido → `ProjectChecks` → até 2 correções → resultado. `data/ajudante/ultimo.json` guarda o último, para desfazer depois de reiniciar.
- `Updater`: marca a imagem atual como `sextafeira:anterior`, monta, sobe e volta se `/api/status` não responder.

- **Pedido de longe (`RemoteCode`):** a issue é o único estado. Cada recado termina com `<!-- sexta:passo -->`: `pedido` → `andamento` → `pronto` → `publicar` ou `desfazer` → `publicado` ou `desfeito`; `falhou` e `resposta` encerram. O aplicativo escreve com `RemoteCodeTools`; na web, `RemoteCodeWorker` chama `RemoteCodeDesk.StepAsync` a cada minuto. `JobRunner.PublishAsync` sobe a versão (`AppRelease`), recusa se houver outra coisa por salvar e envia.
- **Painel (`Own` no `ServiceCatalog`):** serviço que não é MCP nem login. `AutomationPanel` fala com o Apps Script, `PanelTools` tem as ações e `PanelTalk` reconhece as falas; o prefixo `painel__` mantém o conteúdo fora da nuvem. Ferramenta que abre página usa `ToolContext.Show`.

Servidor → ajudante (com resposta): `start(CodeJob)`, `undo`, `save`, `publish(id)`, `apply`, `login(id)`, `computer(ComputerOrder)`, `make(MakeJob)`. Ajudante → servidor: `Hello`, `Made`, `Phase`, `Programmers`, `Changed`, `Finished`, `Notice`.

## Janela de navegador

O mesmo cérebro nas duas versões; só muda o navegador (`IPageShell`).

- **Pedidos:** `Pages/PageTalk` (fala → ordem, só com a janela aberta) → `Tools/PageTools` → `IPageWindow` → `Pages/PageDriver` → `Pages/PageScript`, o único código que roda dentro da página.
- **Aplicativo:** `PageWebView`, um segundo WebView por cima da esfera, no espaço que `PageWindow.tsx` reserva e informa por `PagePlace`.
- **Web:** `PageBrowser`, no ajudante, comanda o Edge ou o Chrome por CDP. A imagem vai por `pageFrame` (até 12 por segundo, e a próxima só depois da entrega); mouse e teclado voltam por `PageInput`. Um iframe não serve: de 14 sites populares, 10 recusam.
- O navegador é comum, com perfil próprio em `data/ajudante/navegador` e a janela fora da tela. No modo sem janela (`--headless`), o Google pedia captcha e o Mercado Livre vinha em branco.
- Se o Google desconfiar da rede, a mesma busca vai para o DuckDuckGo (`PageRules.Instead`).
- **Spotify:** `play_music` abre `PageRules.PlayerSearch` na janela, com a conta da pessoa. `PageRules.Player` é a exceção de `Outside`, e o `PageDriver` recusa ali qualquer ordem de clicar, escrever ou ler. `SpotifyPlayer` (API) atende só os botões do miniplayer; nenhuma ferramenta o recebe, por causa da política do Spotify.
  - Web: `PageBrowser.ShowAsync` traz a janela de verdade para a tela durante o login. Pausa e próxima são teclas de mídia do Windows.
  - Android: o WebView recebe só `PROTECTED_MEDIA_ID`, só de `open.spotify.com`. Ele ignora teclas de mídia, então `PageWebView.Hold` pede o foco de áudio para pausar e devolve para continuar. `MusicKeeper` mantém o som fora do aplicativo.
- `PageRules.Outside` lista o que continua abrindo no navegador da pessoa. O Google também recusa login dentro de WebView.
- `ConversationGate` aceita sem o nome dela o que `PageTalk` reconhece.

## Protocolo SignalR (`/hubs/assistant`)

Cliente → servidor: `Register(deviceId, name, kind)`, `SetMicState(bool)`, `SendUtterance(base64 PCM16 16 kHz)`, `SendText(text)`, `Interrupt()`, `PlaybackFinished()`, `NewConversation()`, `OpenConversation(id)`, `PairCompanion(key)`, `CodeAction("undo"|"save"|"apply"|"login:<id>")`.

Servidor → clientes: `state`, `transcript`, `assistantDelta`, `assistantAudio {turnId, seq, text, audio?, targetDeviceId}`, `tool`, `assistantDone`, `stopAudio`, `notice`, `devices`, `notForMe {turnId, text}`, `conversation {id, title, messages}`.

## HUD (`src/SextaFeira.Web`)

- `lib/voiceCapture.ts`: Silero VAD (`@ricky0123/vad-web`, arquivos servidos em `/vad/`, copiados pelo `vite.config.ts`); fim da frase após 500 ms de silêncio; envia `SpeechStarted` e trechos parciais (`SendPartial`) para a legenda ao vivo; após 200 ms de silêncio, `SendPause` manda entender o que já foi dito, e se a fala acabou ali (`SendPausedUtterance`) o texto já está pronto; mais exigente enquanto a assistente fala. Plano B: `lib/micCapture.ts` (detecção por volume).
- `components/3d/HologramCoreCanvas.tsx`: a esfera. A onda é calculada na placa de vídeo, e o volume chega por referência, sem redesenhar a tela: o processador fica para o modelo.
- `lib/speaker.ts`: emenda os pedaços WAV do servidor com a Web Audio, sem intervalo. Sem áudio fica a legenda. Só `lib/googleVoice.ts` pode usar a voz do navegador, e só se a pessoa escolher (há teste): nesse caso o servidor manda o texto em vez do som (`DeviceInfo.OwnVoice`).
- `hooks/useAssistant.ts`: conexão e estados. Falar por cima não corta o áudio no cliente: quem decide é o núcleo (`stopAudio`). `components/hud/BrainSetupCard.tsx`: aparece quando nenhum cérebro está disponível. `components/hud/SettingsPanel.tsx`: tudo configurável.

## Modelo local no processador

Medido num Ryzen 5 5625U sem placa de vídeo, com o Gemma 4 E2B: lê cerca de 150 a 180 tokens por segundo e escreve cerca de 14 com 6 threads (10 com 12, e disputa com a voz), então tudo gira em torno de **não ler duas vezes**:

- O começo do pedido precisa ser **idêntico byte a byte** entre as falas: prompt estático, ferramentas na mesma ordem, histórico que só cresce (`Conversation.Snapshot` corta em blocos de 12 mensagens, não a cada fala).
- O modelo só retoma a leitura de pontos salvos. `num_batch: 64` os deixa perto do fim e faz a leitura adiantada parar na hora quando a pessoa fala; `LLAMA_ARG_CTX_CHECKPOINTS` diz quantos ficam (6 MB cada). Eles só nascem no fim de cada leitura; por isso `PrefetchAsync` lê primeiro só as instruções (a âncora) e depois a conversa. Sem a âncora, abrir outra conversa ou cortar o começo dela custava 50 s; com ela, 4 s.
- `AssistantSessionService.PrefetchAsync` lê o próximo pedido logo depois de cada resposta e ao trocar de conversa. Para assim que alguém fala.
- `ITool.AnswersDirectly`: o resultado já é a resposta falada, sem segunda rodada. Só no modelo local.
- No llama.cpp, a leitura das instruções fica guardada em disco (`AnchorAsync`): abrir de novo levava 34 s na bancada e passou a 6 s. Os vetores das frases de exemplo também (`VectorCache`, só o resumo criptográfico da frase e os números).
- `KeepAlive` negativo: o modelo nunca sai da memória (cerca de 3,6 GB). Com 2 h, a primeira fala da manhã esperava a releitura inteira.
- `Intents` entende por código os pedidos do dia a dia (listas, lembretes, memória, e-mail, clima, contas, fatos) e já traz o resultado; o modelo só conta. Na dúvida devolve null e o modelo decide. Levou o 2B de 23 para 31 a 32 acertos em 33 na bateria. Busca vazia é respondida pelo código, porque o 2B inventava e-mails.
- `gemma4:e2b-voz` é o `e2b-it-qat` sem a parte de imagem e áudio: 1,3 GB a menos de memória.
- `stop: <nota`: o Gemma copiava a nota interna no fim da resposta, 2 a 5 s a mais por fala.
- `SmallTalk`: papo solto com personalidade e conversa de exemplo, escritas por um modelo grande e conferidas na bateria (ideia do OpenJarvis). Num modelo pequeno, os exemplos pesam mais do que as regras.
- Modelo pequeno anuncia e não faz ("vou checar"): `EndsInPromise` cobra uma vez.
- Ou diz que fez sem ter feito ("coloquei o pão na lista"): `Claims` segura a frase antes de ela ser falada, cobra a ação e, se ele insistir, ela admite que não conseguiu.
- "Você consegue pesquisar no Google?" é pergunta sobre ela (`Abilities`): resposta na hora, pelo código. Virava pesquisa da própria pergunta.
- **Mostrar na tela (`AgentShow`):** quem manda pesquisar vê o Google abrir enquanto ela lê. O agente só diz "mostre esta página"; cada aparelho abre do seu jeito. No computador, o ajudante; em outro aparelho, a própria tela, com um botão se o navegador bloquear. O aplicativo Android vai tratar o mesmo evento. Uma busca que o modelo decide fazer sozinho não abre nada.
- **Pausa no meio da frase (`SpokenPieces`):** o microfone encerra a fala depois de 500 ms de silêncio. Se a pessoa continua antes de ela agir, o áudio dos pedaços é juntado (até 28 s) e transcrito de novo inteiro. Se a segunda escuta perder palavras, ficam os textos dos pedaços.
- **Onde a pessoa está (`PlaceFinder`):** primeiro o aparelho (`ILocator`: navegador na web, GPS no Android), com permissão; depois a cidade que ela informou ("eu estou numa cidade chamada Itajaí"); por último, o provedor de internet, dito como palpite. Raio acima de 10 km não conta como localização. O nome da cidade vem do Nominatim, do OpenStreetMap: a [regra de uso](https://operations.osmfoundation.org/policies/nominatim/) limita o aplicativo inteiro a uma consulta por segundo e pede guardar resultados; no Android, usar o `Geocoder` do sistema.
- Só vai para segundo plano quem pede ("me avisa", "enquanto isso"). Se a conversa não para, depois de 30 segundos ela lê o resultado mesmo assim: antes, cada fala recomeçava a leitura e a resposta nunca vinha.
- "Não, adiciona ovos na lista": o "não," é sobre a resposta anterior; o código tira e reconhece o pedido. "Pesquisa X", sozinho, também sai direto, sem esperar o modelo decidir.

## Aprendizado com o uso

Vetor da frase (EmbeddingGemma, ~30 ms) → regressão logística (`SoftmaxClassifier`, treina em menos de 1 s) → assunto. Um segundo classificador diz de que tarefa uma regra fala.

- **Dados:** `Learning/exemplos.txt` (linhas com `?` são a prova e nunca treinam; `proibe:email` anota do que a regra fala) + `data/learning.json`.
- **Ordem:** `Intents`/`QuickCommands` primeiro (exatos e instantâneos), depois o classificador; abaixo de 0,5 valem as regras antigas de `SmallTalk`. Sem o modelo de vetores, tudo segue sem aprender.
- **Exemplo do uso:** entra quando a fala seguinte não repete nem reclama. Peso 1 se o código reconheceu ou a pessoa elogiou, 0,5 se foi escolha do modelo.
- **Trava (`RetrainAsync`):** compara com o modelo original, não com o último, para perdas pequenas não se acumularem: no máximo uma frase a menos na prova e erro médio até 3% maior.
- **`needs` no agente:** a pessoa pediu clima, e-mail ou agenda e o modelo respondeu sem buscar: a resposta não é falada e a busca é feita. Antes, ele inventou uma temperatura. Em perguntas gerais, só pesquisa se ele ia dizer "não sei".
- **Medir:** `dotnet run -c Release --project tests/SextaFeira.Evals -- --learner`.
- Orientação nova nunca vai nas instruções fixas: invalidava a leitura e a resposta seguinte levava 20 s.

### Fala solta em ação (`Learning/ActionModel`)

Um modelo especializado em uma tarefa só, igual na web e no aplicativo: ação (regressão logística sobre as palavras e, quando há, o vetor da frase) e dado (marcação palavra por palavra, CRF linear). Treina em segundos no processador e vai pronto no programa (`acoes.bin`, menos de 1 MB).

- **Ordem:** o código exato primeiro; `ActionTalk.Check` só pode vetar ("abre o olho"). Depois o assunto (`FollowAsync`) e, se ninguém resolveu, `ActionTalk.Read`. Sem certeza (0,7), sem folga na marcação (4) ou se o classificador de assunto discorda, segue para o modelo de linguagem.
- **Só ações que não estragam nada** se ela entender errado. E-mail, agenda, apagar e enviar ficam fora, e contam como "nada" no treino.
- **Dados:** `acoes.txt` (cerca de 3 mil frases; o dado entre `[ ]`, a lista entre `{ }`). A prova é `tests/SextaFeira.Evals/acoes-prova.txt`, nunca treina, e um teste confere isso.
- **Mudou os exemplos?** Treine e copie o `acoes.bin` para `Learning/`: `dotnet run -c Release --project tests/SextaFeira.Evals -- --actions tests/SextaFeira.Evals/acoes-prova.txt --train src/SextaFeira.Application/Agent/Learning/acoes.txt --bake`, com o Ollama ao alcance (`--url`). Para ajustar limites, use `--cross`, não a prova.

| 150 pedidos soltos, 50 que não são pedido | Certo | Errado | Passa ao Gemma | Agiu à toa |
|---|---|---|---|---|
| Só o código | 10 | 5 | 137 | 2 |
| Código + modelinho | 76 | 13 | 62 | 1 |
| Código + modelinho, sem o modelo de vetores | 81 | 13 | 57 | 1 |

"Errado" inclui dado com palavra a mais ("racionais urgente"). De um treino para outro, o resultado varia uns 5 pedidos, e alguns exemplos foram acrescentados depois de ver erros da prova: a taxa do dia a dia pode ser menor.

**Não foi preciso** ajustar um modelo de linguagem pronto (LoRA num SmolLM2 ou BERTimbau): exige PyTorch e um modelo a mais em cada aparelho. É o próximo candidato se a fala real mostrar que falta entendimento.

### Experiência (`Learning/ExperienceMemory`)

O classificador aprende o que a pessoa quer; a experiência aprende **como ela mesma deve trabalhar**. Guarda, por pedido, a ferramenta e os dados que resolveram, com acertos e erros (`data/experiences.json`, até 300).

- **Quando aprende:** só na fala seguinte. Seguiu a conversa: acerto. "Não era isso": erro, e o pedido refeito (na mesma fala ou na próxima) ensina à frase original o caminho certo. Repetiu: não conta.
- **Semelhança:** vetor da frase mais até 0,25 pelas palavras raras em comum ("moedinha laranja" pesa mais do que "quanto tá"). O modelo de vetores não conhece o apelido que a pessoa inventou.
- **Exemplo:** pedido parecido (≥ 0,6) leva à nota da fala até dois caminhos que deram certo. Quase igual (≥ 0,8) também decide o assunto. No papo, só os quase iguais.
- **Reflexo:** a consulta sai sem esperar o modelo quando a pessoa ensinou aquele caminho e o pedido é quase igual, ou quando as mesmas palavras já deram certo duas vezes. Um erro acaba com o reflexo. Dado dito na frase ensinada precisa estar na nova ("tempo em Curitiba" não responde por "tempo em Recife"). Só para ferramentas que não mudam nada.
- **Tradução (`Translate`):** se a pessoa explicou que "rancho" é a lista de compras, os próximos pedidos trocam um pelo outro, também nos que o código reconhece.
- **Esquecer:** a força cai pela metade em 45 dias sem uso, multiplicados por 1 + acertos (até 8). Fraca demais ou com mais erros do que acertos, some.
- **O que não entra:** ação que pediu "sim", frase com cara de senha, número que a pessoa não disse (data calculada e código interno envelhecem) e, com texto de terceiros na conversa, dados que a pessoa não falou.
- **Medir:** `dotnet run -c Release --project tests/SextaFeira.Evals -- --experience [--arm com|sem] [--set b]`.

**Medido em 22/12/2026** com seis pedidos cheios de apelidos ("quanto tá o pretinho básico?" = preço do café), corrigidos uma vez cada. As frases do grupo c nunca foram usadas para ajustar o código:

| Modelo | Pedido parecido, outras palavras | O mesmo pedido, dias depois |
|---|---|---|
| LFM3 1.7B BR, sem experiência | 1 de 6 | 0 de 6 |
| LFM3 1.7B BR, com experiência | 6 de 6 | 6 de 6 |
| Gemma 4 E2B, sem experiência | 0 de 6 | 0 de 6 |
| Gemma 4 E2B, com experiência | 5 de 6 | 6 de 6 |

São poucas frases, inventadas: mostra que o mecanismo funciona, não a taxa do dia a dia. No Gemma, o que falhou foi pôr um item na lista: às vezes ele não chama a ferramenta nem com o exemplo (numa rodada anterior, foram 5 e 5).

Base: [Memento](https://arxiv.org/abs/2508.16153) (casos que deram certo e errado, sem treinar o modelo) e [estudo sobre memória de agentes](https://arxiv.org/abs/2505.16067): o agente copia o que está guardado, inclusive os erros; por isso só entra o que foi aprovado, e o que falha sai.

### Modelo enxuto (`ModelProfile`)

O LFM3 do celular usa instruções curtas, pouca variação (0,1) e nenhum exemplo de conversa: com as do Gemma, ele se calava ou falava coisas sem sentido. Quem decide se a fala é com ela, nele, é o código. `TagFilter` tira marcas internas da fala, em qualquer modelo.

**Avaliação:** `tests/SextaFeira.Evals` usa o agente, o prompt e as definições reais com respostas inventadas; nada da pessoa é tocado. Rode depois de mexer em prompt, guia, ferramenta ou modelo.

## Aplicativo Android (`src/SextaFeira.Android`)

`Brain` monta o mesmo `ConversationAgent` da web. O projeto referencia `Domain` e `Application` e compila os arquivos de `Infrastructure` de que precisa, porque ela inteira traz o Whisper e o que só o servidor usa. Fica fora do `SextaFeira.sln`: a web não exige as ferramentas do Android.

- **Motor:** o `llama-server` vai no APK como `libllama_server_exec.so`, porque o Android só deixa rodar programas da pasta de bibliotecas do aplicativo (por isso `extractNativeLibs`). `LlamaServerProcess` o liga em `127.0.0.1`; o próprio llama.cpp escolhe a versão feita para o processador.
- **Núcleos:** `FastCores` lê a velocidade de cada um e usa só os rápidos (no A37, quatro).
- **Memória do modelo:** dois espaços de 4.096 tokens, um para papo e outro para tarefa, para um não apagar a leitura do outro.
- **Modelo:** `ModelDownloader` baixa de uma revisão fixa, continua de onde parou e só entrega o arquivo com o SHA-256 certo.
- **Gerar:** `preparar.ps1` uma vez, depois `gerar-apk.ps1`. O APK sai na pasta temporária do sistema (`sexta-feira-apk`), só para conferir: quem publica é o GitHub. Ele é assinado com a chave guardada no volume `sexta-android-cache`. Sem ela, o celular recusa a atualização e é preciso desinstalar antes, o que apaga o modelo e as conversas. Guarde uma cópia fora do computador.
- **Tela:** é a mesma da web, montada pelo Vite e guardada no APK. `lib/core.ts` escolhe o canal: SignalR no navegador, uma porta de mensagens (`WebMessagePort`) no aplicativo. `AppSession` atende com os mesmos nomes de eventos do `AssistantHub` e entrega a conversa ao mesmo `AssistantSessionService`. Evento novo na web precisa existir nos dois. O que o aplicativo ainda não tem fica escondido por `isApp`.
- **Voz e ouvido:** a mesma `ErinomeVoice` e o `LightEar`, baixados juntos (538 MB) quando a pessoa aceita. Dá para conversar por texto sem eles. Depois, um cartão oferece o ouvido da web e o modelo de vetores (951 MB), que trazem o reconhecimento melhor, o aprendizado e as proibições.
- **Ouvido grande no celular:** `Parakeet` lê os pesos direto do arquivo, então o Android pode soltar essa memória quando falta. Só carrega com 1,9 GB livres. Se ele demora demais, ou se o aplicativo fechou duas vezes seguidas enquanto carregava, fica o leve até a próxima versão.
- As bibliotecas nativas da voz vêm dos pacotes do NuGet para android-arm64. Se o aparelho gera a voz mais devagar do que ela fala, `FramesBeforePlaying` junta mais som antes de começar, para não engasgar.
- **Quem pensa:** `GeminiEngine` com o Gemma 4 hospedado, a mesma classe da web. O modelo do celular é o `SleepingEngine`: só ocupa memória quando a nuvem falha ou quando não há chave, e volta a dormir depois de 3 minutos sem uso.
- **Tudo num QR code:** `KeyToPhoneCard` (web) mostra e `KeyScanner` (aplicativo) lê, com [qrcode-generator](https://github.com/kazuhikoarase/qrcode-generator) e [jsQR](https://github.com/cozmo/jsQR). O conteúdo é o `PhonePass`; a chave passa pelo mesmo teste da digitada (`ConnectGemmaAsync`).
- **Serviços:** as mesmas classes de `Infrastructure/Mcp`. O login abre no navegador do celular e volta por `LoopbackReturn`, no mesmo endereço da web, então o cadastro feito lá serve aqui. `LoginKeeper` impede o Android de congelar o aplicativo nesse meio tempo.
- **Mãos:** `PhoneTools` faz com o Android (`IPhoneHands`) o que na web é do ajudante, com os mesmos nomes de ferramenta, então as frases são as mesmas. Lembretes ainda não existem no aplicativo: `Unavailable` percebe pela falta de `set_reminder`.
- **Abertura em fila:** voz, cérebro, extras, atualização. Nada disso na thread da tela. O microfone espera só o ouvido, não a voz. Com o Gemma ligado, o aprendizado começa um minuto depois. A voz que não carrega tenta de novo sozinha; o aviso só aparece na segunda queda de verdade.
- **Processador:** o motor roda com prioridade menor que a da tela e espera dormindo (`--poll 0`). Com prioridade igual, o Android fechava o aplicativo por não responder. Com prioridade menor e espera ativa, escrevia 0,7 token por segundo, em vez de 3. O custo aparece com o processador livre: no computador, 12 tokens por segundo em vez de 18.
- **Memória:** o aprendizado pede 1,5 GB livre e o ouvido grande 1,9 GB. `FreeMemory` solta os extras quando aperta. `PhoneExit` guarda por que o Android fechou o aplicativo; defeito nesta versão liga o modo leve.
- **Ouvido do Google e do Android (`AndroidEar`):** primeiro o do Google, pela internet; depois o que roda dentro do aparelho. Antes de ser usado, `SystemEarExam` toca duas frases da Erinome e confere o texto; só a segunda mede a rapidez, porque a primeira também acorda o serviço. O aprovado fica em `ouvido-aprovado` e na abertura seguinte já entra valendo; se nenhum passar, a prova se repete mais três vezes, a cada minuto e meio. A tela manda o som enquanto a pessoa fala (`SendAudio`), então o texto fica pronto junto com a frase. O ouvido leve continua carregado e assume se ele demorar mais de 1,8 s, falhar ou vier vazio; depois de três falhas seguidas, descansa um minuto. Sem rede, nem tenta. Com as outras línguas ligadas ele não é usado, porque só ouve português.
- **Testar sem um celular:** `EMULADOR=1` em `ferramentas/gerar-apk.sh` gera um APK x64 para o emulador do Android 16, que precisa de KVM. Só nele a tela aceita depuração e o que foi ouvido sai no registro (`sexta-ouvido`). Não compile com o emulador ligado: os dois juntos esgotam a memória do Docker. Serve para ver travamento, memória e tela. O APK arm64 fecha lá por causa da tradução do emulador, e o desenho da tela é lento por falta de placa de vídeo. O `llama-server` não vai nesse APK: a peça no lugar dele chama um que precisa ser instalado no emulador.
- **Microfone:** só com a permissão do Android e com o aplicativo aberto. Sair dele desliga; voltar liga de novo.
- **Atualização:** `AppReleases` lê a ficha `versao.json` da última versão e, se ela falhar, a API do GitHub (60 consultas por hora de cada rede); `ModelDownloader` baixa e confere. No Wi-Fi baixa sozinho; nos dados móveis, pergunta. Quem instala é o Android.
- **Publicar:** mude `ApplicationDisplayVersion` e `ApplicationVersion` (0.2.0 vira 200), escreva a versão no CHANGELOG e envie para a `main`. O GitHub gera, assina com o segredo `CHAVE_DO_APP`, confere se é a chave de sempre e publica.
- **Testar sem celular:** `tests/SextaFeira.Evals --app 8090 --screen src/SextaFeira.WebApi/wwwroot --engine pasta-do-llama --models pasta-do-modelo`. Com `--speech` (pasta com voz e ouvido) e `--clips` (gravações `0.wav`, `1.wav`...), `dizer(0)` no console toca a gravação no microfone. Só a casca (`MainActivity`) fica de fora.

## Como estender

- **Novo guia:** um arquivo curto em `Agent/Skills`. Cada 100 palavras custam uns 4 s na leitura inicial.

- **Nova ferramenta:** adicione um `FunctionTool` em `BuiltinTools.Create` (nome, descrição curta, JSON Schema, handler). Descrições curtas ajudam modelos locais pequenos.
- **Nova engine:** implemente `IChatEngine` e registre em `Program.cs`; adicione a configuração em `AssistantSettings`.
- **Voz:** em português é a Erinome, por decisão do usuário. A do Google (`ChosenVoice` e `AndroidVoice` no aplicativo, `googleVoice.ts` no Chrome) só fala se a pessoa a escolher, e só vozes do Brasil servem: foi de reserva automática que veio, mais de uma vez, o sotaque de Portugal. Mudar o padrão exige o "ok" do usuário depois de ouvir amostras.
- **Línguas:** `SpokenLanguage` decide pelas palavras comuns, sem modelo, e para sair do português exige certeza ("Toca The Dark Side of the Moon" é português). Fora do português, atalhos e classificador saem do caminho e a nota do turno pede a língua. Na web, `ParakeetSpeechToText` roda os dois ouvidos juntos e `WorldEar.Choose` fica com o brasileiro ou o original; medido com 20 gravações em português, nenhuma trocou de língua. No celular só um ouvido grande cabe por vez (`Brain.BestEar`).

## Fluidez da conversa

- **Especulação segura:** o turno começa na primeira pausa, mas a voz e as ferramentas passam por `WaitWhileTalkingAsync`: enquanto a pessoa fala, nada sai. `Turn.Acted` só vira verdadeiro quando o primeiro áudio é enviado ou uma ferramenta vai rodar; antes disso, uma nova fala é juntada ao pedido. `EndOfTurn` dá 2,2 s extras a frases que ficaram no ar.
- **Troca de modelo:** `Engines/BrainSelector` (tela: `GET`/`PUT /api/brain`; voz: `switch_brain`) testa o modelo com `TryModelAsync` antes de salvar. Recusas que duram ficam em `UnavailableModels` (memória, até a cota voltar) e a tela as separa. `settingsChanged` avisa os aparelhos. Cota diária esgotada tira o modelo da frente da fila por 1 hora.
- **Corrida de modelos:** `OpenAiCompatibleEngine.ConnectAsync` dispara o reserva se o primeiro não começar em 1,3 s; vence quem responder antes.
- **Eco:** fala gravada por cima da voz dela só é aceita com o nome, ou se for de quem está conversando, tiver 3+ palavras e não lembrar o que ela disse.
- **Testado e descartado:** Smart Turn v3.2 (fim de turno por áudio) confundiu 83% das pausas no meio da frase com o fim, em gravações do FLEURS; Kokoro int8 é mais lento que o original na CPU; Chatterbox é só voz e pede GPU.
