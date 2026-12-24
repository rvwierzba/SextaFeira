using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using SextaFeira.Infrastructure.Voice;
using Xunit;

namespace SextaFeira.Tests;

public class SpokenLanguageTests
{
    [Theory]
    [InlineData("Friday, what's the weather like today?", "en")]
    [InlineData("Can you play some music please", "en")]
    [InlineData("Thank you", "en")]
    [InlineData("Sexta-feira, ¿qué tiempo hace hoy?", "es")]
    [InlineData("Ne vous demandez pas ce que votre pays peut faire pour vous.", "fr")]
    [InlineData("Alles hat ein Ende, nur die Wurst hat zwei.", "de")]
    [InlineData("Che tempo fa domani a Roma?", "it")]
    public void Foreign_speech_is_recognized(string said, string language) => Assert.Equal(language, SpokenLanguage.Detect(said));

    [Theory]
    [InlineData("Sexta-feira, que horas são?")]
    [InlineData("Toca Stairway to Heaven no Spotify")]
    [InlineData("Abre o Google Drive")]
    [InlineData("Toca The Dark Side of the Moon")]
    [InlineData("Para")]
    [InlineData("Sim, pode mandar")]
    [InlineData("Play")]
    [InlineData("Friday")]
    [InlineData("Ok")]
    [InlineData("Pesquisa o que é machine learning")]
    [InlineData("Lê os meus últimos e-mails")]
    [InlineData("Me conta uma piada")]
    [InlineData("Como está o tempo em Joinville?")]
    [InlineData("")]
    public void Portuguese_stays_portuguese_even_with_foreign_names(string said) => Assert.Equal("pt", SpokenLanguage.Detect(said));

    [Fact]
    public void Short_answers_follow_the_conversation_and_portuguese_brings_it_back()
    {
        Assert.Equal("en", SpokenLanguage.Detect("Ok", "en"));
        Assert.Equal("en", SpokenLanguage.Detect("Joinville", "en"));
        Assert.Equal("pt", SpokenLanguage.Detect("que horas são", "en"));
        Assert.Equal("pt", SpokenLanguage.Detect("obrigado", "en"));
    }

    [Fact]
    public void Each_language_uses_the_ear_that_hears_it_better()
    {
        Assert.Equal(("Não pergunte o que seu país pode fazer", "pt"), WorldEar.Choose("Não pergunte o que seu país pode fazer", "Não pergunte o que seu pais pode fazer", "pt"));
        Assert.Equal(("Ask what you can do for your country", "en"), WorldEar.Choose("Pergunte o que você pode fazer", "Ask what you can do for your country", "pt"));
    }

    [Fact]
    public void Numbers_become_portuguese_words_only_in_portuguese()
    {
        Assert.Contains("vinte e cinco", SpeechText.Clean("Faz 25 graus."));
        Assert.Equal("It is 25 degrees.", SpeechText.Clean("It is **25** degrees.", numbers: false));
    }

    [Fact]
    public async Task She_answers_in_the_language_of_the_person_and_comes_back_to_portuguese()
    {
        var (first, asked) = await Talk("It is 25 degrees in Joinville today.", "Friday, what is the weather like in Joinville today?");
        Assert.Equal(new AgentSentence("It is 25 degrees in Joinville today.", "en"), first);
        Assert.Contains("responda só em inglês", asked);

        (first, asked) = await Talk("Hoje faz 25 graus.", "What is the weather like today?", "E que horas são aí em Lisboa agora, você sabe?");
        Assert.Equal("pt", first.Language);
        Assert.Contains("vinte e cinco", first.Text);
        Assert.DoesNotContain("responda só em", asked);
    }

    private static async Task<(AgentSentence First, string Asked)> Talk(string reply, params string[] said)
    {
        var s = new AgentRoutingTests.Settings(new AssistantSettings { ActiveEngine = "ollama" });
        var engine = new Echo(reply);
        var agent = new ConversationAgent(new EngineRouter([engine], s), new ToolRegistry([], [], s), new AgentRoutingTests.NoMemory(), s, NullLogger<ConversationAgent>.Instance);
        var conversation = new Conversation("t");
        foreach (var before in said[..^1]) { conversation.Add(AgentMessage.User(before)); conversation.Add(AgentMessage.Assistant("Ok.")); }
        AgentSentence? first = null;
        await foreach (var e in agent.RunTurnAsync(conversation, said[^1], new ToolContext("t", null), null, true)) first ??= e as AgentSentence;
        return (first!, string.Join('\n', engine.Asked!.Messages.Select(m => m.Note + m.Content)));
    }

    private sealed class Echo(string reply) : IChatEngine
    {
        public ChatRequest? Asked;
        public string Id => "ollama";
        public string DisplayName => Id;
        public bool IsLocal => true;
        public string CurrentModel => "m";
        public Task<EngineHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new EngineHealth(true, "ok"));
        public async IAsyncEnumerable<ChatEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Asked = request;
            await Task.Yield();
            yield return new TextDelta(reply);
        }
    }
}
