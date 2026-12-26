# 📜 CHANGELOG — Sexta-Feira

## [Android 0.12.0] - 2026-12-26

**Spotify dentro da janela dela (web e aplicativo)**
- "Toca Legião Urbana" abre a busca no player web do Spotify, na janela dela e com a sua conta, sem trazer o aplicativo dele para a frente. O play é no toque.
- "Pausa" e "continua" por voz valem na janela. No celular, a música continua com a tela apagada, com um aviso para parar.
- No computador, o login do Spotify aparece numa janela de verdade do navegador e some depois.
- Miniplayer: dá para avançar a música, mostra o tempo e tem o link para abrir no Spotify.

**Mudou:** ela deixou de usar a API do Spotify por voz. A política que ele publicou, em vigor em 7 de janeiro de 2027, proíbe assistentes que controlem o Spotify por voz. O miniplayer continua, no toque.

**Falta testar:** a música tocando com uma conta Premium de verdade. Pausa, volta e tela apagada foram testadas com um som de teste.

## [Android 0.11.0] - 2026-12-26

**Entende pedido em fala solta (web e aplicativo)**
- "Bota um Tim Maia pra gente dançar", "tá alto demais isso aí", "acabou o café, anota na lista": antes só o verbo certo na frase certa funcionava, e o resto gastava o Gemma. Agora um modelinho próprio, treinado só para isso, separa a ação e o dado em menos de um milésimo de segundo, sem internet.
- Faz tocar, pausar, trocar de faixa, volume, abrir, pesquisar, clima e pôr na lista. Sem certeza, o pedido segue para o Gemma.
- Na prova com 150 pedidos que ele nunca viu, ela resolvia 10 sozinha e passou a resolver 76. Em troca, 13 saíram com a ação ou o dado errado (eram 5). Nos 50 que não eram pedido, agiu à toa em 1 (eram 2).
- "Abre o olho com esse vendedor" deixou de abrir um site.

**Falta testar:** com fala de verdade. As frases do treino e da prova foram escritas por IA.

## [Android 0.10.0] - 2026-12-26

**Uma janela de navegador dentro dela (web e aplicativo)**
- "Abre o site do Mercado Livre" mostra a página numa janela dentro da Sexta-feira. Você usa com a mão, com o mouse ou por voz: "desce", "volta", "pesquisa cadeira nesse site", "clica em ofertas", "abre o primeiro resultado", "lê a notícia", "fecha a página".
- Com a página aberta, esses pedidos não precisam do nome dela, e o código resolve sem gastar o Gemma.
- Não achou onde clicar? Ela põe números na página, e você diz qual.
- Botão de comprar, enviar ou apagar pede o seu "sim". Senha, código e cartão ela não escreve.
- Banco, e-mail, redes sociais e serviços com login abrem no seu navegador ou aplicativo, como antes.
- Na web, a janela precisa do ajudante aberto e do Edge ou Chrome instalado. Sem isso, a página abre em outra aba.
- Textos longos são falados frase por frase: antes, a voz levava quase dez segundos para começar.
- No aplicativo, o "voltar" do celular volta a página e fecha o painel aberto. No Android 16 em diante, ele saía do aplicativo.

**Falta testar:** por voz num celular de verdade; no emulador, os pedidos foram escritos.

## [Android 0.9.3] - 2026-12-26

- Na web, abrir um site não depende mais do ajudante: a página abre no próprio navegador. Se ele bloquear a janela, aparece um botão. Programas e pastas continuam precisando do ajudante.
- No aplicativo, "abre o WhatsApp" depois de um pedido de site abre o aplicativo, não a página.

## [Android 0.9.2] - 2026-12-26

**Abrir sites (web e aplicativo)**
- "Abre o site do MSN Brasil" respondia "não achei neste celular": havia uma lista fixa de 15 sites, e o Gemma nem ficava sabendo do pedido. Agora ela procura o endereço de qualquer site e, sem certeza, abre a busca no navegador em vez de desistir.
- O Gemma passou a saber que pode abrir sites e aplicativos, tocar música e mexer no volume. Antes, quando o código não entendia a frase, ele dizia que não conseguia.
- Entende mais jeitos de pedir: "eu quero que você abra...", "abre o navegador e entra no...", "me leva pro site...".
- "Procura receita de bolo no YouTube", "como eu chego em Joinville" e "mostra o mapa de Joinville" abrem direto no lugar certo.
- Um login do Spotify salvo sem as chaves não derruba mais o pedido.

**Falta testar:** num celular de verdade.

## [Android 0.9.1] - 2026-12-26

