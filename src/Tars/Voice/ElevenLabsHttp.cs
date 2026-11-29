namespace Tars;

internal static class ElevenLabsHttp
{
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new InvalidOperationException(Describe(response, body));
    }

    public static async Task<string> ReadSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(Describe(response, body));

        return body;
    }

    private static string Describe(HttpResponseMessage response, string body)
    {
        var detail = body.Length > 300 ? body[..300] : body;
        return $"ElevenLabs respondeu {(int)response.StatusCode}. {detail}";
    }
}
