using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>Histórico de uma conversa (compartilhado por todos os dispositivos do usuário).</summary>
public sealed class Conversation
{
    private const int OldToolOutputChars = 500;

    private readonly List<AgentMessage> _messages;
    private readonly object _lock = new();

    public string Id { get; }
    public DateTime CreatedAtUtc { get; }
    public DateTime LastActivityUtc { get; private set; }

    public Conversation(string id, IEnumerable<AgentMessage>? messages = null, DateTime? createdAtUtc = null, DateTime? lastActivityUtc = null)
    {
        Id = id;
        _messages = messages?.ToList() ?? [];
        CreatedAtUtc = createdAtUtc ?? DateTime.UtcNow;
        LastActivityUtc = lastActivityUtc ?? DateTime.UtcNow;
        CloseOpenTurn();
    }

    public int Count { get { lock (_lock) return _messages.Count; } }

    /// <summary>Título para listas: a primeira fala do usuário.</summary>
    public string Title
    {
        get
        {
            lock (_lock)
            {
                var first = _messages.FirstOrDefault(m => m.Role == Roles.User)?.Content.Trim();
                if (string.IsNullOrEmpty(first)) return "Nova conversa";
                return first.Length <= 60 ? first : first[..60] + "…";
            }
        }
    }

    public void Add(AgentMessage message)
    {
        lock (_lock) { _messages.Add(message); LastActivityUtc = DateTime.UtcNow; }
    }

    /// <summary>Volta a conversa ao ponto <paramref name="count"/> (fala que não era para a assistente ou que foi completada).</summary>
    public void TruncateTo(int count)
    {
        lock (_lock) { if (count >= 0 && count < _messages.Count) _messages.RemoveRange(count, _messages.Count - count); }
    }

    /// <summary>
    /// Um turno interrompido no meio de uma ferramenta deixa chamadas sem resultado, e as APIs recusam
    /// TODOS os pedidos seguintes com esse histórico. Preenche as respostas que faltam.
    /// </summary>
    public void CloseOpenTurn()
    {
        lock (_lock)
        {
            for (var i = 0; i < _messages.Count; i++)
            {
                if (_messages[i].ToolCalls is not { Count: > 0 } calls) continue;
                var end = i + 1;
                var answered = new HashSet<string?>();
                while (end < _messages.Count && _messages[end].Role == Roles.Tool) answered.Add(_messages[end++].ToolCallId);
                foreach (var call in calls.Where(c => !answered.Contains(c.Id)))
                    _messages.Insert(end++, AgentMessage.ToolResult(call, "Erro: interrompido pelo usuário antes de terminar."));
                i = end - 1;
            }
        }
    }

    public IReadOnlyList<AgentMessage> All() { lock (_lock) return _messages.ToList(); }

    /// <summary>
    /// Últimas mensagens para enviar ao modelo. Começa sempre em uma fala do usuário (nunca deixa resultado de
    /// ferramenta órfão) e encurta resultados de ferramentas de turnos antigos, que só gastariam contexto.
    /// </summary>
    public IReadOnlyList<AgentMessage> Snapshot(int maxMessages)
    {
        lock (_lock)
        {
            var lastUser = _messages.FindLastIndex(m => m.Role == Roles.User);
            var start = Math.Max(0, _messages.Count - maxMessages);
            while (start < _messages.Count && _messages[start].Role != Roles.User) start++;
            // Turno atual com muitas rodadas de ferramentas: nunca corta a própria pergunta.
            if (lastUser >= 0 && start > lastUser) start = lastUser;

            return _messages.Skip(start).Select((m, k) =>
                m.Role == Roles.Tool && start + k < lastUser && m.Content.Length > OldToolOutputChars
                    ? m with { Content = m.Content[..OldToolOutputChars] + "…(resumido)" }
                    : m).ToList();
        }
    }
}
