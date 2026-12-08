using System.Security.Authentication;
using System.Text;
using LibertyCore.ControlApi.Capture;
using LibertyCore.ControlApi.Configuration;
using LibertyCore.ControlApi.Endpoints;
using LibertyCore.ControlApi.Middleware;
using LibertyCore.ControlApi.Security;
using LibertyCore.Shared.Persistence;
using LibertyCore.Shared.Sessions;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddUserSecrets<Program>(optional: true);

builder.Services.Configure<ControlApiOptions>(
    builder.Configuration.GetSection(ControlApiOptions.SectionName));
builder.Services.AddSingleton<HttpCaptureWriter>();
builder.Services.AddSingleton<LocalHttpsCertificateProvider>();
builder.Services.AddSingleton<UpstreamBootstrapRecorder>();
builder.Services.AddSingleton<ISessionTokenStore>(sp =>
{
    ControlApiOptions opts = sp.GetRequiredService<IOptions<ControlApiOptions>>().Value;
    string? redisConn = string.IsNullOrWhiteSpace(opts.RedisConnectionString)
        ? builder.Configuration.GetConnectionString("Redis")
        : opts.RedisConnectionString;

    var logger = sp.GetRequiredService<ILogger<RedisSessionTokenStore>>();
    return new RedisSessionTokenStore(redisConn, msg => logger.LogWarning("{Message}", msg));
});
builder.Services.AddLibertyCorePersistence(builder.Configuration);

builder.WebHost.ConfigureKestrel(kestrelOptions =>
{
    kestrelOptions.ConfigureHttpsDefaults(httpsOptions =>
    {
        httpsOptions.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        httpsOptions.ServerCertificateSelector = (_, sniHostName) =>
        {
            var provider = kestrelOptions.ApplicationServices.GetRequiredService<LocalHttpsCertificateProvider>();
            return provider.SelectCertificate(sniHostName);
        };
    });
});

var app = builder.Build();

// Eagerly initialize the 2-tier local dev PKI so captures/certs/libertycore-root-ca.cer exists
// immediately on startup (before LibertyCore.Launcher or the game client connects).
_ = app.Services.GetRequiredService<LocalHttpsCertificateProvider>();

app.UseMiddleware<HttpCaptureMiddleware>();

app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    service = "LibertyCore.ControlApi",
    target = "net11.0"
}));

app.MapBootstrapEndpoints();
app.MapPlatformAuthEndpoints();
app.MapAccountAndStorageEndpoints();

// Catch-all route for remaining unmapped bootstrap/launcher/auth paths during Phase 2 traffic capture.
// Specific handlers and schemas/auth.proto will be added once decrypted mobileappconfig/api payloads are captured.
app.MapFallback("{*path}", () =>
    Results.Text("{}", "application/json", Encoding.UTF8, StatusCodes.Status200OK));

app.Run();
