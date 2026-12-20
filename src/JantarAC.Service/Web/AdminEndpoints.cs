using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JantarAC.Service.Data;

namespace JantarAC.Service.Web;

/// <summary>Settings, backup, log.</summary>
public static partial class AdminEndpoints
{
    [GeneratedRegex("^([01][0-9]|2[0-3]):[0-5][0-9]$")]
    private static partial Regex TimeRx();

    /// <summary>Validates one setting; returns the value to store, or null when invalid or unknown.</summary>
    public static string? ValidateSetting(string key, string value)
    {
        var v = value.Trim();
        switch (key)
        {
            case "backup_time":
                return TimeRx().IsMatch(v) ? v : null;
            case "log_level":
                return v is "0" or "1" or "3" or "10" ? v : null;
            case "log_keep_days":
                return v.Length is > 0 and <= 3 && v.All(char.IsAsciiDigit)
                    && int.Parse(v, CultureInfo.InvariantCulture) is >= 7 and <= 365
                    ? int.Parse(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : null;
            default:
                return null;
        }
    }

    public static void Map(RouteGroupBuilder api, Env e)
    {
        var admin = Auth.Admin;

        api.MapGet("/settings", () => Http.Ok(e.Read(c => SettingRepo.All(c)))).RequireAuthorization(admin);

        api.MapPut("/settings", async (HttpContext ctx) =>
        {
            Dictionary<string, JsonElement>? body;
            try { body = await ctx.Request.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Http.Json, ctx.RequestAborted); }
            catch (JsonException) { throw new ApiException(400, "error.invalid"); }
            body ??= [];
            var clean = new Dictionary<string, string>();
            foreach (var (key, el) in body)
            {
                string? text = el.ValueKind switch
                {
                    JsonValueKind.String => el.GetString(),
                    JsonValueKind.Number => el.GetRawText(),
                    _ => null,
                };
                var v = text == null ? null : ValidateSetting(key, text);
                if (v == null) throw new ApiException(400, "error.setting_invalid", key);
                clean[key] = v;
            }
            var changes = e.Tx((c, tx) =>
            {
                var list = new List<(string Key, string? Old, string New)>();
                foreach (var (key, value) in clean)
                {
                    var old = SettingRepo.Get(c, tx, key);
                    if (old == value) continue;
                    SettingRepo.Set(c, tx, key, value);
                    list.Add((key, old, value));
                }
                return list;
            });
            foreach (var (key, old, value) in changes)
            {
                if (key == "log_level") e.Log.Level = int.Parse(value, CultureInfo.InvariantCulture);
                e.Audit.Write(ctx.Who(), "SETTINGS_CHANGE", details: Http.Change(key, old, value));
            }
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapPost("/backup", (HttpContext ctx) =>
        {
            try { return Http.Ok(new { file = e.Jobs.BackupNow(ctx.Who()) }); }
            catch (Exception ex) when (ex is not ApiException)
            {
                throw new ApiException(500, "error.database");
            }
        }).RequireAuthorization(admin);

        api.MapGet("/backups", () => Http.Ok(e.Jobs.ListBackups().Select(f => new
        {
            name = f.Name, size = f.Length, time = Clock.Format(f.LastWriteTime),
        }).ToList())).RequireAuthorization(admin);

        api.MapGet("/log", (HttpContext ctx) =>
        {
            var q = ctx.Request.Query;
            var today = Clock.Today();
            var from = string.IsNullOrEmpty(q["from"]) ? today : Http.Date(q["from"], "from");
            var to = string.IsNullOrEmpty(q["to"]) ? today : Http.Date(q["to"], "to");
            string? source = string.IsNullOrEmpty(q["source"]) ? null : Http.OneOf(q["source"], ["event", "audit"], "source");
            string? action = string.IsNullOrEmpty(q["action"]) ? null : q["action"].ToString();
            return Http.Ok(e.Read(c => AuditRepo.Log(c, null, from, to, source, action, q["q"], VisitEndpoints.Page(q["page"]))));
        }).RequireAuthorization(admin);
    }
}
