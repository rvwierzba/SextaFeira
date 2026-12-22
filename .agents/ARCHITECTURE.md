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
  - `ToolSelector`: quais ferramentas entram no turno. `code_*` só quando o USUÁRIO fala do código (nunca por texto vindo da web), e só o que foi oferecido pode ser executado.
  - `SystemPromptBuilder`: prompt **estático** (persona + regras, cacheável) + **nota de contexto** (hora, dispositivo, memórias) anexada só à última fala do usuário.
  - `SentenceSplitter`, `SpeechText` (remove markdown), `WakeWord` (fonética + tolerância a 1 letra só no nome completo).
  - `Approval`: ação sensível (`ITool.RequiresApproval`) não roda na hora. O código, não o modelo, escreve a pergunta, reconhece o "sim" e executa exatamente os argumentos mostrados. Só vale a fala seguinte (`PendingAction.Mark` = tamanho do histórico). Ferramenta MCP sem `readOnlyHint` é sempre sensível: os outros rótulos não são confiáveis.
  - `ToolRegistry` (embutidas + MCP; `code_*` somem se `SelfCode.Enabled=false`), `EngineRouter` (fila de cérebros: `auto` = Groq → Gemini → Ollama, sem serviços pagos; quem falha vai para o fim da fila por 30 a 120 s).
- **Infrastructure**
  - `Engines/OllamaEngine` (`/api/chat` NDJSON + tools; recupera tool call escrita como texto JSON; embeddings na CPU), `OpenAiCompatibleEngine` (`GroqEngine`, `GeminiEngine`, `OpenAiEngine`; o Gemini 3 exige devolver o `thought_signature`, guardado em `ToolCall.ExtraJson`), `AnthropicEngine` (SDK oficial `Anthropic`, beta messages, streaming, blocos de raciocínio guardados em `EngineState`).
  - `Mcp/McpManager`: lê `data/mcp.json`, conecta stdio/HTTP (SDK `ModelContextProtocol`), OAuth com callback em `/oauth/callback` do próprio servidor (por isso funciona no Docker) e tokens em `data/mcp-tokens`. Ao ligar, nunca abre login sozinho.
  - `Mcp/ServiceCatalog` (receitas de Gmail, Agenda, Notion, GitHub), `ConnectionStore` (`data/connections.json`), `ConnectionService` (`connect_service` + `/api/connections`), `GoogleLoginHandler` (contorna dois desvios do login do Google). Todo serviço do Google PRECISA de `Scopes`: sem isso a biblioteca pede todas as permissões. `ServiceUrls:{id}` troca o endereço em testes.
  - `Voice/ParakeetSpeechToText` (padrão, sherpa-onnx na CPU; cai para o Whisper se não carregar), `Voice/LocalTextToSpeech` (sherpa-onnx: Supertonic/Piper/Kokoro, WAV), `Voice/ModelPackage` (baixa e extrai modelos em `data/models`), `Voice/WhisperSpeechToText` (Whisper.net, Vulkan → CPU, contexto de áudio por faixa de duração), `Voice/CloudTranscriber` (segunda transcrição opcional na Groq, só de falas já aceitas).
  - `Storage/JsonSettingsStore`, `Storage/FileMemoryStore` (JSON + cosseno sobre embeddings do Ollama).
  - `Storage/FileConversationStore`, `Storage/ReminderStore` (lembretes e listas).
  - `Tools/PublicOnlyHandler`: cliente HTTP que recusa IPs da rede local (SSRF). Use-o em toda ferramenta que receba URL do modelo.
  - `Tools/BuiltinTools`, `Tools/PersonalTools` (timers, lembretes, listas), `Tools/ComputerTools` (programas, mídia, estado), `Tools/CodeTools` (presos à raiz do repositório; `data/` e `.git` protegidos; build com `--artifacts-path` para não colidir com o processo em execução; `restart_myself` sai com código 42 e o `start.ps1` reinicia).