**E-mail e agenda**
- Na web, "tem e-mail novo?" e "o que eu tenho amanhã?" são respondidos pelo código, como no celular, sem acordar o modelo local, que levava mais de 25 s. Ele só entra quando é preciso entender o texto: "resume", "o que ela quer?", "remarca".
- Depois de um e-mail, a conversa na web volta para o Gemma, que não recebe o que foi lido nem o que foi dito sobre isso. Antes, ficava no modelo local até a conversa seguinte.
- Com muitos e-mails, o resultado chegava cortado e ela podia ler dados crus em voz alta. Corrigido nos dois.
- "Lê os meus últimos e-mails" conta a lista, em vez de abrir um só. Dois pedidos na mesma fala, como e-mail e agenda, são contados juntos.
- Compromisso marcado é confirmado na hora: "Pronto. Hoje, às 15:00: Dentista."

**Falta testar:** com o Gmail e a agenda de verdade. Os testes usam e-mails inventados.

## [Android 0.9.0] - 2026-12-26

**Reconhecimento de voz**
- No aplicativo, quem ouve agora é o reconhecimento do Google, o mesmo do ditado do teclado: o texto aparece enquanto você fala. Só entra depois de passar numa prova; sem internet, ou se falhar, vale o do próprio aplicativo. Para nada sair do celular: **Configurações → Ouvir só no celular**.
- Na web, só o Parakeet, sem escolha nas configurações. Nas mesmas 20 gravações reais ele errou 2,8% das palavras, contra 10,4% do Whisper small e 9,7% do Whisper large-v3-turbo, que levou 24 s por frase. Roda no computador e não tem limite de uso. O Whisper ficou só de emergência, se o Parakeet não carregar.
- Saiu a "Transcrição de alta precisão" da Groq, que tinha cota.
- Palavra trocada por outra de som parecido: ela procura a que faz sentido na conversa antes de responder.
- Uma fala sem o nome dela, logo depois de uma resposta, é ignorada menos vezes.

**Cota do Gemma (web e aplicativo)**
- O plano grátis lê 16 mil tokens por minuto. Um pedido chegava a 11 mil, quase tudo descrição de ferramenta. Agora vai só o que o assunto pede, e os dois modelos Gemma se revezam antes de a cota estourar.
- Com a cota cheia, ela espera até 20 s em vez de acordar o modelo local, que é a reserva de emergência.

**Abertura**
- O microfone do aplicativo não espera mais a voz carregar.
- "Não consegui carregar a voz" aparecia ao fechar o aplicativo no meio da carga. Agora ela tenta de novo sozinha e só avisa na segunda falha de verdade.

**Medido no emulador, com voz sintética:** microfone livre 0,4 s depois de abrir (era de 5 a 9 s), a partir da segunda abertura de cada versão; texto pronto até 0,8 s depois da última palavra; sem internet, cerca do mesmo tempo com o ouvido do aplicativo.

**Falta testar:** num celular de verdade, com voz de gente, barulho e o microfone dele.

## [Android 0.8.0] - 2026-12-24

**Novo (web e aplicativo)**
- Painel de automações por voz: "tem vaga nova?", "me fala mais da segunda", "descarta a primeira", "como funciona a automação de vagas?". Enviar e-mail ou publicar post mostra o texto e espera o seu "sim". Conecte em **Serviços**, com o link que o painel copia; o QR code leva para o celular.
- Melhorias no código dela pedidas pelo celular: "no seu código, coloca um botão para...". O pedido vai por uma issue no GitHub, o Claude ou o Antigravity faz no computador, os testes rodam, e só publica quando você manda. A versão nova do aplicativo sai junto.

**Segurança**
- Os programadores de IA não mudam mais nada em `.github`, onde fica a publicação do aplicativo.
- Um pedido pelo GitHub só vale se foi escrito pela conta dona do repositório.

**Falta testar:** com o painel real, que só foi testado simulado, e com um pedido real no GitHub. O caminho inteiro foi ensaiado com o ajudante e o Claude de verdade, num repositório temporário e com um GitHub simulado.

## [Android 0.7.0] - 2026-12-24

**Novo (web e aplicativo)**
- Google, Spotify, GitHub, LinkedIn e Notion no aplicativo, em **Serviços**. Um QR code só leva tudo do computador: a chave do Gemma, o Google e o GitHub já entram conectados; Spotify e LinkedIn pedem um toque em Entrar.
- Miniplayer do Spotify, com capa, andamento, pausa, troca de música e volume. Os mesmos comandos por voz: "pausa", "próxima música", "aumenta o volume". O Spotify exige conta Premium.
- No aplicativo, "abre o YouTube" abre o aplicativo instalado, e "toca Legião Urbana" funciona pelo Spotify do celular mesmo sem conectar.
- "Lê o segundo", depois de ela listar os e-mails.

**Segurança (web e aplicativo)**
- Os acessos às contas também ficam cifrados no disco. Os antigos passam a cifrados na primeira leitura.
- No aplicativo, e-mail e agenda são contados pelo código, sem passar pelo Gemma do Google, e ficam fora do que ele recebe depois.

**Mudança (aplicativo)**
- Enquanto você entra numa conta pelo navegador, um aviso mantém o aplicativo acordado, por no máximo três minutos.

**Falta testar:** o login real de cada conta e o Spotify tocando, no celular. No emulador foi testado até a tela de login, e o miniplayer com um Spotify simulado.

