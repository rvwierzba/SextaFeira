using System.Text.RegularExpressions;

namespace SextaFeira.Application.Agent;

/// <summary>
/// A voz é brasileira e lê nome estrangeiro como se fosse português: "GitHub" saía "Jitibab" e "Windows" não dava para
/// entender. Aqui o nome vira a grafia que ela fala direito. Só para a voz: a legenda e a conversa guardam o nome certo.
/// Cada grafia foi gerada pela voz em duas frases e conferida por um ouvido de várias línguas; nome que já saía claro
/// (Spotify, WhatsApp, Instagram, Netflix) não entra. É o contrário de <see cref="HeardNames"/>.
/// </summary>
public static class SpokenNames
{
    private static readonly Dictionary<string, string> Said = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GitHub"] = "guit râb", ["YouTube"] = "iutúbi", ["LinkedIn"] = "linquidín", ["Gmail"] = "gimêil",
        ["Google Drive"] = "gúgol dráiv", ["Claude"] = "clôd", ["Gemini"] = "djêminai", ["Antigravity"] = "ânti gréviti",
        ["Wi-Fi"] = "uai fai", ["wifi"] = "uai fai", ["Bluetooth"] = "blutúf", ["Windows"] = "uíndous", ["Linux"] = "línucs",
        ["Chrome"] = "crôumi", ["Outlook"] = "autilúqui", ["Facebook"] = "fêici búqui", ["Twitter"] = "tuíter",
        ["iPhone"] = "aifône", ["Python"] = "páiton", ["Docker"] = "dóquer", ["Web"] = "uébi",
        ["playlist"] = "plêi líst", ["playlists"] = "plêi lísts", ["software"] = "sóftuér", ["hardware"] = "rárdiuér",
        ["download"] = "daunlôudi", ["login"] = "loguín", ["link"] = "línqui", ["links"] = "línquis",
        ["backup"] = "béqui ápi", ["layout"] = "leiáuti", ["marketing"] = "márquetin", ["notebook"] = "nôuti búqui",
        ["app"] = "épi", ["apps"] = "épis", ["commit"] = "comíti", ["delivery"] = "delíveri", ["machine learning"] = "machín lârnin",
        ["rock"] = "róqui", ["Queen"] = "cuín", ["Beatles"] = "bítous", ["Coldplay"] = "côldi plêi",
    };

    // Os mais longos primeiro, para "Google Drive" ganhar de um nome menor. E só palavra inteira.
    private static readonly Regex Names = new(
        $@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', Said.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape))})(?![\p{{L}}\p{{N}}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string ForVoice(string text) => Names.Replace(text, m => Said[m.Value]);
}
