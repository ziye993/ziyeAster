namespace ZiyeAster.Service;

public sealed class AgentPipeHostedService : BackgroundService
{
    private readonly AgentIpcServer _server;

    public AgentPipeHostedService(AgentIpcServer server)
    {
        _server = server;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        _server.RunAsync(stoppingToken);
}
