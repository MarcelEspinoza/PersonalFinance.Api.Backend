namespace PersonalFinance.Api.Features.Contracts
{
    public sealed class ContractsWorker(IServiceScopeFactory scopes, ILogger<ContractsWorker> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunAsync("Gmail ingestion", async scope =>
                {
                    var gmail = scope.ServiceProvider.GetRequiredService<GmailService>();
                    foreach (var userId in await gmail.DueUserIdsAsync(stoppingToken))
                    {
                        using var userScope = scopes.CreateScope();
                        await userScope.ServiceProvider.GetRequiredService<GmailService>().SynchronizeAsync(userId, stoppingToken);
                    }
                }, stoppingToken);
                await RunAsync("Contract explanations", scope =>
                    scope.ServiceProvider.GetRequiredService<ContractExplainer>().ExplainPendingAsync(stoppingToken), stoppingToken);
                await RunAsync("Contract emails", scope =>
                    scope.ServiceProvider.GetRequiredService<ContractExplainer>().SendPendingEmailsAsync(stoppingToken), stoppingToken);
                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task RunAsync(string name, Func<IServiceScope, Task> work, CancellationToken ct)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await work(scope);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{Step} failed.", name);
            }
        }
    }
}
