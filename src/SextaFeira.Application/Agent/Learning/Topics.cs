namespace SextaFeira.Application.Agent.Learning;

/// <summary>Os assuntos que ela reconhece pelo sentido da fala, e as ferramentas de cada um.</summary>
public static class Topics
{
    public const string Chat = "papo", Style = "jeito", Wrong = "errou", Right = "aprovou", Forbid = "proibe", Undo = "desfaz", Later = "depois", Rules = "regras";

    // Assunto, começo do nome das ferramentas, como dizer "me proibir de..." e a palavra que traz a dica e as ferramentas dele.
    private static readonly (string Topic, string[] Tools, string Doing, string Word)[] All =
    [
        ("clima", ["get_weather"], "consultar o clima", "clima"),
        ("pesquisa", ["web_search", "read_webpage", "background_search"], "pesquisar na internet", ""), // sem dica: com ela, pesquisava até a capital da Austrália
        ("email", ["gmail__"], "ler ou mexer nos seus e-mails", "email"),
        ("agenda", ["agenda__"], "ver ou mexer na sua agenda", "agenda"),
        ("lista", ["manage_list"], "mexer nas suas listas", "lista"),
        ("lembrete", ["set_timer", "set_reminder", "cancel_reminder", "list_reminders"], "mexer em timers e lembretes", "lembrete"),
        ("conta", ["calculate"], "fazer contas", ""),
        ("memoria", ["remember", "forget"], "guardar ou apagar coisas da memória", "memoria"),
        ("servico", ["connect_service"], "conectar serviços", "conecta"),
        ("sobre", ["switch_brain"], "trocar meu modelo de IA", ""),
        // Os mais específicos primeiro: "code_" serve de proibição para todos.
        ("codigo_desfaz", ["code_undo"], "desfazer mudanças no meu código", "codigo"),
        ("codigo_salva", ["code_save"], "enviar código para o GitHub", "codigo"),
        ("codigo_aplica", ["code_apply"], "trocar minha versão", "codigo"),
        ("codigo_andamento", ["code_status"], "contar do meu código", "codigo"),
        ("codigo", ["code_", "restart_myself"], "mexer no meu código", "codigo"),
        ("musica", ["play_music", "media_control"], "tocar música ou mexer no volume", ""),
        ("documento", ["create_document"], "criar documentos", ""),
        ("imagem", ["create_image"], "gerar imagens", ""),
        ("skills", ["list_skills"], "falar das suas skills", ""),
        ("abrir", ["open_on_computer", "make_folder"], "abrir ou criar coisas no computador", ""),
        ("linkedin", ["linkedin_post"], "publicar no LinkedIn", "linkedin"),
        ("drive", ["drive__"], "ler seus arquivos do Google Drive", "drive"),
    ];

    public static bool IsTask(string topic) => All.Any(t => t.Topic == topic);
    public static string? Of(string tool) => All.FirstOrDefault(t => t.Tools.Any(p => tool.StartsWith(p, StringComparison.Ordinal))).Topic;
    public static IReadOnlyList<string> Tools(string topic) => All.FirstOrDefault(t => t.Topic == topic).Tools ?? [];
    public static string Doing(string topic) => All.FirstOrDefault(t => t.Topic == topic).Doing ?? "";
    public static string Word(string topic) => All.FirstOrDefault(t => t.Topic == topic).Word ?? "";
}
