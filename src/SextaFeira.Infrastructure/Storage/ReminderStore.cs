using SextaFeira.Application.Agent;
using System.Text.Json;

namespace SextaFeira.Infrastructure.Storage;

public sealed record Reminder(string Id, string Text, DateTimeOffset DueAt, bool IsTimer, string? DeviceId);

/// <summary>Lembretes e timers em data/reminders.json. Os vencidos com o servidor desligado são avisados ao ligar.</summary>
public sealed class ReminderStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<Reminder> _items;

    public ReminderStore(string? path = null)
    {
        _path = path ?? DataPaths.Reminders;
        _items = JsonFile.Read<List<Reminder>>(_path) ?? [];
    }

    public Reminder Add(string text, DateTimeOffset dueAt, bool isTimer, string? deviceId)
    {
        var r = new Reminder(Guid.NewGuid().ToString("N")[..6], text, dueAt, isTimer, deviceId);
        lock (_lock) { _items.Add(r); Persist(); }
        return r;
    }

    public IReadOnlyList<Reminder> List() { lock (_lock) return _items.OrderBy(r => r.DueAt).ToList(); }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            if (_items.RemoveAll(r => r.Id == id) == 0) return false;
            Persist();
            return true;
        }
    }

    public IReadOnlyList<Reminder> Due(DateTimeOffset now) { lock (_lock) return _items.Where(r => r.DueAt <= now).OrderBy(r => r.DueAt).ToList(); }

    private void Persist() => JsonFile.Write(_path, _items);
}

/// <summary>Listas simples (compras, tarefas...) em data/lists.json.</summary>
public sealed class ListStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<string>> _lists;

    public ListStore(string? path = null)
    {
        _path = path ?? DataPaths.Lists;
        _lists = new(JsonFile.Read<Dictionary<string, List<string>>>(_path) ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, List<string>> All() { lock (_lock) return _lists.ToDictionary(p => p.Key, p => p.Value.ToList()); }

    public IReadOnlyList<string> Get(string list) { lock (_lock) return _lists.TryGetValue(list, out var l) ? l.ToList() : []; }

    public void Add(string list, IEnumerable<string> items)
    {
        lock (_lock)
        {
            if (!_lists.TryGetValue(list, out var l)) _lists[list] = l = [];
            l.AddRange(items.Where(i => !l.Contains(i, StringComparer.OrdinalIgnoreCase)));
            JsonFile.Write(_path, _lists);
        }
    }

    public IReadOnlyList<string> Remove(string list, string item)
    {
        lock (_lock)
        {
            if (!_lists.TryGetValue(list, out var l)) return [];
            var hit = l.Where(i => Same(i, item)).ToList();
            if (hit.Count == 0) hit = l.Where(i => WakeWord.Normalize(i).Contains(WakeWord.Normalize(item))).Take(1).ToList();
            foreach (var h in hit) l.Remove(h);
            if (hit.Count > 0) JsonFile.Write(_path, _lists);
            return hit;
        }
    }

    // "cafe" tira "café".
    private static bool Same(string a, string b) => WakeWord.Normalize(a) == WakeWord.Normalize(b);

    public void Clear(string list) { lock (_lock) if (_lists.Remove(list)) JsonFile.Write(_path, _lists); }
}

internal static class JsonFile
{
    public static T? Read<T>(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default; }
        catch (JsonException)
        {
            File.Copy(path, path + ".bak", overwrite: true); // corrompido: preserva antes de recomeçar
            return default;
        }
    }

    public static void Write<T>(string path, T value)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
