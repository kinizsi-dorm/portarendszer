using JantarAC.Service.Data;
using JantarAC.Service.Import;

namespace JantarAC.Service.Web;

/// <summary>Cards, enrollment, Excel import.</summary>
public static class CardEndpoints
{
    private sealed class CardBody
    {
        public string? Code { get; set; }
        public long? Number { get; set; }
        public string? Type { get; set; }
        public string? Access { get; set; }
    }

    private sealed class EnrollBody { public long? ReaderId { get; set; } }

    public static void Map(RouteGroupBuilder api, Env e, ExcelImport import)
    {
        var admin = Auth.Admin;

        api.MapGet("/cards", (HttpContext ctx) =>
            Http.Ok(e.Read(c => CardRepo.List(c, null, ctx.Request.Query["q"], VisitEndpoints.Page(ctx.Request.Query["page"])))))
            .RequireAuthorization(admin);

        api.MapPost("/cards", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<CardBody>();
            var code = Http.CardCode(b.Code, "code");
            var number = Http.Rfid(b.Number, "number");
            var type = Http.OneOf(b.Type, Http.CardTypes, "type");
            var access = b.Access == null ? "ALL" : Http.OneOf(b.Access, Http.AccessLevels, "access");
            var id = e.Tx((c, tx) =>
            {
                if (CardRepo.ByNumber(c, tx, number) != null) throw ApiException.Conflict("error.card_exists");
                if (CardRepo.ByCode(c, tx, code) != null) throw ApiException.Conflict("error.code_exists");
                if (CardRepo.Count(c, tx) >= ExcelImport.CardLimit) throw ApiException.Conflict("error.card_limit");
                var id = CardRepo.Insert(c, tx, code, number, type, access);
                ControllerRepo.SetPendingForEnabled(c, tx);
                return id;
            });
            e.Safe(e.Hw.ControllersChanged, "controllers changed");
            e.Audit.Write(ctx.Who(), "CARD_ADD", code, number,
                details: string.Join("; ", Http.Change("code", null, code), Http.Change("rfid", null, number),
                    Http.Change("type", null, type), Http.Change("access", null, access)));
            e.Changed("cards");
            return Http.Created(id);
        }).RequireAuthorization(admin);

        api.MapPut("/cards/{id:long}", async (long id, HttpContext ctx) =>
        {
            var b = await ctx.Body<CardBody>();
            var code = Http.CardCode(b.Code, "code");
            var number = Http.Rfid(b.Number, "number");
            var type = Http.OneOf(b.Type, Http.CardTypes, "type");
            var access = b.Access == null ? "ALL" : Http.OneOf(b.Access, Http.AccessLevels, "access");
            var (pending, details) = e.Tx((c, tx) =>
            {
                var old = CardRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                if (old.Number != number && CardRepo.ByNumber(c, tx, number) != null) throw ApiException.Conflict("error.card_exists");
                if (old.Code != code && CardRepo.ByCode(c, tx, code) != null) throw ApiException.Conflict("error.code_exists");
                if (old.Type != type)
                {
                    var holder = CardRepo.HolderName(c, tx, id);
                    if (holder != null) throw ApiException.Conflict("error.card_in_use", holder);
                }
                CardRepo.Update(c, tx, id, code, number, type, access);
                var ch = new List<string>();
                if (old.Code != code) ch.Add(Http.Change("code", old.Code, code));
                if (old.Number != number) ch.Add(Http.Change("rfid", old.Number, number));
                if (old.Type != type) ch.Add(Http.Change("type", old.Type, type));
                if (old.Access != access) ch.Add(Http.Change("access", old.Access, access));
                var pending = old.Number != number || old.Type != type || old.Access != access;
                if (pending) ControllerRepo.SetPendingForEnabled(c, tx);
                return (pending, ch.Count == 0 ? null : string.Join("; ", ch));
            });
            if (pending) e.Safe(e.Hw.ControllersChanged, "controllers changed");
            e.Audit.Write(ctx.Who(), "CARD_EDIT", code, number, details: details);
            e.Changed("cards");
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapDelete("/cards/{id:long}", (long id, HttpContext ctx) =>
        {
            var old = e.Tx((c, tx) =>
            {
                var old = CardRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                var holder = CardRepo.HolderName(c, tx, id);
                if (holder != null) throw ApiException.Conflict("error.card_in_use", holder);
                CardRepo.Delete(c, tx, id);
                ControllerRepo.SetPendingForEnabled(c, tx);
                return old;
            });
            e.Safe(e.Hw.ControllersChanged, "controllers changed");
            e.Audit.Write(ctx.Who(), "CARD_DELETE", old.Code, old.Number,
                details: string.Join("; ", Http.Change("code", old.Code, null), Http.Change("rfid", old.Number, null),
                    Http.Change("type", old.Type, null), Http.Change("access", old.Access, null)));
            e.Changed("cards");
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapPost("/enroll", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<EnrollBody>();
            var readerId = b.ReaderId ?? throw ApiException.Invalid("reader_id");
            var err = e.Cards.StartEnroll(readerId, ctx.Who());
            if (err != null) throw Http.FromHw(err);
            return Http.Accepted();
        }).RequireAuthorization(admin);

        api.MapDelete("/enroll", () =>
        {
            e.Cards.CancelEnroll();
            return Http.Accepted();
        }).RequireAuthorization(admin);

        api.MapPost("/import/cards", async (HttpContext ctx) =>
        {
            var (stream, name) = await ReadFile(ctx);
            using (stream) return Http.Ok(new { inserted = import.ImportCards(stream, name, ctx.Who()) });
        }).RequireAuthorization(admin);

        api.MapPost("/import/residents", async (HttpContext ctx) =>
        {
            var (stream, name) = await ReadFile(ctx);
            using (stream) return Http.Ok(new { inserted = import.ImportResidents(stream, name, ctx.Who()) });
        }).RequireAuthorization(admin);
    }

    private static async Task<(Stream, string)> ReadFile(HttpContext ctx)
    {
        if (!ctx.Request.HasFormContentType) throw ApiException.Invalid("file");
        var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
        var file = form.Files["file"] ?? throw ApiException.Invalid("file");
        var ms = new MemoryStream();
        await file.CopyToAsync(ms, ctx.RequestAborted);
        ms.Position = 0;
        return (ms, file.FileName);
    }
}
