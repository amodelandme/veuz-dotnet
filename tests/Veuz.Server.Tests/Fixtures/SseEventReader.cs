using System.Text.Json;

namespace Veuz.Server.Tests.Fixtures;

internal sealed record SseMessage(string EventName, JsonElement Data);

internal static class SseEventReader
{
    public static async Task<IReadOnlyList<SseMessage>> ReadAllAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var messages = new List<SseMessage>();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        string? eventName = null;
        var dataLines = new List<string>();

        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                break;
            }

            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    var json = string.Join('\n', dataLines);
                    using var doc = JsonDocument.Parse(json);
                    messages.Add(new SseMessage(eventName ?? "message", doc.RootElement.Clone()));
                }

                eventName = null;
                dataLines.Clear();
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line["data:".Length..].Trim());
            }
        }

        return messages;
    }
}
