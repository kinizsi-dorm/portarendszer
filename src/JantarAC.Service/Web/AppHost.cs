using System.Net.WebSockets;
using Jantar.Driver;
using JantarAC.Service.Data;
using JantarAC.Service.Hardware;
using JantarAC.Service.Import;
using JantarAC.Service.Jobs;
using Microsoft.AspNetCore.DataProtection;

namespace JantarAC.Service.Web;

/// <summary>Composition of the whole service; used by Program and by the tests.</summary>
public static class AppHost
{
    public const string Version = "v1.0";

    /// <summary>Builds the full app (not started). <paramref name="webRootPath"/> defaults to ProgramDir/wwwroot.</summary>
    public static WebApplication Build(AppConfig cfg, ISerialLink link, string[]? args = null, string? webRootPath = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = cfg.ProgramDir,
            WebRootPath = webRootPath ?? Path.Combine(cfg.ProgramDir, "wwwroot"),
            EnvironmentName = Environments.Production, // one configuration only, no environment variants
        });
        builder.Host.UseWindowsService(o => o.ServiceName = "JantarAC");
        builder.Logging.ClearProviders(); // the technical log is TechLog only
        builder.WebHost.UseUrls(cfg.Urls);
        builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);

        // Startup (spec section 6): migrations, rooms, log settings
        var db = new Db(cfg.Database);
        db.Migrate();
        var rooms = db.LoadRooms(Path.Combine(cfg.ProgramDir, "rooms.txt"));
        int keepDays = 30, level = 3;
        using (var c = db.Open())
        {
            if (int.TryParse(SettingRepo.Get(c, null, "log_keep_days"), out var k)) keepDays = k;
            if (int.TryParse(SettingRepo.Get(c, null, "log_level"), out var l)) level = l;
        }
        var log = new TechLog(cfg.LogDir, keepDays) { Level = level };
        if (rooms < 0) log.Start("rooms.txt is missing or empty and the rooms table is empty: no resident can be saved");
        log.Start("service start " + Version);

        var s = builder.Services;
        s.AddSingleton(cfg);
        s.AddSingleton(db);
        s.AddSingleton(log);
        s.AddSingleton<Audit>();
        s.AddSingleton<WsHub>();
        s.AddSingleton(link);
        s.AddSingleton<HardwareWorker>();
        s.AddSingleton<DoorService>();
        s.AddSingleton<CardService>();
        s.AddSingleton<ClockSync>();
        s.AddSingleton<DailyJobs>();
        s.AddSingleton<ExcelImport>();
        s.AddSingleton<Env>();
        s.AddHostedService(sp => sp.GetRequiredService<HardwareWorker>());
        s.AddHostedService(sp => sp.GetRequiredService<ClockSync>());
        s.AddHostedService(sp => sp.GetRequiredService<DailyJobs>());

        Directory.CreateDirectory(cfg.KeysDir);
        s.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(cfg.KeysDir)).SetApplicationName("JantarAC");
        Auth.Add(s, db);
        s.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = Http.Json.PropertyNamingPolicy;
            o.SerializerOptions.DictionaryKeyPolicy = Http.Json.DictionaryKeyPolicy;
        });

        var app = builder.Build();
        var env = app.Services.GetRequiredService<Env>();

        app.Lifetime.ApplicationStopped.Register(() =>
        {
            log.Start("service stop " + Version);
            log.Dispose();
        });

        app.Use(ErrorHandler(env));
        app.Use(Auth.Pages);
        app.UseStaticFiles();
        app.UseWebSockets();
        app.UseAuthentication();
        app.UseAuthorization();

        var api = app.MapGroup("/api");
        AccountEndpoints.Map(api, env);
        VisitEndpoints.Map(api, env);
        ResidentEndpoints.Map(api, env);
        CardEndpoints.Map(api, env, app.Services.GetRequiredService<ExcelImport>());
        DoorEndpoints.Map(api, env);
        AdminEndpoints.Map(api, env);
        // unknown /api path: JSON 404 (after the auth check)
        api.MapFallback((HttpContext _) => throw ApiException.NotFound()).RequireAuthorization(Auth.Porta);

        app.Map("/ws", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) return Results.StatusCode(400);
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
            await env.Ws.RunAsync(socket, [env.Hw.ControllersMessage(), env.Doors.DoorsMessage()], ctx.RequestAborted);
            return Results.Empty;
        }).RequireAuthorization(Auth.Porta);

        return app;
    }

    private static Func<HttpContext, Func<Task>, Task> ErrorHandler(Env env) => async (ctx, next) =>
    {
        try
        {
            await next();
        }
        catch (Exception ex) when (!ctx.Response.HasStarted)
        {
            ctx.Response.Clear();
            ctx.Response.ContentType = null;
            var (status, key, detail) = ex switch
            {
                ApiException a => (a.Status, a.Key, a.Detail),
                Microsoft.Data.Sqlite.SqliteException => (500, "error.database", null),
                BadHttpRequestException b => (b.StatusCode, "error.invalid", null),
                _ => (500, "error.unknown", null),
            };
            if (status >= 500) env.Log.Error($"{ctx.Request.Method} {ctx.Request.Path}: {ex.GetType().Name}: {ex.Message}");
            ctx.Response.StatusCode = status;
            await ctx.Response.WriteAsJsonAsync(new { error = key, detail }, Http.Json);
        }
    };
}
