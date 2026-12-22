using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;

namespace SextaFeira.Infrastructure.Storage;

public sealed record ConversationSummary(string Id, string Title, DateTime LastActivityUtc, int Messages);

/// <summary>Conversas salvas em data/conversations/*.json: sobrevivem a reinícios e dá para voltar a uma antiga.</summary>
public sealed partial class FileConversationStore
{
    private sealed record Saved(string Id, DateTime CreatedAtUtc, DateTime LastActivityUtc, string Title, List<AgentMessage> Messages, string? Summary = null, int SummarizedUpTo = 0);

    private const int MaxSavedMessages = 400;
    private readonly ILogger<FileConversationStore> _logger;
    private readonly string _folder;
    private readonly object _lock = new();

    public FileConversationStore(ILogger<FileConversationStore> logger, string? folder = null)
    {
        _logger = logger;
        _folder = folder ?? DataPaths.Conversations;
        Directory.CreateDirectory(_folder);
    }

    public static Conversation CreateNew() => new(Guid.NewGuid().ToString("N")[..12]);

    public void Save(Conversation c)
    {
        if (c.Count == 0) return;
        try
        {
            lock (_lock)
            {
                var path = PathFor(c.Id);
                var all = c.All();
                var cut = Math.Max(0, all.Count - MaxSavedMessages);
                var saved = new Saved(c.Id, c.CreatedAtUtc, c.LastActivityUtc, c.Title, all.Skip(cut).ToList(), c.Summary, Math.Max(0, c.SummarizedUpTo - cut));
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(saved));
                File.Move(path + ".tmp", path, overwrite: true);
            }
        }
        catch (IOException ex) { _logger.LogWarning(ex, "Não consegui salvar a conversa."); }
    }

    public Conversation? Load(string id)
    {
        if (!ValidId().IsMatch(id)) return null; // o id vem do cliente e vira nome de arquivo
        var saved = Read(PathFor(id));
        return saved == null ? null : new Conversation(saved.Id, saved.Messages, saved.CreatedAtUtc, saved.LastActivityUtc, saved.Summary, saved.SummarizedUpTo);
    }

    public IReadOnlyList<ConversationSummary> List(int limit = 30) =>
        new DirectoryInfo(_folder).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(limit)
            .Select(f => Read(f.FullName)).OfType<Saved>()
            .Select(s => new ConversationSummary(s.Id, s.Title, s.LastActivityUtc, s.Messages.Count(m => m.Role == Roles.User)))
            .OrderByDescending(s => s.LastActivityUtc).ToList();

    private Saved? Read(string path)
    {
        try { lock (_lock) return File.Exists(path) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            _logger.LogWarning(ex, "Conversa ilegível: {File}", Path.GetFileName(path));
            return null;
        }
    }

    private string PathFor(string id) => Path.Combine(_folder, id + ".json");

    [GeneratedRegex("^[a-z0-9]{1,32}$")]
    private static partial Regex ValidId();
}
