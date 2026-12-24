using System.Text.Json;
using SextaFeira.Infrastructure.Storage;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// Serviços conectados pela tela e as chaves deles (data/connections.json). Fica separado do mcp.json porque
/// aquele texto é mostrado na tela de configurações; estas chaves nunca saem do servidor.
/// </summary>
/// <param name="shared">Cadastros que já vêm com a instalação (ServiceApps:spotify:clientId): quem recebe assim só clica em entrar.</param>
public sealed class ConnectionStore(string? path = null, Func<string, string?>? shared = null, SecretFiles? files = null)
{
    private sealed class Data
    {
        public HashSet<string> Services { get; set; } = [];
        public Dictionary<string, Dictionary<string, string>> Secrets { get; set; } = [];
    }

    private readonly string _path = path ?? DataPaths.Connections;
    private readonly object _lock = new();
    private readonly SecretFiles _files = files ?? new();

    public IReadOnlyList<ServiceRecipe> Connected() { lock (_lock) { var d = Load(); return ServiceCatalog.All.Where(s => d.Services.Contains(s.Id)).ToList(); } }

    public IReadOnlyDictionary<string, string> Secrets(ServiceRecipe s) { lock (_lock) return Known(Load(), s); }

    private Dictionary<string, string> Known(Data data, ServiceRecipe s)
    {
        if (data.Secrets.GetValueOrDefault(s.SecretsId) is { Count: > 0 } own) return new(own);
        return s.Fields.Select(f => (f.Id, Value: shared?.Invoke($"{s.SecretsId}:{f.Id}")?.Trim())).Where(f => !string.IsNullOrEmpty(f.Value)).ToDictionary(f => f.Id, f => f.Value!);
    }

    /// <summary>Guarda o serviço. Campos vazios mantêm o valor já salvo. Retorna o nome do campo que faltou, ou null.</summary>
    public string? Save(ServiceRecipe s, IReadOnlyDictionary<string, string?> values)
    {
        lock (_lock)
        {
            var data = Load();
            var (secrets, typed) = (Known(data, s), false);
            foreach (var field in s.Fields)
            {
                var value = values.GetValueOrDefault(field.Id)?.Trim();
                if (!string.IsNullOrEmpty(value)) { secrets[field.Id] = value; typed = true; }
                if (!secrets.TryGetValue(field.Id, out var final) || final.Length > 4000 || final.Any(char.IsControl)) return field.Label;
            }
            data.Services.Add(s.Id);
            if (typed) data.Secrets[s.SecretsId] = secrets;
            Write(data);
            return null;
        }
    }

    /// <summary>Guarda só o cadastro: falta a pessoa entrar na conta.</summary>
    public void Keep(ServiceRecipe s, IReadOnlyDictionary<string, string?> values)
    {
        lock (_lock)
        {
            var was = Load().Services.Contains(s.Id);
            if (Save(s, values) != null || was) return;
            var data = Load();
            data.Services.Remove(s.Id);
            Write(data);
        }
    }

    public bool HasSecrets { get { lock (_lock) return Load().Secrets.Count > 0; } }

    public void Remove(ServiceRecipe s)
    {
        lock (_lock)
        {
            var data = Load();
            data.Services.Remove(s.Id);
            // O registro do aplicativo fica: não dá acesso a nada sozinho, e sem ele o próximo login não seria um clique. Um token é o próprio acesso.
            if (s.Fields.Any(f => f.Id == "token")) data.Secrets.Remove(s.SecretsId);
            Write(data);
        }
    }

    private Data Load() => _files.Read(_path) is { } text ? JsonSerializer.Deserialize<Data>(text) ?? new() : new();

    private void Write(Data data) => _files.Write(_path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
}
