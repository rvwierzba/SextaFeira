using SextaFeira.Application.Agent;
using SextaFeira.Domain.Agent;
using Xunit;

namespace SextaFeira.Tests;

/// <summary>A conversa em que ela ficou presa em "Testando você!" (22/12/2026).</summary>
public class ParrotTests
{
    private static readonly GateContext Quiet = new(["sexta-feira"], RequireWakeWord: true, InFollowUpWindow: false, TurnActive: false, CanContinueTurn: false, SpokenNow: "");

    [Theory]
    [InlineData("Testando você!", "Eu estou testando você!", true)]
    [InlineData("Estou testando você.", "Estou testando você.", true)]
    [InlineData("Pode testar à vontade!", "Eu estou testando você!", false)]
    [InlineData("Bom dia!", "bom dia", false)]
    [InlineData("Sim.", "sim", false)]
    public void Echo(string reply, string said, bool expected) => Assert.Equal(expected, Parrot.Echoes(reply, said));

    [Fact]
    public void RepeatedReplyToAnotherQuestion()
    {
        var recent = Parrot.Recent([AgentMessage.User("Eu estou testando você!"), AgentMessage.Assistant("Testando você!")]);
        Assert.True(Parrot.Repeats("Testando você!", "Qual filme você indica?", recent));
        Assert.False(Parrot.Repeats("Testando você!", "repete, não ouvi", recent));
        Assert.False(Parrot.Repeats("Outra coisa, então.", "Qual filme você indica?", recent));
    }

    [Fact]
    public void AlmostTheSameStart()
    {
        IReadOnlyList<AgentPair> recent = [new("Estou testando você.", "Poxa, aí tá dando um teste? Se passar, eu olho.")];
        Assert.True(Parrot.StartsAlike("Poxa, aí tá testando um teste? Então vai.", "Qual filme você me indica?", recent));
        Assert.False(Parrot.StartsAlike("Vai de Matrix, é difícil não gostar.", "Qual filme você me indica?", recent));
    }

    [Theory]
    [InlineData("Você está conectado à minha conta Google?", GateAction.Respond)]
    [InlineData("qual filme você me indica", GateAction.Respond)]
    [InlineData("ele chegou em casa ontem", GateAction.Ignore)]
    public void QuestionRightAfterTheWindowIsAnswered(string heard, GateAction expected) =>
        Assert.Equal(expected, ConversationGate.Decide(heard, Quiet with { RecentConversation = true }).Action);

    [Fact]
    public void AmbientTalkIsIgnoredButInsistingWorks()
    {
        const string said = "Você está conectado à minha conta Google.";
        Assert.Equal(GateAction.Ignore, ConversationGate.Decide(said, Quiet).Action);
        Assert.Equal(GateAction.Respond, ConversationGate.Decide(said, Quiet with { LastIgnored = "Você está conectado à minha conta Google?" }).Action);
        Assert.Equal(GateAction.Ignore, ConversationGate.Decide(said, Quiet with { LastIgnored = "vamos jantar mais tarde hoje" }).Action);
    }

    [Theory]
    [InlineData("Estou testando você.", true)]
    [InlineData("hoje o dia foi puxado", true)]
    [InlineData("você é muito lerda, hein", true)]
    [InlineData("qual filme você me indica?", true)]
    [InlineData("vai chover hoje?", false)]
    [InlineData("coloca um timer de dez minutos", false)]
    [InlineData("me conta uma curiosidade sobre o mar", false)]
    [InlineData("quem escreveu Dom Casmurro?", false)]
    public void SmallTalkOrTask(string said, bool expected) => Assert.Equal(expected, SmallTalk.Is(said, [], []));

    [Fact]
    public void AfterAToolTheTaskGoesOn() =>
        Assert.False(SmallTalk.Is("e amanhã?", [], [AgentMessage.User("como tá o tempo?"), new(Roles.Tool, "sol"), AgentMessage.Assistant("Sol.")]));

    [Fact]
    public void SmallTalkNeverSeesToolOutput() =>
        Assert.DoesNotContain(SmallTalk.Messages([AgentMessage.User("oi"), new(Roles.Tool, "segredo")]), m => m.Content.Contains("segredo"));
}
