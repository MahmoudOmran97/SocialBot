using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace SocialBot;

public class AiService(HttpClient http)
{
    public const string Handoff = "[HANDOFF]";
    private record Turn(string Role, string Text);

    public async Task<string?> ReplyAsync(Provider provider, string businessPrompt, IEnumerable<Message> history, string text, CancellationToken ct)
    {
        // دمج الرسائل المتتالية لنفس الطرف، والمحادثة تبدأ بالعميل
        var turns = new List<Turn>();
        foreach (var t in history.Select(m => new Turn(m.Sender == Sender.Customer ? "user" : "assistant", m.Text))
                     .Append(new Turn("user", text)))
        {
            if (turns.Count == 0 && t.Role != "user") continue;
            if (turns.Count > 0 && turns[^1].Role == t.Role)
                turns[^1] = t with { Text = turns[^1].Text + "\n" + t.Text };
            else turns.Add(t);
        }

        var system = businessPrompt +
            "\nأنت مساعد آلى. رد بنفس لغة العميل، باختصار وأدب. " +
            "لا تخترع أسعار أو مواعيد أو عروض غير مكتوبة هنا؛ قل إن موظف هيتواصل معاه. " +
            "التزم بموضوع النشاط فقط.";

        var reply = provider.Type switch
        {
            AiType.OpenAI => await OpenAiAsync(provider, system, turns, ct),
            AiType.Gemini => await GeminiAsync(provider, system, turns, ct),
            _ => await ClaudeAsync(provider, system, turns, ct)
        };
        return string.IsNullOrWhiteSpace(reply) ? null : reply;
    }

    private async Task<string?> ClaudeAsync(Provider p, string system, List<Turn> turns, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        request.Headers.Add("x-api-key", p.ApiKey);
        request.Headers.Add("anthropic-version", "2023-06-01");
        var json = await SendAsync(request, new JsonObject
        {
            ["model"] = p.Model, ["max_tokens"] = 2048, ["system"] = system,
            ["messages"] = Messages(turns)
        }, ct);
        return string.Join("\n", json["content"]!.AsArray()
            .Where(b => (string?)b!["type"] == "text").Select(b => (string?)b!["text"]));
    }

    private async Task<string?> OpenAiAsync(Provider p, string system, List<Turn> turns, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.ApiKey);
        var messages = Messages(turns);
        messages.Insert(0, new JsonObject { ["role"] = "system", ["content"] = system });
        var json = await SendAsync(request, new JsonObject
        {
            ["model"] = p.Model, ["max_completion_tokens"] = 4096, ["messages"] = messages
        }, ct);
        return (string?)json["choices"]?[0]?["message"]?["content"];
    }

    private async Task<string?> GeminiAsync(Provider p, string system, List<Turn> turns, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(p.Model)}:generateContent");
        request.Headers.Add("x-goog-api-key", p.ApiKey);
        static JsonObject Parts(string s) => new() { ["parts"] = new JsonArray(new JsonObject { ["text"] = s }) };
        var contents = new JsonArray();
        foreach (var t in turns)
        {
            var c = Parts(t.Text);
            c["role"] = t.Role == "user" ? "user" : "model";
            contents.Add(c);
        }
        var json = await SendAsync(request, new JsonObject
        {
            ["system_instruction"] = Parts(system), ["contents"] = contents
        }, ct);
        var parts = json["candidates"]?[0]?["content"]?["parts"]?.AsArray();
        return parts is null ? null : string.Concat(parts
            .Where(x => (bool?)x!["thought"] != true).Select(x => (string?)x!["text"]));
    }

    private static JsonArray Messages(List<Turn> turns)
    {
        var array = new JsonArray();
        foreach (var t in turns) array.Add(new JsonObject { ["role"] = t.Role, ["content"] = t.Text });
        return array;
    }

    private async Task<JsonNode> SendAsync(HttpRequestMessage request, JsonObject body, CancellationToken ct)
    {
        request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"AI {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }
}
