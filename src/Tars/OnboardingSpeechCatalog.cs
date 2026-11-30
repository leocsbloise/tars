using Tars.Protocol;

namespace Tars;

/// <summary>Linhas de onboarding 100% estáticas — áudio pré-gerado, nunca TTS em runtime.</summary>
internal readonly record struct OnboardingLine(string Id, string Text)
{
    public static readonly OnboardingLine Welcome = new(
        "welcome",
        "Bem-vindo. Antes de começar de verdade, preciso te conhecer um pouco.");

    public static readonly OnboardingLine AskName = new(
        "ask-name",
        "Como você prefere ser chamado?");

    public static readonly OnboardingLine NameMissed = new(
        "name-missed",
        "Não peguei o nome. Pode repetir?");

    public static readonly OnboardingLine NameRetry = new(
        "name-retry",
        "Beleza. Vamos de novo.");

    public static readonly OnboardingLine NameUnclear = new(
        "name-unclear",
        "Não ficou claro. Como prefere ser chamado?");

    public static readonly OnboardingLine AskDob = new(
        "ask-dob",
        "Qual a sua data de nascimento? Pode falar dia, mês e ano.");

    public static readonly OnboardingLine DobMissed = new(
        "dob-missed",
        "Não consegui entender a data. Tente no formato dia, mês e ano.");

    public static readonly OnboardingLine DobRetry = new(
        "dob-retry",
        "Ok, diga a data de novo.");

    public static readonly OnboardingLine DobAgain = new(
        "dob-again",
        "Vamos tentar a data outra vez.");

    public static readonly OnboardingLine LocationReading = new(
        "location-reading",
        "Vou ler a localização deste computador.");

    public static readonly OnboardingLine LocationFailed = new(
        "location-failed",
        "Não consegui ler a localização. Verifique a permissão no Windows e diga sim quando estiver pronto para tentar de novo.");

    public static readonly OnboardingLine LocationUnavailable = new(
        "location-unavailable",
        "Posso registrar localização como indisponível por enquanto?");

    public static readonly OnboardingLine LocationReread = new(
        "location-reread",
        "Vou ler de novo.");

    public static readonly OnboardingLine LocationConfirmYn = new(
        "location-confirm-yn",
        "Confirma a localização com sim ou não?");

    public static readonly OnboardingLine EnrollIntro = new(
        "enroll-intro",
        $"Agora vou matricular a frase {WakeEnrollmentDefaults.Phrase}. " +
        "Vou pedir que você diga isso várias vezes, com clareza.");

    public static readonly OnboardingLine Ready = new(
        "ready",
        $"Pronto. Pode me chamar dizendo {WakeEnrollmentDefaults.Phrase}. Configurações liberadas.");

    /// <summary>Todas as linhas cacheáveis (ordem estável para o gerador).</summary>
    public static IReadOnlyList<OnboardingLine> All { get; } =
    [
        Welcome,
        AskName,
        NameMissed,
        NameRetry,
        NameUnclear,
        AskDob,
        DobMissed,
        DobRetry,
        DobAgain,
        LocationReading,
        LocationFailed,
        LocationUnavailable,
        LocationReread,
        LocationConfirmYn,
        EnrollIntro,
        Ready
    ];
}
