using System.Text.Json;

namespace Jantar.Driver.Tests;

/// <summary>Hex text such as "CC E1 01" to bytes and back.</summary>
public static class Hex
{
    public static byte[] Parse(string hex) =>
        hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToArray();

    public static string Format(IEnumerable<byte> bytes) => string.Join(" ", bytes.Select(b => b.ToString("X2")));
}

/// <summary>Helpers for request frames as written on the wire.</summary>
public static class Frames
{
    /// <summary>Removes the CC stuffing (every CC after the start byte is doubled).</summary>
    public static byte[] Unstuff(byte[] frame)
    {
        var result = new List<byte> { frame[0] };
        for (int i = 1; i < frame.Length; i++)
        {
            result.Add(frame[i]);
            if (frame[i] == 0xCC)
                i++;
        }
        return result.ToArray();
    }

    public static byte Hdr(byte[] frame) => Unstuff(frame)[1];

    public static byte Addr(byte[] frame) => Unstuff(frame)[2];

    public static byte[] Payload(byte[] frame) => Unstuff(frame)[6..];
}

/// <summary>The captured frames of jantar_test_vectors.json.</summary>
public static class Vectors
{
    private static readonly Lazy<JsonElement> Root = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "jantar_test_vectors.json"))).RootElement);

    public static IEnumerable<JsonElement> Requests => Root.Value.GetProperty("requests").EnumerateArray();
    public static IEnumerable<JsonElement> Replies => Root.Value.GetProperty("replies").EnumerateArray();
    public static IEnumerable<JsonElement> Events => Root.Value.GetProperty("events").EnumerateArray();

    public static TheoryData<string, int, string, string> RequestData()
    {
        var data = new TheoryData<string, int, string, string>();
        foreach (var r in Requests)
            data.Add(r.GetProperty("hdr").GetString()!, r.GetProperty("addr").GetInt32(),
                r.GetProperty("payload").GetString()!, r.GetProperty("wire").GetString()!);
        return data;
    }

    public static TheoryData<string, string, string> ReplyData()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var r in Replies)
            data.Add(r.GetProperty("request_payload").GetString()!, r.GetProperty("wire").GetString()!,
                r.GetProperty("data").GetString()!);
        return data;
    }

    public static TheoryData<string, int, int, int, int, int, int, int, int> EventData()
    {
        var data = new TheoryData<string, int, int, int, int, int, int, int, int>();
        foreach (var e in Events)
            data.Add(e.GetProperty("record").GetString()!, e.GetProperty("month").GetInt32(), e.GetProperty("day").GetInt32(),
                e.GetProperty("hour").GetInt32(), e.GetProperty("minute").GetInt32(), e.GetProperty("second").GetInt32(),
                e.GetProperty("reader").GetInt32(), e.GetProperty("code").GetInt32(), e.GetProperty("card").GetInt32());
        return data;
    }
}
