namespace SocialBot;

public class BotOptions
{
    public string VerifyToken { get; set; } = "";
    public string AppSecret { get; set; } = "";
    public string ProxyKey { get; set; } = "";
    public string AdminKey { get; set; } = "";
    public string GraphVersion { get; set; } = "v27.0";
    public string AiKey { get; set; } = "";
    public string AiModel { get; set; } = "";
    public List<PageConfig> Pages { get; set; } = [];
    public WhatsAppConfig WhatsApp { get; set; } = new();
}

public class PageConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Token { get; set; } = "";
    public string Prompt { get; set; } = "";
}

public class WhatsAppConfig
{
    public string PhoneNumberId { get; set; } = "";
    public string Token { get; set; } = "";
    public string Prompt { get; set; } = "";
}

public enum Source { Messenger, Comment, WhatsApp }

// AccountId = Page ID أو PhoneNumberId ، TargetId = المرسل أو الكومنت
public record Incoming(Source Source, string AccountId, string TargetId, string MessageId, string Text);