- **WebApi**
  - `Realtime/AssistantHub` + `AssistantSessionService`: dispositivos, fala → STT → `ConversationGate` → turno. Um turno por vez: o novo cancela o anterior e espera ele se desfazer antes de mexer no histórico. `AnnounceAsync` fala por iniciativa própria.
  - `Controllers/SystemController`: `/api/status`, `/api/settings` (chaves mascaradas), `/api/engines/{id}/test`, `/api/conversations`, `/api/mcp/config`, `/api/memory`.
  - `Hosting/LocalAccessMiddleware` (host conhecido, mesma origem, administração só local), `Hosting/ReminderWorker` (avisa lembretes vencidos).
  - `Hosting/LanCertificate` (HTTPS autoassinado com os IPs da rede), `EngineWarmupService` (carrega o LLM local depois do Whisper, se ele for o primeiro da fila).

## Protocolo SignalR (`/hubs/assistant`)

Cliente → servidor: `Register(deviceId, name, kind)`, `SetMicState(bool)`, `SendUtterance(base64 PCM16 16 kHz)`, `SendText(text)`, `Interrupt()`, `PlaybackFinished()`, `NewConversation()`, `OpenConversation(id)`.

Servidor → clientes: `state`, `transcript`, `assistantDelta`, `assistantAudio {turnId, seq, text, audio?, targetDeviceId}`, `tool`, `assistantDone`, `stopAudio`, `notice`, `devices`, `notForMe {turnId, text}`, `conversation {id, title, messages}`.

## HUD (`src/SextaFeira.Web`)

- `lib/voiceCapture.ts`: Silero VAD (`@ricky0123/vad-web`, arquivos servidos em `/vad/`, copiados pelo `vite.config.ts`); fim da frase após 500 ms de silêncio; envia `SpeechStarted` e trechos parciais (`SendPartial`) para a legenda ao vivo; mais exigente enquanto a assistente fala. Plano B: `lib/micCapture.ts` (detecção por volume).
- `lib/speaker.ts`: fila ordenada de frases; WAV do servidor se houver, senão `speechSynthesis` com a voz preferida.
- `hooks/useAssistant.ts`: conexão e estados. Falar por cima não corta o áudio no cliente: quem decide é o núcleo (`stopAudio`). `components/hud/BrainSetupCard.tsx`: aparece quando nenhum cérebro está disponível. `components/hud/SettingsPanel.tsx`: tudo configurável.

## Como estender

- **Nova ferramenta:** adicione um `FunctionTool` em `BuiltinTools.Create` (nome, descrição curta, JSON Schema, handler). Descrições curtas ajudam modelos locais pequenos.
- **Nova engine:** implemente `IChatEngine` e registre em `Program.cs`; adicione a configuração em `AssistantSettings`.
- **TTS no servidor:** implemente `ITextToSpeech` retornando WAV e troque o registro de `LocalTextToSpeech`.

## Fluidez da conversa

- **Especulação segura:** o turno começa na primeira pausa, mas a voz e as ferramentas passam por `WaitWhileTalkingAsync`: enquanto a pessoa fala, nada sai. `Turn.Acted` só vira verdadeiro quando o primeiro áudio é enviado ou uma ferramenta vai rodar; antes disso, uma nova fala é juntada ao pedido. `EndOfTurn` dá 2,2 s extras a frases que ficaram no ar.
- **Troca de modelo:** `Engines/BrainSelector` (tela: `GET`/`PUT /api/brain`; voz: `switch_brain`) testa o modelo com `TryModelAsync` antes de salvar. Recusas que duram ficam em `UnavailableModels` (memória, até a cota voltar) e a tela as separa. `settingsChanged` avisa os aparelhos. Cota diária esgotada tira o modelo da frente da fila por 1 hora.
- **Corrida de modelos:** `OpenAiCompatibleEngine.ConnectAsync` dispara o reserva se o primeiro não começar em 1,3 s; vence quem responder antes.
- **Eco:** fala gravada por cima da voz dela só é aceita com o nome, ou se for de quem está conversando, tiver 3+ palavras e não lembrar o que ela disse.
- **Testado e descartado:** Smart Turn v3.2 (fim de turno por áudio) confundiu 83% das pausas no meio da frase com o fim, em gravações do FLEURS; Kokoro int8 é mais lento que o original na CPU; Chatterbox é só voz e pede GPU.
