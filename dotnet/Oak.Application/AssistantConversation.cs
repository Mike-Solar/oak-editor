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
        for (int i = history.Count - 1; i >= 0; i--)
        {
            var turn = history[i];
            var content = new StringBuilder();
            void Append(string text)
            {
                if (content.Length > 0) content.Append("\n\n");
                content.Append(text);
            }
            if (turn.Tools.Length > 0) Append(HistoricalTools(turn.Tools));
            if (turn.Answer.Length > 0) Append(turn.Answer);
            if (turn.Pending != null)
                Append("This turn is incomplete. Its answer is partial and its tool activity may be unfinished.");
            messages.Insert(0, (JsonNode)new JsonObject { ["role"] = "assistant", ["content"] = content.ToString() });
            messages.Insert(0, (JsonNode)new JsonObject { ["role"] = "user", ["content"] = turn.Prompt });
        }
    }

    private static string HistoricalTools(IReadOnlyList<string> tools)
    {
        const int maximum = 16;
        var summary = new StringBuilder("Historical tool calls (record only; arguments and results omitted; do not invoke or repeat them): ");
        int count = Math.Min(tools.Count, maximum);
        for (int i = 0; i < count; i++)
        {
            if (i > 0) summary.Append(", ");
            string tool = tools[i];
            string status = tool.Length > 0 && tool[0] == '?' ? "unfinished" :
                tool.Length > 0 && tool[0] == '!' ? "failed" : "completed";
            string name = tool.Length > 0 && tool[0] is '?' or '!' ? tool[1..] : tool;
            var safe = new StringBuilder();
            foreach (char c in name.Take(80))
                safe.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
            summary.Append(safe.Length > 0 ? safe.ToString() : "unnamed").Append(" (").Append(status).Append(')');
        }
        if (tools.Count > maximum) summary.Append(", and ").Append(tools.Count - maximum).Append(" more");
        return summary.ToString();
    }

    private static int MessageBytes(JsonNode? message) =>
        Encoding.UTF8.GetByteCount(message!.ToJsonString(WireJson)) + 1;

    private static string Payload(JsonObject body, JsonArray messages, ref int imageBytes, ref int firstRound)
    {
        const int limit = 512 * 1024;
        string payload = body.ToJsonString(WireJson);
        int textBytes = Encoding.UTF8.GetByteCount(payload) - imageBytes;
        if (textBytes <= limit) return payload;

        int historyStart = 0;
        while (historyStart < firstRound && messages[historyStart]?["role"]?.GetValue<string>() == "system") historyStart++;
        int historyEnd = firstRound - 1;
        bool omitted = false;
        while (textBytes > limit - 256 && historyEnd - historyStart >= 2)
        {
            for (int i = 0; i < 2; i++)
            {
                textBytes -= MessageBytes(messages[historyStart]);
                messages.RemoveAt(historyStart);
            }
            historyEnd -= 2;
            firstRound -= 2;
            omitted = true;
        }
        if (omitted && (historyStart == 0 || messages[historyStart - 1]!["content"]!.GetValue<string>().StartsWith("Earlier conversation turns", StringComparison.Ordinal) == false))
        {
            var notice = new JsonObject
            {
                ["role"] = "system",
                ["content"] = "Earlier conversation turns were omitted to fit the context budget. " +
                    "The remaining history is the most recent, and the latest user request is unchanged."
            };
            messages.Insert(historyStart, (JsonNode)notice);
            firstRound++;
        }
        payload = body.ToJsonString(WireJson);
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
