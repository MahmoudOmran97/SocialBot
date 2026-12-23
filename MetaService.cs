using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace SocialBot;

public class MetaService(HttpClient http, IOptions<BotOptions> options)
{
    private readonly BotOptions _o = options.Value;

    public Task SendAsync(BotPage page, Conversation chat, string text, CancellationToken ct) => chat.Source switch
    {
        Source.WhatsApp => PostAsync($"{page.Id}/messages", page.Token, new
        {
            messaging_product = "whatsapp", to = chat.TargetId, type = "text",
            text = new { body = Cut(text, 4096) }
        }, ct),
        Source.Comment => PostAsync($"{chat.TargetId}/comments", page.Token, new { message = text }, ct),
        _ => PostAsync($"{page.Id}/messages", page.Token, new
        {
            recipient = new { id = chat.TargetId }, messaging_type = "RESPONSE",
            message = new { text = Cut(text, 2000) }
        }, ct)
    };

    public Task<JsonNode?> PublishAsync(BotPage page, string message, DateTimeOffset? at, CancellationToken ct)
    {
        var body = new JsonObject { ["message"] = message };
        if (at is not null)
        {
            body["published"] = false;
            body["scheduled_publish_time"] = at.Value.ToUnixTimeSeconds();
        }
        return PostAsync($"{page.Id}/feed", page.Token, body, ct);
    }

    public Task<JsonNode?> SubscribeAsync(BotPage page, CancellationToken ct) =>
        PostAsync($"{page.Id}/subscribed_apps", page.Token,
            new { subscribed_fields = "messages,messaging_postbacks,feed" }, ct);

    private async Task<JsonNode?> PostAsync(string path, string token, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.facebook.com/{_o.GraphVersion}/{path}")
        { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Meta {(int)response.StatusCode}: {json}");
        return JsonNode.Parse(json);
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
