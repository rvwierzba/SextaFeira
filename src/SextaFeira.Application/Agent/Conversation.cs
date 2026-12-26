using SextaFeira.Domain.Agent;

namespace SextaFeira.Application.Agent;

/// <summary>Histórico de uma conversa (compartilhado por todos os dispositivos do usuário).</summary>
public sealed class Conversation
{
    private const int OldToolOutputChars = 500;
    private const int TrimStep = 12;

    private readonly List<AgentMessage> _messages;
    private readonly object _lock = new();

    /// <summary>Resumo do que já saiu da janela enviada ao modelo, e até que mensagem ele vai.</summary>
    public string? Summary { get; private set; }
    public int SummarizedUpTo { get; private set; }

    public string Id { get; }
    public DateTime CreatedAtUtc { get; }
    public DateTime LastActivityUtc { get; private set; }

    public Conversation(string id, IEnumerable<AgentMessage>? messages = null, DateTime? createdAtUtc = null, DateTime? lastActivityUtc = null, string? summary = null, int summarizedUpTo = 0)
    {
        Id = id;
        // Nome de função escrito numa resposta antiga ensina o modelo a escrever de novo.
        _messages = messages?.Select(m => m.Role == Roles.Assistant ? m with { Content = WrittenCalls.Strip(m.Content) } : m).ToList() ?? [];
        if (summarizedUpTo > 0 && summarizedUpTo <= _messages.Count) (Summary, SummarizedUpTo) = (summary, summarizedUpTo);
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

    public void SetNote(int index, string note)
    {
        lock (_lock) { if (index >= 0 && index < _messages.Count) _messages[index] = _messages[index] with { Note = note }; }
    }

    /// <summary>A fala em <paramref name="index"/> foi respondida por quem viu conteúdo particular.</summary>
    public void Hide(int index)
    {
        lock (_lock) { if (index >= 0 && index < _messages.Count) _messages[index] = _messages[index] with { Private = true }; }
    }

    /// <summary>Volta a conversa ao ponto <paramref name="count"/> (fala que não era para a assistente ou que foi completada).</summary>
    public void TruncateTo(int count)
    {
        lock (_lock)
        {
            if (count < 0 || count >= _messages.Count) return;
            _messages.RemoveRange(count, _messages.Count - count);
            if (count < SummarizedUpTo) (Summary, SummarizedUpTo) = (null, 0);
        }
    }

    public void SetSummary(string summary, int upTo)
    {
        lock (_lock) if (upTo > SummarizedUpTo && upTo <= _messages.Count) (Summary, SummarizedUpTo) = (summary, upTo);
    }

    /// <summary>As falas que vão ficar de fora do próximo pedido e ainda não estão no resumo.</summary>
    public (IReadOnlyList<AgentMessage> Messages, int UpTo) ToSummarize(int maxMessages)
    {
        lock (_lock)
        {
            var (start, _) = Window(_messages.Count, maxMessages); // a próxima fala entrará no fim
            return start > SummarizedUpTo ? (_messages.GetRange(SummarizedUpTo, start - SummarizedUpTo), start) : ([], start);
        }
    }

    /// <summary>Onde começa o que é enviado, e até onde os resultados de ferramentas são antigos.</summary>
    private (int Start, int Old) Window(int lastUser, int maxMessages)
    {
        var step = Math.Min(TrimStep, Math.Max(1, maxMessages / 2));
        // Conta até a pergunta atual: as ferramentas deste turno não podem mudar o corte no meio dele.
        var count = lastUser + 1;
        var start = count <= maxMessages ? 0 : (count - maxMessages + step - 1) / step * step;
        while (start < _messages.Count && _messages[start].Role != Roles.User) start++;
        // Turno atual com muitas rodadas de ferramentas: nunca corta a própria pergunta.
        if (lastUser >= 0 && start > lastUser) start = lastUser;
        return (start, lastUser / step * step);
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
    /// ferramenta órfão) e encurta resultados de ferramentas de turnos antigos, que só gastariam contexto. Corta em blocos, não a cada fala: enquanto o começo
    /// não muda, o modelo local não precisa reler a conversa.
    /// </summary>
    public IReadOnlyList<AgentMessage> Snapshot(int maxMessages)
    {
        lock (_lock)
        {
            var lastUser = _messages.FindLastIndex(m => m.Role == Roles.User);
            var (start, old) = Window(lastUser, maxMessages);
            return _messages.Skip(start).Select((m, k) =>
                m.Role == Roles.Tool && start + k < old ? m with { Content = ExternalContent.Cut(m.Content, OldToolOutputChars) }
                : k == 0 && start > 0 && Summary != null && m.Role == Roles.User ? m with { Content = $"<nota>antes disto, vocês já conversaram: {Summary}</nota>\n{m.Content}" } : m)
                .Where(m => m.Role != Roles.Assistant || m.Content.Length > 0 || m.ToolCalls is { Count: > 0 } || m.EngineState != null).ToList();
        }
    }
}
