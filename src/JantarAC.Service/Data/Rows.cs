using System.Text.Json.Serialization;

namespace JantarAC.Service.Data;

// Row classes: PascalCase properties; JSON names are the snake_case_lower of the property name
// (use JsonNamingPolicy.SnakeCaseLower), except where [JsonPropertyName] is given.

public sealed class Paged<T>
{
    public List<T> Rows { get; set; } = new();
    public long Total { get; set; }
}

public sealed class ControllerRow
{
    public long Id { get; set; }
    public int Address { get; set; }
    public string Name { get; set; } = "";
    [JsonIgnore] public bool Apb { get; set; }
    public bool Enabled { get; set; }
    public bool DownloadPending { get; set; }
}

public sealed class ReaderRow
{
    public long Id { get; set; }
    public long ControllerId { get; set; }
    public int ControllerAddress { get; set; }
    public int Number { get; set; }
    public string Name { get; set; } = "";
    public string? Gate { get; set; }
    public string Direction { get; set; } = "";
}

/// <summary>GET /api/cards row: id, code, number, type, access, resident_id.</summary>
public sealed class CardRow
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public int Number { get; set; }
    public string Type { get; set; } = "";
    public string Access { get; set; } = "";
    public long? ResidentId { get; set; }
}

/// <summary>GET /api/cards/free row: id, code (Number is internal).</summary>
public sealed class FreeCardRow
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    [JsonIgnore] public int Number { get; set; }
}

/// <summary>One row of v_card_records (the card table of a full download).</summary>
public sealed class CardRecordRow
{
    public int Number { get; set; }
    public int Ctrl { get; set; }
    public int GroupNo { get; set; }
    public int Flags { get; set; }
    public string? Expiry { get; set; }
}

/// <summary>GET /api/residents row: id, name, room, card_id, card_code, visits_30d, open_day, open_night, ban_until, ban_note, has_photo.
/// Note is omitted from JSON when null.</summary>
public sealed class ResidentRow
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Room { get; set; } = "";
    public long? CardId { get; set; }
    public string? CardCode { get; set; }
    [JsonPropertyName("visits_30d")] public int Visits30d { get; set; }
    /// <summary>Open VISITOR visits (not checked out) with this host, DAY and NIGHT.</summary>
    public int OpenDay { get; set; }
    public int OpenNight { get; set; }
    public string? BanUntil { get; set; }
    public string? BanNote { get; set; }
    public bool HasPhoto { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; set; }
}

public sealed class NewVisit
{
    public string Category { get; set; } = "";
    public long? CardId { get; set; }
    public string Name { get; set; } = "";
    public long? HostId { get; set; }
    public string? VisitType { get; set; }
    public string Arrival { get; set; } = "";
    public string? Departure { get; set; }
    public string? Note { get; set; }
    public long? InBy { get; set; }
}

/// <summary>GET /api/visits/open row. Date-times are returned as 'YYYY-MM-DD HH:MM'.</summary>
public class VisitRow
{
    public long Id { get; set; }
    public string Category { get; set; } = "";
    public long? CardId { get; set; }
    public string? CardCode { get; set; }
    public string Name { get; set; } = "";
    public long? HostId { get; set; }
    public string? HostName { get; set; }
    public string? HostRoom { get; set; }
    public string? VisitType { get; set; }
    public string Arrival { get; set; } = "";
    public string? Departure { get; set; }
    public string? Note { get; set; }
}

/// <summary>GET /api/visits row: open-visit fields + in_by_name, out_at, out_by_name.</summary>
public sealed class VisitAdminRow : VisitRow
{
    public string? InByName { get; set; }
    public string? OutAt { get; set; }
    public string? OutByName { get; set; }
}

public sealed class NewEvent
{
    public string Time { get; set; } = "";
    public int Ctrl { get; set; }
    public int Reader { get; set; }
    public int Code { get; set; }
    public int CardNumber { get; set; }
    public long? CardId { get; set; }
    public long? ResidentId { get; set; }
    public long? VisitId { get; set; }
    public string? CardCode { get; set; }
    public string? Name { get; set; }
}

/// <summary>Event row: id, time, reader_id, reader_name, ctrl, reader, code, card_number, card_code, name.</summary>
public sealed class EventRow
{
    public long Id { get; set; }
    public string Time { get; set; } = "";
    public long? ReaderId { get; set; }
    public string? ReaderName { get; set; }
    public int Ctrl { get; set; }
    public int Reader { get; set; }
    public int Code { get; set; }
    public int CardNumber { get; set; }
    public string? CardCode { get; set; }
    public string? Name { get; set; }
}

/// <summary>GET /api/residents/inside: f, l.</summary>
public sealed class InsideCounts
{
    public int F { get; set; }
    public int L { get; set; }
}

/// <summary>Users row: id, username, name, role, lang, active (PasswordHash is never serialized).</summary>
public sealed class UserRow
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Lang { get; set; } = "en";
    public bool Active { get; set; }
    [JsonIgnore] public string PasswordHash { get; set; } = "";
}

public sealed class AuditEntry
{
    public long? UserId { get; set; }
    public string? UserName { get; set; }
    public string Action { get; set; } = "";
    public string? CardCode { get; set; }
    public int? CardNumber { get; set; }
    public string? Person { get; set; }
    public string? Place { get; set; }
    public string? Details { get; set; }
    public bool Ok { get; set; } = true;
}

/// <summary>GET /api/log row: source, time, user_name, action, card_code, card_number, person, place, details, ok.</summary>
public sealed class LogRow
{
    public string Source { get; set; } = "";
    public string Time { get; set; } = "";
    public string? UserName { get; set; }
    public string Action { get; set; } = "";
    public string? CardCode { get; set; }
    public int? CardNumber { get; set; }
    public string? Person { get; set; }
    public string? Place { get; set; }
    public string? Details { get; set; }
    public bool Ok { get; set; }
}
