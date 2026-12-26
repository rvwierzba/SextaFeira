# Plano de evolução

Cada etapa só fecha com testes automáticos, teste real por voz, documentação atualizada e o "ok" do usuário. As etapas ainda não construídas são proposta, não decisão.

| Etapa | Entrega | Situação |
|---|---|---|
| 0 | Trocar o modelo pela tela e por voz | pronta |
| 1 | Base segura: rodar no Windows, confirmação obrigatória, conexões por voz | pronta; falta o login com as contas reais |
| 2 | Memória que aprende e localização | proposta |
| 3 | Spotify | pronta, pelo player web; falta testar com a conta real |
| 4 | Gmail | leitura pronta; faltam rascunho e envio |
| 5 | Autoprogramação | pronta |
| 5b | Computador por voz: sites, programas, pastas, documentos e imagens | pronta; falta testar em macOS |
| 6 | LinkedIn (só publicar) | pronta; falta o login com a conta real |
| 7 | Instalador e cópia de segurança | pronta |
| 8 | Aplicativo de celular independente (Android; iOS só documentado) | 0.4.0 com voz, o ouvido da web e aprendizado; faltam lembretes e serviços conectados |
| 9 | Agente autônomo: vários passos num pedido só | pedido pelo usuário; não começou |
| 10 | Modelo escolhido conforme o aparelho | pedido pelo usuário; viável, não começou |
| 11 | Conversar com outros aparelhos: Bluetooth, TV, som | pedido pelo usuário; viável em parte, não começou |
| 12 | Modelos pequenos, um por tarefa | o primeiro (fala em ação) está pronto; os próximos dependem de como ele se sai com fala real |

## Limites que moldam o plano

- **Modelo local:** o cérebro é o Gemma 4 E2B no processador (no lugar do Qwen 3.5 2B em 22/12/2026, porque o Qwen respondia bobagem no papo; por decisão do usuário. Se não bastar: Gemma 4 E4B, depois avaliar o OpenJarvis; em 21/12/2026: nada pago, sem o Gemini). Conversa e ferramentas simples funcionam; programar não (quem programa é o Claude ou o Antigravity, etapa 5). Um segundo modelo ao mesmo tempo não cabe na memória com folga.
- **Cota grátis do Gemini:** o Google recusou a chave com limite de **20 pedidos por dia** no 3.8 Flash e no 3.7 Flash, e limite zero no 3.1 Pro e no 4 Neon e Carbon (medido em 21/12/2026). Um pedido com ferramenta gasta dois ou mais. Conversa: Flash Lite. Programar exige um modelo forte com cota maior.
- **Docker:** o container não enxerga o repositório nem os programas do computador. Quem faz essa ponte é o ajudante.

## Etapa 1: base segura (pronta)

Ver `Approval`, `ServiceCatalog` e `-FromDocker` em ARCHITECTURE.md e no README. Testado com um serviço falso local (login, leitura de e-mail com ordem maliciosa, envio só após o "sim"). Nos servidores reais do Google e do Notion, conferido até a página de login; GitHub não foi testado.

## Etapa 2: memória e localização

- **Memória:** ao fim da conversa, extrair fatos duradouros (preferências, pessoas, projetos), juntar repetidos e corrigir os que mudaram. Tudo visível e apagável na tela e por voz. Não guardar senhas, saúde ou dinheiro sem pedido.
- **Aprender com o uso:** pronto (ver ARCHITECTURE.md). Falta mostrar na tela o que foi aprendido, com botão de apagar; hoje as regras saem por voz.
- **Busca por sentido** sem Ollama: hoje, sem ele, a busca é só por palavras iguais. Avaliar um modelo de embeddings local pequeno, medindo com frases reais.
- **Resumo de conversas:** pronto dentro da mesma conversa; falta retomar "aquilo de ontem" numa conversa nova.
- **Localização:** pelo navegador de cada aparelho, com permissão, usada só quando a pergunta precisa e sem histórico.

## Etapa 3: Spotify

Pronto: a busca abre no player web, dentro da janela dela, e o miniplayer controla no toque. A API do Spotify por voz saiu, porque a política dele proíbe. Não retomar sem autorização por escrito do Spotify.

