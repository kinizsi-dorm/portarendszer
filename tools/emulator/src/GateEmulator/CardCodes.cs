namespace GateEmulator;

/// <summary>Reads the 4-digit card codes from the card export: one <c>code;rfid</c> per line, RFID in decimal.</summary>
public static class CardCodes
{
    /// <summary>RFID number to code. Other lines (header, empty) are skipped.</summary>
    public static Dictionary<int, string> Parse(IEnumerable<string> lines)
    {
        var codes = new Dictionary<int, string>();
        foreach (var line in lines)
        {
            var parts = line.Split(';', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], out int code) && TryRfid(parts[1], out int rfid))
                codes[rfid] = code.ToString("0000");
        }
        return codes;
    }

    /// <summary>A decimal RFID number, 1-16777215.</summary>
    public static bool TryRfid(string text, out int rfid) =>
        int.TryParse(text.Trim(), out rfid) && rfid is >= 1 and <= 0xFFFFFF;
}
