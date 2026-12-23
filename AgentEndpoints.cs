using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace SocialBot;

public record Login(string Username, string Password);
public record UserInput(int Id, string Username, string? Password, bool IsAdmin, bool Active, Perm Permissions, string[]? PageIds);
public record ProviderInput(int Id, AiType Type, string Name, string? ApiKey, string Model);
public record PageInput(string Id, string Name, string? Token, string Prompt, bool IsWhatsApp, bool Active, int? ProviderId, bool IsNew);
public record Text(string Value);
public record Post(string Value, DateTimeOffset? ScheduleAt);

public static class AgentEndpoints
{
    private static bool IsAdmin(ClaimsPrincipal u) => u.IsInRole("admin");
    private static int UserId(ClaimsPrincipal u) => int.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // الأدمن يشوف كل الصفحات، وصاحب الصفحة يشوف صفحاته بس
    private static IQueryable<BotPage> Mine(BotDb db, ClaimsPrincipal u)
    {
        if (IsAdmin(u)) return db.Pages;
        var id = UserId(u);
        return db.Pages.Where(p => db.UserPages.Any(x => x.UserId == id && x.PageId == p.Id));
    }

    private static async Task<(Conversation? chat, BotPage? page)> Chat(BotDb db, ClaimsPrincipal u, int id)
    {
        var chat = await db.Conversations.FirstOrDefaultAsync(c => c.Id == id);
        if (chat is null) return (null, null);
        var page = await Mine(db, u).FirstOrDefaultAsync(p => p.Id == chat.AccountId);
        return page is null ? (null, null) : (chat, page);
    }

    // فحص الصلاحية من القاعدة، فأى تعديل يتطبق فوراً
    private static RouteHandlerBuilder Need(this RouteHandlerBuilder route, Perm perm) =>
        route.AddEndpointFilter(async (ctx, next) =>
        {
            var db = ctx.HttpContext.RequestServices.GetRequiredService<BotDb>();
            var id = UserId(ctx.HttpContext.User);
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            return user is not null && (user.IsAdmin || user.Permissions.HasFlag(perm))
                ? await next(ctx) : Results.StatusCode(403);
        });