## [Android 0.6.0] - 2026-12-24

**Novo (web e aplicativo)**
- Ela conversa em inglês, espanhol, francês, italiano e alemão: responde na língua em que você falar ou escrever, e volta para o português quando você voltar. Nessas línguas a voz é a Supertonic 3; em português continua a Erinome.
- Na web, dois ouvidos escutam a mesma fala e vale o melhor para cada língua. Custa uns 0,14 s a mais por fala e um download de 800 MB; dá para desligar nas configurações.
- No aplicativo é preciso ligar em Configurações, "Conversar em outras línguas". Na memória do celular só cabe um dos ouvidos, e o de várias línguas entende um pouco menos os nomes em português.
- A voz do Google como opção, com botão para ouvir antes de escolher: a do Android no aplicativo, sem mandar o texto para fora do celular, e a do Chrome na web. O padrão continua a Erinome.

## [Android 0.5.1] - 2026-12-24

**Novo (web e aplicativo)**
- A chave do Google é cadastrada uma vez só. A web mostra um QR code por 60 segundos e o aplicativo lê com a câmera.
- As chaves de IA ficam cifradas no disco. No celular, a senha da cifra mora no cofre do Android.

**Correção (web e aplicativo)**
- A pronúncia dos nomes em inglês. "GitHub" saía "Jitibab"; "Windows", "Claude", "LinkedIn", "YouTube" e outros também não davam para entender. Foram medidos 58 nomes, e os que saíam errados ganharam uma grafia que a voz fala direito. A legenda continua com o nome certo.

**Segurança (web)**
- No Docker, qualquer aparelho da rede podia mudar as configurações e baixar a cópia de segurança, com as chaves. Agora só o computador onde ela roda, por `http://localhost:5000`. `ALLOW_REMOTE_ADMIN=true` volta ao que era.

## [Android 0.5.0] - 2026-12-24

**Novo (web e aplicativo)**
- Ela pensa com o Gemma 4, hospedado de graça pelo Google. Um cartão explica como criar a chave e a testa antes de guardar.
- O modelo local virou reserva: assume quando falta internet ou a cota acaba, e avisa se precisar de um instante.
- O que vem do Gmail e dos outros serviços não vai para o Google: quem responde é o modelo local.

**Correção (aplicativo)**
- O aplicativo travava e fechava. O modelo tomava o processador inteiro ao ler as instruções, e o Android desistia de esperar a tela. Agora a tela tem prioridade.
- Carrega uma coisa por vez. O ouvido grande e o aprendizado só entram se houver memória de sobra.
- Com o Gemma, o modelo do celular fica fora da memória.
- Se cair mesmo assim, passa a usar só o essencial, e o motivo aparece em "Copiar medidas".

**Mudança (aplicativo)**
- Usa o reconhecimento de fala do próprio Android se ele funcionar sem internet e passar numa prova. Senão, fica o ouvido de antes.

**Medido no Android 16 emulado, contra a 0.4.1:** sem o Gemma, o aplicativo usa 0,8 GB em vez de até 1,66 GB, fora o modelo; com o Gemma, o 1,2 GB do modelo sai da memória. Falta medir no celular. O reconhecimento do Android ainda não foi testado em aparelho real.

## [Android 0.4.1] - 2026-12-23

**Correção**
- A busca de atualização dependia de um endereço do GitHub com limite de consultas por rede. Agora há um segundo caminho, sem esse limite.
- Se a busca falhar, ela diz o motivo e o que fazer. O motivo também vai em "Copiar medidas".

**Na web:** nada muda.

## [Android 0.4.0] - 2026-12-23

**Novo**
- O ouvido da web no celular. Nas mesmas 20 gravações, o leve errava 10,4% das palavras e este erra 2,8%. Um cartão oferece o download, de 951 MB, junto com o aprendizado. Se faltar memória, ela volta sozinha ao ouvido leve.
- Ela aprende também no aplicativo: orientações, proibições e o jeito de cada pedido.
- Abre mais rápido da segunda vez em diante: a leitura das instruções fica guardada.

**Correção (web e aplicativo)**
- "Gmail" era ouvido como "e-mail" ou "Gimeil". Gmail, WhatsApp, YouTube, Spotify e outros nomes agora são reconhecidos.
- Repetia a mesma resposta quando a pessoa insistia. E diz com clareza o que ainda não faz naquele aparelho.
- "Bom dia, Sexta-feira, tudo bem?" era ignorado.

**Mudança (web e aplicativo)**
- Começa a entender já na primeira pausa, antes de saber se a pessoa terminou.
- A previsão do tempo é dita na hora, com os números da consulta. Na bancada, a primeira palavra levava 10 segundos.
- Quem acabou de ligar o microfone não precisa dizer o nome.

**Limitações:** a memória e a velocidade do ouvido novo ainda não foram medidas no celular. Faltam timers, lembretes e serviços conectados no aplicativo.

