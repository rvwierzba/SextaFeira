# Para agentes de código

Leia antes de mudar qualquer coisa: [.agents/CONVENTIONS.md](.agents/CONVENTIONS.md), [.agents/ARCHITECTURE.md](.agents/ARCHITECTURE.md) e [.agents/SECURITY.md](.agents/SECURITY.md).

1. **Toda implementação vale para todas as versões que existem** (web/servidor e, quando houver, o aplicativo Android). O que ela sabe fazer fica em `Domain` e `Application`; cada aparelho só troca as peças dele.
2. Em português a voz é a Erinome, a não ser que a pessoa escolha a do Google nas configurações. Não troque o padrão nem crie outra reserva.
3. Regras de segurança ficam no código, com teste.
4. Rode os testes e a build da tela, e atualize a documentação no mesmo commit.
