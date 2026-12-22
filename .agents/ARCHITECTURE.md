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
  - `Intents.Computer.cs` + `MakeRequest`: pedidos para o computador (abrir, música, pasta, documento, imagem). O modelo não vê essas ferramentas (`Hidden`).
  - `QuickCommands`: hora, data, timer e leitura de lista sem passar pelo modelo.
  - `ExternalContent` + `ConversationAgent.Guard`: texto de terceiros e o "sim" obrigatório depois dele (ver SECURITY.md).
  - `SentenceSplitter`, `SpeechText` (remove markdown e, com `SpokenNumbers`, escreve números, horas e valores por extenso só para a voz), `WakeWord` (fonética + tolerância a 1 letra só no nome completo).
  - `Approval`: ação sensível (`ITool.RequiresApproval`) não roda na hora. O código, não o modelo, escreve a pergunta, reconhece o "sim" e executa exatamente os argumentos mostrados. Só vale a fala seguinte (`PendingAction.Mark` = tamanho do histórico). Ferramenta MCP sem `readOnlyHint` é sempre sensível: os outros rótulos não são confiáveis.
  - `WrittenCalls`: o modelo pequeno às vezes escreve `get_weather{}` em vez de chamar. O filtro tira nomes internos do texto enquanto ele chega e a chamada segue pelo caminho normal. `Conversation` limpa as conversas antigas ao abrir, porque ele imita o histórico.
  - `Learning/Learner`: aprende com o uso (ver abaixo). `Learning/Topics` liga assunto a ferramentas.
  - `HouseRules`: orientações (vão no começo da conversa ou junto do resultado da ferramenta) e proibições (`Blocks`, conferidas em `RunToolAsync` e antes da confirmação).
  - `ConversationAgent.Learning.cs`: o que fazer com o assunto entendido, resumo da conversa e respostas em segundo plano. `ITool.Hidden`: ferramenta que só o código chama; o modelo nem a vê.
  - `ToolRegistry` (embutidas + MCP; `code_*` somem se `SelfCode.Enabled=false`), `EngineRouter` (fila de cérebros: `auto` = Groq → Gemini → Ollama, sem serviços pagos; quem falha vai para o fim da fila por 30 a 120 s).
- **Infrastructure**
  - `Engines/OllamaEngine` (`/api/chat` NDJSON + tools; recupera tool call escrita como texto JSON; embeddings na CPU), `LocalEmbedder` (EmbeddingGemma, vetores cortados em 256), `OpenAiCompatibleEngine` (`GroqEngine`, `GeminiEngine`, `OpenAiEngine`; o Gemini 3 exige devolver o `thought_signature`, guardado em `ToolCall.ExtraJson`), `AnthropicEngine` (SDK oficial `Anthropic`, beta messages, streaming, blocos de raciocínio guardados em `EngineState`).
  - `Mcp/McpManager`: lê `data/mcp.json`, conecta stdio/HTTP (SDK `ModelContextProtocol`), OAuth com callback em `/oauth/callback` do próprio servidor (por isso funciona no Docker) e tokens em `data/mcp-tokens`. Ao ligar, nunca abre login sozinho.
  - `Mcp/ServiceCatalog` (receitas; `Direct` = login sem MCP, para Spotify e LinkedIn), `DirectLogins` (OAuth com PKCE e renovação), `ConnectionStore` (`data/connections.json`; o registro sobrevive a desconectar; `ServiceApps:{serviço}:{campo}` traz um já pronto), `ConnectionService` (`connect_service` + `/api/connections`), `GoogleLoginHandler` (contorna dois desvios do login do Google). Todo serviço do Google PRECISA de `Scopes`: sem isso a biblioteca pede todas as permissões. `ServiceUrls:{id}` troca o endereço em testes.
  - `Voice/ParakeetSpeechToText` (padrão, sherpa-onnx na CPU; cai para o Whisper se não carregar), `Voice/ErinomeVoice` (a única voz: Pocket TTS em português, entregue em pedaços WAV enquanto gera) e `Voice/PocketTts` (o modelo, em ONNX), `Voice/ModelPackage` (baixa e extrai modelos em `data/models`), `Voice/WhisperSpeechToText` (Whisper.net, Vulkan → CPU, contexto de áudio por faixa de duração), `Voice/CloudTranscriber` (segunda transcrição opcional na Groq, só de falas já aceitas).
  - `Storage/JsonSettingsStore`, `Storage/FileMemoryStore` (JSON + cosseno sobre embeddings do Ollama).
  - `Storage/FileConversationStore`, `Storage/ReminderStore` (lembretes e listas).
  - `Tools/PublicOnlyHandler`: cliente HTTP que recusa IPs da rede local (SSRF). Use-o em toda ferramenta que receba URL do modelo.
  - `Tools/BuiltinTools`, `Tools/PersonalTools` (timers, lembretes, listas), `Tools/ComputerTools` (computador da pessoa, pelo ajudante), `Tools/SpotifyPlayer`, `Tools/LinkedInPoster`, `Storage/BackupService`, `Tools/CodeTools` (presos à raiz do repositório; `data/` e `.git` protegidos; build com `--artifacts-path` para não colidir com o processo em execução; `restart_myself` sai com código 42 e o `start.ps1` reinicia).
