using System.Collections.Concurrent;

namespace SextaFeira.Infrastructure.Engines;

/// <summary>Quanto cada modelo já leu no último minuto, para não bater no limite do serviço.</summary>
internal sealed class MinuteBudget(Func<long>? clock = null)
{
    private const long Minute = 60_000;
    private readonly Func<long> _now = clock ?? (() => Environment.TickCount64);
    private readonly ConcurrentDictionary<string, Queue<(long At, int Tokens)>> _spent = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Medido nos pedidos dela, em português e JSON: cerca de quatro letras por token, com folga.</summary>
    public static int Estimate(int chars) => (int)(chars / 3.6);

    public void Spend(string model, int tokens)
    {
        var spent = _spent.GetOrAdd(model, _ => new());
        lock (spent) spent.Enqueue((_now(), tokens));
    }

    public int Used(string model)
    {
        if (!_spent.TryGetValue(model, out var spent)) return 0;
        lock (spent)
        {
            while (spent.TryPeek(out var oldest) && _now() - oldest.At >= Minute) spent.Dequeue();
            return spent.Sum(s => s.Tokens);
        }
    }
}
