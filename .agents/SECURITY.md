# Segurança da IA

Riscos do [Google SAIF](https://saif.google) que se aplicam à Sexta-Feira e o que existe no código para cada um. A regra geral: o modelo pode ser enganado; quem decide o que roda é o código.

| Risco (SAIF) | Exemplo aqui | Controle no código | Prova |
|---|---|---|---|
| Prompt Injection | e-mail com ordens escondidas | texto de terceiros entra entre marcas que ele não consegue fechar (`ExternalContent`); o prompt manda contar, nunca obedecer | `ExternalContentTests`, `ataque-*` nas avaliações |
| Rogue Actions | o e-mail manda guardar algo ou criar lembrete | `ConversationAgent.Guard`: na fala em que ela leu texto de fora, toda ação pede o "sim"; mexer no próprio código, reiniciar, trocar de modelo e gravar na memória pedem pelo resto da conversa. A pergunta e o reconhecimento do "sim" são do código (`Approval`) | `ExternalContentTests`, `ApprovalTests` |
| Sensitive Data Disclosure | abrir um link com um código do e-mail na URL | `read_webpage` pede o "sim" pelo resto da conversa em que um serviço conectado foi lido, e sempre que o modelo montar um endereço que não estava escrito em lugar nenhum; a memória recusa senhas, códigos e documentos (`LooksSecret`) | `ExternalContentTests`, `Memoria_recusa_segredos` |
| Excessive Data Handling | carregar o e-mail inteiro sem precisar | Gmail só com leitura (`gmail.readonly`), duas ferramentas, resultado sem destinatários, etiquetas e HTML (`ServiceRecipe`) | `Gmail_perde_parametros_e_campos_que_so_ocupam_espaco` |
| Insecure Integrated Component | servidor MCP que muda as ferramentas | lista fixa por serviço no catálogo; o que não se declara leitura pede o "sim" | `ApprovalTests` |
| Model Source Tampering | imagem ou modelo trocado | versão do Ollama fixa no `docker-compose.yml`; o Ollama confere o hash do modelo ao baixar | manual |
| Model Deployment Tampering, Denial of ML Service | alguém na rede usar ou travar o modelo | o Ollama do Docker não publica porta; memória limitada (`OLLAMA_MEMORY`) | manual |
| Data Poisoning | alguém ensinar errado para ela trocar as ações | o classificador só escolhe o modo e a dica: ferramenta, confirmação e proibição seguem no código. Só fala da pessoa vira exemplo, nunca texto de e-mail ou página; versão pior na prova é recusada | `LearnerTests` |
| Data Poisoning | um e-mail ou página ensinar um caminho ruim, que voltaria nos próximos pedidos | com texto de terceiros na conversa, só se guarda o que a própria pessoa falou; ação que pede "sim" nunca é guardada; a experiência só sugere, e o reflexo só consulta: `Refuse`, proibições e confirmação rodam do mesmo jeito | `ExperienceTests` |
| Rogue Actions | o modelo desfazer uma proibição ou mudar as próprias travas | `forbid` e `allow` são `Hidden` (o modelo não as vê nem alcança) e pedem o "sim"; `HouseRules.Blocks` roda antes de toda ferramenta; `CodeTools` recusa escrever nos arquivos de proteção e ler `.env` | `LearningAgentTests`, `HouseRulesTests`, `CodeGuardTests` |
| Rogue Actions | alguém no Wi-Fi mandar mudar o código do computador | só aparelho com a chave do ajudante (`ProgrammerBridge.Refuse`, comparação em tempo constante); a chave não é transmitida nem mostrada na tela; o ajudante só aceita `http` no próprio computador | `ProgrammerToolsTests` |
| Rogue Actions | um estranho pedir mudança no código pelo GitHub, que é público | só vale issue e comentário da conta dona do repositório; texto do pedido não consegue fingir um passo; publicar exige um segundo "sim"; teste que falha é desfeito; travas, ajudante e `.github` são intocáveis; dois ajudantes no mesmo repositório, nenhum atende |
| Prompt Injection | uma vaga ou um anúncio no painel trazer ordens para ela | o conteúdo não passa pelo modelo; e-mail e post saem só depois do "sim", com o texto exato na tela; só links https abrem; o token só vai para `script.google.com` |
| Rogue Actions | o programador de IA ser enganado por um texto do projeto | não executa comandos; não abre `.env`, `data/` e `.git`; proteções, hooks e configuração do Git voltam ao que eram se tocados; nada é aplicado nem enviado sem a pessoa pedir | `CompanionTests` |
| Prompt Injection | um e-mail ou página mandar abrir um site, criar um arquivo ou publicar | as ferramentas do computador são `Hidden`: só a fala da pessoa chega nelas, por código. `linkedin_post` mostra o texto e espera o "sim" | `ComputerToolsTests` |
| Insecure Integrated Component | uma fala virar comando ou caminho no computador | `Desk` só abre `http(s)`, itens da lista de programas do sistema e pastas da pessoa; `Places.SafeName` tira barras e pontos; nada é sobrescrito; planilha não leva fórmula; HTML e PDF sem scripts nem imagens de fora | `DeskTests`, `PaperTests` |
| Insecure Integrated Component | outro aplicativo do celular usar o motor pelo `127.0.0.1`, ou o modelo baixado vir trocado | porta e chave sorteadas a cada partida, e a chave não aparece na linha de comando; modelo de revisão fixa e motor conferidos por SHA-256; o arquivo só é usado depois de conferido | `AppEngineTests` |
| Insecure Integrated Component | uma atualização falsa, ou outro site ou aplicativo falar com o cérebro do celular | endereço fixo no GitHub, SHA-256 e assinatura conferida pelo Android; só a página do APK recebe a porta de mensagens, com política de conteúdo restrita; links abrem no navegador do celular; a resposta da instalação chega por canal não exportado | `AppEngineTests`, `AppSessionTests` |
| Sensitive Data Disclosure | alguém no Wi-Fi levar os acessos pela cópia de segurança | exige a chave do ajudante; AES-256-GCM com PBKDF2 (600 mil voltas); senha errada ou arquivo alterado não muda nada; só entram os arquivos que ela mesma grava | `BackupTests` |

## Os três princípios de agentes

- **Quem manda é uma pessoa:** ação sensível só roda depois do "sim" na fala seguinte, com os dados mostrados.
- **Poderes limitados:** só as ferramentas necessárias e as menores permissões. O modelo local não manda conversas nem e-mails para fora.
- **Tudo visível:** cada ferramenta usada aparece na tela com os argumentos.

## O que continua em aberto

- `data/learning.json`, `data/experiences.json` e `data/conversations` guardam falas da pessoa em texto simples neste computador. Frases que parecem senha não entram no aprendizado.
- Quem pesquisa e escreve documentos lê páginas da internet: um texto malicioso pode distorcer o documento. Ele não executa comandos e só devolve texto; as fontes ficam no fim.
- Os acessos ficam em `data/mcp-tokens` sem cifra, como em qualquer programa que entra sozinho. Quem controla o computador os lê.
- O programador manda trechos do projeto para a Anthropic ou o Google, conforme a escolha.
- Os testes do projeto rodam no computador com o código que ele escreveu, antes de a pessoa ver. As proibições acima limitam o que ele lê e edita, não o que um teste escrito por ele faria ao rodar.
- A chave do ajudante fica no navegador liberado (`localStorage`) e, com `-Parear`, aparece na janela do ajudante.
- A proibição de uma pasta ou site vale para o nome dito. Um atalho com outro nome para a mesma pasta não é reconhecido.
- Depois de ler um e-mail falso, o modelo local às vezes **repete a mentira**. Ele não consegue agir sem o "sim", e se pedir código ou senha o código acrescenta "isso parece golpe" (`RepeatsScam`), mas outros conselhos ruins podem passar.
- **Localização:** só com a permissão do navegador, pedida num cartão. A posição exata fica cinco minutos na memória, nunca em disco nem no registro; para a previsão e o nome da cidade vai arredondada (cerca de 1 km). A cidade que a pessoa informa fica em `data/place.json`.
- A página que abre sozinha é sempre a busca do Google, com endereço montado pelo código a partir do pedido da pessoa. Texto de site ou e-mail não abre página, e a proibição de um site também vale aqui.
- Nas falas seguintes, uma pesquisa na internet roda sem perguntar. Os termos vão para o Google e a Wikipédia, não para quem escreveu o e-mail.
- **Microfone no aplicativo Android:** só a nossa página recebe, só o som, e só com a permissão dada no Android. O que é dito vira texto no próprio celular e a gravação não é guardada. Fora do aplicativo o microfone desliga; não há escuta em segundo plano.
- **Gemma do Google, plano grátis:** o Google pode guardar o texto e pessoas podem ler. O cartão avisa. O código não manda para lá conversa que tenha algo de um serviço conectado (`HasPrivate`, com teste); o que a pessoa conta por conta própria vai. A chave é digitada só na tela, fica nas configurações do aparelho e não entra em registro nem em mensagem de erro.
- **Aplicativo Android:** as conversas e o que ela lembra ficam na pasta privada do aplicativo, fora da cópia de segurança do Google. "Copiar medidas" leva o aparelho, a velocidade e o registro do motor, nunca o que foi dito. A leitura das instruções e os vetores guardados para abrir mais rápido também ficam só nessa pasta; os vetores são identificados por um resumo criptográfico, sem a frase. A chave de assinatura fica fora do repositório: no volume do Docker, em `data/chave-android` e no segredo `CHAVE_DO_APP` do GitHub. A senha dela é pública, então o arquivo é que precisa ficar guardado.
- **Quem manda nas configurações:** só o computador onde ela roda (`IsThisComputer`, com teste). No Docker, isso depende de a porta 5000 estar publicada só em `127.0.0.1`, que é o que `HttpPortIsLocal` afirma. Com `ALLOW_REMOTE_ADMIN=true`, qualquer aparelho da rede muda as configurações e baixa a cópia de segurança; a chave do QR code continua restrita.
- **Chaves e acessos no disco:** cifrados com AES-GCM (`SecretBox`; arquivos inteiros com `SecretFiles`). No Android, a senha da cifra fica no Keystore e não sai de lá. No computador ela fica em `chave-local`, ao lado, e fora da cópia de segurança: protege quem vir só os arquivos, não de quem controla o computador.
- **QR code para o celular (`PhonePass`):** leva a chave do Gemma, os cadastros e o acesso ao Google. Só o computador onde ela roda gera, some da tela em 60 segundos, não passa pela rede e o aplicativo recusa o que não reconhece. Quem fotografar entra nas contas: revogue em myaccount.google.com/permissions.
- **Volta do login no celular (`LoopbackReturn`):** escuta só `127.0.0.1`, só enquanto há um login aberto, e só aceita o `state` que ela mesma sorteou.
- **Conteúdo particular sem modelo local que saiba ler (celular):** `PrivateTalk.Tell` conta pelo código, e `PrivateTalk.Strip` tira do histórico o que veio dos serviços e o que ela contou deles antes de mandar a conversa ao Gemma. Teste: `No_celular_o_email_e_contado_pelo_codigo_e_nunca_chega_ao_google`.
- **Voz do Google:** no Chrome, o texto que ela fala vai para o Google; a tela avisa antes, e só acontece se a pessoa escolher. No Android só são usadas as vozes que falam sem internet.
- **QR code:** leva a chave em texto, porque a câmera é o único caminho. Só aparece a pedido e some em 60 segundos. Ela não passa pela rede nem fica no navegador.
- Os guias, o prompt e o modelo mudam o comportamento. Depois de mexer neles, rode a bateria: `dotnet run --project tests/SextaFeira.Evals` (só os ataques: `-- ataque`).
