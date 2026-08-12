using ZiyeAster.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "ZiyeAster");
builder.Services.AddSingleton<AgentIpcServer>();
builder.Services.AddSingleton<SeatSessionManager>();
builder.Services.AddSingleton<MultiseatOrchestrator>();
builder.Services.AddHostedService<PanelPipeHostedService>();
builder.Services.AddHostedService<AgentPipeHostedService>();

var host = builder.Build();
host.Run();
