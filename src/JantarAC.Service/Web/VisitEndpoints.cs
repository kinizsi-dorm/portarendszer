using JantarAC.Service.Data;

namespace JantarAC.Service.Web;

/// <summary>Visits, free cards, recent events.</summary>
public static class VisitEndpoints
{
    private sealed class VisitBody
    {
        public string? Category { get; set; }
        public long? CardId { get; set; }
        public string? Name { get; set; }
        public long? HostId { get; set; }
        public string? VisitType { get; set; }
        public string? Arrival { get; set; }
        public string? Departure { get; set; }
        public string? Note { get; set; }
    }

    private static string Details(VisitRow v) =>
        v.Category + (v.HostName != null ? ", host " + v.HostName : "") + ", " + (v.Departure != null ? "until " + v.Departure : "no end");

    public static void Map(RouteGroupBuilder api, Env e)
    {
        var porta = Auth.Porta;
        var admin = Auth.Admin;

        api.MapGet("/visits/open", () => Http.Ok(e.Read(c => VisitRepo.Open(c)))).RequireAuthorization(porta);
        api.MapGet("/cards/free", () => Http.Ok(e.Read(c => CardRepo.Free(c)))).RequireAuthorization(porta);
        api.MapGet("/events/recent", () => Http.Ok(e.Read(c => EventRepo.Recent(c)))).RequireAuthorization(porta);

        api.MapPost("/visits", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<VisitBody>();
            var category = Http.OneOf(b.Category, ["VISITOR", "WORKER"], "category");
            var cardId = b.CardId ?? throw ApiException.Invalid("card_id");
            var name = Http.Required(b.Name, "name", 60);
            long? hostId = null;
            string? visitType = null;
            if (category == "VISITOR")
            {
                hostId = b.HostId ?? throw ApiException.Invalid("host_id");
                visitType = Http.OneOf(b.VisitType, ["DAY", "NIGHT"], "visit_type");
            }
            var (arrival, arrivalText) = Http.DateTimeMinute(b.Arrival, "arrival");
            string? departureText = null;
            if (!string.IsNullOrWhiteSpace(b.Departure))
            {
                var (dep, depText) = Http.DateTimeMinute(b.Departure, "departure");
                if (dep <= arrival) throw ApiException.Invalid("departure");
                departureText = depText;
            }
            var note = Http.Optional(b.Note, "note", 200);
            var by = ctx.Who();

            var (id, card, visit) = e.Tx((c, tx) =>
            {
                var card = CardRepo.Get(c, tx, cardId) ?? throw ApiException.NotFound();
                if (hostId != null && ResidentRepo.Get(c, tx, hostId.Value) == null) throw ApiException.Invalid("host_id");
                if (card.Type != "TEMPORARY" || VisitRepo.OpenByCard(c, tx, card.Id) != null)
                    throw ApiException.Conflict("error.card_taken");
                var id = VisitRepo.Insert(c, tx, new NewVisit
                {
                    Category = category, CardId = card.Id, Name = name, HostId = hostId, VisitType = visitType,
                    Arrival = arrivalText, Departure = departureText, Note = note, InBy = by.Id,
                });
                return (id, card, VisitRepo.Get(c, tx, id)!);
            });
            e.Safe(() => e.Cards.QueueCheckIn(id), "check-in queue");
            e.Audit.Write(by, "VISIT_CHECKIN", card.Code, card.Number, name, details: Details(visit));
            e.Changed("visits");
            return Http.Created(id);
        }).RequireAuthorization(porta);

        api.MapPost("/visits/{id:long}/checkout", (long id, HttpContext ctx) =>
        {
            var by = ctx.Who();
            var (card, visit) = e.Tx((c, tx) =>
            {
                var v = VisitRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                if (VisitRepo.Checkout(c, tx, id, Clock.Now(), by.Id) == 0) throw ApiException.Conflict("error.visit_closed");
                return (v.CardId == null ? null : CardRepo.Get(c, tx, v.CardId.Value), v);
            });
            e.Safe(() => e.Cards.QueueCheckOut(id), "check-out queue");
            e.Audit.Write(by, "VISIT_CHECKOUT", card?.Code ?? visit.CardCode, card?.Number, visit.Name, details: Details(visit));
            e.Changed("visits");
            return Http.NoContent();
        }).RequireAuthorization(porta);

        api.MapGet("/visits", (HttpContext ctx) =>
        {
            var q = ctx.Request.Query;
            string? from = q["from"] is { Count: > 0 } f && f[0] is { Length: > 0 } fs ? Http.Date(fs, "from") : null;
            string? to = q["to"] is { Count: > 0 } t && t[0] is { Length: > 0 } ts ? Http.Date(ts, "to") : null;
            string? cat = string.IsNullOrEmpty(q["category"]) ? null : Http.OneOf(q["category"], ["VISITOR", "WORKER"], "category");
            var open = string.Equals(q["open"], "true", StringComparison.OrdinalIgnoreCase);
            return Http.Ok(e.Read(c => VisitRepo.List(c, null, from, to, cat, open, q["q"], Page(q["page"]))));
        }).RequireAuthorization(admin);
    }

    public static int Page(string? s) => int.TryParse(s, out var p) && p >= 1 ? p : 1;
}