- **WebApi**
  - `Realtime/AssistantHub` + `AssistantSessionService`: dispositivos, fala → STT → `ConversationGate` → turno. Um turno por vez: o novo cancela o anterior e espera ele se desfazer antes de mexer no histórico. `AnnounceAsync` fala por iniciativa própria.
  - `Controllers/SystemController`: `/api/status`, `/api/settings` (chaves mascaradas), `/api/engines/{id}/test`, `/api/conversations`, `/api/mcp/config`, `/api/memory`.
  - `Hosting/LocalAccessMiddleware` (host conhecido, mesma origem, administração só local), `Hosting/ReminderWorker` (avisa lembretes vencidos), `Hosting/BackgroundTaskWorker` (pesquisas "para depois": a busca é na hora, o modelo só lê o resultado quando ninguém fala).
  - `Hosting/LanCertificate` (HTTPS autoassinado com os IPs da rede), `EngineWarmupService` (carrega o LLM local depois do Whisper, se ele for o primeiro da fila).

## Ajudante (`src/SextaFeira.Companion`)

Programa à parte, fora do container, que se conecta **ao** servidor em `/hubs/companion` (não abre porta no computador). Faz um pedido de código e um documento por vez, e mexe no computador:

- `Desk` (sites, programas, música), `Places` (pastas; nome falado nunca vira caminho), `Maker` (chama quem escreve ou desenha), `Paper` (Markdown → docx, xlsx, pdf, html, csv, md, txt), `SkillShelf` (cópia das skills da pessoa).
- **Google:** Gmail, Agenda e Drive usam um token só (`mcp-tokens/google.json`), com a soma das permissões: um login para os três. O `gmail.json` antigo vale até o próximo login.
- **Documento para o Drive:** o ajudante devolve o conteúdo em `Made` e o `ProgrammerAnnouncer` envia com `create_file`. Só aceita o que foi pedido (`_making`).


- `ProgrammerTools` (WebApi oferece, Infrastructure define): `code_task`, `code_undo`, `code_save`, `code_apply`, `code_status`. `code_decide` e `code_answer` são `Hidden`: só `ProgrammerAnnouncer` as abre, com `ConversationAgent.Offer`, depois de contar um resultado.
- `ApprovalRequest.Choice`: confirmação com opções. O código reconhece a escolha (`Approval.Pick`) e a põe nos argumentos; na dúvida pergunta de novo uma vez.
- `ProgrammerBridge`: liga ajudante e telas pela chave. O aparelho a envia em `PairCompanion`; ela fica em `DeviceInfo.CompanionKey`, vai em `ToolContext` e nunca é transmitida. Sem a chave certa, `ITool.Refuse` barra antes da pergunta.
- `Programmers`: `ClaudeCli` e `AntigravityCli`, só leitura e edição, com regras de negação por caminho e sem chaves de API no ambiente. Para incluir outro, implemente `IProgrammerCli`.
- `JobRunner`: foto do projeto (`git write-tree` num índice à parte) → programador → restaura o que era proibido → `ProjectChecks` → até 2 correções → resultado. `data/ajudante/ultimo.json` guarda o último, para desfazer depois de reiniciar.
- `Updater`: marca a imagem atual como `sextafeira:anterior`, monta, sobe e volta se `/api/status` não responder.

