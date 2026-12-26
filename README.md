# Sexta-Feira

Assistente pessoal por voz, inspirada na F.R.I.D.A.Y. dos filmes do Homem de Ferro. O ouvido é **local** (Parakeet, na CPU) e o cérebro é **gratuito**: um modelo local (Gemma 4 E2B, no Ollama), que funciona sem chave e sem internet, ou Groq e Gemini, com troca automática quando um atinge o limite. Também aceita Claude e ChatGPT, entra nos seus serviços (Google, Spotify, LinkedIn, Notion, GitHub) com um botão, abre sites e programas, pesquisa e escreve documentos, gera imagens, edita o próprio código e escuta pelo microfone de **qualquer dispositivo da sua rede**.

## Como funciona

```
 Celular / tablet / PC (navegador)                 Computador principal
 ┌──────────────────────────────┐   SignalR    ┌────────────────────────────────────────┐
 │ Microfone → VAD → PCM 16 kHz │ ───────────▶ │ Parakeet local (CPU) → palavra de       │
 │                              │              │ ativação → agente (loop de ferramentas) │
 │ Alto-falante ◀── voz WAV ◀───│ ◀─────────── │ ← LLM em streaming: Ollama | Claude |   │
 │ HUD 3D + legendas            │              │   ChatGPT | Gemini  + MCP + memória      │
 └──────────────────────────────┘              └────────────────────────────────────────┘
```

