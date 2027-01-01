using HrSystem.Infrustructure.Notifications;

namespace HrSystem.API.BackgroundJobs;

/// <summary>P12: drains the push queue so requests never wait on Firebase. A failed push is logged and dropped.</summary>
public sealed class PushDispatcher(IPushQueue queue, IServiceScopeFactory scopes, ILogger<PushDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<PushDelivery>().DeliverAsync(item, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Push delivery failed for notification {NotificationId}", item.NotificationId);
            }
        }
    }
}
