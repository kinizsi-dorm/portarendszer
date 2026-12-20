using JantarAC.Service.Data;

namespace JantarAC.Service.Web;

/// <summary>Doors, gates, readers and controllers.</summary>
public static class DoorEndpoints
{
    private sealed class OnBody { public bool? On { get; set; } }
    private sealed class DisabledBody { public bool? Disabled { get; set; } }
    private sealed class EnabledBody { public bool? Enabled { get; set; } }
    private sealed class DownloadBody { public List<long>? ControllerIds { get; set; } }

    public static void Map(RouteGroupBuilder api, Env e)
    {
        var porta = Auth.Porta;
        var admin = Auth.Admin;

        api.MapGet("/doors", () => Http.Ok(e.Doors.GetDoors())).RequireAuthorization(porta);

        api.MapPost("/gates/{controllerId:long}/open", (long controllerId, HttpContext ctx) =>
        {
            var err = e.Doors.GateOpen(controllerId, ctx.Who());
            return err == null ? Http.Accepted() : throw Http.FromHw(err);
        }).RequireAuthorization(porta);

        api.MapPut("/gates/{controllerId:long}/hold", async (long controllerId, HttpContext ctx) =>
        {
            var on = (await ctx.Body<OnBody>()).On ?? throw ApiException.Invalid("on");
            var err = e.Doors.GateHold(controllerId, on, ctx.Who());
            return err == null ? Http.Accepted() : throw Http.FromHw(err);
        }).RequireAuthorization(porta);

        api.MapPut("/readers/{readerId:long}/disabled", async (long readerId, HttpContext ctx) =>
        {
            var disabled = (await ctx.Body<DisabledBody>()).Disabled ?? throw ApiException.Invalid("disabled");
            var err = e.Doors.ReaderDisabled(readerId, disabled, ctx.Who());
            return err == null ? Http.Accepted() : throw Http.FromHw(err);
        }).RequireAuthorization(porta);

        api.MapGet("/controllers", () =>
        {
            var rows = e.Read(c => ControllerRepo.All(c));
            return Http.Ok(rows.Select(r =>
            {
                var live = e.Hw.GetLive(r.Id);
                return new
                {
                    id = r.Id, name = r.Name, address = r.Address, enabled = r.Enabled,
                    online = r.Enabled && live.Online, last_reply = live.LastReply, clock = live.Clock, model = live.Model,
                    download_pending = r.DownloadPending,
                };
            }).ToList());
        }).RequireAuthorization(admin);

        api.MapPut("/controllers/{id:long}/enabled", async (long id, HttpContext ctx) =>
        {
            var enabled = (await ctx.Body<EnabledBody>()).Enabled ?? throw ApiException.Invalid("enabled");
            var ctrl = e.Tx((c, tx) =>
            {
                var r = ControllerRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                ControllerRepo.SetEnabled(c, tx, id, enabled);
                if (enabled && !r.Enabled) ControllerRepo.SetPending(c, tx, id, true);
                return r;
            });
            e.Safe(e.Hw.ControllersChanged, "controllers changed");
            e.Audit.Write(ctx.Who(), enabled ? "CONTROLLER_ENABLE" : "CONTROLLER_DISABLE", place: ctrl.Name);
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapPost("/controllers/sync-clock", (HttpContext ctx) =>
        {
            e.Clock.SyncNow(ctx.Who());
            return Http.Accepted();
        }).RequireAuthorization(admin);

        api.MapPost("/controllers/download", async (HttpContext ctx) =>
        {
            var ids = (await ctx.Body<DownloadBody>()).ControllerIds ?? [];
            var err = e.Cards.StartDownload(ids, ctx.Who());
            return err == null ? Http.Accepted() : throw Http.FromHw(err);
        }).RequireAuthorization(admin);
    }
}