    public static void MapAgentEndpoints(this WebApplication app)
    {
        // حماية CSRF: كل طلب تعديل لازم يحمل هذا الـ header
        var root = app.MapGroup("/api/panel").AddEndpointFilter(async (ctx, next) =>
            ctx.HttpContext.Request.Method == "GET" || ctx.HttpContext.Request.Headers["X-Panel"] == "1"
                ? await next(ctx) : Results.StatusCode(403));

        root.MapPost("/login", async (Login body, BotDb db, HttpContext http) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Username == body.Username && u.Active);
            if (user is null || new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash, body.Password)
                == PasswordVerificationResult.Failed) return Results.Unauthorized();
            var identity = new ClaimsIdentity(
            [
                new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new(ClaimTypes.Role, user.IsAdmin ? "admin" : "owner")
            ], CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(new ClaimsPrincipal(identity));
            return Results.Ok();
        }).RequireRateLimiting("login");

        var api = root.MapGroup("").RequireAuthorization();
        var admin = api.MapGroup("").RequireAuthorization(p => p.RequireRole("admin"));

        api.MapPost("/logout", async (HttpContext http) => { await http.SignOutAsync(); return Results.Ok(); });

        api.MapGet("/data", async (BotDb db, ClaimsPrincipal u) =>
        {
            var id = UserId(u);
            var me = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            var all = IsAdmin(u);
            var links = all ? await db.UserPages.ToListAsync() : [];
            return Results.Ok(new
            {
                Me = new { me!.Id, me.Username, me.IsAdmin, Permissions = (int)(all ? (Perm)31 : me.Permissions) },
                Pages = (await Mine(db, u).ToListAsync()).Select(p => new
                    { p.Id, p.Name, p.Prompt, p.IsWhatsApp, p.Active, p.ProviderId, HasToken = p.Token != "" }),
                Users = (all ? await db.Users.ToListAsync() : []).Select(x => new
                {
                    x.Id, x.Username, x.IsAdmin, x.Active, Permissions = (int)x.Permissions,
                    PageIds = links.Where(l => l.UserId == x.Id).Select(l => l.PageId)
                }),
                Providers = (await db.Providers.ToListAsync()).Select(x => new { x.Id, x.Type, x.Name, x.Model, HasKey = x.ApiKey != "" })
            });
        });

        admin.MapPost("/users", async (UserInput i, BotDb db, ClaimsPrincipal me) =>
        {
            var user = i.Id == 0 ? new User() : await db.Users.FirstOrDefaultAsync(x => x.Id == i.Id);
            if (user is null) return Results.NotFound();
            var name = i.Username.Trim();
            if (name == "" || await db.Users.AnyAsync(x => x.Username == name && x.Id != i.Id))
                return Results.BadRequest("اسم المستخدم فاضى أو مكرر");
            if (i.Id == UserId(me) && (!i.Active || !i.IsAdmin)) return Results.BadRequest("مينفعش توقف أو تنزّل حسابك");
            if ((i.Id == 0 || !string.IsNullOrEmpty(i.Password)) && (i.Password?.Length ?? 0) < 8)
                return Results.BadRequest("كلمة السر 8 حروف على الأقل");
            user.Username = name; user.IsAdmin = i.IsAdmin; user.Active = i.Active;
            if (!string.IsNullOrEmpty(i.Password)) user.PasswordHash = new PasswordHasher<User>().HashPassword(user, i.Password);
            user.Permissions = i.Permissions;
            if (i.Id == 0) db.Users.Add(user);
            await db.SaveChangesAsync();
            db.UserPages.RemoveRange(await db.UserPages.Where(x => x.UserId == user.Id).ToListAsync());
            foreach (var pageId in (i.PageIds ?? []).Distinct())
                db.UserPages.Add(new UserPage { UserId = user.Id, PageId = pageId });
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        admin.MapPost("/users/{id:int}/delete", async (int id, BotDb db, ClaimsPrincipal me) =>
        {
            if (id == UserId(me)) return Results.BadRequest("مينفعش تمسح حسابك");
            var user = await db.Users.FirstOrDefaultAsync(x => x.Id == id);
            if (user is null) return Results.NotFound();
            db.UserPages.RemoveRange(await db.UserPages.Where(x => x.UserId == id).ToListAsync());
            db.Users.Remove(user);
            await db.SaveChangesAsync();
            return Results.Ok();
        });

        api.MapPost("/providers/{id:int}/delete", async (int id, BotDb db) =>
        {
            var provider = await db.Providers.FirstOrDefaultAsync(x => x.Id == id);
            if (provider is null) return Results.NotFound();
            foreach (var page in await db.Pages.Where(p => p.ProviderId == id).ToListAsync()) page.ProviderId = null;
            db.Providers.Remove(provider);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).Need(Perm.Ai);

        api.MapPost("/providers", async (ProviderInput i, BotDb db) =>
        {
            var p = i.Id == 0 ? new Provider() : await db.Providers.FirstOrDefaultAsync(x => x.Id == i.Id);
            if (p is null) return Results.NotFound();
            if (!Enum.IsDefined(i.Type)) return Results.BadRequest("نوع غير مدعوم");
            p.Type = i.Type; p.Name = i.Name; p.Model = i.Model.Trim();
            if (!string.IsNullOrWhiteSpace(i.ApiKey)) p.ApiKey = i.ApiKey.Trim();
            if (i.Id == 0) db.Providers.Add(p);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).Need(Perm.Ai);

        api.MapPost("/pages", async (PageInput i, BotDb db, ClaimsPrincipal u) =>
        {
            var id = i.Id.Trim();
            if (id == "") return Results.BadRequest("اكتب الـ ID");
            var p = await Mine(db, u).FirstOrDefaultAsync(x => x.Id == id);
            if (i.IsNew || p is null)
            {
                if (await db.Pages.AnyAsync(x => x.Id == id)) return Results.BadRequest("الصفحة متسجلة قبل كده");
                db.Pages.Add(p = new BotPage { Id = id });
                if (!IsAdmin(u)) db.UserPages.Add(new UserPage { UserId = UserId(u), PageId = id });
            }
            p.Name = i.Name; p.Prompt = i.Prompt; p.IsWhatsApp = i.IsWhatsApp; p.Active = i.Active;
            p.ProviderId = i.ProviderId;
            if (!string.IsNullOrWhiteSpace(i.Token)) p.Token = i.Token.Trim();
            await db.SaveChangesAsync();
            return Results.Ok();
        }).Need(Perm.Pages);

        api.MapPost("/pages/{id}/delete", async (string id, BotDb db, ClaimsPrincipal u) =>
        {
            var page = await Mine(db, u).FirstOrDefaultAsync(p => p.Id == id);
            if (page is null) return Results.NotFound();
            db.Conversations.RemoveRange(await db.Conversations.Where(c => c.AccountId == id).ToListAsync());
            db.UserPages.RemoveRange(await db.UserPages.Where(x => x.PageId == id).ToListAsync());
            db.Pages.Remove(page);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).Need(Perm.Pages);

        api.MapPost("/pages/{id}/prompt", async (string id, Text body, BotDb db, ClaimsPrincipal u) =>
        {
            var page = await Mine(db, u).FirstOrDefaultAsync(p => p.Id == id);
            if (page is null) return Results.NotFound();
            page.Prompt = body.Value;
            await db.SaveChangesAsync();
            return Results.Ok();
        }).Need(Perm.Prompts);

        api.MapPost("/pages/{id}/publish", async (string id, Post body, BotDb db, ClaimsPrincipal u, MetaService meta, CancellationToken ct) =>
        {
            var page = await Mine(db, u).FirstOrDefaultAsync(p => p.Id == id && !p.IsWhatsApp);
            if (page is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(body.Value)) return Results.BadRequest("المنشور فاضى");
            try { await meta.PublishAsync(page, body.Value, body.ScheduleAt, ct); return Results.Ok(); }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: 502); }
        }).Need(Perm.Publish);

        api.MapPost("/pages/{id}/generate", async (string id, Text body, BotDb db, ClaimsPrincipal u, AiService ai, CancellationToken ct) =>
        {
            var page = await Mine(db, u).FirstOrDefaultAsync(p => p.Id == id);
            if (page is null) return Results.NotFound();
            var provider = await db.Providers.FirstOrDefaultAsync(p => p.Id == page.ProviderId, ct);
            if (provider is null) return Results.BadRequest("الصفحة مالهاش AI");
            try
            {
                return Results.Ok(new { Text = await ai.ReplyAsync(provider,
                    page.Prompt + "\nاكتب نص منشور فيسبوك فقط بدون مقدمات.", [], body.Value, ct) });
            }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: 502); }
        }).Need(Perm.Publish);

        api.MapPost("/providers/{id:int}/test", async (int id, BotDb db, AiService ai, CancellationToken ct) =>
        {
            var provider = await db.Providers.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (provider is null) return Results.NotFound();
            try { return Results.Ok(new { Text = await ai.ReplyAsync(provider, "رد باختصار.", [], "قول أهلاً", ct) }); }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: 502); }
        }).Need(Perm.Ai);

        api.MapPost("/pages/{id}/subscribe", async (string id, BotDb db, ClaimsPrincipal u, MetaService meta, CancellationToken ct) =>
        {
            var page = await Mine(db, u).FirstOrDefaultAsync(p => p.Id == id && !p.IsWhatsApp);
            if (page is null) return Results.NotFound();
            try { await meta.SubscribeAsync(page, ct); return Results.Ok(); }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: 502); }
        }).Need(Perm.Pages);

        api.MapGet("/chats", async (BotDb db, ClaimsPrincipal u) =>
        {
            var pages = await Mine(db, u).ToListAsync();
            var ids = pages.Select(p => p.Id).ToList();
            var chats = await db.Conversations.Where(c => ids.Contains(c.AccountId))
                .OrderByDescending(c => c.NeedsHuman).ThenByDescending(c => c.UpdatedAt).Take(100).ToListAsync();
            return chats.Select(c => new
            {
                c.Id, c.TargetId, c.NeedsHuman, Channel = c.Source.ToString(),
                Page = pages.First(p => p.Id == c.AccountId).Name
            });
        }).Need(Perm.Chats);

        api.MapGet("/chats/{id:int}", async (int id, BotDb db, ClaimsPrincipal u) =>
        {
            if ((await Chat(db, u, id)).chat is null) return Results.NotFound();
            var list = await db.Messages.Where(m => m.ConversationId == id).OrderByDescending(m => m.Id).Take(100).ToListAsync();
            return Results.Ok(list.OrderBy(m => m.Id).Select(m => new { Sender = m.Sender.ToString(), m.Text }));
        }).Need(Perm.Chats);

        api.MapPost("/chats/{id:int}/reply", async (int id, Text body, BotDb db, ClaimsPrincipal u, MetaService meta, CancellationToken ct) =>
        {
            var (chat, page) = await Chat(db, u, id);
            if (chat is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(body.Value)) return Results.BadRequest("الرد فاضى");
            chat.NeedsHuman = true;
            await db.SaveChangesAsync(ct);
            try { await meta.SendAsync(page!, chat, body.Value, ct); }
            catch (HttpRequestException ex) { return Results.Problem(ex.Message, statusCode: 502); }
            db.Messages.Add(new Message { ConversationId = id, Sender = Sender.Agent, Text = body.Value });
            chat.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok();
        }).Need(Perm.Chats);

        api.MapPost("/chats/{id:int}/bot", async (int id, BotDb db, ClaimsPrincipal u) =>
        {
            var chat = (await Chat(db, u, id)).chat;
            if (chat is null) return Results.NotFound();
            chat.NeedsHuman = false;
            await db.SaveChangesAsync();
            return Results.Ok();
        }).Need(Perm.Chats);
    }
}
