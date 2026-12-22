# Plano de evolução

Cada etapa só fecha com testes automáticos, teste real por voz, documentação atualizada e o "ok" do usuário. As etapas ainda não construídas são proposta, não decisão.

| Etapa | Entrega | Situação |
|---|---|---|
| 0 | Trocar o modelo pela tela e por voz | pronta |
| 1 | Base segura: rodar no Windows, confirmação obrigatória, conexões por voz | pronta; falta o login com as contas reais |
| 2 | Memória que aprende e localização | proposta |
| 3 | Spotify | pronta; falta o login com a conta real |
| 4 | Gmail | leitura pronta; faltam rascunho e envio |
| 5 | Autoprogramação | pronta |
| 5b | Computador por voz: sites, programas, pastas, documentos e imagens | pronta; falta testar em macOS |
| 6 | LinkedIn (só publicar) | pronta; falta o login com a conta real |
| 7 | Instalador e cópia de segurança | pronta |
| 8 | Aplicativo de celular independente (Android; iOS só documentado) | pedido pelo usuário; não começou |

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

Pronto: tocar música, artista ou playlist pela conta (Premium), e pausar, pular e volume pelas teclas de mídia do computador. Falta: fila, "gostei" e escolher o aparelho.

## Etapa 4: Gmail

Pronto: leitura e resumo por voz, só com as duas ferramentas necessárias, e a trava depois de ler texto de terceiros (ver SECURITY.md). Falta: rascunhos; envio por último e sempre com confirmação.

## Etapa 5: autoprogramação (pronta)

Ver "Ajudante" em ARCHITECTURE.md. Decisões do usuário em 22/12/2026: ela continua no Docker, trabalha direto no repositório (sem cópia), e pergunta a cada pedido se usa o Claude ou o Antigravity.

Medido com o mesmo pedido real (botão para copiar a conversa), uma vez cada: Claude, uns 100 s e com teste novo; Antigravity, uns 150 s, só na tela. Os dois passaram nos testes. É pouco para dizer qual é melhor.

Falta: uma revisão por um segundo programador antes de entregar; mostrar ao vivo o que ele está fazendo; testar em macOS.

## Etapa 6: LinkedIn

A API aberta permite publicar em nome do usuário. Não encontramos acesso aberto para ler mensagens ou o feed, e automatizar o site por robô pode violar os termos e bloquear a conta. Pronto: ela mostra o texto, o usuário aprova, ela publica.

## Etapa 8: aplicativo de celular

**Pedido (22/12/2026):** usar a Sexta-feira de qualquer lugar, com tudo rodando no próprio celular e o computador desligado. Só Android: o iOS fica documentado aqui, porque gerar o aplicativo exige um Mac, que o usuário não tem. Tudo o que for feito depois precisa valer para web e celular (ver CONVENTIONS.md).

**Aparelho de referência:** Galaxy A37 5G, Exynos 1480 (8 núcleos, até 2,75 GHz), 7,23 GB de memória, Android 17 (API 37), 256 GB. No relatório do aparelho, 4,76 GB de memória já estavam em uso: sobravam cerca de 2,5 GB.

**Proposta, ainda não testada:** .NET MAUI, para aproveitar `Domain` e `Application` em C# e a mesma tela em React dentro do aplicativo. Mudam só as peças de cada aparelho: modelo, voz, microfone, arquivos e login.

Ordem sugerida:

1. **Medir antes de construir:** no aparelho de referência, a velocidade do modelo local, do reconhecimento e da voz Erinome, e a memória usada. O modelo de hoje ocupa cerca de 3,6 GB no computador, mais do que sobrava no celular: é o maior risco do plano. Medir em três modos: processador, placa gráfica e NPU. O chip tem NPU (6K MAC, segundo a Samsung, informado pelo usuário), mas não sabemos se os programas que rodam o modelo conseguem usá-la: o plano precisa funcionar sem ela, e ela não resolve a falta de memória.
2. Separar de `Infrastructure` e `WebApi` o que o celular também usa (memória, lembretes, listas, serviços conectados, a sessão de conversa).
3. Aplicativo Android com conversa por voz, clima, pesquisa, lembretes, listas e serviços.
4. Conferir as três versões a cada mudança: testes comuns, build da web e build do aplicativo.
5. iOS, só se um dia houver um Mac para gerar o aplicativo e uma conta de desenvolvedor da Apple para distribuir. Até lá, não use nada que só exista no Android fora das peças do Android.

**Em aberto:** o que fazer se o modelo ficar lento nele (outro menor, ou uma nuvem gratuita com o "ok" do usuário); o retorno do login de cada serviço num aplicativo; se memória e conversas devem ser as mesmas no computador e no celular. Mexer no computador continua dependendo dele ligado.
