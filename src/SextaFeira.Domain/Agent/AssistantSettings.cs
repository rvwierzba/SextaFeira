namespace SextaFeira.Domain.Agent;

/// <summary>
/// Configuração viva da assistente, persistida em data/settings.json e editável pelo HUD.
/// </summary>
public sealed class AssistantSettings
{
    public string AssistantName { get; set; } = "Sexta-Feira";
    public string UserName { get; set; } = "";

    /// <summary>"auto" (padrão: Groq e Gemini gratuitos se houver chave, depois Ollama local) ou uma engine fixa:
    /// "groq", "gemini", "ollama", "openai", "anthropic".</summary>
    public string ActiveEngine { get; set; } = "auto";

    /// <summary>Se a engine em nuvem falhar, responde com o modelo local.</summary>
    public bool FallbackToLocal { get; set; } = true;

    public OllamaSettings Ollama { get; set; } = new();
    public CloudEngineSettings Groq { get; set; } = new() { Model = "openai/gpt-oss-120b", BaseUrl = "https://api.groq.com/openai/v1" };
    public CloudEngineSettings OpenAI { get; set; } = new() { Model = "gpt-4o-mini", BaseUrl = "https://api.openai.com/v1" };
    public CloudEngineSettings Anthropic { get; set; } = new() { Model = "claude-opus-5-5", BaseUrl = "https://api.anthropic.com" };
    public CloudEngineSettings Gemini { get; set; } = new() { Model = "gemma-4-26b-a4b-it", BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai" };

    /// <summary>Opcional: URL de um SearXNG próprio (ex.: http://localhost:8080) para busca web completa sem chave.</summary>
    public string SearxngUrl { get; set; } = "";

    /// <summary>Depois de quantas horas parada a próxima fala começa uma conversa nova (0 = nunca).</summary>
    public int NewConversationAfterHours { get; set; } = 6;

    public VoiceSettings Voice { get; set; } = new();
    public SelfCodeSettings SelfCode { get; set; } = new();
}

public sealed class OllamaSettings
{
    public string BaseUrl { get; set; } = "http://localhost:11434";
    /// <summary>Modelo de chat. Precisa suportar tool calling (gemma4, qwen3.5, llama3.1...).</summary>
    public string Model { get; set; } = "gemma4:e2b-voz";
    public string EmbeddingModel { get; set; } = "embeddinggemma:300m-qat-q4_0";
    public int ContextLength { get; set; } = 8192;
    /// <summary>Quanto tempo o modelo fica na memória sem uso. Negativo = sempre: recarregar custa mais de um minuto no processador.</summary>
    public string KeepAlive { get; set; } = "-1m";
}

public sealed class CloudEngineSettings
{
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "";
    public string BaseUrl { get; set; } = "";
}

public sealed class VoiceSettings
{
    /// <summary>Quem transcreve a fala: "parakeet" (mais preciso e rápido) ou "whisper".</summary>
    public string Recognizer { get; set; } = "parakeet";

    /// <summary>Modelo Whisper local: tiny, base, small, medium, large-v3-turbo.</summary>
    public string WhisperModel { get; set; } = "small";

    /// <summary>
    /// Refaz com o Whisper large-v3-turbo da Groq (gratuito) a transcrição das falas dirigidas à assistente.
    /// Desligado por padrão porque envia esse áudio para a nuvem. Conversas ignoradas nunca saem do computador.
    /// </summary>
    public bool CloudTranscription { get; set; } = false;

    /// <summary>Ouve e fala outras línguas. Baixa mais 800 MB e usa mais memória: no celular começa desligado (nulo = o padrão de cada aparelho).</summary>
    public bool? OtherLanguages { get; set; }

    /// <summary>Só no aplicativo: falar com a voz do Google que vem no Android. Na web a escolha é de cada navegador.</summary>
    public bool GoogleVoice { get; set; }

    public List<string> WakeWords { get; set; } = ["sexta-feira", "sexta feira", "sexta", "sextafeira", "friday"];

    /// <summary>Exige a palavra de ativação para iniciar uma conversa.</summary>
    public bool RequireWakeWord { get; set; } = true;

    /// <summary>Depois de uma resposta, por quantos segundos dá para continuar falando sem repetir a palavra de ativação.</summary>
    public int FollowUpWindowSeconds { get; set; } = 15;
}

public sealed class SelfCodeSettings
{
    /// <summary>Permite que a assistente leia/edite o próprio código-fonte.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Raiz do repositório. Vazio = detecta automaticamente (pasta com SextaFeira.sln).</summary>
    public string RepoPath { get; set; } = "";
}

public interface ISettingsStore
{
    AssistantSettings Current { get; }
    Task SaveAsync(AssistantSettings settings, CancellationToken ct = default);
    event Action<AssistantSettings>? Changed;
}
