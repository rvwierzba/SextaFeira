using Microsoft.AspNetCore.Mvc;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Mcp;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.WebApi.Hosting;

namespace SextaFeira.WebApi.Controllers;

/// <summary>Conectar e desconectar serviços externos. As chaves só entram; a única saída é o QR code para o celular.</summary>
[ApiController]
public sealed class ConnectionsController(ConnectionService connections, LoginCallbacks logins) : ControllerBase
{
    [HttpGet("api/connections")]
    public IActionResult List() => Ok(new { services = connections.List() });

    [HttpPost("api/connections/{id}")]
    public async Task<IActionResult> Connect(string id, [FromBody] Dictionary<string, string?> values) =>
        ConnectionService.Recipes(id) == null ? NotFound(new { error = "Serviço desconhecido." })
        : await connections.ConnectAsync(id, values) is { } error ? BadRequest(new { error }) : Accepted();

    [HttpDelete("api/connections/{id}")]
    public async Task<IActionResult> Disconnect(string id)
    {
        if (ConnectionService.Recipes(id) == null) return NotFound(new { error = "Serviço desconhecido." });
        await connections.DisconnectAsync(id);
        return NoContent();
    }

    /// <summary>Para onde o serviço devolve a pessoa depois do login.</summary>
    [HttpGet("oauth/callback")]
    public IActionResult Callback([FromQuery] string? state, [FromQuery] string? code, [FromQuery] string? iss, [FromQuery] string? error) =>
        Content(logins.Answer(state, code, iss, error), "text/html; charset=utf-8");

    /// <summary>Tudo o que o aplicativo precisa, para o QR code. É o único lugar que devolve as chaves, e só para este computador.</summary>
    [HttpPost("api/connections/phone")]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> ForPhone([FromServices] ISettingsStore settings, [FromServices] ConnectionStore store, [FromServices] SecretFiles files, CancellationToken ct)
    {
        if (!LocalAccessMiddleware.IsThisComputer(HttpContext)) return StatusCode(StatusCodes.Status403Forbidden, new { error = "Por segurança, isto só funciona no computador onde ela roda, em http://localhost:5000." });
        return await PhonePass.CreateAsync(settings, store, files, ct) is not { } pass ? NotFound(new { error = "Ainda não há nada cadastrado aqui para levar." })
            : pass.Length > PhonePass.MaxBytes ? BadRequest(new { error = "São chaves demais para um código só. Cadastre no celular as que faltarem." }) : Ok(new { pass });
    }
}
