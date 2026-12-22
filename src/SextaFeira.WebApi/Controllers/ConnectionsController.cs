using System.Net;
using Microsoft.AspNetCore.Mvc;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.WebApi.Controllers;

/// <summary>Conectar e desconectar serviços externos. As chaves só entram; nenhuma resposta as devolve.</summary>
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
    public IActionResult Callback([FromQuery] string? state, [FromQuery] string? code, [FromQuery] string? iss, [FromQuery] string? error)
    {
        var known = logins.Complete(state, code, iss, error);
        var text = !known ? "Este login não é mais válido. Volte e clique em entrar de novo."
            : code != null ? "Pronto, autorizado. Pode fechar esta aba e voltar para a Sexta-Feira."
            : error == "access_denied" ? "Você não autorizou. Nada foi conectado." : $"Login não concluído: {error ?? "sem código"}.";
        return Content($"<!doctype html><html lang=\"pt-BR\"><meta charset=\"utf-8\"><title>Sexta-Feira</title><body style=\"font-family:sans-serif;background:#050a14;color:#cfefff;padding:2rem\"><p>{WebUtility.HtmlEncode(text)}</p>{(known && code != null ? "<script>setTimeout(()=>close(),1500)</script>" : "")}</body></html>", "text/html; charset=utf-8");
    }
}
