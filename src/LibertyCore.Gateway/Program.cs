using LibertyCore.Gateway.Configuration;
using LibertyCore.Gateway.Networking;
using LibertyCore.Shared.Ipc;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Sessions;
using LibertyCore.Shared.World;
using Microsoft.Extensions.Options;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddUserSecrets<Program>(optional: true);

builder.Services.Configure<GatewayOptions>(
    builder.Configuration.GetSection(GatewayOptions.SectionName));
builder.Services.AddSingleton<WorldCommandChannel>();
builder.Services.AddSingleton<PacketRouter>();
builder.Services.AddSingleton<ISessionTokenStore>(sp =>
{
    GatewayOptions opts = sp.GetRequiredService<IOptions<GatewayOptions>>().Value;
    string? redisConn = string.IsNullOrWhiteSpace(opts.RedisConnectionString)
        ? builder.Configuration.GetConnectionString("Redis")
        : opts.RedisConnectionString;

    var logger = sp.GetRequiredService<ILogger<RedisSessionTokenStore>>();
    return new RedisSessionTokenStore(redisConn, msg => logger.LogWarning("{Message}", msg));
});
builder.Services.AddLibertyCorePersistence(builder.Configuration);
builder.Services.AddLibertyCoreWorldCore(builder.Configuration);
builder.Services.AddHostedService<TcpGatewayService>();
builder.Services.AddHostedService<EmbeddedWorldHostedService>();

var host = builder.Build();
host.Run();