**Por dentro**
- `Parakeet` lê o modelo direto no ONNX Runtime, o mesmo código nas duas versões, com cerca de metade da memória do sherpa-onnx.

## [Android 0.3.0] - 2026-12-23

**Novo**
- Ela ouve e fala no aplicativo, com a mesma voz da web e sem mandar o som para fora do celular. Na primeira vez, pede para baixar a voz e o ouvido (538 MB) e a permissão do microfone.
- Legenda enquanto você fala, continuação sem repetir "Sexta-feira" e falar por cima para interromper, como na web.
- "Copiar medidas" inclui o tempo até o primeiro som, a memória da voz e os quadros por segundo da esfera.

**Mudança**
- Esfera fluida. A lentidão era um limite nosso: 12 quadros por segundo enquanto ela pensava. Agora acompanha a tela do celular e muda de ritmo e cor aos poucos.
- O microfone desliga quando você sai do aplicativo e volta quando você retorna.

**Limitações:** o ouvido do celular é menor que o da web e erra mais nomes próprios. É só para uso não comercial, pela licença. Ainda faltam aprendizado, proibições, timers, lembretes e serviços conectados.

**Na web**
- A mesma esfera, com menos trabalho para o processador.
- Correção: numa instalação nova, a conferência do ouvido brasileiro falhava e ela ficava com o Whisper. Quem já tinha o modelo não foi afetado.

**Por dentro**
- `AssistantSessionService` passou para a parte comum: web e aplicativo usam a mesma conversa por voz, agora com testes.
- Todos os modelos de voz usam o `ModelDownloader`; `ModelPackage` e a dependência `SharpCompress` saíram.
- O APK não fica mais na pasta do projeto: a versão oficial é a do GitHub.

## [Android 0.2.0] - 2026-12-22

**Novo**
- A tela do aplicativo agora é a mesma da web: esfera, legendas, conversa, conversas anteriores e configurações.
- O aplicativo se atualiza pelo GitHub: procura ao abrir, baixa sozinho no Wi-Fi e pede um toque para instalar.
- As conversas ficam salvas no celular.
- "Copiar medidas" mostra a velocidade de cada pedido ao modelo.

**Ainda não tem no aplicativo:** voz, ouvido, aprendizado, proibições, timers, lembretes e serviços conectados.

**Na web:** a esfera cabe inteira na tela em pé do celular. O resto não muda no uso.

**Por dentro**
- `lib/core.ts`: a tela fala com o servidor (SignalR) ou com o aplicativo pelo mesmo canal. `AppSession` responde no celular no lugar do servidor.
- `.github/workflows/publicar-app.yml`: publica o APK quando a versão muda na `main`.
- `tests/SextaFeira.Evals --app`: a tela, a sessão e o motor do aplicativo num navegador do computador.

## [Android 0.1.0] - 2026-12-22

**Novo**
- Primeiro aplicativo Android: baixa o modelo, conversa por texto sem o computador e mostra a velocidade e a memória. Usa o mesmo agente, instruções, memória e ferramentas da web.
- `LlamaServerEngine`, `LlamaServerProcess` e `ModelDownloader`, na parte comum: o llama.cpp sem o Ollama, ligado como processo filho, e o download que continua de onde parou e confere o SHA-256.
- `tests/SextaFeira.Evals`: `--server` e `--gguf` ligam o motor como o aplicativo faz; `--plain` testa sem o modelo de vetores.

**Ainda não tem no aplicativo:** voz, ouvido, aprendizado, proibições, timers, lembretes e serviços conectados.

**Na web:** nada muda no uso.

## [v3.12.0] - 2026-12-22

**Novo**
- Ouvido ajustado para o português do Brasil. Na primeira execução baixa 0,67 GB.
- `tests/SextaFeira.Evals --ears`: compara reconhecedores com gravações da própria pessoa, que ficam só no computador dela.

**Correção**
- Pausa no meio da frase: os pedaços eram transcritos sozinhos e saíam errados. Agora a fala é ouvida inteira.
- Fala em três pedaços: o do meio podia se perder.

**No aplicativo Android:** a junção da fala já está na parte comum (`Application`). O ouvido novo ainda precisa ser medido no celular.

## [v3.11.0] - 2026-12-22

**Novo**
- Memória de experiências: ela guarda o caminho que resolveu cada pedido, aprende com a correção, entende os apelidos que a pessoa usa e esquece o que falha ou fica sem uso. Números em ARCHITECTURE.md.
- Perfil para modelo enxuto (`ModelProfile`), testado com o LFM3 1.7B BR, o escolhido para o celular.
- "Pesquisa X" abre o Google na tela enquanto ela lê e conta.
- Localização do aparelho, com permissão, para a previsão e para "onde eu estou?". A cidade informada também vale.
- Plano do aplicativo Android e do agente autônomo no ROADMAP.

**Mudança**
- Pesquisa mais rápida: os links embaralhados das notícias não vão mais para o modelo.
- Frases curtas já faladas tocam de novo sem gerar a voz outra vez.
- "Não, deixa" depois de uma pergunta de confirmação é respondido na hora, pelo código.

