using DMT.Inventory;

namespace DMT.Web;

public sealed class UpdateCheckService(OperationsStore operations, ILogger<UpdateCheckService> logger,
    Func<string,CancellationToken,Task<UpdateOffer?>>? check = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (operations.Read().AutomaticUpdateCheck)
                {
                    var offer = await (check ?? GitHubUpdates.CheckAsync)(operations.Read().UpdateChannel, stoppingToken);
                    OperationsStore.AtomicWrite(Path.Combine(operations.Root, "config", "update-check.json"), new { checkedAt = DateTimeOffset.UtcNow, currentVersion = GitHubUpdates.CurrentVersion, offer });
                }
            }
            catch (OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Update availability check failed"); }
            try { await Task.Delay(TimeSpan.FromHours(24), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
