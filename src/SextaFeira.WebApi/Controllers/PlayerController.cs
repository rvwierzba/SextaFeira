using Microsoft.AspNetCore.Mvc;
using SextaFeira.Infrastructure.Tools;

namespace SextaFeira.WebApi.Controllers;

/// <summary>O miniplayer: o que toca no Spotify da pessoa e os botões dele.</summary>
[ApiController]
[Route("api/player")]
public sealed class PlayerController(SpotifyPlayer spotify) : ControllerBase
{
    public sealed record Order(string? Action, int? Amount);

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(new { connected = spotify.Connected, now = await spotify.NowAsync(ct) });

    [HttpPost]
    public async Task<IActionResult> Do([FromBody] Order order, CancellationToken ct) =>
        order.Action is not ("play" or "pause" or "next" or "previous" or "volume" or "seek") ? BadRequest(new { error = "Comando desconhecido." })
        : await spotify.DoAsync(order.Action, order.Amount ?? 0, ct) ? Ok(new { ok = true }) : BadRequest(new { error = "O Spotify não respondeu. Abra ele em algum aparelho e tente de novo." });
}
