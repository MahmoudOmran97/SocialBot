using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

namespace SocialBot;

public class ReplyWorker(Channel<Incoming> queue, IServiceScopeFactory scopes,
    ILogger<ReplyWorker> log) : BackgroundService
{
    private static readonly string[] HumanWords = ["موظف", "خدمة العملاء", "اكلم حد", "أكلم حد", "human", "agent"];
    private const string HandoffText = "تمام، هحوّلك لموظف يتابع معاك فى أقرب وقت.";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(ct))
        {
            try { await HandleAsync(item, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "فشل الرد على {Source} {Id}", item.Source, item.MessageId);
            }
        }
    }

    private async Task HandleAsync(Incoming item, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BotDb>();
        var ai = scope.ServiceProvider.GetRequiredService<AiService>();
        var meta = scope.ServiceProvider.GetRequiredService<MetaService>();

        var isWhatsApp = item.Source == Source.WhatsApp;
        var page = await db.Pages.FirstOrDefaultAsync(p => p.Id == item.AccountId
            && p.IsWhatsApp == isWhatsApp && p.Active, ct);
        if (page is null) return;
        var provider = await db.Providers.FirstOrDefaultAsync(p => p.Id == page.ProviderId, ct);

        if (await db.Messages.AnyAsync(m => m.ExternalId == item.MessageId, ct)) return;

        var chat = await db.Conversations.FirstOrDefaultAsync(c => c.Source == item.Source
            && c.AccountId == item.AccountId && c.TargetId == item.TargetId, ct);
        if (chat is null)
        {
            chat = new Conversation { Source = item.Source, AccountId = item.AccountId, TargetId = item.TargetId };
            db.Conversations.Add(chat);
            await db.SaveChangesAsync(ct);
        }

        var history = await db.Messages.Where(m => m.ConversationId == chat.Id)
            .OrderByDescending(m => m.Id).Take(12).ToListAsync(ct);
        history.Reverse();

        db.Messages.Add(new Message { ConversationId = chat.Id, Sender = Sender.Customer, Text = item.Text, ExternalId = item.MessageId });
        chat.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        if (chat.NeedsHuman) return; // الموظف هو اللى بيرد

        string? reply;
        if (HumanWords.Any(w => item.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            reply = AiService.Handoff;
        else
        {
            var prompt = page.Prompt;
            if (item.Source == Source.Comment)
                prompt += "\nده رد على تعليق عام: جملة أو اتنين، ولا تطلب بيانات شخصية علناً.";
            prompt += $"\nلو العميل طلب إنسان أو عنده شكوى أو سؤال مش تقدر تجاوبه، رد بـ {AiService.Handoff} فقط.";
            try { reply = provider is null ? AiService.Handoff : await ai.ReplyAsync(provider, prompt, history, item.Text, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "AI فشل، تحويل لموظف");
                reply = AiService.Handoff;
            }
        }
        if (reply is null) reply = AiService.Handoff;

        // لو موظف استلم المحادثة أثناء تجهيز الرد
        await db.Entry(chat).ReloadAsync(ct);
        if (chat.NeedsHuman) return;

        if (reply.Contains(AiService.Handoff))
        {
            chat.NeedsHuman = true;
            reply = HandoffText;
            await db.SaveChangesAsync(ct);
        }

        await meta.SendAsync(page, chat, reply, ct);
        db.Messages.Add(new Message { ConversationId = chat.Id, Sender = Sender.Bot, Text = reply });
        await db.SaveChangesAsync(ct);
    }
}
