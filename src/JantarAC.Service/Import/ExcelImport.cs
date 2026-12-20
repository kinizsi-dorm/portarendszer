using System.Globalization;
using Dapper;
using JantarAC.Service.Data;
using JantarAC.Service.Hardware;
using JantarAC.Service.Web;
using MiniExcelLibs;

namespace JantarAC.Service.Import;

/// <summary>Excel import of cards and residents (spec section 12): first sheet, header row = row 1, one transaction.</summary>
public sealed class ExcelImport(Db db, Audit audit, WsHub ws, HardwareWorker hw, TechLog log)
{
    public const int CardLimit = 3008;

    public int ImportCards(Stream xlsx, string fileName, Actor by)
    {
        var rows = Read(xlsx);
        var col = Header(rows, "code", "rfid", "type", "access");
        int n;
        using (var c = db.Open())
        using (var tx = c.BeginTransaction())
        {
            var count = CardRepo.Count(c, tx);
            var seenCodes = new HashSet<string>();
            n = 0;
            for (var i = 1; i < rows.Count; i++)
            {
                var r = rows[i];
                if (string.IsNullOrWhiteSpace(Cell(r, 0))) break;
                var row = i + 1;
                var code = Web.Http.NormalizeCode(Cell(r, col["code"]));
                if (code == null) throw Bad(row);
                var rfid = ParseInt(Cell(r, col["rfid"]));
                if (rfid is null or < 1 or > 16777215) throw Bad(row);
                var type = (Cell(r, col["type"]) ?? "").Trim().ToUpperInvariant();
                if (!Web.Http.CardTypes.Contains(type)) throw Bad(row);
                var access = (Cell(r, col["access"]) ?? "").Trim().ToUpperInvariant();
                if (access.Length == 0) access = "ALL";
                if (!Web.Http.AccessLevels.Contains(access)) throw Bad(row);
                if (CardRepo.ByNumber(c, tx, (int)rfid) != null) throw new ApiException(409, "error.card_exists", row.ToString(CultureInfo.InvariantCulture));
                if (CardRepo.ByCode(c, tx, code) != null) throw new ApiException(409, "error.code_exists", row.ToString(CultureInfo.InvariantCulture));
                if (count >= CardLimit) throw new ApiException(409, "error.card_limit", row.ToString(CultureInfo.InvariantCulture));
                CardRepo.Insert(c, tx, code, (int)rfid, type, access);
                count++;
                n++;
            }
            if (n > 0) ControllerRepo.SetPendingForEnabled(c, tx);
            tx.Commit();
        }
        if (n > 0)
            try { hw.ControllersChanged(); } catch (Exception ex) { log.Error($"controllers changed failed: {ex.Message}"); }
        audit.Write(by, "IMPORT_CARDS", details: $"{Path.GetFileName(fileName)}, {n} rows");
        ws.Broadcast(new WsChanged("cards"));
        return n;
    }

    public int ImportResidents(Stream xlsx, string fileName, Actor by)
    {
        var rows = Read(xlsx);
        var col = Header(rows, "name", "room", "card_code");
        int n;
        using (var c = db.Open())
        using (var tx = c.BeginTransaction())
        {
            var rooms = RoomRepo.Names(c, tx);
            n = 0;
            for (var i = 1; i < rows.Count; i++)
            {
                var r = rows[i];
                if (string.IsNullOrWhiteSpace(Cell(r, 0))) break;
                var row = i + 1;
                var name = (Cell(r, col["name"]) ?? "").Trim();
                if (name.Length == 0 || name.Length > 60) throw Bad(row);
                var roomText = (Cell(r, col["room"]) ?? "").Trim();
                var room = rooms.FirstOrDefault(x => string.Equals(x, roomText, StringComparison.OrdinalIgnoreCase));
                if (roomText.Length == 0 || room == null) throw new ApiException(400, "error.import_room", row.ToString(CultureInfo.InvariantCulture));
                long? cardId = null;
                var codeText = (Cell(r, col["card_code"]) ?? "").Trim();
                if (codeText.Length > 0)
                {
                    var code = Web.Http.NormalizeCode(codeText);
                    var card = code == null ? null : CardRepo.ByCode(c, tx, code);
                    if (card == null || card.Type != "PERMANENT" || ResidentRepo.ByCardId(c, tx, card.Id) != null)
                        throw new ApiException(400, "error.import_card_code", row.ToString(CultureInfo.InvariantCulture));
                    cardId = card.Id;
                }
                ResidentRepo.Insert(c, tx, name, room, cardId, null);
                n++;
            }
            tx.Commit();
        }
        audit.Write(by, "IMPORT_RESIDENTS", details: $"{Path.GetFileName(fileName)}, {n} rows");
        ws.Broadcast(new WsChanged("residents"));
        return n;
    }

    private static ApiException Bad(int row) => new(400, "error.invalid", row.ToString(CultureInfo.InvariantCulture));

    private static string? Cell(string?[] r, int i) => i < r.Length ? r[i] : null;

    /// <summary>Whole number from text or a number cell ("123", "123.0"); null otherwise.</summary>
    private static long? ParseInt(string? s)
    {
        var t = s?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var l)) return l;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d) && Math.Abs(d) < 1e12)
            return (long)d;
        return null;
    }

    private static Dictionary<string, int> Header(List<string?[]> rows, params string[] names)
    {
        var map = new Dictionary<string, int>();
        if (rows.Count == 0) throw Bad(1);
        var h = rows[0];
        for (var i = 0; i < h.Length; i++)
        {
            var k = h[i]?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(k)) map.TryAdd(k, i);
        }
        foreach (var n in names)
            if (!map.ContainsKey(n)) throw Bad(1);
        return map;
    }

    /// <summary>All rows of the first sheet as text arrays (index = column). Row 1 = header.</summary>
    private static List<string?[]> Read(Stream xlsx)
    {
        var result = new List<string?[]>();
        try
        {
            foreach (var raw in MiniExcel.Query(xlsx, useHeaderRow: false))
            {
                var dict = (IDictionary<string, object?>)raw;
                var cells = new List<(int Index, string? Text)>();
                foreach (var kv in dict) cells.Add((ColumnIndex(kv.Key), Text(kv.Value)));
                var width = cells.Count == 0 ? 0 : cells.Max(x => x.Index) + 1;
                var arr = new string?[width];
                foreach (var (index, text) in cells) arr[index] = text;
                result.Add(arr);
            }
        }
        catch (ApiException) { throw; }
        catch (Exception)
        {
            throw new ApiException(400, "error.invalid", "file");
        }
        return result;
    }

    private static string? Text(object? v) => v switch
    {
        null => null,
        string s => s,
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString(),
    };

    private static int ColumnIndex(string letters)
    {
        var n = 0;
        foreach (var ch in letters.ToUpperInvariant()) n = n * 26 + (ch - 'A' + 1);
        return n - 1;
    }
}
