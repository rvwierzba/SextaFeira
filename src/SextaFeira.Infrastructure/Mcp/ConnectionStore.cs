using System.Text.Json;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// Serviços conectados pela tela e as chaves deles (data/connections.json). Fica separado do mcp.json porque
/// aquele texto é mostrado na tela de configurações; estas chaves nunca saem do servidor.
/// </summary>
public sealed class ConnectionStore(string? path = null)
{
    private sealed class Data
    {
        public HashSet<string> Services { get; set; } = [];
        public Dictionary<string, Dictionary<string, string>> Secrets { get; set; } = [];
    }

    private readonly string _path = path ?? DataPaths.Connections;
    private readonly object _lock = new();

    public IReadOnlyList<ServiceRecipe> Connected() { lock (_lock) { var d = Load(); return ServiceCatalog.All.Where(s => d.Services.Contains(s.Id)).ToList(); } }

    public IReadOnlyDictionary<string, string> Secrets(ServiceRecipe s) { lock (_lock) return Load().Secrets.GetValueOrDefault(s.SecretsId) ?? []; }

    /// <summary>Guarda o serviço. Campos vazios mantêm o valor já salvo. Retorna o nome do campo que faltou, ou null.</summary>
    public string? Save(ServiceRecipe s, IReadOnlyDictionary<string, string?> values)
    {
        lock (_lock)
        {
            var data = Load();
            var secrets = new Dictionary<string, string>(data.Secrets.GetValueOrDefault(s.SecretsId) ?? []);
            foreach (var field in s.Fields)
            {
                var value = values.GetValueOrDefault(field.Id)?.Trim();
                if (!string.IsNullOrEmpty(value)) secrets[field.Id] = value;
                if (!secrets.TryGetValue(field.Id, out var final) || final.Length > 4000 || final.Any(char.IsControl)) return field.Label;
            }
            data.Services.Add(s.Id);
            if (secrets.Count > 0) data.Secrets[s.SecretsId] = secrets;
            Write(data);
            return null;
        }
    }

    public void Remove(ServiceRecipe s)
    {
        lock (_lock)
        {
            var data = Load();
            data.Services.Remove(s.Id);
            if (!ServiceCatalog.All.Any(o => o.SecretsId == s.SecretsId && data.Services.Contains(o.Id))) data.Secrets.Remove(s.SecretsId);
            Write(data);
        }
    }

    private Data Load() => File.Exists(_path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(_path)) ?? new() : new();

    private void Write(Data data)
    {
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, true);
    }
}
