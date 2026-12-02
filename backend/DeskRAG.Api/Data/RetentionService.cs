using DeskRAG.Api.Options;
using Microsoft.Extensions.Options;

namespace DeskRAG.Api.Data;

/// <summary>
/// Enforces the data-retention policy once an hour: escalations (which may hold a contact email),
/// server-side conversations and the audit trail are deleted after their configured age. 0 disables a rule.
/// </summary>
public sealed class RetentionService(
    EscalationRepository escalations, ConversationRepository conversations, AuditRepository audit,
    IOptions<GovernanceOptions> options, TimeProvider clock, ILogger<RetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let startup (migrations, seeding) finish first.
        try { await Task.Delay(TimeSpan.FromSeconds(10), clock, stoppingToken); }
        catch (OperationCanceledException) { return; }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Retention run failed");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow();
        var removedEscalations = o.EscalationRetentionDays > 0 ? await escalations.PurgeOlderThanAsync(now.AddDays(-o.EscalationRetentionDays), ct) : 0;
        var removedConversations = o.ConversationRetentionDays > 0 ? await conversations.PurgeInactiveSinceAsync(now.AddDays(-o.ConversationRetentionDays), ct) : 0;
        var removedAudit = o.AuditRetentionDays > 0 ? await audit.PurgeOlderThanAsync(now.AddDays(-o.AuditRetentionDays), ct) : 0;

        if (removedEscalations + removedConversations + removedAudit == 0) return;
        logger.LogInformation("Retention removed {Escalations} escalations, {Conversations} conversations, {Audit} audit entries",
            removedEscalations, removedConversations, removedAudit);
        await audit.WriteAsync("system", "system", AuditActions.RetentionPurge, null,
            $"escalations={removedEscalations}, conversations={removedConversations}, audit={removedAudit}", ct);
    }
}
