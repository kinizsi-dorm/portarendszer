using Jantar.Driver;
using JantarAC.Service;
using JantarAC.Service.Web;

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .Build();
var cfg = AppConfig.Load(config);

if (args is ["init-admin", var user])
    return InitAdmin.Run(user, cfg, InitAdmin.ReadConsolePassword, Console.Out);

try
{
    var app = AppHost.Build(cfg, new SerialLink(cfg.PortName), args);
    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    try
    {
        using var log = new TechLog(cfg.LogDir, 30);
        log.Start("fatal: " + ex);
    }
    catch (Exception) { /* nothing more to do */ }
    throw;
}
