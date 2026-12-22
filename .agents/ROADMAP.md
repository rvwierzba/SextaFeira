# Plano de evolução

Cada etapa só fecha com testes automáticos, teste real por voz, documentação atualizada e o "ok" do usuário. As etapas ainda não construídas são proposta, não decisão.

| Etapa | Entrega | Situação |
|---|---|---|
| 0 | Trocar o modelo pela tela e por voz | pronta |
| 1 | Base segura: rodar no Windows, confirmação obrigatória, conexões por voz | pronta; falta o login com as contas reais |
| 2 | Memória que aprende e localização | proposta |
| 3 | Spotify | proposta |
| 4 | Gmail | leitura pronta; faltam rascunho e envio |
| 5 | Autoprogramação | pronta |
| 5b | Abrir programas e sites por voz, pelo ajudante | proposta |
| 6 | LinkedIn (só publicar) | proposta |

## Limites que moldam o plano

- **Modelo local:** o cérebro é o Gemma 4 E2B no processador (no lugar do Qwen 3.5 2B em 22/12/2026, porque o Qwen respondia bobagem no papo; por decisão do usuário. Se não bastar: Gemma 4 E4B, depois avaliar o OpenJarvis; em 21/12/2026: nada pago, sem o Gemini). Conversa e ferramentas simples funcionam; programar não (quem programa é o Claude ou o Antigravity, etapa 5). Um segundo modelo ao mesmo tempo não cabe na memória com folga.
- **Cota grátis do Gemini:** o Google recusou a chave com limite de **20 pedidos por dia** no 3.8 Flash e no 3.7 Flash, e limite zero no 3.1 Pro e no 4 Neon e Carbon (medido em 21/12/2026). Um pedido com ferramenta gasta dois ou mais. Conversa: Flash Lite. Programar exige um modelo forte com cota maior.
- **Docker:** o container não enxerga o repositório nem os programas do computador. Quem faz essa ponte é o ajudante; hoje, só para código.

## Etapa 1: base segura (pronta)

Ver `Approval`, `ServiceCatalog` e `-FromDocker` em ARCHITECTURE.md e no README. Testado com um serviço falso local (login, leitura de e-mail com ordem maliciosa, envio só após o "sim"). Nos servidores reais do Google e do Notion, conferido até a página de login; GitHub não foi testado.

## Etapa 2: memória e localização

- **Memória:** ao fim da conversa, extrair fatos duradouros (preferências, pessoas, projetos), juntar repetidos e corrigir os que mudaram. Tudo visível e apagável na tela e por voz. Não guardar senhas, saúde ou dinheiro sem pedido.
- **Aprender com o uso:** pronto (ver ARCHITECTURE.md). Falta mostrar na tela o que foi aprendido, com botão de apagar; hoje as regras saem por voz.
- **Busca por sentido** sem Ollama: hoje, sem ele, a busca é só por palavras iguais. Avaliar um modelo de embeddings local pequeno, medindo com frases reais.
- **Resumo de conversas:** pronto dentro da mesma conversa; falta retomar "aquilo de ontem" numa conversa nova.
- **Localização:** pelo navegador de cada aparelho, com permissão, usada só quando a pergunta precisa e sem histórico.

## Etapa 3: Spotify

API oficial. Exige conta **Premium** do dono do app e cadastro de um app gratuito no painel do Spotify. Entrega: tocar, pausar, pular, buscar, playlists. Antes de construir: confirmar no painel quais comandos de reprodução a camada Personal libera.

## Etapa 4: Gmail

Pronto: leitura e resumo por voz, só com as duas ferramentas necessárias, e a trava depois de ler texto de terceiros (ver SECURITY.md). Falta: rascunhos; envio por último e sempre com confirmação.

## Etapa 5: autoprogramação (pronta)

Ver "Ajudante" em ARCHITECTURE.md. Decisões do usuário em 22/12/2026: ela continua no Docker, trabalha direto no repositório (sem cópia), e pergunta a cada pedido se usa o Claude ou o Antigravity.

Medido com o mesmo pedido real (botão para copiar a conversa), uma vez cada: Claude, uns 100 s e com teste novo; Antigravity, uns 150 s, só na tela. Os dois passaram nos testes. É pouco para dizer qual é melhor.

Falta: uma revisão por um segundo programador antes de entregar; mostrar ao vivo o que ele está fazendo; testar em macOS.

## Etapa 6: LinkedIn

A API aberta permite publicar em nome do usuário. Não encontramos acesso aberto para ler mensagens ou o feed, e automatizar o site por robô pode violar os termos e bloquear a conta. Proposta: ela escreve, o usuário aprova, ela publica.