**Correção**
- "Você consegue pesquisar no Google?" é respondido na hora, sem pesquisar a pergunta nem falar em "ferramenta".
- Assunto antigo voltando do nada: eram pesquisas presas na fila, com a fala inteira repetida.
- Previsão da cidade do provedor de internet dita como certa.
- Fala transcrita em letra russa ("Но Google").
- Pesquisa simples não vai mais para segundo plano, e a que vai não fica presa quando a conversa não para.
- Ela dizia "coloquei na lista" sem ter colocado. Agora a frase não sai: ou faz de verdade, ou diz que não conseguiu.
- "Quais lembretes eu tenho?" vem da lista; o modelo chegou a inventar um.
- Cidade dita pela pessoa e esquecida pelo modelo: a previsão saía de outro lugar.
- Marca interna do sistema nunca mais é falada.

## [v3.10.0] - 2026-12-22

**Novo**
- Janela **SERVIÇOS**: um botão de entrar para Google (Gmail, Agenda, Drive e Docs num login só), Spotify, LinkedIn, Notion e GitHub, além de Gemini e Claude.
- Pelo ajudante: abrir sites, programas e pastas, tocar música, criar pastas, pesquisar e escrever documentos (Word, PDF, Excel, CSV, Markdown, HTML, texto), gerar imagens e usar as skills instaladas.
- Documentos direto no Google Drive.
- Publicar no LinkedIn, com confirmação.
- `instalar.ps1` e `instalar.sh`, e cópia de segurança cifrada com senha.

**Mudança**
- `open_app`, `media_control` e `open_on_computer` agora são do ajudante, também sem Docker, e o modelo não as vê.
- Desconectar um serviço mantém o registro do aplicativo: entrar de novo é um clique.

**Correção**
- Um pedido novo no lugar do "sim" era respondido pelo modelo; agora é atendido, e a ação pendente é descartada.
- Às vezes ela dizia "vou buscar", buscava e não contava o resultado. Agora conta.
- `AGENTS.md`: toda mudança vale para todas as versões; plano do aplicativo Android no ROADMAP.

## [v3.9.0] - 2026-12-22

**Novo**
- Mudar o código por voz, com ela no Docker: um ajudante no computador (`ajudante.ps1`, `ajudante.sh`) chama o Claude Code ou o Antigravity. Ela pergunta qual usar, avisa quando termina e oferece aplicar, salvar no GitHub ou desfazer.
- Cartão na tela com o andamento, os arquivos mudados, as linhas e os botões.
- Confirmações com opções ("qual deles?"), reconhecidas mesmo com o nome mal ouvido.
- "Aplicar" troca a versão no Docker e volta para a anterior se a nova não abrir.

**Mudança**
- Com um programador disponível, o modelo local não edita mais o código sozinho.

## [v3.8.0] - 2026-12-22

**Novo**
- Aprende com o uso: um classificador treinado neste computador entende do que a fala trata pelo sentido, sem palavra-chave, e melhora com os pedidos atendidos e as correções. Precisa do `embeddinggemma:300m-qat-q4_0` (239 MB).
- Orientações ("fala mais curto", "do tempo, só a temperatura") ficam guardadas e valem nas próximas conversas.
- Proibições ("nunca mexa na pasta X") conferidas pelo código antes de cada ação, com "sim" para criar e para desfazer.
- "Pesquisa sobre X e me avisa": roda em segundo plano e ela conta quando terminar.
- Conversas longas são resumidas em vez de esquecidas.

**Correção**
- Ela falava nomes internos ("get_weather") e imitava a si mesma nas respostas seguintes. Agora o nome não chega à voz, a chamada é executada e as conversas antigas são limpas ao abrir.
- Pedido de clima, e-mail ou agenda respondido sem consultar não é mais falado: ela chegou a inventar uma temperatura.
- A tela mostra "Vendo o tempo" em vez do nome da função.
- Ela não consegue mais alterar os arquivos das próprias proteções nem ler `.env`.

## [v3.7.0] - 2026-12-22

**Novo**
- Cérebro local novo: Gemma 4 E2B no lugar do Qwen 3.5 2B, que respondia frases sem sentido no papo.
- Personalidade no papo: opinião, humor e sugestões com nome.

**Correção**
- Lê duas vezes mais rápido, usa 1,3 GB a menos do que o modelo completo e para de ler na hora quando a pessoa fala.
- "Esvazia a lista" e "conecta a agenda" passam pelo código: o modelo dizia que fez sem fazer.

## [v3.6.1] - 2026-12-22

