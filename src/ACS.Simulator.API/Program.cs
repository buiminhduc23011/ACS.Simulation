using ACS.Simulator.API.Hubs;
using ACS.Simulator.API.Services;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    var runtimeConfigPath = Path.Combine(AppContext.BaseDirectory, "data", "runtime-config.json");

    builder.Configuration.AddJsonFile(runtimeConfigPath, optional: true, reloadOnChange: true);
    builder.Host.UseWindowsService(options =>
    {
        options.ServiceName = "ACS.Simulator";
    });
    builder.Host.UseSystemd();

    // Logging
    builder.Host.UseSerilog((ctx, lc) => lc
        .WriteTo.Console()
        .WriteTo.File("logs/simulator-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
        .ReadFrom.Configuration(ctx.Configuration));

    // Config
    var simulatorConfig = new SimulatorConfig();
    builder.Configuration.GetSection("Simulator").Bind(simulatorConfig);
    builder.Services.AddSingleton(simulatorConfig);
    builder.Services.AddSingleton<SimulatorRuntimeConfigStore>();

    // Core services
    builder.Services.AddSingleton<FleetPersistenceService>();
    builder.Services.AddSingleton<ConformanceFindingStore>();
    builder.Services.AddSingleton<SimulatorService>();
    builder.Services.AddHostedService<UnknownAgvMqttObserver>();
    builder.Services.AddHostedService<SimulatorBroadcastService>();
    builder.Services.AddSingleton<SimulatorMapGraphLoaderService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SimulatorMapGraphLoaderService>());

    // Workflow pump — giữ số transaction running mục tiêu trên ACS.
    builder.Services.AddSingleton<ACS.Simulator.API.Services.Pump.PumpService>();
    builder.Services.AddHostedService<ACS.Simulator.API.Services.Pump.PumpWorker>();

    // HTTP client for ACS API proxy
    builder.Services.AddHttpClient("AcsApi");
    builder.Services.AddHttpClient("PumpAcs").ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(8));

    // Controllers
    builder.Services.AddControllers();
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new() { Title = "ACS Simulator API", Version = "v1" });
    });

    // SignalR
    builder.Services.AddSignalR();

    // CORS
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("AllowAll", policy =>
            policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
    });

    var app = builder.Build();

    app.UseCors("AllowAll");
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "ACS Simulator API v1"));
    // index.html luôn no-cache để sau deploy browser lấy asset hash mới, tránh chunk cũ 404.
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path == "/" || ctx.Request.Path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        }
        await next();
    });
    app.UseDefaultFiles();
    app.UseStaticFiles();

    app.MapControllers();
    app.MapHub<SimulatorHub>("/hubs/simulator");
    app.MapFallbackToFile("index.html");

    Log.Information("ACS Simulator API starting...");

    // Restore saved AGV fleet from disk
    var simulatorService = app.Services.GetRequiredService<SimulatorService>();
    await simulatorService.RestoreFleetAsync();

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Simulator API failed to start");
}
finally
{
    Log.CloseAndFlush();
}
