using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.Infrastructure.Storage;

/// <summary>Exemplos aprendidos em data/learning.json. São frases da pessoa: ficam só neste computador, e nunca as que parecem senha.</summary>
public sealed class FileLearningStore(string? path = null) : ILearningStore
{
    private readonly string _path = path ?? DataPaths.Learning;
    public IReadOnlyList<LearnedExample> Load() => JsonFile.Read<List<LearnedExample>>(_path) ?? [];
    public void Save(IReadOnlyList<LearnedExample> examples) => JsonFile.Write(_path, examples.Where(e => !BuiltinTools.LooksSecret(e.Text)).ToList());
}

/// <summary>Experiências em data/experiences.json. Também são frases da pessoa: mesmo cuidado.</summary>
public sealed class FileExperienceStore(string? path = null) : IExperienceStore
{
    private readonly string _path = path ?? DataPaths.Experiences;
    public IReadOnlyList<Experience> Load() => JsonFile.Read<List<Experience>>(_path) ?? [];
    public void Save(IReadOnlyList<Experience> experiences) => JsonFile.Write(_path, experiences.Where(e => !BuiltinTools.LooksSecret(e.Text) && !BuiltinTools.LooksSecret(e.Arguments ?? "")).ToList());
}

/// <summary>Orientações e proibições em data/rules.json.</summary>
public sealed class HouseRulesStore : IHouseRules
{
    private sealed record Saved(List<Lesson> Lessons, List<Ban> Bans);

    private const int MaxLessons = 40;
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Saved _saved;

    public HouseRulesStore(string? path = null)
    {
        _path = path ?? DataPaths.Rules;
        _saved = JsonFile.Read<Saved>(_path) ?? new Saved([], []);
    }

    public IReadOnlyList<Lesson> Lessons { get { lock (_lock) return [.. _saved.Lessons]; } }
    public IReadOnlyList<Ban> Bans { get { lock (_lock) return [.. _saved.Bans]; } }

    public void Add(Lesson lesson)
    {
        if (BuiltinTools.LooksSecret(lesson.Text)) return;
        lock (_lock)
        {
            _saved.Lessons.Add(lesson);
            if (_saved.Lessons.Count > MaxLessons) _saved.Lessons.RemoveAt(0);
            JsonFile.Write(_path, _saved);
        }
    }

    public void Add(Ban ban) { lock (_lock) { _saved.Bans.RemoveAll(b => b.Text == ban.Text); _saved.Bans.Add(ban); JsonFile.Write(_path, _saved); } }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            if (_saved.Lessons.RemoveAll(l => l.Id == id) + _saved.Bans.RemoveAll(b => b.Id == id) == 0) return false;
            JsonFile.Write(_path, _saved);
            return true;
        }
    }
}

public sealed record BackgroundTask(string Id, string Query, string? DeviceId, DateTime CreatedAtUtc);

/// <summary>Pesquisas em segundo plano ainda não contadas, em data/tasks.json: um reinício não as perde.</summary>
public sealed class BackgroundTaskStore
{
    public const int Max = 5;
    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<BackgroundTask> _items;

    public BackgroundTaskStore(string? path = null)
    {
        _path = path ?? DataPaths.Tasks;
        _items = JsonFile.Read<List<BackgroundTask>>(_path) ?? [];
    }

    public IReadOnlyList<BackgroundTask> List() { lock (_lock) return [.. _items]; }

    public bool Add(string query, string? deviceId)
    {
        lock (_lock)
        {
            if (_items.Count >= Max) return false;
            _items.Add(new(Guid.NewGuid().ToString("N")[..8], query, deviceId, DateTime.UtcNow));
            JsonFile.Write(_path, _items);
            return true;
        }
    }

    public void Remove(string id) { lock (_lock) if (_items.RemoveAll(i => i.Id == id) > 0) JsonFile.Write(_path, _items); }
}