Servidor → ajudante (com resposta): `start(CodeJob)`, `undo`, `save`, `apply`, `login(id)`, `computer(ComputerOrder)`, `make(MakeJob)`. Ajudante → servidor: `Hello`, `Made`, `Phase`, `Programmers`, `Changed`, `Finished`, `Notice`.

## Protocolo SignalR (`/hubs/assistant`)

Cliente → servidor: `Register(deviceId, name, kind)`, `SetMicState(bool)`, `SendUtterance(base64 PCM16 16 kHz)`, `SendText(text)`, `Interrupt()`, `PlaybackFinished()`, `NewConversation()`, `OpenConversation(id)`, `PairCompanion(key)`, `CodeAction("undo"|"save"|"apply"|"login:<id>")`.

Servidor → clientes: `state`, `transcript`, `assistantDelta`, `assistantAudio {turnId, seq, text, audio?, targetDeviceId}`, `tool`, `assistantDone`, `stopAudio`, `notice`, `devices`, `notForMe {turnId, text}`, `conversation {id, title, messages}`.

## HUD (`src/SextaFeira.Web`)

- `lib/voiceCapture.ts`: Silero VAD (`@ricky0123/vad-web`, arquivos servidos em `/vad/`, copiados pelo `vite.config.ts`); fim da frase após 500 ms de silêncio; envia `SpeechStarted` e trechos parciais (`SendPartial`) para a legenda ao vivo; mais exigente enquanto a assistente fala. Plano B: `lib/micCapture.ts` (detecção por volume).
- `lib/speaker.ts`: emenda os pedaços WAV do servidor com a Web Audio, sem intervalo. Sem áudio fica a legenda; voz do navegador é proibida (há teste).
- `hooks/useAssistant.ts`: conexão e estados. Falar por cima não corta o áudio no cliente: quem decide é o núcleo (`stopAudio`). `components/hud/BrainSetupCard.tsx`: aparece quando nenhum cérebro está disponível. `components/hud/SettingsPanel.tsx`: tudo configurável.

## Modelo local no processador

Medido num Ryzen 5 5625U sem placa de vídeo, com o Gemma 4 E2B: lê cerca de 150 a 180 tokens por segundo e escreve cerca de 14 com 6 threads (10 com 12, e disputa com a voz), então tudo gira em torno de **não ler duas vezes**:

- O começo do pedido precisa ser **idêntico byte a byte** entre as falas: prompt estático, ferramentas na mesma ordem, histórico que só cresce (`Conversation.Snapshot` corta em blocos de 12 mensagens, não a cada fala).
- O modelo só retoma a leitura de pontos salvos. `num_batch: 64` os deixa perto do fim e faz a leitura adiantada parar na hora quando a pessoa fala; `LLAMA_ARG_CTX_CHECKPOINTS` diz quantos ficam (6 MB cada). Eles só nascem no fim de cada leitura; por isso `PrefetchAsync` lê primeiro só as instruções (a âncora) e depois a conversa. Sem a âncora, abrir outra conversa ou cortar o começo dela custava 50 s; com ela, 4 s.
- `AssistantSessionService.PrefetchAsync` lê o próximo pedido logo depois de cada resposta e ao trocar de conversa. Para assim que alguém fala.
- `ITool.AnswersDirectly`: o resultado já é a resposta falada, sem segunda rodada. Só no modelo local.
- `KeepAlive` negativo: o modelo nunca sai da memória (cerca de 3,6 GB). Com 2 h, a primeira fala da manhã esperava a releitura inteira.
- `Intents` entende por código os pedidos do dia a dia (listas, lembretes, memória, e-mail, clima, contas, fatos) e já traz o resultado; o modelo só conta. Na dúvida devolve null e o modelo decide. Levou o 2B de 23 para 31 a 32 acertos em 33 na bateria. Busca vazia é respondida pelo código, porque o 2B inventava e-mails.
- `gemma4:e2b-voz` é o `e2b-it-qat` sem a parte de imagem e áudio: 1,3 GB a menos de memória.
- `stop: <nota`: o Gemma copiava a nota interna no fim da resposta, 2 a 5 s a mais por fala.
- `SmallTalk`: papo solto com personalidade e conversa de exemplo, escritas por um modelo grande e conferidas na bateria (ideia do OpenJarvis). Num modelo pequeno, os exemplos pesam mais do que as regras.
- Modelo pequeno anuncia e não faz ("vou checar"): `EndsInPromise` cobra uma vez.

