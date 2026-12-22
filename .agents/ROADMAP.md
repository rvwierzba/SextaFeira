# Plano de evolução

Cada etapa só fecha com testes automáticos, teste real por voz, documentação atualizada e o "ok" do usuário. As etapas ainda não construídas são proposta, não decisão.

| Etapa | Entrega | Situação |
|---|---|---|
| 0 | Trocar o modelo pela tela e por voz | pronta |
| 1 | Base segura: rodar no Windows, confirmação obrigatória, conexões por voz | pronta; falta o login com as contas reais |
| 2 | Memória que aprende e localização | proposta |
| 3 | Spotify | proposta |
| 4 | Gmail | leitura pronta; faltam rascunho e envio |
| 5 | Autoprogramação | proposta |
| 6 | LinkedIn (só publicar) | proposta |

## Limites que moldam o plano

- **Modelo local:** o cérebro é o Gemma 4 E2B no processador (no lugar do Qwen 3.5 2B em 22/12/2026, porque o Qwen respondia bobagem no papo; por decisão do usuário. Se não bastar: Gemma 4 E4B, depois avaliar o OpenJarvis; em 21/12/2026: nada pago, sem o Gemini). Conversa e ferramentas simples funcionam; programar não (ver etapa 5). Um segundo modelo ao mesmo tempo não cabe na memória com folga.
- **Cota grátis do Gemini:** o Google recusou a chave com limite de **20 pedidos por dia** no 3.8 Flash e no 3.7 Flash, e limite zero no 3.1 Pro e no 4 Neon e Carbon (medido em 21/12/2026). Um pedido com ferramenta gasta dois ou mais. Conversa: Flash Lite. Programar exige um modelo forte com cota maior.
- **Docker:** o container não enxerga o repositório, o login do Git nem os programas do Windows. Autoprogramação e controle do computador precisam dela rodando direto no Windows (`start.ps1`). O Docker continua valendo para servidores.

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

## Etapa 5: autoprogramação

O que existe hoje (`CodeTools`) não basta: edita a pasta de trabalho direto, `code_commit` leva tudo com `git add -A` e `code_revert` sem arquivo apaga qualquer mudança não salva, inclusive do usuário.

Fluxo proposto:
1. **Entender:** ela repete o pedido e pergunta o que faltar.
2. **Isolar:** cria uma cópia separada (`git worktree`) a partir da `main`. A pasta do usuário não é tocada.
3. **Planejar:** lê `.agents/` e o código relacionado e diz em duas frases o que vai mudar.
4. **Fazer** em segundo plano, com aviso de andamento; dá para continuar conversando.
5. **Provar:** compilar, rodar todos os testes, criar teste para o que mudou e subir a versão nova em outra porta. Falhou três vezes: para e conta o motivo.
6. **Revisar:** uma segunda passada, sem ver o raciocínio da primeira, procura erros, segredos e mudanças fora do pedido.
7. **Documentar:** CHANGELOG e, se for o caso, ARCHITECTURE no mesmo commit.
8. **Entregar:** resumo falado e diff na tela. Só com "pode aplicar" entra na `main`; envio ao GitHub é uma segunda confirmação.
9. **Voltar atrás:** se a versão nova não subir, a anterior volta sozinha.

Fora do alcance dela, conferido no código: `data/`, chaves, as próprias regras de confirmação e de proteção, e apagar testes para fazê-los passar.

**Quem programa** (a decidir): um agente de código pronto (ex.: Claude Code, que usaria o plano do usuário; conferir as regras de cobrança antes) dirigido por ela, ou o laço próprio com um modelo de API. O primeiro é mais confiável. O modelo local de 4B não serve para isso, e com a cota grátis do Gemini o segundo não termina uma tarefa média.

**Apostila de C#:** não entra. Modelos fortes já sabem C#; o que falta é o contexto deste projeto, que vem de `.agents/`, dos testes e de um mapa do código gerado a cada mudança.

**Prova antes de liberar:** 10 pedidos reais de tamanhos diferentes, contando quantos ficam certos sem ajuda.

## Etapa 6: LinkedIn

A API aberta permite publicar em nome do usuário. Não encontramos acesso aberto para ler mensagens ou o feed, e automatizar o site por robô pode violar os termos e bloquear a conta. Proposta: ela escreve, o usuário aprova, ela publica.