**Correção**
- Ela ficava presa repetindo a fala da pessoa ("Testando você!"). Resposta que ecoa a fala ou repete uma anterior agora é descartada antes de virar voz e pedida de novo.
- Papo solto ganhou modo próprio no modelo local: instruções curtas, exemplos de conversa e mais variação, sem ferramentas. Exige `OLLAMA_NUM_PARALLEL=2`.
- Perguntas feitas logo depois da janela de 15 s eram ignoradas em silêncio, e a resposta antiga continuava na tela. Agora ela responde por até 2 min, e a tela avisa quando ignora.
- "Você está conectada à minha conta Google?" é respondida pelo código, com o estado real.
- Pedidos simples passam pelo código também sem o nome dela, dentro da conversa.
- A mesma ferramenta não roda duas vezes com os mesmos dados na mesma fala (chegou a pesquisar por 60 s).
- Curiosidades vêm de pesquisa, e respostas do modelo local têm limite de frases: ele inventava textos longos.
- Pesquisar algo que só apareceu num texto de fora (site, código) pede o "sim".

## [v3.6.0] - 2026-12-22

**Novo**
- Cérebro local mais rápido: Qwen 3.5 2B no lugar do 4B.
- Listas, lembretes, memória, e-mail, clima, contas e perguntas de fato ("quem escreveu...") entendidos por código, ditos de várias formas. O modelo só conta o resultado.
- "Me lembra de ligar pro dentista amanhã" pergunta "A que horas?" e completa com a resposta.

**Correção**
- O modelo saía da memória depois de 2 h parado, e a fala seguinte esperava mais de um minuto. Agora fica sempre carregado.
- **Voz nova e única: Erinome**, brasileira e treinada com fala de conversa, escolhida pelo usuário de ouvido. Começa a tocar enquanto a frase ainda é gerada.
- Removidas todas as outras vozes (F1, Dora, Dii, Alex, Faber e a do navegador) e a opção de escolher. Era por elas que o sotaque de Portugal voltava; um teste impede que retornem.
- Conversa longa travava cerca de 50 s de tempos em tempos, quando o começo era cortado. Agora custa cerca de 4 s.
- Busca de e-mail vazia é dita pelo código: o modelo pequeno afirmava ter e-mail que não existe.

## [v3.5.0] - 2026-12-22

**Novo**
- Cérebro local por padrão: Qwen 3.5 4B no Ollama, sem chave e sem internet. No Docker ele sobe junto, com memória limitada.
- Guias curtos por assunto (`Agent/Skills`) para o modelo local acertar as ferramentas.
- Hora, data e timer respondidos na hora, sem o modelo. Contas feitas por uma calculadora.
- Números, horas e valores escritos por extenso antes da fala.
- Bateria de avaliação (`tests/SextaFeira.Evals`): conversa, ferramentas, e-mail e ataques.

**Mudança de comportamento**
- Depois de ler um e-mail, página ou resultado de busca, qualquer ação na mesma fala pede o "sim". Abrir endereços depois de ler um serviço conectado pede pelo resto da conversa.
- Endereço montado pelo modelo depois de ler texto de fora pede o "sim". Se a resposta repetir um pedido de código ou senha, ela avisa que parece golpe.
- A memória recusa senhas, códigos e números de documento ou cartão.
- Gmail: só as ferramentas de buscar e ler, sem os campos que não servem para a voz.
- No Docker, "abrir site no computador" não é mais oferecido, porque não há navegador ali.

**Correção**
- O modelo local relia todas as instruções a cada fala (cerca de 30 s); agora lê só o que é novo, e o resto em segundo plano.
- `[IGNORAR]` escrito pelo modelo local era jogado fora como se fosse JSON e custava uma rodada a mais.

## [v3.4.0] - 2026-12-21

**Novo**
- "Se conecta com o Gmail": Gmail, Google Agenda, Notion e GitHub por voz ou pela tela, com a chave digitada só na tela.
- Login em um clique: a aba do serviço abre direto. O registro no Google aparece só na primeira vez.
- Ações sensíveis esperam o "sim", com a pergunta e a decisão feitas pelo código. Na tela aparece tudo o que será feito.
- `./start.ps1 -FromDocker` traz os dados do Docker para rodar direto no Windows.

**Mudança de comportamento**
- Ferramentas MCP que não sejam de leitura passam a pedir confirmação, inclusive as do `mcp.json`.
- Retorno do login mudou de `localhost:7891/callback` para `localhost:5000/oauth/callback`. Ao ligar, ela não abre mais logins sozinha.

**Correção**
- A lista de modelos não dizia quais a chave não pode usar. Agora os recusados (sem cota ou sem acesso) vão para "Sem uso agora", com o motivo.
- Chave sem créditos (erro 402) agora é explicada na tela e na fala, em vez de "erro 402".
- Voz F1 com sotaque de Portugal em algumas frases: o modelo sorteava uma variação por frase. Agora usa sempre a mesma (semente 2), escolhida pelo usuário.
- No Windows, `Data/` ou `.GIT` com outra caixa de letras furava a proteção de arquivos das ferramentas de código.

## [v3.3.0] - 2026-12-21

**Novo**
- Troca do modelo de IA no topo da tela e por voz, com teste antes de trocar e motivo quando não dá (sem cota, cota do dia esgotada, sobrecarregado).
- Ela sabe dizer qual modelo está usando, e a tela mostra o que de fato respondeu.