## Aprendizado com o uso

Vetor da frase (EmbeddingGemma, ~30 ms) → regressão logística (`SoftmaxClassifier`, treina em menos de 1 s) → assunto. Um segundo classificador diz de que tarefa uma regra fala.

- **Dados:** `Learning/exemplos.txt` (linhas com `?` são a prova e nunca treinam; `proibe:email` anota do que a regra fala) + `data/learning.json`.
- **Ordem:** `Intents`/`QuickCommands` primeiro (exatos e instantâneos), depois o classificador; abaixo de 0,5 valem as regras antigas de `SmallTalk`. Sem o modelo de vetores, tudo segue sem aprender.
- **Exemplo do uso:** entra quando a fala seguinte não repete nem reclama. Peso 1 se o código reconheceu ou a pessoa elogiou, 0,5 se foi escolha do modelo.
- **Trava (`RetrainAsync`):** compara com o modelo original, não com o último, para perdas pequenas não se acumularem: no máximo uma frase a menos na prova e erro médio até 3% maior.
- **`needs` no agente:** a pessoa pediu clima, e-mail ou agenda e o modelo respondeu sem buscar: a resposta não é falada e a busca é feita. Antes, ele inventou uma temperatura. Em perguntas gerais, só pesquisa se ele ia dizer "não sei".
- **Medir:** `dotnet run -c Release --project tests/SextaFeira.Evals -- --learner`.
- Orientação nova nunca vai nas instruções fixas: invalidava a leitura e a resposta seguinte levava 20 s.

**Avaliação:** `tests/SextaFeira.Evals` usa o agente, o prompt e as definições reais com respostas inventadas; nada da pessoa é tocado. Rode depois de mexer em prompt, guia, ferramenta ou modelo.

## Como estender

- **Novo guia:** um arquivo curto em `Agent/Skills`. Cada 100 palavras custam uns 4 s na leitura inicial.

- **Nova ferramenta:** adicione um `FunctionTool` em `BuiltinTools.Create` (nome, descrição curta, JSON Schema, handler). Descrições curtas ajudam modelos locais pequenos.
- **Nova engine:** implemente `IChatEngine` e registre em `Program.cs`; adicione a configuração em `AssistantSettings`.
- **Voz:** só existe a Erinome, por decisão do usuário. Não adicione voz reserva nem opção de escolha: foi daí que veio, mais de uma vez, o sotaque de Portugal. Trocar de voz é trocar a `ErinomeVoice`, com o "ok" do usuário depois de ouvir amostras.

## Fluidez da conversa

- **Especulação segura:** o turno começa na primeira pausa, mas a voz e as ferramentas passam por `WaitWhileTalkingAsync`: enquanto a pessoa fala, nada sai. `Turn.Acted` só vira verdadeiro quando o primeiro áudio é enviado ou uma ferramenta vai rodar; antes disso, uma nova fala é juntada ao pedido. `EndOfTurn` dá 2,2 s extras a frases que ficaram no ar.
- **Troca de modelo:** `Engines/BrainSelector` (tela: `GET`/`PUT /api/brain`; voz: `switch_brain`) testa o modelo com `TryModelAsync` antes de salvar. Recusas que duram ficam em `UnavailableModels` (memória, até a cota voltar) e a tela as separa. `settingsChanged` avisa os aparelhos. Cota diária esgotada tira o modelo da frente da fila por 1 hora.
- **Corrida de modelos:** `OpenAiCompatibleEngine.ConnectAsync` dispara o reserva se o primeiro não começar em 1,3 s; vence quem responder antes.
- **Eco:** fala gravada por cima da voz dela só é aceita com o nome, ou se for de quem está conversando, tiver 3+ palavras e não lembrar o que ela disse.
- **Testado e descartado:** Smart Turn v3.2 (fim de turno por áudio) confundiu 83% das pausas no meio da frase com o fim, em gravações do FLEURS; Kokoro int8 é mais lento que o original na CPU; Chatterbox é só voz e pede GPU.
