namespace SextaFeira.Domain.Agent;

/// <param name="Accuracy">Raio de erro, em metros.</param>
public sealed record DevicePosition(double Latitude, double Longitude, double Accuracy, DateTime AtUtc);

/// <summary>Onde está o aparelho de quem pediu. Na web, o navegador responde; no Android, o GPS. Sempre com a permissão da pessoa.</summary>
public interface ILocator
{
    /// <param name="ask">Pode mostrar na tela o pedido de permissão. Sem isso, só usa a que já foi dada.</param>
    /// <returns>Nulo se não há permissão, sinal ou resposta a tempo.</returns>
    Task<DevicePosition?> WhereAsync(string? deviceId, bool ask, CancellationToken ct);
}