1. Uma rede neural no navegador (Silero VAD) separa voz de barulho e manda só a fala (PCM 16 kHz) para o núcleo.
2. O Parakeet transcreve localmente (enquanto você fala, a legenda já aparece) e o núcleo decide se a fala é com ela (veja [Como ela sabe que é com ela](#como-ela-sabe-que-é-com-ela)).
3. O agente conversa com o LLM em streaming, executa ferramentas de verdade (clima, busca, memória, MCP, código), devolve os resultados ao modelo e repete até ter a resposta.
4. Cada frase pronta já é falada no aparelho que perguntou, sem esperar o fim da resposta. Para interromper, diga "para" ou "Sexta-Feira, ...".

## Instalar

Precisa de **Docker** e do **.NET 10 SDK**. O instalador confere os dois, sobe tudo, baixa os modelos (4,5 GB, uma vez só) e abre o [ajudante](#ajudante-o-seu-computador-por-voz). Pode rodar de novo quando quiser, inclusive para atualizar: ele não apaga nada.

```powershell
git clone https://github.com/rvwierzba/SextaFeira.git
cd SextaFeira
powershell -ExecutionPolicy Bypass -File ./instalar.ps1   # Windows
```

```bash
./instalar.sh        # Linux e macOS (--sem-ajudante para um servidor sem tela)
```

### Formatou o computador?

1. **Antes:** clique em **SERVIÇOS → Cópia de segurança**, escolha uma senha e guarde o arquivo fora do computador (Drive, pen drive). Sem ele não há como recuperar.
2. **Depois:** clone, rode o instalador e, na mesma janela, clique em **Restaurar uma cópia**.

Voltam as contas conectadas, a memória, as conversas, as regras e as configurações. O arquivo é cifrado com a sua senha (AES-256); **se você esquecer a senha, ninguém recupera**. Um serviço ainda pode pedir login de novo se o acesso tiver vencido. As contas do Claude e do Gemini usadas pelo ajudante não vão na cópia: entre nelas outra vez.

### Outras pessoas

Cada pessoa instala no próprio computador e entra com as próprias contas: dados, acessos e memória ficam separados porque cada instalação tem os seus. Duas pessoas na mesma instalação dividem tudo.

### Sem Docker

Precisa de **.NET 10 SDK** e **Node.js**.

```powershell
./start.ps1      # Windows (no Linux/macOS: ./start.sh)
```

O HUD abre sozinho. Na primeira vez ele pede um cérebro. Escolha um:

- **Groq:** crie uma chave grátis em [console.groq.com/keys](https://console.groq.com/keys) e cole no cartão. Usar os dois juntos soma os limites.
- **Gemma, do Google (recomendado):** é o modelo mais capaz dos gratuitos daqui. Crie uma chave em [aistudio.google.com/apikey](https://aistudio.google.com/apikey), em um **projeto novo, sem faturamento**, e cole no cartão. A chave só é guardada se o Gemma responder com ela. Num projeto com faturamento, quando o saldo acaba o Google [para tudo](https://aistudio.google.com/docs/billing), até o que é grátis. Para usar no aplicativo, não cole de novo: na web, abra **Configurações**, clique em **Levar para o celular** e leia o código com o aplicativo.
- **100% local:** instale o [Ollama](https://ollama.com) e rode `ollama pull gemma4:e2b-it-qat` (4,3 GB) e escolha esse modelo em **Configurações**. No Docker, veja [abaixo](#docker). Para ela aprender com o uso, rode também `ollama pull embeddinggemma:300m-qat-q4_0` (239 MB); ele também melhora a busca na memória.

Depois clique em **Ligar microfone** e diga *"Sexta-Feira, como está o tempo?"*.

Na primeira execução o núcleo baixa o reconhecimento de voz (Parakeet do Brasil, 673 MB) e a voz (Erinome, 403 MB) para `data/models`. Depois, sem atrapalhar a conversa, as outras línguas (800 MB). O andamento aparece no status; depois disso, a voz funciona sem internet.

### Outros dispositivos (celular, tablet, outro PC)

O terminal mostra os endereços da rede, por exemplo `https://192.168.1.100:5001`. Abra no aparelho, aceite o aviso de certificado autoassinado ("Avançado → Continuar") e ligue o microfone. É o HTTPS que permite ao navegador liberar o microfone fora do `localhost`. Para usar só no PC: `./start.ps1 -LocalOnly` (ou `./start.sh --local-only`).

Todos os aparelhos compartilham a mesma conversa; quem pergunta é quem ouve a resposta.

## Plataformas

A Sexta-Feira tem duas partes:

- **Núcleo** (servidor .NET 10 + Whisper, e Ollama se quiser): roda em **Windows, Linux e macOS** (x64 e ARM, inclusive Apple Silicon e Raspberry Pi 5), ou em **Docker**. Fica num computador da casa: PC, Mac, mini PC, NAS ou servidor.
- **Dispositivos** (HUD no navegador): qualquer aparelho com navegador moderno, ou seja **Android, iPhone/iPad, Windows, macOS, Linux**, TV ou tablet. Eles só capturam o áudio e falam a resposta; o pesado roda no núcleo.

O **aplicativo Android** não precisa do núcleo e instala do Android 11 em diante. Os testes automáticos rodam no 16; no 17, foi usado num celular de verdade. O ouvido do Google exige o 13; nos anteriores, ela usa o ouvido dela.

| Como rodar o núcleo | Comando | Reconhecimento de voz |
|---|---|---|
| Windows | `./start.ps1` | GPU (Vulkan) ou CPU |
| Linux | `./start.sh` | GPU (Vulkan) ou CPU |
| macOS | `./start.sh` | CPU (Apple Silicon é rápido o suficiente para `small`) |
| Docker (Linux/servidor) | `docker compose up -d` | CPU |

### Docker

```bash
docker compose up -d                                              # usa o Ollama do host (porta 11434)
PUBLIC_HOSTS=192.168.1.50 docker compose up -d                    # IP/nome do servidor na rede, para o HTTPS
```

O [instalador](#instalar) já faz o que segue. À mão, para o Ollama subir junto, crie um `.env` na raiz (modelo em `.env.example`) com `COMPOSE_PROFILES=ollama` e `OLLAMA_URL=http://ollama:11434`, rode `docker compose up -d` e baixe os modelos uma vez (4,3 GB do cérebro e 239 MB do aprendizado) com o comando abaixo, que também tira do cérebro a parte de imagem e áudio, sem uso aqui, e economiza 1 GB de memória. Ele usa até 7 GB de memória (`OLLAMA_MEMORY`).

```bash
docker exec sextafeira-ollama sh -c "ollama pull gemma4:e2b-it-qat && ollama show --modelfile gemma4:e2b-it-qat | awk '/^FROM / && n++ {next} 1' > /tmp/voz && ollama create gemma4:e2b-voz -f /tmp/voz && ollama pull embeddinggemma:300m-qat-q4_0"
```

Variáveis úteis: `GROQ_API_KEY`, `GEMINI_API_KEY`, `ALLOW_REMOTE_ADMIN`, `OLLAMA_URL`, `OLLAMA_MODEL`, `WHISPER_MODEL` (o tamanho do Whisper, que só entra se o Parakeet não carregar), `PUBLIC_HOSTS`, `TZ`. Os dados ficam no volume `sextafeira-data`. O container não enxerga o seu computador: para ela mexer nele, abra o [ajudante](#ajudante-o-seu-computador-por-voz).

**Do Docker para o Windows:** `./start.ps1 -FromDocker` (uma vez só) para o container e traz chaves, memória, conversas e modelos para `data/`. O que já havia em `data/` vai para uma pasta `backup-...`, e o volume do Docker fica intacto. Para voltar: feche o terminal dela e rode `docker compose up -d`.

Se o Ollama do host só escuta em `127.0.0.1`, o container não o alcança: inicie-o com `OLLAMA_HOST=0.0.0.0`.

## Cérebro (LLM)

O modo padrão é **Automático**: tenta Groq, depois o Gemma do Google, depois o modelo local, pulando os que não têm chave. Se um falhar ou atingir o limite, o próximo assume no mesmo pedido. Serviços pagos nunca entram no automático; só se você os escolher.

| Engine | Custo | Modelo padrão | Observações |
|---|---|---|---|
| Groq | grátis | `openai/gpt-oss-120b` | muito rápida; em dez/2026, cerca de 100 pedidos por dia e 8 mil tokens por minuto |
| Gemma (Google) | grátis | `gemma-4-26b-a4b-it`, o mais leve dos hospedados; a reserva é o `gemma-4-31b-it` | [sem plano pago](https://aistudio.google.com/docs/pricing); o Google pode guardar o texto para melhorar os produtos dele. O limite aparece em [aistudio.google.com/rate-limit](https://aistudio.google.com/rate-limit) |
| Ollama | grátis, local | `gemma4:e2b-voz` | nada sai do computador; precisa de modelo com *tool calling* |
| Claude | pago | `claude-opus-5-5` | chave nas configurações, ou o perfil do `ant auth login` |
| ChatGPT | pago | `gpt-4o-mini` | chave da OpenAI |

**Trocar de modelo:** pelo seletor no topo da tela ou por voz. O modelo novo é testado antes; se não responder, ela continua no atual e diz o motivo. Os modelos Gemini também aparecem na lista, mas a cota grátis é menor (20 pedidos por dia no 3.8 Flash, medido em 21/12/2026). Serviços pagos só são escolhidos nas configurações.

**Abrir sites:** quando ela não conhece um site, manda só o nome dele ao Wikidata, para achar o endereço oficial.

**O que vai para a nuvem** com Groq ou Gemma: o texto da conversa, as memórias relevantes e os resultados das ferramentas. Na web, o áudio fica no computador. No aplicativo, o som das falas vai para o reconhecimento do Google, a não ser que você toque em **Ouvir só no celular**. Os limites gratuitos mudam; confira na página de cada serviço. E-mails, agenda e o resto dos serviços conectados não vão para o Google: o próprio código conta o que achou, na hora, e a nuvem recebe a conversa sem essa parte. Na web, pedidos que exigem entender o texto ("resume", "o que ela quer?", "remarca") ficam com o modelo local, que demora mais.

As chaves também podem vir das variáveis `GROQ_API_KEY`, `GEMINI_API_KEY`, `OPENAI_API_KEY` e `ANTHROPIC_API_KEY`.

**Modelo local:** o padrão é o Gemma 4 E2B, o que conversa melhor em português entre os que ficaram rápidos o bastante para conversar por voz num computador sem placa de vídeo. Medido num Ryzen 5 5625U: conversa começa a responder em 1 a 2 s; clima, pesquisa e e-mail, de 3 a 9 s. Hora, timer, listas, lembretes e contas são instantâneos, porque o código os entende sem o modelo. Ao ligar, ela leva cerca de 1 minuto lendo as instruções. Limites: erra fatos e não serve para programar. Troque em **Configurações**.

## Aprender com o uso

Um segundo modelo, pequeno, entende o sentido de cada fala (uns 30 ms no processador) e um classificador treinado neste computador decide do que ela trata. Não há palavra-chave a decorar.

- **Pedido atendido vira exemplo.** Se você seguir a conversa sem reclamar, ela aprende que aquela frase queria dizer aquilo. "Não era isso" descarta o exemplo e, quando você explica, ensina o certo. O treino leva segundos e roda quando ninguém está falando.
- **Ela aprende a trabalhar melhor.** Cada pedido resolvido deixa guardado o caminho que funcionou. Se ela erra e você corrige ("não, pesquisa a cotação do dólar"), a frase original passa a levar ao caminho certo, inclusive dita de outro jeito, e na vez seguinte ela nem espera o modelo decidir. O que falha ou fica sem uso é esquecido.
- **Orientações:** "fala mais curto", "quando eu perguntar do tempo, só a temperatura". Ela guarda e segue nas próximas conversas; as de um assunto só entram nele.
- **Proibições:** "nunca mexa na pasta Contratos", "não leia meus e-mails". Ela repete o que entendeu, espera o "sim", e a partir daí quem impede é o código. "Pode voltar a..." desfaz, também com "sim".
- **Conferir:** "quais regras eu te passei?".
- **Pesquisa na tela:** "pesquisa hotéis em Gramado no Google". O Google abre com a busca enquanto ela lê e conta o que achou. No computador com o [ajudante](#ajudante-o-seu-computador-por-voz) abre sozinho; sem ele, o navegador pode pedir para liberar pop-ups.
- **Onde você está:** na primeira previsão do tempo sem cidade, um cartão pede para usar a sua localização. No celular ela costuma ser precisa; num computador, depende das redes Wi-Fi por perto. Também dá para dizer "eu moro em Itajaí". Sem nenhum dos dois, sobra o provedor de internet, que erra a cidade.
- **Para depois:** "pesquisa sobre X e me avisa". Ela pesquisa enquanto vocês conversam e conta em voz alta (até 5 na fila).
- **Conversa longa:** o que sai da memória do modelo fica num resumo, em vez de ser esquecido.

Uma versão nova só entra se passar numa prova fixa de 94 frases, contra o modelo original: no máximo um acerto a menos. Medido: o classificador acerta 87 das 94; com 10 exemplos do jeito de falar de uma pessoa, frases novas dela foram de 3 para 6 acertos em 10. Ela aprende o que você quer e como prefere; não fica mais inteligente em assuntos gerais. Tudo fica em `data/learning.json`, `data/experiences.json` e `data/rules.json`, só neste computador.

Medido com seis apelidos inventados, corrigidos uma vez: sem essa memória, os dois modelos acertam no máximo 1 de 6 depois; com ela, o Gemma acerta 5 ou 6 e o modelo escolhido para o celular, 6. É um teste pequeno; os detalhes estão em [ARCHITECTURE.md](.agents/ARCHITECTURE.md).

**Fala solta:** não precisa decorar comando. "Bota um Tim Maia pra gente dançar" ou "tá alto demais isso aí" são entendidos por um modelo pequeno, treinado só para transformar fala em ação. Vem com o programa, roda no próprio aparelho e não gasta a cota do Gemma. Quando ele não tem certeza, quem decide é o Gemma.

## Serviços

Clique em **SERVIÇOS**, no topo, ou diga "conecta o Spotify". Você clica em **Entrar**, faz o login no site do próprio serviço e autoriza. Uma vez só: o acesso fica guardado e se renova. Ela nunca vê a sua senha.

| Serviço | O que ela faz | Permissão pedida |
|---|---|---|
| Google | lê o Gmail, vê e marca na Agenda, acha, lê e guarda arquivos no Drive e no Google Docs | Gmail e Drive só leitura, mais os arquivos que ela mesma criar; eventos da Agenda |
| Spotify | miniplayer com capa, andamento, pausa, troca de música e volume, no toque. Por voz, veja [Música](#música) | ver e controlar a reprodução |
| LinkedIn | publica no seu perfil, sempre com o seu "sim" | publicar; o LinkedIn não libera ler mensagens nem o feed |
| Notion | busca, lê e cria páginas | definida pelo Notion |
| GitHub | vê repositórios, issues e pull requests; no celular, leva os [pedidos de mudança no código dela](#pedir-do-celular) | a do token que você criar |
| Painel de automações | conta as vagas, os posts e as casas que as suas automações acharam, e faz o que os botões do painel fazem | a do token do painel |
| Gemini e Claude | pesquisam, escrevem documentos e programam; o Gemini gera imagens | a sua conta, pelo [ajudante](#ajudante-o-seu-computador-por-voz) |

**O registro, uma vez por instalação.** Google, Spotify e LinkedIn só mostram a tela de autorização para um aplicativo registrado no site deles. A janela traz o passo a passo e o link, e quem instala faz isso uma vez. Para entregar pronto a outra pessoa, preencha `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET`, `SPOTIFY_CLIENT_ID`, `LINKEDIN_CLIENT_ID` e `LINKEDIN_CLIENT_SECRET` no `.env`: ela só clica em Entrar.

| Limite do próprio serviço (dez/2026) | |
|---|---|
| Google | o registro do modo pessoal vale só para a conta que o criou; cada pessoa cria o seu ([regras](https://support.google.com/cloud/answer/15549945)) |
| Spotify | o dono do registro precisa ser Premium; até 5 pessoas além dele ([regras](https://developer.spotify.com/documentation/web-api/concepts/access-tiers)); novo login a cada 180 dias ([regras](https://developer.spotify.com/documentation/web-api/tutorials/code-pkce-flow)) |
| LinkedIn | novo login a cada 60 dias ([regras](https://learn.microsoft.com/en-us/linkedin/shared/authentication/authorization-code-flow)) |

**Sem conectar também funciona, em parte:** a [música](#música) toca pelo player web do Spotify, e ela abre o LinkedIn com o texto pronto para você publicar.

O login precisa ser feito no computador onde ela roda. As chaves ficam cifradas em `data/connections.json` e `data/mcp-tokens`, e não passam pelo modelo de IA. **Nunca dite chaves nem senhas.**

O que você lê por ela (e-mails, agenda) não vai para o Gemma do Google: quem conta é o código e, na web, quem resume ou explica é o modelo local. Com Groq, Claude ou ChatGPT, vai para o modelo em uso.

**Textos de outras pessoas** (e-mail, página, busca) podem trazer ordens escondidas. Depois de ler um, qualquer ação na mesma fala pede o seu "sim". Detalhes em [.agents/SECURITY.md](.agents/SECURITY.md).

### Painel de automações

Para quem usa a [central de automações](https://github.com/rvwierzba/central-automacoes). No painel, abra **Configurar API** e toque em **Copiar link p/ celular**; cole esse link em **Serviços → Painel de automações**. Uma vez basta, e o QR code leva para o aplicativo.

| Diga | O que acontece |
|---|---|
| "o que tem de novo no painel?", "tem vaga nova?" | conta o que está pendente |
| "me fala mais da segunda", "abre a primeira" | detalhes, ou o link na tela |
| "descarta a segunda", "marca a casa 1 como visitada", "volta para pendente" | muda a situação, como os botões do painel |
| "envia o e-mail da primeira", "publica o primeiro post" | mostra o texto e só sai com o seu "sim". Sem o LinkedIn conectado, abre a página dele com o texto pronto |
| "como funciona a automação de vagas?" | explica pelo README do painel, relido do GitHub: mudou lá, ela acompanha |
| "abre o painel das automações" | abre o site do painel |

Quem conta é o código: o conteúdo do painel não vai para o modelo de IA na nuvem.

**No aplicativo Android:** em **Serviços → Trazer do computador**, aponte a câmera para o QR code que o computador mostra em **Configurações → Levar para o celular**. A chave do Gemma, o Google e o GitHub já entram conectados. O acesso do Spotify muda a cada uso, então ele e o LinkedIn pedem um toque em **Entrar**. O QR code vale por 60 segundos na tela e dá acesso às suas contas: não o fotografe. Desconectar o Google no computador desconecta também o celular.

**Confirmação:** em serviços conectados, só leitura roda direto. Enviar, publicar, mudar ou apagar aparece por inteiro na tela e espera o seu "sim" na fala seguinte. "Sim, mas troca o assunto" não executa. A exceção é guardar no Drive um documento que você acabou de pedir para guardar lá.

### Outros servidores MCP

Edite em **Configurações → Serviços** (ou `data/mcp.json`). O formato é o mesmo do Claude Desktop, Cursor e VS Code:

```jsonc
{
  "mcpServers": {
    "arquivos": { "command": "npx", "args": ["-y", "@modelcontextprotocol/server-filesystem", "C:\\Users\\voce\\Documents"] },
    "github":   { "url": "https://api.githubcopilot.com/mcp/" }
  }
}
```

- Servidores **locais** (`command`) rodam como processos filhos.
- Servidores **remotos** (`url`) com OAuth mostram um link de login uma vez; o token fica salvo em `data/mcp-tokens`. É assim que dá para conectar contas sem chave de API, quando o serviço oferece um servidor MCP remoto.
- As ferramentas aparecem para a assistente como `servidor__ferramenta`.

## Ferramentas embutidas

| Ferramenta | O que faz |
|---|---|
| `get_weather` | clima e previsão (Open-Meteo, sem chave) |
| `web_search` / `read_webpage` | Wikipédia + Google Notícias (RSS); opcionalmente seu SearXNG (`SearxngUrl`) |
| `remember` / `forget` | memória de longo prazo local; as memórias relevantes entram sozinhas no contexto |
| `switch_brain` | diz ou troca o modelo de IA ("troca para o 3.1 flash lite", "usa o modelo local") |
| `connect_service` | abre a janela para entrar num serviço, ou diz quais estão conectados |
| `set_timer`, `set_reminder`, `list_reminders`, `cancel_reminder` | timers e lembretes; ela avisa em voz alta na hora, mesmo depois de reiniciar |
| `manage_list` | listas de compras, tarefas etc. |
| `system_status` | bateria, memória e disco |
| `open_on_computer`, `make_folder`, `play_music`, `media_control`, `list_skills` | sites, programas, pastas, música e volume, pelo ajudante; no aplicativo, quem faz é o próprio celular |
| `page_do`, `page_confirm`, `pagina__ler`, `page_summary` | operam a [janela de navegador](#janela-de-navegador), só com uma página aberta |
| `create_document`, `create_image` | pesquisa e escreve um arquivo, ou gera uma imagem, pelo ajudante |
| `linkedin_post` | publica no LinkedIn, com o seu "sim" |
| `painel__itens`, `painel__item`, `painel__sobre`, `painel__abrir` | o [painel de automações](#painel-de-automações) por voz |
| `code_task`, `code_undo`, `code_save`, `code_apply`, `code_status` | **pede código ao Claude ou ao Antigravity** pelo [ajudante](#ajudante-o-seu-computador-por-voz) |
| demais `code_*`, `restart_myself` | **autoprogramação** sem o ajudante, só fora do Docker: lê, busca, edita e compila o próprio código, desfaz mudanças e reinicia. Commit e desfazer pedem o seu "sim". Só ficam disponíveis quando você fala do código. |

## Ajudante: o seu computador por voz

Dentro do Docker ela não alcança o seu computador. O ajudante é um programa pequeno que roda fora dele e faz a ponte. Ele abre sites e programas, cria pastas e arquivos, e chama o **Claude Code** ou o **Gemini** (pelo Antigravity) com a sua conta, sem chave de API paga; o uso conta no plano dela.

```powershell
./ajudante.ps1               # Windows
./ajudante.ps1 -ComWindows   # abre sozinho, minimizado, ao entrar no Windows (-SemWindows desfaz)
./ajudante.ps1 -Parear       # libera outro navegador ou aparelho
```

```bash
./ajudante.sh                # Linux e macOS (--parear libera outro aparelho)
```

| Diga | O que acontece |
|---|---|
| "abre o YouTube", "abre a calculadora", "abre o site do MSN Brasil" | abre o site ou programa; se não tem certeza do endereço, abre a busca |
| "procura receita de bolo no YouTube", "como eu chego em Joinville" | abre já no resultado ou no caminho |
| "toca Legião Urbana", "pula essa música", "abaixa o som" | música e volume |
| "cria uma pasta chamada Viagem na área de trabalho" | cria a pasta |
| "pesquisa sobre energia solar e me faz um PDF" | pesquisa na internet, escreve com as fontes e salva. Leva um ou dois minutos, e ela avisa |
| "faz uma planilha com... e salva no meu Google Drive" | vira um Google Docs ou Planilhas na sua conta |
| "gera uma imagem de um farol ao pôr do sol" | gera com o Gemini, em cerca de um minuto |
| "abre o documento" | abre o último que ela criou |
| "quais são as minhas skills?" | lista as que você instalou |

- **Formatos:** Word, PDF, Excel, CSV, Markdown, HTML e texto. Sem dizer o formato, sai em Word. O PDF usa o Edge ou o Chrome instalado.
- **Onde fica:** pasta `Sexta-feira`, em Documentos, ou onde você disser. Um arquivo existente nunca é sobrescrito.
- **Quem escreve:** o Claude, ou o Gemini se você disser "com o Gemini".
- **Skills:** as de `~/.claude/skills` vão numa cópia para quem escreve ou programa, que decide quais usar.
- **Confira os fatos.** O texto é de um modelo de IA; as fontes ficam no fim do documento.

### Mudar o código dela

O modelo local conversa bem, mas não programa bem. Para isso ela chama o Claude Code ou o Antigravity e pergunta qual você quer usar. **Precisa de:** Git, .NET 10 SDK, Node.js e pelo menos um dos dois, com a sua conta já conectada.

Deixe a janela aberta. Na primeira vez ele abre o navegador já liberado. Depois é só falar:

1. "No código da sua tela, coloca um botão para copiar a conversa." Ela pergunta: "o Claude ou o Antigravity?" Se você já disser o nome, ela só confirma.
2. Ele trabalha enquanto vocês continuam conversando. O ajudante compila, roda os testes e, se algo falhar, devolve o erro para ele corrigir até duas vezes. "Para a mudança no código" interrompe na hora e deixa tudo como estava.
3. Ela conta o que mudou e mostra os arquivos na tela. Você escolhe **aplicar** (monta e troca a versão no Docker; se a nova não abrir, a anterior volta), **salvar no GitHub** (só os arquivos mexidos por ele, na branch atual) ou **desfazer**.

#### Pedir do celular

O aplicativo não alcança o computador da sua casa, então o recado vai por uma issue no repositório dela no GitHub.

1. No celular, diga: "no seu código, coloca um botão para copiar a conversa". Ela mostra o pedido e pergunta quem faz. **O repositório é público: qualquer pessoa pode ler o pedido.**
2. Com a Sexta-feira e o ajudante abertos no computador, o trabalho começa em até um minuto. Computador desligado? O pedido espera.
3. Com o aplicativo aberto, ela avisa quando terminar. Diga "publica" ou "desfaz". Se os testes falharem, ela desfaz sozinha e conta.
4. Publicar envia ao GitHub, troca a versão da web e sobe a versão do aplicativo, que aparece para baixar uns dez minutos depois.

**Precisa de:** GitHub conectado na web e no celular, com um token que tenha **Issues: Read and write** no repositório. Ajudante aberto de antes da versão 0.8.0 precisa ser fechado e aberto de novo. Num fork, defina `Repository=voce/projeto` na web; o aplicativo publicado usa o repositório original.

#### O que acontece com os seus arquivos

A mudança é feita direto na pasta do projeto. Desfazer devolve só o que o programador mexeu: o que você ainda não salvou continua lá, e um arquivo que você mudou depois não é tocado. Pediu duas mudanças seguidas? "Desfaz" volta uma de cada vez, e "salva" envia as duas.

**O que protege você:** só um aparelho liberado pelo ajudante pode pedir mudanças. O programador lê e edita o projeto, mas não executa comandos, e não abre `.env`, `data/` nem `.git`. Se ele tocar nas travas de segurança ou numa pasta que você proibiu, essa parte é desfeita. Detalhes em [.agents/SECURITY.md](.agents/SECURITY.md).

| Problema | O que fazer |
|---|---|
| "preciso do ajudante aberto" | rode `ajudante` na pasta do projeto |
| "só mexo no computador" ou "só mudo o código a pedido de um aparelho liberado" | `./ajudante.ps1 -Parear` e use o navegador que abrir |
| "Nenhum programador está pronto" | use os botões que aparecem na tela para entrar na conta |
| ela roda em outro computador | `./ajudante.ps1 -Servidor https://IP:5001`; "aplicar" só funciona onde está o Docker dela |

## Música

Diga "toca Legião Urbana". A busca abre no player web do Spotify, dentro da janela dela, e você toca no play. Funciona com a sua assinatura.

- **Na primeira vez, entre na sua conta** pela própria janela. No computador, uma janela do navegador aparece só para isso, e some depois. No celular, use e-mail ou telefone: o Google não deixa entrar com a conta dele dentro de aplicativos.
- **Por voz:** "pausa a música", "continua" e volume. "Próxima" funciona no computador; na janela do celular, é no toque.
- **Fora do aplicativo:** a música continua com a tela apagada, com um aviso que tem o botão de parar.
- **Sem o ajudante, na web,** a busca abre em outra aba do seu navegador.

**Por que o play é seu:** a [política do Spotify](https://developer.spotify.com/policy), em vigor em 7 de janeiro de 2027, proíbe assistentes que controlem o Spotify por voz. Por isso ela não usa a API dele por voz, não clica nos botões do player e não lê a página dele. "Pausa" usa a tecla de música do computador ou o foco de áudio do celular, que valem para qualquer tocador.

## Janela de navegador

Peça um site e ele abre dentro dela, onde você também pode clicar e digitar. No aplicativo já vem pronto. Na web, precisa do [ajudante](#ajudante-o-seu-computador-por-voz) aberto e do Edge ou do Chrome instalado; sem eles, a página abre em outra aba.

| Você diz | Ela faz |
|---|---|
| "desce", "sobe um pouco", "vai pro topo", "volta" | anda pela página |
| "clica em Esportes", "abre o primeiro resultado" | clica |
| "mostra os números", "clica no 7" | numera o que dá para clicar |
| "pesquisa tênis azul nesse site" | usa a busca do próprio site |
| "escreve Joinville no campo cidade" | preenche |
| "lê a página", "continua" | lê em voz alta |
| "resume essa notícia" | conta em poucas frases |
| "aumenta a janela", "fecha a página" | muda ou fecha a janela |

Com a página aberta, não precisa dizer "Sexta-feira" antes. Comprar, enviar e apagar pedem o seu "sim". Senha, código e cartão quem digita é você. Banco, e-mail, redes sociais e o que mais depende da sua conta abrem no seu navegador, onde você já entrou.

O que a página mostra não vai para o Gemma. Só no "resume" ela busca a versão pública da mesma página, sem os seus logins, e manda essa.

## Voz

- **Reconhecimento:** NVIDIA Parakeet TDT 0.6B v3 [ajustado para o português do Brasil](https://huggingface.co/alefiury/parakeet-tdt-0.6b-v3-ptBR-TAGARELA-onnx) por Alexandre Costa Ferro Filho (CC BY 4.0; dados de treino para uso não comercial), local e na CPU (~0,4 s por frase). Uma pausa no meio da frase não atrapalha: ela ouve a fala inteira de novo. Não tem limite de uso. Medido com 20 gravações reais num Ryzen 5 5625U: 2,8% das palavras erradas, contra 10,4% do Whisper small (2,8 s por frase) e 9,7% do Whisper large-v3-turbo (24 s por frase). Com ruído de fundo, 10,4% contra 18,8% do small. Por isso não há mais escolha nas configurações.
- **Reconhecimento no aplicativo:** o do Google, o mesmo do ditado do teclado, que escreve enquanto você fala. Ele só entra se passar numa prova com a voz dela. Sem internet, ou se ele falhar, ouve o do próprio aplicativo.
- **Fim da fala:** depois de 0,5 s de silêncio ela já prepara a resposta. Se você voltar a falar antes de ela começar, as partes viram um pedido só; se a frase ficou no ar ("me lembra de..."), ela espera 2,2 s.
- **Fala:** Erinome, feminina e brasileira ([Pocket TTS](https://github.com/kyutai-labs/pocket-tts) ajustado, licença CC BY 4.0). É gerada no núcleo e começa a tocar antes de a frase ficar pronta. Se falhar, aparece só a legenda.
- **Voz do Google (opcional):** em **Configurações** dá para ouvir as duas e escolher. No aplicativo é a voz do Android, que fala sem internet. Na web só existe no Chrome, que manda o texto falado para o Google; o Firefox não tem.
- **Outras línguas:** ela responde em inglês, espanhol, francês, italiano ou alemão se você falar assim. Quem ouve é o [Parakeet v3](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx) original (CC BY 4.0) e quem fala é o [Supertonic 3](https://huggingface.co/csukuangfj2/sherpa-onnx-supertonic-3-tts-int8-2026-05-11) (pesos OpenRAIL-M), os dois locais. São mais 800 MB. Na web vem ligado; no aplicativo, ligue em **Configurações**.

### Como ela sabe que é com ela

| Situação | O que acontece |
|---|---|
| Chamou pelo nome, no começo ("Sexta-Feira, ...") ou no fim ("..., Sexta-Feira?") | responde |
| Falou até 15 s depois de uma resposta, sem o nome | responde; num pedido, o modelo ainda pode concluir que era conversa com outra pessoa e ficar quieto |
| Pergunta, pedido ou fala com "você" até 2 min depois, sem o nome | responde |
| Repetiu algo que ela tinha ignorado | responde |
| Fez uma pausa no meio da frase | junta as duas partes em um pedido só |
| "Para", "chega", "deixa pra lá" enquanto ela fala | para na hora |
| Outra conversa enquanto ela responde | ignora e continua falando |
| Eco do alto-falante, TV, barulho | ignora |

O painel **Conversa** mostra o que foi ignorado e o motivo. Aceita erros de transcrição do nome ("Sesta-Feira").

### Conversas

As conversas ficam salvas em `data/conversations` e continuam depois de reiniciar. No painel **Conversa** dá para abrir uma anterior ou começar outra. Depois de 6 horas parada, a próxima fala começa uma conversa nova (`NewConversationAfterHours`).

## Segurança

- Outros sites abertos no navegador não conseguem falar com o servidor (checagem de origem e de endereço).
- Configurações, chaves e servidores MCP só podem ser alterados no computador principal, por `http://localhost:5000`. No Docker, a porta 5000 só atende esse computador; `ALLOW_REMOTE_ADMIN=true` libera os outros aparelhos da rede. As chaves de IA ficam cifradas no disco.
- O leitor de páginas não acessa a rede local.
- Mexer no computador, criar documentos, publicar no LinkedIn, mudar o código e baixar a cópia de segurança exigem a chave do ajudante, guardada em `data/ajudante/chave.txt` e no navegador liberado. Quem tiver essa chave pode fazer tudo isso: não a compartilhe. Para trocá-la, feche o ajudante, apague o arquivo e abra de novo.
- **Não há senha na rede local:** quem estiver no mesmo Wi-Fi consegue conversar com ela e usar as ferramentas. Em redes que não são suas, use `./start.ps1 -LocalOnly`.

## Estrutura

```
src/SextaFeira.Companion       ajudante: roda no computador, abre, cria e chama o Claude ou o Antigravity
src/SextaFeira.Domain          contratos: mensagens, engines, ferramentas, memória, voz, configurações
src/SextaFeira.Application     agente (loop de ferramentas), prompt, divisor de frases, palavra de ativação
src/SextaFeira.Infrastructure  engines (Ollama/OpenAI/Gemini/Anthropic), MCP, Parakeet/Whisper, voz, memória, ferramentas
src/SextaFeira.WebApi          hub SignalR multi-dispositivo, API de configurações, HTTPS da rede local
src/SextaFeira.Android         aplicativo Android, com o Gemma pela internet e um modelo de reserva no celular (em teste)
src/SextaFeira.Web             HUD React + Three.js (captura de voz, fala, configurações)
tests/SextaFeira.Tests         testes do agente, palavra de ativação e streaming
data/                          (fora do git) configurações, chaves, memória, modelos, certificados
```

## Desenvolvimento

Toda mudança precisa valer para todas as versões: as regras estão em [AGENTS.md](AGENTS.md), que os agentes de código leem sozinhos. O aplicativo Android roda sozinho: pensa com o Gemma do Google, se você colar uma chave, e tem um modelo no próprio celular para quando faltar internet ou cota. Ainda está em teste. Conversa por texto e, depois de baixar a voz (538 MB), pelo microfone. Mais 951 MB trazem o mesmo ouvido da web e o aprendizado: [baixar](https://github.com/rvwierzba/SextaFeira/releases), [plano](.agents/ROADMAP.md) e [como gerar e publicar](.agents/ARCHITECTURE.md).

```powershell
dotnet test -c Release                        # testes (sem Release, o treino do classificador leva minutos)
cd src/SextaFeira.Web; npm run dev            # HUD com hot reload em :5173 (usa o núcleo em :5000)
dotnet run --project src/SextaFeira.WebApi    # núcleo
```

## Licença

MIT
