# Convenções

## Uma mudança, todas as versões

Regra do usuário (22/12/2026), para pessoas e agentes: **toda implementação vale para todos os clientes**. Hoje existe a versão web/servidor (computador, tablet e navegador do celular); o aplicativo de celular está planejado (Etapa 8 do [ROADMAP.md](ROADMAP.md)).

- O que ela sabe fazer fica em `Domain` e `Application`, sem depender de Docker, servidor, Windows ou navegador. O que muda de aparelho para aparelho fica atrás de uma interface de `Domain` (`IChatEngine`, `ISpeechToText`, `ITextToSpeech`, `IComputerBridge`...).
- A tela é uma só (`SextaFeira.Web`), feita primeiro para o celular. Não crie uma segunda tela para o mesmo recurso.
- Se um recurso não puder existir em um cliente (mexer no computador com ele desligado, por exemplo), ela diz isso com clareza, e o README registra a diferença.
- Só está pronto quando: funciona em cada cliente que existe, tem teste, e README, `.agents` e CHANGELOG foram atualizados no mesmo commit.

## Código

- C# / .NET 10, `Nullable` habilitado, namespaces = pastas. Textos para o usuário em português do Brasil.
- Nada de dados simulados: se algo não está configurado ou falhou, diga isso (no log, no `/api/status` ou na fala). Nunca invente resultados.
- Ferramenta que envia, publica ou apaga algo declara `approval` no `FunctionTool`. Regras de segurança ficam no código, nunca só no prompt.
- Ferramentas retornam texto curto e útil para o modelo; erros começam com "Erro:" em vez de lançar exceção para o agente.
- Chaves e dados pessoais ficam em `data/` (fora do git). Nunca registre chaves em log.
- Frontend: React + TypeScript; chamadas sempre por caminho relativo (`/api`, `/hubs`) para funcionar em qualquer dispositivo da rede.
- Mudou o protocolo do ajudante? Feche e abra o `ajudante` e reconstrua o container: os dois precisam da mesma versão.
- Rode `dotnet test -c Release` e `npm run build` (em `src/SextaFeira.Web`) antes de concluir uma mudança.
