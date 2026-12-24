using System.Collections.Concurrent;
using System.Net;
using System.Web;
using ModelContextProtocol.Authentication;

namespace SextaFeira.Infrastructure.Mcp;

/// <summary>
/// Liga o retorno do login (GET /oauth/callback) à conexão que está esperando. O <c>state</c> aleatório garante
/// que só o login que ela mesma abriu é aceito.
/// </summary>
public sealed class LoginCallbacks
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<AuthorizationResult>> _waiting = new();

    /// <summary>Um login abriu, e a volta dele é esperada. E: não há mais nenhum aberto.</summary>
    public event Action<Uri>? Opened;
    public event Action? Closed;

    public async Task<AuthorizationResult> WaitAsync(Uri authorizationUri, CancellationToken ct)
    {
        var state = HttpUtility.ParseQueryString(authorizationUri.Query)["state"]
            ?? throw new InvalidOperationException("O serviço não enviou o código de segurança do login.");
        var done = new TaskCompletionSource<AuthorizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[state] = done;
        try { Opened?.Invoke(authorizationUri); return await done.Task.WaitAsync(ct); }
        finally { _waiting.TryRemove(state, out _); if (_waiting.IsEmpty) Closed?.Invoke(); }
    }

    /// <summary>Entrega a volta a quem espera e devolve a página que a pessoa vê.</summary>
    public string Answer(string? state, string? code, string? iss, string? error)
    {
        var known = Complete(state, code, iss, error);
        var text = !known ? "Este login não é mais válido. Volte e clique em entrar de novo."
            : code != null ? "Pronto, autorizado. Pode fechar esta aba e voltar para a Sexta-Feira."
            : error == "access_denied" ? "Você não autorizou. Nada foi conectado." : $"Login não concluído: {error ?? "sem código"}.";
        return $"<!doctype html><html lang=\"pt-BR\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Sexta-Feira</title><body style=\"font-family:sans-serif;background:#050a14;color:#cfefff;padding:2rem\"><p>{WebUtility.HtmlEncode(text)}</p>{(known && code != null ? "<script>setTimeout(()=>close(),1500)</script>" : "")}</body></html>";
    }

    /// <summary>Retorna false se ninguém esperava por este login.</summary>
    public bool Complete(string? state, string? code, string? iss, string? error)
    {
        if (string.IsNullOrEmpty(state) || !_waiting.TryRemove(state, out var done)) return false;
        return string.IsNullOrEmpty(code)
            ? done.TrySetException(new InvalidOperationException(error == "access_denied" ? "o login foi recusado." : $"o login falhou ({error ?? "sem código"})."))
            : done.TrySetResult(new AuthorizationResult { Code = code, State = state, Iss = iss });
    }
}
