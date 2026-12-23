using Microsoft.EntityFrameworkCore;

namespace SocialBot;

public enum Sender { Customer, Bot, Agent }

[Flags]
public enum Perm { None = 0, Chats = 1, Prompts = 2, Publish = 4, Pages = 8, Ai = 16 }

public class UserPage
{
    public int UserId { get; set; }
    public string PageId { get; set; } = "";
}

public class User
{
    public Perm Permissions { get; set; }
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsAdmin { get; set; }
    public bool Active { get; set; } = true;
}

public enum AiType { Claude, OpenAI, Gemini }

public class Provider
{
    public AiType Type { get; set; }
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "";
}

// Id = Page ID أو PhoneNumberId للواتساب
public class BotPage
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Token { get; set; } = "";
    public string Prompt { get; set; } = "";
    public bool IsWhatsApp { get; set; }
    public bool Active { get; set; } = true;
    public int? OwnerId { get; set; }
    public int? ProviderId { get; set; }
}

public class Conversation
{
    public int Id { get; set; }
    public Source Source { get; set; }
    public string AccountId { get; set; } = "";
    public string TargetId { get; set; } = "";
    public bool NeedsHuman { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<Message> Messages { get; set; } = [];
}

public class Message
{
    public int Id { get; set; }
    public int ConversationId { get; set; }
    public Sender Sender { get; set; }
    public string Text { get; set; } = "";
    public string? ExternalId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class BotDb(DbContextOptions<BotDb> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();

    public DbSet<User> Users => Set<User>();
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<BotPage> Pages => Set<BotPage>();

    public DbSet<UserPage> UserPages => Set<UserPage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e => { e.Property(x => x.Username).HasMaxLength(100); e.HasIndex(x => x.Username).IsUnique(); });
        b.Entity<BotPage>(e => e.Property(x => x.Id).HasMaxLength(100));
        b.Entity<UserPage>(e => { e.HasKey(x => new { x.UserId, x.PageId }); e.Property(x => x.PageId).HasMaxLength(100); });
        b.Entity<Conversation>(e =>
        {
            e.Property(x => x.AccountId).HasMaxLength(100);
            e.Property(x => x.TargetId).HasMaxLength(200);
            e.HasIndex(x => new { x.Source, x.AccountId, x.TargetId }).IsUnique();
        });
        b.Entity<Message>(e =>
        {
            e.Property(x => x.ExternalId).HasMaxLength(300);
            e.HasIndex(x => x.ExternalId).IsUnique();
        });
    }
}
