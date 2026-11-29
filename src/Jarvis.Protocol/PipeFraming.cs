using System.Text.Json;

namespace Jarvis.Protocol;

public static class JarvisPipe
{
    public const string Name = "jarvis";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task WriteAsync(Stream stream, WireMessage message, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        var header = BitConverter.GetBytes(payload.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public static async Task<WireMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, cancellationToken))
            return null;

        var length = BitConverter.ToInt32(header);
        if (length is <= 0 or > 1_000_000)
            throw new InvalidDataException("Mensagem do pipe fora do tamanho esperado.");

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, cancellationToken))
            return null;

        return JsonSerializer.Deserialize<WireMessage>(payload, JsonOptions);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[read..], cancellationToken);
            if (count == 0)
                return false;

            read += count;
        }

        return true;
    }
}
