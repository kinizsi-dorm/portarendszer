using JantarAC.Service.Data;

namespace JantarAC.Service.Web;

/// <summary>Residents, ban, photo, rooms.</summary>
public static class ResidentEndpoints
{
    public const int PhotoMax = 150 * 1024;

    private sealed class ResidentBody
    {
        public string? Name { get; set; }
        public string? Room { get; set; }
        public long? CardId { get; set; }
        public string? Note { get; set; }
    }

    private sealed class BanBody
    {
        public string? Until { get; set; }
        public string? Note { get; set; }
    }

    public static void Map(RouteGroupBuilder api, Env e)
    {
        var porta = Auth.Porta;
        var admin = Auth.Admin;

        api.MapGet("/residents", () => Http.Ok(e.Read(c => ResidentRepo.List(c)))).RequireAuthorization(porta);
        api.MapGet("/residents/inside", () => Http.Ok(e.Read(c => EventRepo.Inside(c)))).RequireAuthorization(porta);
        api.MapGet("/rooms", () => Http.Ok(e.Read(c => RoomRepo.Names(c)))).RequireAuthorization(admin);

        api.MapGet("/residents/{id:long}/photo", (long id) =>
        {
            var photo = e.Read(c => ResidentRepo.GetPhoto(c, null, id));
            if (photo == null || photo.Length == 0) throw ApiException.NotFound();
            return Results.File(photo, "image/jpeg");
        }).RequireAuthorization(porta);

        api.MapPut("/residents/{id:long}/ban", async (long id, HttpContext ctx) =>
        {
            var b = await ctx.Body<BanBody>();
            var until = Http.Date(b.Until, "until");
            if (string.CompareOrdinal(until, Clock.Today()) < 0) throw ApiException.Invalid("until");
            var note = Http.Required(b.Note, "note", 200);
            var (r, card) = e.Tx((c, tx) =>
            {
                var r = ResidentRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                ResidentRepo.SetBan(c, tx, id, until, note);
                return (r, r.CardId == null ? null : CardRepo.Get(c, tx, r.CardId.Value));
            });
            e.Audit.Write(ctx.Who(), "BAN_SET", card?.Code, card?.Number, r.Name, details: $"{until}, {note}");
            e.Changed("residents");
            return Http.NoContent();
        }).RequireAuthorization(porta);

        api.MapPost("/residents", async (HttpContext ctx) =>
        {
            var b = await ctx.Body<ResidentBody>();
            var name = Http.Required(b.Name, "name", 60);
            var note = Http.Optional(b.Note, "note", 200);
            var roomText = b.Room?.Trim();
            var (id, card, room) = e.Tx((c, tx) =>
            {
                var room = string.IsNullOrEmpty(roomText) || !RoomRepo.Exists(c, tx, roomText) ? throw ApiException.Invalid("room") : roomText;
                var card = CheckCard(c, tx, b.CardId, null);
                var id = ResidentRepo.Insert(c, tx, name, room, card?.Id, note);
                return (id, card, room);
            });
            e.Audit.Write(ctx.Who(), "RESIDENT_ADD", card?.Code, card?.Number, name, details: $"room {room}" + (note != null ? $"; note {note}" : ""));
            e.Changed("residents");
            return Http.Created(id);
        }).RequireAuthorization(admin);

        api.MapPut("/residents/{id:long}", async (long id, HttpContext ctx) =>
        {
            var b = await ctx.Body<ResidentBody>();
            var name = Http.Required(b.Name, "name", 60);
            var note = Http.Optional(b.Note, "note", 200);
            var roomText = b.Room?.Trim();
            var (card, details) = e.Tx((c, tx) =>
            {
                var old = ResidentRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                var room = string.IsNullOrEmpty(roomText) || !RoomRepo.Exists(c, tx, roomText) ? throw ApiException.Invalid("room") : roomText;
                var card = CheckCard(c, tx, b.CardId, id);
                ResidentRepo.Update(c, tx, id, name, room, card?.Id, note);
                var ch = new List<string>();
                if (old.Name != name) ch.Add(Http.Change("name", old.Name, name));
                if (old.Room != room) ch.Add(Http.Change("room", old.Room, room));
                if (old.CardCode != card?.Code) ch.Add(Http.Change("card", old.CardCode, card?.Code));
                if ((old.Note ?? "") != (note ?? "")) ch.Add(Http.Change("note", old.Note, note));
                return (card, string.Join("; ", ch));
            });
            e.Audit.Write(ctx.Who(), "RESIDENT_EDIT", card?.Code, card?.Number, name, details: details.Length == 0 ? null : details);
            e.Changed("residents");
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapDelete("/residents/{id:long}", (long id, HttpContext ctx) =>
        {
            var (r, card) = e.Tx((c, tx) =>
            {
                var r = ResidentRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                var card = r.CardId == null ? null : CardRepo.Get(c, tx, r.CardId.Value);
                ResidentRepo.Delete(c, tx, id);
                return (r, card);
            });
            e.Audit.Write(ctx.Who(), "RESIDENT_DELETE", card?.Code, card?.Number, r.Name, details: $"room {r.Room}");
            e.Changed("residents");
            e.Changed("visits");
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapPut("/residents/{id:long}/photo", async (long id, HttpContext ctx) =>
        {
            if (ctx.Request.ContentLength is > PhotoMax) throw new ApiException(400, "error.photo_invalid");
            using var ms = new MemoryStream();
            var buf = new byte[8192];
            int n;
            while ((n = await ctx.Request.Body.ReadAsync(buf, ctx.RequestAborted)) > 0)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > PhotoMax) throw new ApiException(400, "error.photo_invalid");
            }
            var bytes = ms.ToArray();
            if (bytes.Length < 3 || bytes[0] != 0xFF || bytes[1] != 0xD8) throw new ApiException(400, "error.photo_invalid");
            var r = e.Tx((c, tx) =>
            {
                var r = ResidentRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                ResidentRepo.SetPhoto(c, tx, id, bytes);
                return r;
            });
            e.Audit.Write(ctx.Who(), "RESIDENT_PHOTO", r.CardCode, null, r.Name, details: "set");
            e.Changed("residents");
            return Http.NoContent();
        }).RequireAuthorization(admin);

        api.MapDelete("/residents/{id:long}/photo", (long id, HttpContext ctx) =>
        {
            var r = e.Tx((c, tx) =>
            {
                var r = ResidentRepo.Get(c, tx, id) ?? throw ApiException.NotFound();
                ResidentRepo.ClearPhoto(c, tx, id);
                return r;
            });
            e.Audit.Write(ctx.Who(), "RESIDENT_PHOTO", r.CardCode, null, r.Name, details: "removed");
            e.Changed("residents");
            return Http.NoContent();
        }).RequireAuthorization(admin);
    }

    /// <summary>The card of a resident: must exist, be PERMANENT and be free (or held by <paramref name="selfId"/>).</summary>
    private static CardRow? CheckCard(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx, long? cardId, long? selfId)
    {
        if (cardId == null) return null;
        var card = CardRepo.Get(c, tx, cardId.Value);
        if (card == null || card.Type != "PERMANENT") throw ApiException.Invalid("card_id");
        var holder = ResidentRepo.ByCardId(c, tx, card.Id);
        if (holder != null && holder.Id != selfId) throw ApiException.Conflict("error.card_in_use", holder.Name);
        return card;
    }
}
