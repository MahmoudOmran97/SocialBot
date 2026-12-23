using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SocialBot;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<BotOptions>(builder.Configuration.GetSection("Bot"));
builder.Services.AddMemoryCache();
builder.Services.AddDbContext<BotDb>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Db")));
builder.Services.AddSingleton(Channel.CreateBounded<Incoming>(1000));
builder.Services.AddHttpClient<AiService>();
builder.Services.AddHttpClient<MetaService>();
builder.Services.AddHostedService<ReplyWorker>();
builder.AddPanelAuth();
var app = builder.Build();

await Setup.InitAsync(app);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => "SocialBot is running");

// تحقق Meta من الـ Callback URL
app.MapGet("/webhook", (HttpRequest req, IOptions<BotOptions> o) =>
    req.Query["hub.mode"] == "subscribe" && o.Value.VerifyToken != ""
    && req.Query["hub.verify_token"] == o.Value.VerifyToken
        ? Results.Text(req.Query["hub.challenge"].ToString())
        : Results.StatusCode(403));

app.MapPost("/webhook", async (HttpRequest req, IOptions<BotOptions> o,
    Channel<Incoming> queue, IMemoryCache cache) =>
{
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms);
    var raw = ms.ToArray();

    var expected = "sha256=" + Convert.ToHexStringLower(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(o.Value.AppSecret), raw));
    if (o.Value.AppSecret == "" || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(req.Headers["X-Hub-Signature-256"].ToString())))
        return Results.Unauthorized();

    foreach (var item in WebhookParser.Parse(JsonNode.Parse(raw)!))
    {
        var seen = $"seen:{item.MessageId}";
        if (cache.TryGetValue(seen, out _)) continue;
        if (!queue.Writer.TryWrite(item)) return Results.StatusCode(503);
        cache.Set(seen, true, TimeSpan.FromHours(24));
    }
    return Results.Ok(); // لازم نرد بسرعة، والمعالجة فى الخلفية
});

app.MapAgentEndpoints();

app.Run();