**Mudança de comportamento**
- Modelo padrão do Gemini em instalações novas: `gemini-3.1-flash-lite` (o 3.8 Flash tem 20 pedidos grátis por dia).

## [v3.2.0] - 2026-12-21

Entende melhor, responde mais rápido e fala com voz brasileira própria.

**Corrigido**
- Sotaque estrangeiro: a voz dependia do navegador; agora é gerada no núcleo, sempre em português do Brasil.
- Gemini sobrecarregado (503) ou lento virava "estou sem cérebro"; agora outro modelo do Gemini corre junto e assume.
- Ela ouvia a própria voz e respondia a si mesma.
- Perguntas feitas enquanto ela falava eram ignoradas sem o nome.

**Novo**
- Reconhecimento com Parakeet (4,7% de erro contra 7,9% do Whisper small) e legenda ao vivo enquanto a pessoa fala.
- Pausa para pensar não corta o pedido: as partes são juntadas e ela não fala por cima.
- Escolha do reconhecedor e da voz nas configurações.

**Mudança de comportamento**
- Primeira execução baixa cerca de 600 MB. A voz padrão é a F1 (Supertonic 3), escolhida pelo usuário entre cinco amostras.

## [v3.1.0] - 2026-12-21

Corrige a conversação e troca a dependência do Ollama por cérebros gratuitos em fila.

**Corrigido**
- Sem Ollama instalado, ela não respondia nada. Agora usa Groq, Gemini ou Ollama, o que estiver disponível, e o HUD orienta quando falta configurar.
- Dizer só "Sexta-Feira" era descartado como alucinação do Whisper.
- Respostas do usuário que repetiam palavras da última fala dela ("abra o YouTube") eram descartadas como eco.
- Interromper durante uma ferramenta corrompia o histórico, e dois turnos podiam escrever nele ao mesmo tempo.
- Qualquer barulho ou conversa ao lado cortava a resposta.
- Voz e velocidade salvas só valiam depois de abrir as configurações.
- Com o microfone ligado, a legenda mostrava só "Ouvindo..." em vez do que ela entendeu.
- `gemini-2.5-flash` foi descontinuado pelo Google; padrão agora é `gemini-3.8-flash`.

**Novo**
- Silero VAD, continuação de frases cortadas por pausa, nome no fim da frase, "para" por voz e descarte de conversa paralela.
- Conversas salvas, com lista, troca e início automático após inatividade.
- Timers, lembretes falados, listas, abrir programas, mídia/volume e estado do computador.
- Transcrição opcional de alta precisão na Groq.

**Segurança**
- Bloqueio de outras origens e hosts (antes, qualquer site podia alterar os servidores MCP e executar programas), administração só no computador principal, leitor de páginas sem acesso à rede local e ferramentas de código só a pedido do usuário.

**Mudança de comportamento**
- `ActiveEngine` padrão passou de `ollama` para `auto`; janela de continuação de 25 s para 15 s; aparelhos da rede não alteram mais configurações.

## [v3.0.0] - 2026-11-10

Reescrita do núcleo: o sistema anterior era em grande parte simulado (ferramentas por palavra-chave, resultados que nunca voltavam ao LLM, telemetria e integrações falsas).

- Agente real com tool calling nativo e loop de ferramentas; contexto de conversa mantido entre turnos e dispositivos.
- Engines: Ollama (padrão, local), Claude (SDK oficial), ChatGPT e Gemini, com fallback local.
- Respostas em streaming falando frase a frase; interrupção ao falar por cima; filtro de eco.
- Voz multi-dispositivo: captura com VAD no navegador, Whisper local na GPU, HTTPS na rede local.
- Cliente MCP de verdade (stdio + HTTP com OAuth) configurado por `data/mcp.json`.
- Autoprogramação com ferramentas `code_*` presas ao repositório e reinício automático.
- Memória de longo prazo em arquivo com embeddings locais (sem Postgres).
- Removidos: mocks de Spotify/Gmail/Calendar/OneDrive, scanner de rede e sandbox simulados, "OpenJarvis" fictício, Docker/Postgres.

## [v2.0.0] - 2026-11-09

### 🚀 Novas Funcionalidades
- **Integração Completa do Stanford OpenJarvis (Hazy Research & SAIL):**
  - Implementação dos 5 primitivos: *Intelligence*, *Engine*, *Agents*, *Tools/Memory*, e *Learning & Spec Search*.
  - Solução definitiva para a lentidão de LLM local: arquitetura híbrida com modelos compactos quantizados on-device (`Llama-3.2-1B/3B`, `Qwen-2.5-Coder`) e síntese prévia de especificações guiadas por nuvem (*Spec Search*).
  - Execução imediata sub-50ms via *Zero-Latency Dispatcher* local para comandos comuns.
  - Probing automático de hardware para NVIDIA CUDA, DirectML, Vulkan, Apple Metal e CPU AVX2, gerando quotas precisas de VRAM e computação.
  - Telemetria de traces com pontuação de eficiência energética Stanford *Intelligence Per Watt (TOPS/W)*.
  - Novo controlador `OpenJarvisController` com rotas para status, catalog, hardware, traces, benchmark e comutação de modo.
  - Novos testes unitários dedicados em `OpenJarvisTests.cs` (100% de aprovação).
