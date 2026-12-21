using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed partial class Assistant
{
    // These bytes go directly into application/json, never an HTML document.
    // Escaping '+' as six characters charged base64 data to the text budget.
    private static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static void PrependConversation(JsonArray messages, IReadOnlyList<AssistantTurn>? history)
    {
        if (history == null) return;
        int remaining = 32 * 1024;
        foreach (var turn in history.Reverse().Take(12))
        {
            remaining -= Encoding.UTF8.GetByteCount(turn.Prompt) + Encoding.UTF8.GetByteCount(turn.Answer);
            if (remaining < 0) break;
            messages.Insert(0, (JsonNode)new JsonObject { ["role"] = "assistant", ["content"] = turn.Answer });
            messages.Insert(0, (JsonNode)new JsonObject { ["role"] = "user", ["content"] = turn.Prompt });
        }
    }

    private static string Payload(JsonObject body, JsonArray messages, ref int imageBytes, int firstRound)
    {
        const int limit = 512 * 1024;
        string payload = body.ToJsonString(WireJson);
        if (Encoding.UTF8.GetByteCount(payload) - imageBytes <= limit) return payload;

        // Preserve tool-call pairing. Discard older bulky results first, then
        // provide a bounded prefix of a single oversized result for orientation.
        int target = Encoding.UTF8.GetByteCount(payload) - imageBytes - 384 * 1024;
        foreach (var item in messages)
        {
            if (item?["role"]?.GetValue<string>() != "tool" ||
                item["content"]?.GetValue<string>() is not { Length: > 2048 } text) continue;
            int before = Encoding.UTF8.GetByteCount(item.ToJsonString(WireJson));
            int count = Math.Min(text.Length, 4096);
            if (char.IsHighSurrogate(text[count - 1])) count--;
            item["content"] = text.Length > 16384
                ? new JsonObject { ["truncated"] = true, ["prefix"] = text[..count],
                    ["note"] = "Incomplete data. Request a narrower scope before editing." }.ToJsonString(WireJson)
                : """{"expired":true,"note":"Request fresh data if needed."}""";
            target -= before - Encoding.UTF8.GetByteCount(item.ToJsonString(WireJson));
            if (target <= 0) break;
        }
        payload = body.ToJsonString(WireJson);
        // Long edits also accumulate many small receipts. Evict whole old
        // exchanges, never orphan a tool result or remove the current request.
        if (Encoding.UTF8.GetByteCount(payload) - imageBytes > limit)
        {
            int keep = messages.Count;
            int bytes = 0;
            for (int i = messages.Count - 1; i >= firstRound; i--)
            {
                var item = messages[i]!;
                bytes += Encoding.UTF8.GetByteCount(item.ToJsonString(WireJson));
                if (item["tool_calls"] is not JsonArray) continue;
                if (keep < messages.Count && bytes > 256 * 1024) break;
                keep = i;
            }
            if (keep > firstRound && keep < messages.Count)
            {
                for (int i = keep - 1; i >= firstRound; i--)
                {
                    if (messages[i]?["content"] is JsonArray parts)
                        foreach (var part in parts)
                            if (part?["image_url"]?["url"] is JsonValue url)
                                imageBytes -= url.GetValue<string>().Length;
                    messages.RemoveAt(i);
                }
                messages.Insert(firstRound, (JsonNode)new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = "Earlier tool exchanges expired. Check the current timeline before continuing. Do not repeat edits already completed."
                });
                payload = body.ToJsonString(WireJson);
            }
            if (Encoding.UTF8.GetByteCount(payload) - imageBytes > limit)
                throw new InvalidDataException("Context too large");
        }
        return payload;
    }
}
