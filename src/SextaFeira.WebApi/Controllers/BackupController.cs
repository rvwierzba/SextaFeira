using Microsoft.AspNetCore.Mvc;
using SextaFeira.Infrastructure.Storage;
using SextaFeira.WebApi.Realtime;

namespace SextaFeira.WebApi.Controllers;

/// <summary>
/// Cópia de segurança. Leva os acessos às contas da pessoa: estar na mesma rede não basta, o aparelho precisa da chave do ajudante.
/// </summary>
[ApiController]
[Route("api/backup")]
public sealed class BackupController(ProgrammerBridge bridge, IHostApplicationLifetime lifetime) : ControllerBase
{
    public sealed record Ask(string? Password);

    private IActionResult? Refuse(string? password) =>
        bridge.RefuseComputer(Request.Headers["X-Ajudante"].ToString() is { Length: > 0 } key ? key : null) is { } no ? StatusCode(StatusCodes.Status403Forbidden, new { error = no })
        : password is not { Length: >= BackupService.MinPassword and <= 200 } ? BadRequest(new { error = $"Use uma senha com pelo menos {BackupService.MinPassword} letras ou números." }) : null;

    [HttpPost]
    public IActionResult Create([FromBody] Ask ask) =>
        Refuse(ask.Password) ?? File(BackupService.Create(DataPaths.Root, ask.Password!), "application/octet-stream", $"sexta-feira-{DateTime.Now:yyyy-MM-dd}.backup");

    [HttpPost("restaurar")]
    [RequestSizeLimit(BackupService.MaxBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = BackupService.MaxBytes)]
    public async Task<IActionResult> Restore([FromForm] string? password, IFormFile? file)
    {
        if (Refuse(password) is { } no) return no;
        if (file == null) return BadRequest(new { error = "Escolha o arquivo da cópia." });
        using var memory = new MemoryStream();
        await file.CopyToAsync(memory);
        if (BackupService.Prepare(DataPaths.Root, memory.ToArray(), password!) is { } error) return BadRequest(new { error });
        // Reinicia para nada em uso gravar por cima. O Docker e o start.ps1 a ligam de novo.
        _ = Task.Run(async () => { await Task.Delay(1000); Environment.ExitCode = 42; lifetime.StopApplication(); });
        return Ok(new { message = "Cópia conferida. Estou reiniciando com os seus dados." });
    }
}