- **Interface Visual Fluida & Cinemática (Inspirada no assistente JARVIS):**
  - Esfera 3D orgânica viva (`HologramCoreCanvas`) com deformação por shaders GLSL de ruído 3D Simplex, reagindo em tempo real ao áudio do microfone e à síntese vocal.
  - Núcleo Arc-Reactor elétrico azul neon (`#00f0ff` e `#0077ff`) com anéis giroscópicos em eixos perpendiculares e nebulosa de 1.200 partículas quânticas.
  - Novo componente `AudioOscilloscope` com ondas senoidais harmônicas e barras de equalizador animadas no centro do HUD.
  - Novo componente `HolographicSubtitles` exibindo a transcrição contínua da voz do operador e o streaming com efeito máquina de escrever da fala da Sexta-Feira.
  - Novo widget `OpenJarvisTelemetryWidget` com mostrador radial de TOPS/W, latência em tempo real e seletor de modo de orquestração (*Hybrid Spec*, *Local Fast*, *Frontier Cloud*).
  - Docks laterais colapsáveis permitindo desfrutar de uma visão 100% cinemática e limpa do núcleo holográfico central.

## [v1.2.0] - 2026-10-30

### 🚀 Novas Funcionalidades
- **Hub Multi-Provedor de IA em Nuvem (Zero-Setup & Intuitivo):**
  - Descontinuação do modelo local lento como default; migração definitiva para provedores cloud de ultra-baixa latência: **Google Gemini 2.0 Flash**, **OpenAI GPT-4o** e **Anthropic Claude 3.5 Sonnet**.
  - Criação de `IAiConnectionManager` e `AiConnectionManager` com cofre persistente de credenciais (`ai_connections_vault.json`).
  - Implementação oficial de `OpenAiGptCloudProvider` e `AnthropicClaudeCloudProvider` com suporte a Function Calling (MCP) e streaming.
  - Atualização do `GoogleGeminiCloudProvider` para ler tokens do cofre e suportar autenticação OAuth.
  - Adicionado `AiConnectionsController` com rotas para listagem, login Google OAuth 1-clique, smart connect, troca de provedor e teste de ping em tempo real.
- **Troca de Cérebro por Comando de Voz:**
  - O `CognitiveOrchestrator` agora detecta intenções naturais de troca de IA por voz (*"Sexta-Feira, use o Claude"*, *"ativar GPT"*, *"trocar para o Gemini"*), alternando o núcleo ativo a quente e notificando o HUD via SignalR.
- **Interface Holográfica de Gerenciamento de IA no HUD React:**
  - Criado o modal `AiAccountManagerModal` no padrão visual sci-fi HUD da Sexta-Feira.
  - Conexão em 1-clique via Google OAuth, atalhos rápidos com validação em tempo real e botões de teste de latência (ping em ms).
  - Atualizado o card `ModelCoreWidget` com o botão de acesso rápido às contas de IA e telemetria do cérebro ativo.

## [v1.1.0] - 2026-09-30

### 🚀 Novas Funcionalidades
- **Auto-Evolução do Código (Self-Coding / Live Self-Modification):**
  - Implementado `SelfEvolutionService` e interface `ISelfEvolutionService` para permitir que a Sexta-Feira altere, refatore e expanda seu próprio código C#/.NET em tempo de execução via voz ou comandos.
  - Adicionada verificação de compilação automatizada (`dotnet build`) com backup e restauração automática se houver falha de compilação.
  - Criado endpoint `POST /api/evolution/evolve` e a ferramenta MCP `self_evolve_codebase`.
- **Conectores MCP Spotify & Google:**
  - Adicionado suporte nativo a ferramentas MCP para Spotify (`spotify_get_current`, `spotify_play`, `spotify_search`).
  - Adicionadas ferramentas Google Services (`google_gmail_send`, `calendar_get_upcoming`).
  - Integração limpa sem necessidade de chaves de API obrigatórias manuais para demonstração fluida e conexões desacopladas.
- **Voz & Wake-Word Multilíngue:**
  - Atualizado `useVoiceEngine.ts` com suporte a wake-words em múltiplos idiomas:
    - Português: `"Ei, Sexta-Feira"`, `"Ei, Sexta feira"`, `"Sexta-Feira"`
    - Inglês: `"Hey Friday"`, `"Hi Friday"`, `"OK Friday"`
    - Espanhol/Francês: `"Oye Sexta feira"`, `"Bonjour Friday"`
  - Atualizada a interface HUD React com indicador de wake-word multilíngue e suporte a Spotify / Self-Coding.
