using LibertyCore.Shared.Ipc;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.World;
using LibertyCore.World.Networking;
using LibertyCore.World.Simulation;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddUserSecrets<Program>(optional: true);

builder.Services.AddSingleton<WorldCommandChannel>();
builder.Services.AddLibertyCorePersistence(builder.Configuration);
builder.Services.AddLibertyCoreWorldCore(builder.Configuration);
builder.Services.AddHostedService<WorldSimulationService>();
builder.Services.AddHostedService<WorldTcpServerService>();
builder.Services.AddHostedService<LibertyCore.World.DevAdminApiService>();

var host = builder.Build();
host.Run();