## Etapa 4: Gmail

Pronto: leitura e resumo por voz, só com as duas ferramentas necessárias, e a trava depois de ler texto de terceiros (ver SECURITY.md). Falta: rascunhos; envio por último e sempre com confirmação.

## Etapa 5: autoprogramação (pronta)

Ver "Ajudante" em ARCHITECTURE.md. Decisões do usuário em 22/12/2026: ela continua no Docker, trabalha direto no repositório (sem cópia), e pergunta a cada pedido se usa o Claude ou o Antigravity.

Medido com o mesmo pedido real (botão para copiar a conversa), uma vez cada: Claude, uns 100 s e com teste novo; Antigravity, uns 150 s, só na tela. Os dois passaram nos testes. É pouco para dizer qual é melhor.

Falta: uma revisão por um segundo programador antes de entregar; mostrar ao vivo o que ele está fazendo; testar em macOS.

## Etapa 6: LinkedIn

A API aberta permite publicar em nome do usuário. Não encontramos acesso aberto para ler mensagens ou o feed, e automatizar o site por robô pode violar os termos e bloquear a conta. Pronto: ela mostra o texto, o usuário aprova, ela publica.

## O princípio do projeto

Palavras do usuário (22/12/2026), resumidas: o modelo de linguagem é só o motor; quem fica melhor é a Sexta-feira. O trabalho é descobrir quanto dá para extrair de modelos pequenos, em máquina comum, com o que construímos em volta deles.

Na prática:

- **O que ela aprende fica nela, nunca no modelo.** Trocar de motor não joga nada fora (`ModelProfile` guarda o que muda de um para o outro).
- **O código decide o que dá para decidir por código.** O modelo pequeno só recebe o que precisa dele.
- **Toda melhoria se mede com o mesmo modelo, com e sem ela** (`tests/SextaFeira.Evals`). Sem ganho medido, não fica.
- **Vale para web e celular.** Toda entrega diz o que já vale para o aplicativo e o que falta nele. Enquanto o APK não existe, só a web é atualizada no ar.
- **Local é só o cérebro.** Ela usa a internet normalmente, em qualquer aparelho: pesquisar, abrir sites, Google, Spotify e outros serviços.

Mais adiante, sem data: trocar de modelo conforme a tarefa e um computador em casa, com placa de vídeo, servindo um modelo maior para a mesma Sexta-feira. Depende de dinheiro que hoje tem outras prioridades.

## Etapa 8: aplicativo de celular

**Pedido (22/12/2026):** usar a Sexta-feira de qualquer lugar, com tudo rodando no próprio celular e o computador desligado. Abrir o aplicativo e, no máximo, ele pedir para baixar o modelo: nada para instalar por fora. Só Android; o iOS fica documentado aqui, porque gerar o aplicativo exige um Mac, que o usuário não tem.

**Aparelho de referência:** Galaxy A37 5G, Exynos 1480 (8 núcleos, até 2,75 GHz, com NPU), 7,23 GB de memória com uns 2,5 GB livres, Android 17 (API 37), 256 GB.

