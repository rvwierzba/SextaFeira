using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SextaFeira.Infrastructure.Mcp;

namespace SextaFeira.Infrastructure.Tools;

/// <summary>Publica no perfil da pessoa. É só isso que o LinkedIn libera: ler mensagens e feed, não.</summary>
public sealed class LinkedInPoster(IHttpClientFactory http, DirectLogins logins, Microsoft.Extensions.Configuration.IConfiguration config)
{
    public const int MaxText = 3000;
    /// <summary>A página do LinkedIn com o texto já escrito, para a própria pessoa publicar.</summary>
    public static string ShareUrl(string text) => "https://www.linkedin.com/feed/?shareActive=true&text=" + Uri.EscapeDataString(text);
    private static ServiceRecipe Recipe => ServiceCatalog.All.First(s => s.Id == "linkedin");

    /// <summary>Nulo = não está conectada.</summary>
    public async Task<string?> PostAsync(string text, CancellationToken ct)
    {
        if (await logins.TokenAsync(Recipe, ct) is not { } token) return null;
        var root = config["ServiceUrls:linkedin"] ?? "https://api.linkedin.com/v2";
        var client = http.CreateClient("linkedin"); // sem repetir sozinho: publicaria duas vezes
        using var who = new HttpRequestMessage(HttpMethod.Get, $"{root}/userinfo");
        who.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var me = await client.SendAsync(who, ct);
        if (!me.IsSuccessStatusCode) return me.StatusCode == System.Net.HttpStatusCode.Unauthorized ? null : "Erro: o LinkedIn não respondeu. Nada foi publicado.";
        var id = (await me.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("sub").GetString();

        using var post = new HttpRequestMessage(HttpMethod.Post, $"{root}/ugcPosts")
        {
            Content = JsonContent.Create(new Dictionary<string, object>
            {
                ["author"] = $"urn:li:person:{id}", ["lifecycleState"] = "PUBLISHED",
                ["specificContent"] = new Dictionary<string, object> { ["com.linkedin.ugc.ShareContent"] = new { shareCommentary = new { text }, shareMediaCategory = "NONE" } },
                ["visibility"] = new Dictionary<string, object> { ["com.linkedin.ugc.MemberNetworkVisibility"] = "PUBLIC" },
            }),
        };
        post.Headers.Authorization = who.Headers.Authorization;
        post.Headers.Add("X-Restli-Protocol-Version", "2.0.0");
        using var done = await client.SendAsync(post, ct);
        return done.IsSuccessStatusCode ? "Publiquei no seu LinkedIn." : $"Erro: o LinkedIn recusou a publicação ({(int)done.StatusCode}). Nada foi publicado.";
    }
}
