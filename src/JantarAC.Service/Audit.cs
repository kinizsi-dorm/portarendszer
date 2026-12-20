using JantarAC.Service.Data;

namespace JantarAC.Service;

/// <summary>Writes business rows to the audit table (spec section 6, "Audit actions").</summary>
public sealed class Audit(Db db, TechLog log)
{
    public void Write(Actor by, string action, string? cardCode = null, int? cardNumber = null,
        string? person = null, string? place = null, string? details = null, bool ok = true)
    {
        try
        {
            using var c = db.Open();
            AuditRepo.Insert(c, null, new AuditEntry
            {
                UserId = by.Id, UserName = by.Name, Action = action, CardCode = cardCode,
                CardNumber = cardNumber, Person = person, Place = place, Details = details, Ok = ok,
            });
        }
        catch (Exception ex)
        {
            log.Error($"audit {action} not written: {ex.Message}");
        }
    }
}
