using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace SocialBot;

public static class Setup
{
    public static void AddPanelAuth(this WebApplicationBuilder builder)
    {
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromHours(12);
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
            // إيقاف المستخدم يخرجه فوراً
            o.Events.OnValidatePrincipal = async c =>
            {
                var db = c.HttpContext.RequestServices.GetRequiredService<BotDb>();
                var id = int.Parse(c.Principal!.FindFirstValue(ClaimTypes.NameIdentifier)!);
                var admin = c.Principal!.IsInRole("admin");
                if (!await db.Users.AnyAsync(u => u.Id == id && u.Active && u.IsAdmin == admin)) c.RejectPrincipal();
            };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
                ClientIp(ctx),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 8, Window = TimeSpan.FromMinutes(5) }));
        });
    }

    // IP المستخدم الحقيقى لما الطلب جاى من مشروع الأدمن
    private static string ClientIp(HttpContext ctx)
    {
        var key = ctx.RequestServices.GetRequiredService<IOptions<BotOptions>>().Value.ProxyKey;
        return key != "" && ctx.Request.Headers["X-Proxy-Key"] == key
            ? ctx.Request.Headers["X-Client-IP"].ToString()
            : ctx.Connection.RemoteIpAddress?.ToString() ?? "";
    }

    public static async Task InitAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BotDb>();
        var o = scope.ServiceProvider.GetRequiredService<IOptions<BotOptions>>().Value;
        await db.Database.EnsureCreatedAsync();

        // قاعدة النسخة السابقة: نضيف الجداول الجديدة بدون مسح المحادثات
        await db.Database.ExecuteSqlRawAsync("""
            IF OBJECT_ID(N'Users') IS NULL
              CREATE TABLE Users (Id int IDENTITY PRIMARY KEY, Username nvarchar(100) NOT NULL UNIQUE,
                PasswordHash nvarchar(max) NOT NULL, IsAdmin bit NOT NULL, Active bit NOT NULL);
            IF OBJECT_ID(N'Providers') IS NULL
              CREATE TABLE Providers (Id int IDENTITY PRIMARY KEY, Name nvarchar(max) NOT NULL,
                ApiKey nvarchar(max) NOT NULL, Model nvarchar(max) NOT NULL);
            IF OBJECT_ID(N'Pages') IS NULL
              CREATE TABLE Pages (Id nvarchar(100) NOT NULL PRIMARY KEY, Name nvarchar(max) NOT NULL,
                Token nvarchar(max) NOT NULL, Prompt nvarchar(max) NOT NULL, IsWhatsApp bit NOT NULL,
                Active bit NOT NULL, OwnerId int NULL, ProviderId int NULL);
            """);

        await db.Database.ExecuteSqlRawAsync(
            "IF COL_LENGTH('Providers', 'Type') IS NULL ALTER TABLE Providers ADD [Type] int NOT NULL DEFAULT 0;");

        // الصلاحيات: عمود جديد للمستخدمين، وجدول يربط المستخدم بأكتر من صفحة
        await db.Database.ExecuteSqlRawAsync(
            "IF COL_LENGTH('Users', 'Permissions') IS NULL ALTER TABLE Users ADD Permissions int NOT NULL DEFAULT 7;");
        await db.Database.ExecuteSqlRawAsync("""
            IF OBJECT_ID(N'UserPages') IS NULL
            BEGIN
              CREATE TABLE UserPages (UserId int NOT NULL, PageId nvarchar(100) NOT NULL, PRIMARY KEY (UserId, PageId));
              INSERT INTO UserPages (UserId, PageId) SELECT OwnerId, Id FROM Pages WHERE OwnerId IS NOT NULL;
            END
            """);

        // أول أدمن: admin وكلمة السر = AdminKey
        if (!await db.Users.AnyAsync() && o.AdminKey.Length >= 8)
        {
            var admin = new User { Username = "admin", IsAdmin = true };
            admin.PasswordHash = new PasswordHasher<User>().HashPassword(admin, o.AdminKey);
            db.Users.Add(admin);
            await db.SaveChangesAsync();
        }

        // استيراد الصفحات من appsettings مرة واحدة
        if (!await db.Pages.AnyAsync())
        {
            var provider = new Provider { Name = "Claude", ApiKey = o.AiKey, Model = o.AiModel };
            db.Providers.Add(provider);
            await db.SaveChangesAsync();
            foreach (var p in o.Pages)
                db.Pages.Add(new BotPage { Id = p.Id, Name = p.Name, Token = p.Token, Prompt = p.Prompt, ProviderId = provider.Id });
            var w = o.WhatsApp;
            if (w.PhoneNumberId != "")
                db.Pages.Add(new BotPage { Id = w.PhoneNumberId, Name = "واتساب", Token = w.Token, Prompt = w.Prompt, IsWhatsApp = true, ProviderId = provider.Id });
            await db.SaveChangesAsync();
        }
    }
}