**Motor escolhido pelo usuário:** [LFM3 1.7B BR](https://huggingface.co/fabriciocarraro/LFM3-1.7B-BR), Q4_K_M, 1,12 GB, ajustado para português do Brasil. Licença LFM Open 1.0: livre, menos para uso comercial por empresas com receita acima de US$ 10 milhões. Reserva: SmolLM3 3B (1,92 GB).

**Medido no computador** (Ryzen 5 5625U, sem placa de vídeo), contra o Gemma 4 E2B da web: escreve 28 tokens por segundo contra 14, e ocupa 1,2 GB contra 3,6 GB. Na bateria de conversas, saiu de 51 para 58 acertos em 58 só com mudanças em volta do modelo. Conhece menos fatos e às vezes conversa sem jeito.

**Medido no A37** (0.1.0, uma mensagem): carrega em 4,2 s, lê as instruções em 25,5 s, primeira palavra em 1,0 s e resposta completa em 1,4 s, com quatro núcleos rápidos. O motor ocupou de 1,9 a 2,3 GB, mais que o 1,2 GB do computador, e sobraram 2,1 GB livres. Falta medir a velocidade de escrita, conversas longas e bateria. A melhorar: a leitura inicial (guardar pronta no disco) e a memória.

**Desenho:** .NET no Android, com `Domain`, `Application` e a tela em React de hoje. Mudam as peças do aparelho:

| Peça | No computador | No celular |
|---|---|---|
| Modelo principal | Gemma 4 26B, do Google | o mesmo |
| Modelo de reserva | Ollama, Gemma 4 E2B | llama.cpp dentro do aplicativo, LFM3 1.7B BR |
| Ouvido | Parakeet do Brasil (0,67 GB) | o mesmo desde a 0.4.0; FastConformer (136 MB) de reserva, se faltar memória |
| Voz | Erinome | a mesma Erinome, no aplicativo desde a 0.3.0 ([já roda em Android](https://github.com/Glowing-Radiant/pocket-tts-android), 1,64 vez o tempo real num aparelho parecido) |
| Vetores | EmbeddingGemma (239 MB) | o mesmo |

**Técnicas a aplicar**, de projetos que rodaram modelos pequenos em celular:

- Poucas threads, presas nos núcleos rápidos: usar todos fica mais lento ([teste em Exynos](https://jonathansblog.co.uk/running-local-llms-on-android-with-llama-cpp-in-termux), [Offline-Gemma](https://github.com/naumanbutt2002/Offline-Gemma-Voice-Assistant)).
- Guardar em disco a leitura já feita das instruções, uma por assunto, para não ler tudo de novo ao abrir.
- Poucas ferramentas por fala. Instruções e ferramentas somam uns 7.700 caracteres hoje, e as ferramentas são mais da metade.
- Limitar a saída a chamadas válidas por gramática ([OffHand](https://github.com/MRDarshan7/OffHand)) e baixar o modelo dentro do aplicativo com conferência SHA-256 ([PotowAI](https://github.com/Potowai/PotowAI-app)).
- Palavra de ativação lida uma vez por fala, na primeira pausa, para gastar menos bateria ([jarvis, de Eric Tech](https://github.com/EricTechPro/jarvis); AGPL-3.0: só ideias, nenhum código).

**Ordem:**

1. **APK mínimo (0.1.0, em `src/SextaFeira.Android`):** baixa o modelo, conversa por texto e mostra a velocidade. Medir no A37: velocidade, memória, bateria. As ferramentas ficam numa imagem do Docker, sem instalar nada no computador, e a licença do Android SDK quem aceita é a pessoa. O llama.cpp vem pronto da página do projeto, então o NDK (780 MB) não é preciso.
   - **Aprendizado no celular:** pronto na 0.4.0. Medido com o mesmo motor e o mesmo modelo: com o modelo de vetores e o que ela aprende, 58 acertos em 58; sem isso, como no 0.1.0, 46 em 58. O modelo de vetores ocupa uns 115 MB de memória. Falta medir no A37.
2. Separar de `Infrastructure` e `WebApi` o que o celular também usa.
3. Ouvido e voz: prontos na 0.3.0, faltando medir no A37. Serviços e miniplayer: prontos na 0.7.0, faltando o login real no A37. Faltam lembretes.
4. **Atualização pelo GitHub:** pronta na 0.2.0. Com o aplicativo polido, pôr o link para baixar no topo do README.
5. **Duas palmas** para começar, na web e no aplicativo. O microfone precisa ficar ligado: no celular, com aviso fixo e gasto de bateria; no computador, com a página fechada, quem escuta é o ajudante.

**Gemma do Google como cérebro (24/12/2026, web e aplicativo):** decisão do usuário, com o modelo local de reserva. A chave é gratuita, de um projeto sem faturamento. O Gemma 4 não tem plano pago na API do Gemini. A assinatura Google AI Pro não cobre o uso da chave. Na web, já responde com uma chave real; falta medir no A37.

**Antes disso, Gemini como cérebro, sem chave paga:** pesquisado e descartado. O aplicativo Gemini não oferece aos outros um jeito de perguntar e receber a resposta, e usar o login de assinante fora dos programas do Google [é proibido](https://antigravity.google/terms) e pode suspender a conta. O Gemini Nano do Android [não lista](https://developers.google.com/ml-kit/genai) nenhum Galaxy A. A chave gratuita existe, mas o Google [pode usar e ler](https://aistudio.google.com/docs/terms) o que for enviado: não serve para e-mail e agenda. O contrário é possível no futuro: o Gemini chamar ações do nosso aplicativo ([AppFunctions](https://developer.android.com/ai/appfunctions), em teste).

**Em aberto:** se memória e conversas devem ser as mesmas no computador e no celular. Mexer no computador continua dependendo dele ligado.

## Ouvido em português do Brasil

**Feito na web (22/12/2026).** O usuário gravou 20 frases (144 palavras). Teste pequeno, de uma pessoa só, lendo:

| Palavras erradas | Parakeet de 25 línguas | Parakeet do Brasil |
|---|---|---|
| Frase inteira | 2,8% (4 de 144) | 2,8% (4 de 144; duas são "emails" por "e-mails") |
| Frases perfeitas | 16 de 20 | 18 de 20 |
| Frase cortada no meio, cada pedaço transcrito sozinho | 11,8% | 9,7% |
| Mesmo corte, com pausa, pelo sistema inteiro já corrigido | não medido | 18 de 20 frases perfeitas (antes, 7 de 20) |
| Tempo por frase, no computador | 0,32 s | 0,39 s |

- **O maior estrago era o corte, não o modelo.** Uma pausa de meio segundo separa a fala em dois pedaços. Agora a fala é ouvida de novo inteira (`SpokenPieces`), e nenhum pedaço é descartado.
- **Modelo:** [Parakeet v3 ajustado para o Brasil](https://huggingface.co/alefiury/parakeet-tdt-0.6b-v3-ptBR-TAGARELA-onnx), int8, 0,67 GB. Desde a 0.4.0 o código o lê direto no ONNX Runtime (`Parakeet`), sem o sherpa-onnx.
- **Licença:** o modelo é CC BY 4.0, mas os dados do [TAGARELA](https://arxiv.org/html/2603.15326v1) são para uso não comercial. Resolver antes de vender ou publicar o aplicativo.
- **No Android:** `SpokenPieces` e a correção de nomes estão em `Application` e valem lá. Desde a 0.4.0 o reconhecedor também é o mesmo. Nas mesmas 20 gravações, com 4 núcleos do computador:

  | | Parakeet do Brasil, leitor próprio | O mesmo, no sherpa-onnx | FastConformer (reserva) |
  |---|---|---|---|
  | Palavras erradas | 2,8% (4 de 144) | 3,5% (5 de 144) | 10,4% (15 de 144) |
  | Frases perfeitas | 18 de 20 | 17 de 20 | 9 de 20 |
  | Tempo por frase | 0,45 a 0,65 s | 0,42 s | 0,11 s |
  | Memória que o sistema não pode soltar | pico de uns 560 MB | 1.165 MB | não medida |

  O FastConformer erra mais nomes próprios e finais de verbo. A licença do [FastConformer](https://huggingface.co/nvidia/stt_pt_fastconformer_hybrid_large_pc) é CC BY-NC 4.0, só para uso não comercial: resolver junto com a do TAGARELA. Falta medir memória e tempo do Parakeet no A37.
- **Dica de palavras (hotwords):** nesse modelo o sherpa-onnx [perde fala](https://github.com/k2-fsa/sherpa-onnx/issues/3267). Não usar enquanto não corrigirem.
- **Trocar de novo:** `dotnet run --project tests/SextaFeira.Evals -- --ears pastaA,pastaB --folder data/ouvido` compara; `--record` grava; `--cut` imita a pausa.

## Etapa 9: agente autônomo

**Pedido (22/12/2026):** "pesquisa tal coisa, cria um documento em tal lugar, envia para tal pessoa". Um pedido, vários passos, sem a pessoa conduzir cada um, na web e no celular.

**Hoje:** pesquisar, abrir sites e programas, tocar música, criar documentos e ler e-mail funcionam, um por vez. O login real do Spotify ainda não foi testado. Faltam enviar e-mail e encadear.

**Proposta, ainda não construída:**

- **Quem encadeia é o código.** O modelo pequeno se perde em planos longos: ele separa o pedido em passos; o código confere cada um, executa em ordem, passa o resultado adiante e para no primeiro erro, dizendo onde parou.
- **Um "sim" por ação sensível**, com o conteúdo final na tela (para quem, o quê). Texto lido no caminho nunca acrescenta passo nem destinatário.
- **Plano que deu certo vira experiência** (`ExperienceMemory`): da próxima vez, o caminho já está pronto.
- **Peças que faltam:** enviar e-mail pelo Gmail; tocar uma playlist da pessoa pelo nome; abrir vídeo no YouTube; baixar arquivo, com confirmação.
- **Vagas do LinkedIn:** pela busca aberta na internet. Robô dentro da conta pode violar os termos e bloqueá-la.
- **No celular,** abrir aplicativos e tocar música usa os recursos do Android; o ajudante do computador não existe lá.

## Etapa 10: modelo conforme o aparelho

**Pedido (22/12/2026):** ler o hardware, com permissão, e baixar o melhor modelo que ele aguenta, na web e no celular.

**É viável,** e o que ela aprendeu não se perde na troca (fica fora do modelo). O projeto [llmfit](https://github.com/AlexsJones/llmfit) já faz essa conta para centenas de modelos; aqui a lista é curta de propósito: **só entra modelo que passou na nossa bateria em português**, porque caber na memória não diz se ele presta.

- **Ler:** memória total e livre, núcleos, placa de vídeo e a memória dela, espaço em disco. No computador quem lê é o ajudante ou o instalador, porque o Docker só enxerga a parte que lhe deram. No celular, o próprio aplicativo. Nada disso sai do aparelho.
- **Escolher:** pela memória que sobra, descontados voz, ouvido e vetores, com folga.
- **Conferir:** depois de baixar, medir uma resposta de verdade. Lento demais, oferecer o menor. É a medida que decide, não a ficha técnica.
- **Perguntar antes de baixar,** com nome e tamanho, e nunca trocar sozinha um modelo que a pessoa escolheu.

| Aparelho | Modelo | Situação |
|---|---|---|
| Celular ou computador com pouca memória livre (uns 2,5 GB) | LFM3 1.7B BR | testado no computador; falta no celular |
| Computador comum, sem placa de vídeo | Gemma 4 E2B | em uso |
| Mais memória ou placa de vídeo | a testar (Gemma 4 E4B é o primeiro candidato) | falta medir |

## Etapa 11: outros aparelhos

**Pedido (22/12/2026):** encontrar e comandar outros aparelhos pela rede e por Bluetooth, sempre com permissão.

| O quê | Computador (ajudante) | Celular |
|---|---|---|
| Conectar caixa ou fone Bluetooth já pareado | dá, no Windows ([exemplo aberto](https://github.com/PolarGoose/BluetoothDevicePairing)) | o Android [não oferece](https://developer.android.com/reference/android/bluetooth/BluetoothA2dp) isso a aplicativos comuns: ela abre a tela de Bluetooth e a pessoa toca no aparelho |
| Parear um aparelho novo | dá; a pessoa confirma | a pessoa confirma na janela do Android |
| Achar aparelhos na rede | dá | dá, com a [permissão de rede local](https://developer.android.com/privacy-and-security/local-network-permission) do Android 17 |
| Tocar e parar em Chromecast e TV com Google | dá | dá |
| Outras TVs (Samsung, por exemplo) | depende do modelo; a TV pede para autorizar na primeira vez | igual |

**Regras de segurança:** procurar na rede só quando a pessoa pede, e só para listar o que anuncia o próprio nome, sem varrer portas nem testar senha. Só comanda aparelho que a pessoa autorizou uma vez, por nome; a lista pode ser vista e apagada. O nome que um aparelho anuncia é texto de terceiros: nunca é ordem. Fechaduras, câmeras e alarmes ficam de fora.

**Começar por:** caixa Bluetooth no Windows e Chromecast.
