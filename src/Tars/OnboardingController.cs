using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tars.Protocol;
using Tars.Voice.Wake;
using Microsoft.Extensions.AI;

namespace Tars;

internal sealed class OnboardingController
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly Regex YesPattern = new(
        @"\b(sim|isso|certo|confirmo|confirma|pode|ok|okay|claro|afirmativ)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NoPattern = new(
        @"\b(n[aã]o|negativ|errado|incorreto|de novo|outra|outro)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly TarsSession _session;
    private readonly IAudioCapture _microphone;
    private readonly ISpeechToTextClient _speechToText;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IAudioPlayback _speaker;
    private readonly OnboardingSpeechBank _speechBank;
    private readonly UserProfileStore _profiles;
    private readonly Func<WireMessage, CancellationToken, Task> _send;
    private readonly Func<CancellationToken, Task> _runEnrollment;
    private readonly Action<float> _publishLevel;

    private TaskCompletionSource? _visualDone;

    public OnboardingController(
        TarsSession session,
        IAudioCapture microphone,
        ISpeechToTextClient speechToText,
        ITextToSpeechClient textToSpeech,
        IAudioPlayback speaker,
        OnboardingSpeechBank speechBank,
        UserProfileStore profiles,
        Func<WireMessage, CancellationToken, Task> send,
        Func<CancellationToken, Task> runEnrollment,
        Action<float> publishLevel)
    {
        _session = session;
        _microphone = microphone;
        _speechToText = speechToText;
        _textToSpeech = textToSpeech;
        _speaker = speaker;
        _speechBank = speechBank;
        _profiles = profiles;
        _send = send;
        _runEnrollment = runEnrollment;
        _publishLevel = publishLevel;
    }

    public bool NeedsOnboarding => !_profiles.IsComplete();

    public void SignalVisualDone() => _visualDone?.TrySetResult();

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!NeedsOnboarding)
        {
            _session.UpsertProfileBlock(_profiles.RenderSystemBlock());
            await EmitPhaseAsync(WireOnboardingPhase.Ready, "Pronto", cancellationToken);
            return;
        }

        var missing = _speechBank.MissingLines();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Faltam {missing.Count} artefato(s) de onboarding TTS para a voz '{_speechBank.VoiceId}' " +
                $"({string.Join(", ", missing.Select(m => m.Id))}). " +
                "Gere com: dotnet run --project src/Tars -- --generate-onboarding-tts");
        }

        _visualDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await EmitPhaseAsync(WireOnboardingPhase.WelcomeVisual, "WELCOME", cancellationToken);

        using (cancellationToken.Register(() => _visualDone.TrySetCanceled(cancellationToken)))
            await _visualDone.Task;

        cancellationToken.ThrowIfCancellationRequested();

        await EmitPhaseAsync(WireOnboardingPhase.WelcomeSpeak, "Bem-vindo", cancellationToken);
        await SpeakCannedAsync(OnboardingLine.Welcome, cancellationToken);

        var name = await AskPreferredNameAsync(cancellationToken);
        var birth = await AskBirthDateAsync(cancellationToken);
        var location = await AskLocationAsync(cancellationToken);

        var profile = new UserProfile
        {
            PreferredName = name,
            BirthDate = birth,
            LocationLabel = location.Label,
            Latitude = location.Latitude,
            Longitude = location.Longitude,
            AccuracyMeters = location.AccuracyMeters
        };
        _profiles.Save(profile);
        _session.UpsertProfileBlock(_profiles.RenderSystemBlock());

        await EmitPhaseAsync(WireOnboardingPhase.VoiceEnroll, $"Matrícula · {WakeEnrollmentService.Phrase}", cancellationToken);
        await SpeakCannedAsync(OnboardingLine.EnrollIntro, cancellationToken);

        await _runEnrollment(cancellationToken);

        await EmitPhaseAsync(WireOnboardingPhase.Ready, "Pronto", cancellationToken);
        await SpeakCannedAsync(OnboardingLine.Ready, cancellationToken);
    }

    private async Task<string> AskPreferredNameAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await EmitPhaseAsync(WireOnboardingPhase.AskName, "Como quer ser chamado?", cancellationToken);
            await SpeakCannedAsync(OnboardingLine.AskName, cancellationToken);
            var spoken = await ListenAsync(cancellationToken);
            var name = await ExtractNameAsync(spoken, cancellationToken);
            if (string.IsNullOrWhiteSpace(name))
            {
                await SpeakCannedAsync(OnboardingLine.NameMissed, cancellationToken);
                continue;
            }

            await EmitPhaseAsync(WireOnboardingPhase.ConfirmName, $"Chamar de {name}?", cancellationToken);
            // Nome é dinâmico — única fala que ainda usa TTS nesta etapa.
            await SpeakLiveAsync($"Posso te chamar de {name}?", cancellationToken);
            var confirm = await ListenAsync(cancellationToken);
            if (IsYes(confirm))
                return name;
            if (IsNo(confirm) || string.IsNullOrWhiteSpace(confirm))
            {
                await SpeakCannedAsync(OnboardingLine.NameRetry, cancellationToken);
                continue;
            }

            // Resposta ambígua: tenta extrair novo nome.
            var maybe = await ExtractNameAsync(confirm, cancellationToken);
            if (!string.IsNullOrWhiteSpace(maybe) && !string.Equals(maybe, name, StringComparison.OrdinalIgnoreCase))
            {
                name = maybe;
                await EmitPhaseAsync(WireOnboardingPhase.ConfirmName, $"Chamar de {name}?", cancellationToken);
                await SpeakLiveAsync($"Então {name}. Confirma?", cancellationToken);
                confirm = await ListenAsync(cancellationToken);
                if (IsYes(confirm))
                    return name;
            }

            await SpeakCannedAsync(OnboardingLine.NameUnclear, cancellationToken);
        }

        throw new OperationCanceledException(cancellationToken);
    }

    private async Task<DateOnly> AskBirthDateAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await EmitPhaseAsync(WireOnboardingPhase.AskDob, "Data de nascimento", cancellationToken);
            await SpeakCannedAsync(OnboardingLine.AskDob, cancellationToken);
            var spoken = await ListenAsync(cancellationToken);
            if (!TryParseBirthDate(spoken, out var date))
            {
                await SpeakCannedAsync(OnboardingLine.DobMissed, cancellationToken);
                continue;
            }

            var label = date.ToString("dd/MM/yyyy", PtBr);
            await EmitPhaseAsync(WireOnboardingPhase.ConfirmDob, label, cancellationToken);
            await SpeakLiveAsync($"Confirma {label}?", cancellationToken);
            var confirm = await ListenAsync(cancellationToken);
            if (IsYes(confirm))
                return date;
            if (IsNo(confirm))
            {
                await SpeakCannedAsync(OnboardingLine.DobRetry, cancellationToken);
                continue;
            }

            if (TryParseBirthDate(confirm, out var again))
            {
                label = again.ToString("dd/MM/yyyy", PtBr);
                await EmitPhaseAsync(WireOnboardingPhase.ConfirmDob, label, cancellationToken);
                await SpeakLiveAsync($"Então {label}. Confirma?", cancellationToken);
                confirm = await ListenAsync(cancellationToken);
                if (IsYes(confirm))
                    return again;
            }

            await SpeakCannedAsync(OnboardingLine.DobAgain, cancellationToken);
        }

        throw new OperationCanceledException(cancellationToken);
    }

    private async Task<(string Label, double Latitude, double Longitude, double AccuracyMeters)> AskLocationAsync(
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await EmitPhaseAsync(WireOnboardingPhase.ConfirmLocation, "Localização", cancellationToken);
            DevicePosition position;
            try
            {
                await SpeakCannedAsync(OnboardingLine.LocationReading, cancellationToken);
                position = await DeviceLocation.GetCurrentAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                await SpeakCannedAsync(OnboardingLine.LocationFailed, cancellationToken);
                Console.WriteLine($"Onboarding location: {ex.Message}");
                var retry = await ListenAsync(cancellationToken);
                if (IsYes(retry) || string.IsNullOrWhiteSpace(retry))
                    continue;
                // Sem GPS: salva rótulo genérico se o usuário aceitar.
                await SpeakCannedAsync(OnboardingLine.LocationUnavailable, cancellationToken);
                var accept = await ListenAsync(cancellationToken);
                if (IsYes(accept))
                    return ("Indisponível", 0, 0, 0);
                continue;
            }

            string label;
            try
            {
                var place = await ReverseGeocoding.ResolveAsync(
                    position.Latitude,
                    position.Longitude,
                    cancellationToken);
                label = string.IsNullOrWhiteSpace(place.Label)
                    ? place.DisplayName
                    : place.Label;
                Console.WriteLine($"Onboarding location: {label} ({place.DisplayName})");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Onboarding reverse geocode: {ex.Message}");
                label =
                    $"lat {position.Latitude.ToString("F4", CultureInfo.InvariantCulture)}, " +
                    $"lon {position.Longitude.ToString("F4", CultureInfo.InvariantCulture)} " +
                    $"(~{position.AccuracyInMeters:F0} m)";
            }

            await EmitPhaseAsync(WireOnboardingPhase.ConfirmLocation, label, cancellationToken);
            await SpeakLiveAsync($"Estou lendo {label}. Essa localização está ok?", cancellationToken);
            var confirm = await ListenAsync(cancellationToken);
            if (IsYes(confirm))
                return (label, position.Latitude, position.Longitude, position.AccuracyInMeters);
            if (IsNo(confirm))
            {
                await SpeakCannedAsync(OnboardingLine.LocationReread, cancellationToken);
                continue;
            }

            await SpeakCannedAsync(OnboardingLine.LocationConfirmYn, cancellationToken);
        }

        throw new OperationCanceledException(cancellationToken);
    }

    /// <summary>Frase pré-gerada — nunca chama a API de TTS.</summary>
    private async Task SpeakCannedAsync(OnboardingLine line, CancellationToken cancellationToken)
    {
        Console.WriteLine($"TTS cache << [{line.Id}] {line.Text}");
        await _send(State(WireState.Speaking), cancellationToken);
        await using var playback = _speechBank.Open(line);
        await _speaker.PlayAsync(playback, cancellationToken, _publishLevel);
        await _send(State(WireState.Idle), cancellationToken);
    }

    /// <summary>Só para trechos dinâmicos (nome, data, rótulo de lugar).</summary>
    private async Task SpeakLiveAsync(string text, CancellationToken cancellationToken)
    {
        Console.WriteLine($"TTS live << {text}");
        await _send(State(WireState.Speaking), cancellationToken);
        var spoken = await _textToSpeech.GetAudioAsync(text, cancellationToken: cancellationToken);
        var content = spoken.Contents.OfType<DataContent>().FirstOrDefault();
        if (content?.Data is { Length: > 0 } data)
        {
            await using var playback = new MemoryStream(data.ToArray());
            await _speaker.PlayAsync(playback, cancellationToken, _publishLevel);
        }

        await _send(State(WireState.Idle), cancellationToken);
    }

    private async Task<string> ListenAsync(CancellationToken cancellationToken)
    {
        await _send(State(WireState.Listening), cancellationToken);
        try
        {
            await using var audio = await _microphone.CaptureUtteranceAsync(
                cancellationToken,
                _publishLevel,
                waitForSpeech: true);
            if (audio.Length < 800)
                return "";

            var transcript = (await _speechToText.GetTextAsync(audio, cancellationToken: cancellationToken)).Text?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(transcript))
                await _send(new WireMessage { Type = WireMessageType.Transcript, Text = transcript }, cancellationToken);
            return transcript;
        }
        finally
        {
            await _send(State(WireState.Idle), CancellationToken.None);
        }
    }

    private async Task<string?> ExtractNameAsync(string? spoken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(spoken))
            return null;

        var cleaned = Regex.Replace(spoken, @"\b(me chamo|meu nome e|meu nome é|pode me chamar de|chama de|sou o|sou a|eu sou)\b",
            " ", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"[^\p{L}\s'-]", " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        if (cleaned.Length is >= 2 and <= 40)
        {
            var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length is >= 1 and <= 3 && words.All(w => w.Length >= 2))
            {
                var candidate = string.Join(' ', words.Select(Capitalize));
                if (!IsYes(candidate) && !IsNo(candidate))
                    return candidate;
            }
        }

        try
        {
            await _send(State(WireState.Thinking), cancellationToken);
            var prompt =
                "Extraia apenas o nome preferido pelo qual a pessoa quer ser chamada. " +
                "Responda SOMENTE com o nome, sem pontuação. Se não houver nome, responda VAZIO.\n\n" +
                $"Fala: {spoken}";
            var reply = new StringBuilder();
            await foreach (var chunk in _session.SendAsync(prompt, cancellationToken))
                reply.Append(chunk);

            var text = reply.ToString().Trim().Trim('"', '\'', '.', '!');
            if (string.IsNullOrWhiteSpace(text) || text.Equals("VAZIO", StringComparison.OrdinalIgnoreCase))
                return null;
            return Capitalize(text.Split(' ', StringSplitOptions.RemoveEmptyEntries).First());
        }
        finally
        {
            await _send(State(WireState.Idle), CancellationToken.None);
        }
    }

    private static bool TryParseBirthDate(string? spoken, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(spoken))
            return false;

        var text = spoken.Trim().ToLowerInvariant();
        text = text
            .Replace(" de ", "/", StringComparison.Ordinal)
            .Replace("-", "/", StringComparison.Ordinal)
            .Replace(".", "/", StringComparison.Ordinal);
        text = Regex.Replace(text, @"\s+", " ");

        string[] formats =
        [
            "d/M/yyyy", "dd/MM/yyyy", "d/M/yy", "dd/MM/yy",
            "d M yyyy", "dd MM yyyy", "d MMMM yyyy", "dd MMMM yyyy"
        ];

        if (DateOnly.TryParseExact(text, formats, PtBr, DateTimeStyles.None, out date))
            return IsPlausibleBirth(date);

        // "quinze de março de 1990"
        if (DateTime.TryParse(spoken, PtBr, DateTimeStyles.None, out var dt))
        {
            date = DateOnly.FromDateTime(dt);
            return IsPlausibleBirth(date);
        }

        var digits = Regex.Matches(spoken, @"\d{1,4}");
        if (digits.Count >= 3
            && int.TryParse(digits[0].Value, out var day)
            && int.TryParse(digits[1].Value, out var month)
            && int.TryParse(digits[2].Value, out var year))
        {
            if (year < 100)
                year += year >= 30 ? 1900 : 2000;
            if (day is >= 1 and <= 31 && month is >= 1 and <= 12)
            {
                try
                {
                    date = new DateOnly(year, month, day);
                    return IsPlausibleBirth(date);
                }
                catch
                {
                    return false;
                }
            }
        }

        return false;
    }

    private static bool IsPlausibleBirth(DateOnly date)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return date.Year is >= 1920 and <= 2018 && date < today;
    }

    private static bool IsYes(string? text) =>
        !string.IsNullOrWhiteSpace(text) && YesPattern.IsMatch(text) && !NoPattern.IsMatch(text);

    private static bool IsNo(string? text) =>
        !string.IsNullOrWhiteSpace(text) && NoPattern.IsMatch(text);

    private static string Capitalize(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
            return word;
        word = word.Trim();
        if (word.Length == 1)
            return word.ToUpper(PtBr);
        return char.ToUpper(word[0], PtBr) + word[1..].ToLower(PtBr);
    }

    private Task EmitPhaseAsync(string phase, string caption, CancellationToken cancellationToken) =>
        _send(new WireMessage
        {
            Type = WireMessageType.OnboardingPhase,
            State = phase,
            Text = caption
        }, cancellationToken);

    private static WireMessage State(string state) => new()
    {
        Type = WireMessageType.State,
        State = state
    };
}
