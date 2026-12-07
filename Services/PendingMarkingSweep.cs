using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;

namespace SmartSchoolAI.Services;

/// <summary>
/// The AI marks a submission in the background, after it is saved. If the app stops in between, or the marking hangs,
/// the attempt stays submitted with <c>GradingPending</c> set and the teacher sees "the AI is still marking". Shortly
/// after start this finishes those (submitted over 2 minutes ago), then every 5 minutes those stuck for longer than
/// <see cref="AdminInsights.StuckAfter"/>, one at a time. Finishing always clears the flag.
/// </summary>
public sealed class PendingMarkingSweep : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PendingMarkingSweep> _logger;

    public PendingMarkingSweep(IServiceScopeFactory scopes, ILogger<PendingMarkingSweep> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); }
        catch (OperationCanceledException) { return; }

        var olderThan = TimeSpan.FromMinutes(2);                 // at start: whatever the stop cut short
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SweepAsync(DateTime.UtcNow - olderThan, stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _logger.LogWarning(ex, "The pending-marking sweep failed"); }

            olderThan = AdminInsights.StuckAfter;                // afterwards: only marking that hangs
            try { await Task.Delay(Every, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Finishes the marking of every submitted attempt still pending since before <paramref name="submittedBefore"/>.</summary>
    public async Task<int> SweepAsync(DateTime submittedBefore, CancellationToken stoppingToken = default)
    {
        List<Guid> pending;
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            pending = await db.StudentResults
                .Where(r => r.IsSubmitted && r.GradingPending && r.SubmittedAt < submittedBefore)
                .Select(r => r.Id)
                .ToListAsync(stoppingToken);
        }

        foreach (var id in pending)
        {
            if (stoppingToken.IsCancellationRequested) break;
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<SubmissionService>().GradeAfterSubmitAsync(id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not finish marking result {ResultId}", id);
            }
        }
        return pending.Count;
    }
}
