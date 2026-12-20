using JantarAC.Service.Tests.Web;
using MiniExcelLibs;

namespace JantarAC.Service.Tests.Import;

public class ExcelImportTests : IDisposable
{
    private readonly TestApp _a = new();
    public void Dispose() => _a.Dispose();

    private static MultipartFormDataContent Xlsx(IEnumerable<Dictionary<string, object?>> rows, string name = "data.xlsx")
    {
        var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, rows);
        ms.Position = 0;
        var f = new StreamContent(ms);
        var m = new MultipartFormDataContent { { f, "file", name } };
        return m;
    }

    private static Dictionary<string, object?> Card(object? code, object? rfid, object? type, object? access = null) =>
        new() { ["code"] = code, ["rfid"] = rfid, ["type"] = type, ["access"] = access };

    private static Dictionary<string, object?> Res(object? name, object? room, object? code = null) =>
        new() { ["name"] = name, ["room"] = room, ["card_code"] = code };

    [Fact]
    public async Task Cards_import_pads_code_defaults_access_and_marks_pending()
    {
        var admin = await _a.AsAdmin();
        _a.Exec("UPDATE controllers SET download_pending = 0");
        var r = await admin.Send("POST", "/api/import/cards", content: Xlsx([Card(123, 1001, "TEMPORARY"), Card("0124", 1002, "permanent", "f_only")]));
        Assert.Equal(200, r.Code);
        Assert.Equal(2, r.Json.GetProperty("inserted").GetInt32());
        Assert.Equal("0123", _a.Q<string>("SELECT code FROM cards WHERE number = 1001"));
        Assert.Equal("ALL", _a.Q<string>("SELECT access FROM cards WHERE number = 1001"));
        Assert.Equal("PERMANENT", _a.Q<string>("SELECT type FROM cards WHERE number = 1002"));
        Assert.Equal("F_ONLY", _a.Q<string>("SELECT access FROM cards WHERE number = 1002"));
        Assert.Equal(3, _a.Q<long>("SELECT COUNT(*) FROM controllers WHERE download_pending = 1"));
        Assert.Equal(1, _a.AuditCount("IMPORT_CARDS"));
        Assert.Contains("data.xlsx", (string)_a.LastAudit("IMPORT_CARDS").details);
    }

    [Fact]
    public async Task Cards_import_stops_at_first_wrong_row_and_saves_nothing()
    {
        var admin = await _a.AsAdmin();
        _a.NewCard("0500", 5000, "TEMPORARY");
        var cases = new (Dictionary<string, object?> Bad, string Error)[]
        {
            (Card("0600", 5000, "TEMPORARY"), "error.card_exists"),
            (Card("0500", 6001, "TEMPORARY"), "error.code_exists"),
            (Card("0601", 0, "TEMPORARY"), "error.invalid"),
            (Card("0601", 16777216, "TEMPORARY"), "error.invalid"),
            (Card("0601", 6002, "GUEST"), "error.invalid"),
            (Card("0601", 6003, "TEMPORARY", "X"), "error.invalid"),
            (Card("12345", 6004, "TEMPORARY"), "error.invalid"),
        };
        foreach (var (bad, error) in cases)
        {
            var r = await admin.Send("POST", "/api/import/cards", content: Xlsx([Card("0700", 7000, "TEMPORARY"), bad, Card("0701", 7001, "TEMPORARY")]));
            Assert.Equal(error, r.Error);
            Assert.Equal("3", r.Detail); // header = row 1
            Assert.Equal(1, _a.Q<long>("SELECT COUNT(*) FROM cards"));
        }
        Assert.Equal(0, _a.AuditCount("IMPORT_CARDS"));
    }

    [Fact]
    public async Task Cards_import_limit_3008()
    {
        var admin = await _a.AsAdmin();
        _a.Exec("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 3007) INSERT INTO cards (code, number, type, access) SELECT printf('%04d', i), i, 'TEMPORARY', 'ALL' FROM n");
        var r = await admin.Send("POST", "/api/import/cards", content: Xlsx([Card("4000", 90001, "TEMPORARY"), Card("4001", 90002, "TEMPORARY")]));
        Assert.Equal("error.card_limit", r.Error);
        Assert.Equal("3", r.Detail);
        Assert.Equal(3007, _a.Q<long>("SELECT COUNT(*) FROM cards"));
    }

    [Fact]
    public async Task Header_order_is_free_and_rows_end_at_first_empty_first_column()
    {
        var admin = await _a.AsAdmin();
        var rows = new List<Dictionary<string, object?>>
        {
            new() { ["access"] = "NONE", ["type"] = "TEMPORARY", ["rfid"] = 10, ["code"] = "1" },
            new() { ["access"] = null, ["type"] = null, ["rfid"] = null, ["code"] = null },
            new() { ["access"] = "NONE", ["type"] = "TEMPORARY", ["rfid"] = 11, ["code"] = "2" },
        };
        var r = await admin.Send("POST", "/api/import/cards", content: Xlsx(rows));
        Assert.Equal(1, r.Json.GetProperty("inserted").GetInt32());
        Assert.Equal("NONE", _a.Q<string>("SELECT access FROM cards WHERE number = 10"));
        var missing = await admin.Send("POST", "/api/import/cards", content: Xlsx([new() { ["code"] = "1", ["rfid"] = 1 }]));
        Assert.Equal("error.invalid", missing.Error);
        Assert.Equal("file", (await admin.Send("POST", "/api/import/cards", content: new ByteArrayContent([1, 2]))).Detail);
    }

    [Fact]
    public async Task Residents_import_room_case_insensitive_and_card_code()
    {
        var admin = await _a.AsAdmin();
        _a.NewCard("0123", 123, "PERMANENT");
        var r = await admin.Send("POST", "/api/import/residents", content: Xlsx([Res("Anna", " l601 ", 123), Res("Bela", "L601")]));
        Assert.Equal(200, r.Code);
        Assert.Equal(2, r.Json.GetProperty("inserted").GetInt32());
        Assert.Equal("L601", _a.Q<string>("SELECT room FROM residents WHERE name = 'Anna'"));
        Assert.NotNull(_a.Q<long?>("SELECT card_id FROM residents WHERE name = 'Anna'"));
        Assert.Null(_a.Q<long?>("SELECT card_id FROM residents WHERE name = 'Bela'"));
        Assert.Equal(1, _a.AuditCount("IMPORT_RESIDENTS"));
    }

    [Fact]
    public async Task Residents_import_errors_carry_the_row_and_save_nothing()
    {
        var admin = await _a.AsAdmin();
        _a.NewCard("0200", 200, "PERMANENT");
        _a.NewCard("0201", 201, "TEMPORARY");
        var held = _a.NewCard("0202", 202, "PERMANENT");
        _a.NewResident("Holder", "L601", held);
        var cases = new (Dictionary<string, object?> Bad, string Error)[]
        {
            (Res("X", "NOPE"), "error.import_room"),
            (Res("X", ""), "error.import_room"),
            (Res("X", "L601", "9999"), "error.import_card_code"),
            (Res("X", "L601", "0201"), "error.import_card_code"),
            (Res("X", "L601", "0202"), "error.import_card_code"),
            (Res(new string('x', 61), "L601"), "error.invalid"),
        };
        foreach (var (bad, error) in cases)
        {
            var r = await admin.Send("POST", "/api/import/residents", content: Xlsx([Res("Ok", "L601", "0200"), bad]));
            Assert.Equal(error, r.Error);
            Assert.Equal("3", r.Detail);
            Assert.Equal(1, _a.Q<long>("SELECT COUNT(*) FROM residents"));
        }
        // the same card twice in one file: second row fails
        var dup = await admin.Send("POST", "/api/import/residents", content: Xlsx([Res("A", "L601", "0200"), Res("B", "L601", "0200")]));
        Assert.Equal("error.import_card_code", dup.Error);
        Assert.Equal("3", dup.Detail);
        Assert.Equal(1, _a.Q<long>("SELECT COUNT(*) FROM residents"));
    }
}
