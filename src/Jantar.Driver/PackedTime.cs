namespace Jantar.Driver;

/// <summary>The 4-byte packed time of event records and status bytes 10-13.</summary>
public static class PackedTime
{
    /// <summary>
    /// Decodes month, day, hour, minute, second and the reader number (b3 bits 3-0).
    /// The year is <paramref name="now"/>'s year, or the year before when the decoded month is after now's month.
    /// </summary>
    /// <exception cref="JantarProtocolException">The bytes do not form a valid date and time.</exception>
    public static (DateTime Time, int Reader) Decode(ReadOnlySpan<byte> b4, DateTime now) =>
        TryDecode(b4, now, out var time, out int reader)
            ? (time, reader)
            : throw new JantarProtocolException($"Invalid packed time {FrameCodec.Hex(b4)}.");

    /// <summary>Like <see cref="Decode"/>, but returns false (time = default) for an impossible date or time; the reader is always decoded.</summary>
    internal static bool TryDecode(ReadOnlySpan<byte> b4, DateTime now, out DateTime time, out int reader)
    {
        if (b4.Length != 4)
            throw new ArgumentException("Packed time is 4 bytes.", nameof(b4));

        int month = (b4[0] >> 3) & 0x0F;
        int day = ((b4[0] & 0x07) << 2) | (b4[1] >> 6);
        int hour = (b4[1] >> 1) & 0x1F;
        int minute = ((b4[1] & 0x01) << 5) | (b4[2] >> 3);
        int second = ((b4[2] & 0x07) << 3) | (b4[3] >> 5);
        reader = b4[3] & 0x0F;
        int year = month > now.Month ? now.Year - 1 : now.Year;

        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59)
        {
            time = default;
            return false;
        }

        time = new DateTime(year, month, day, hour, minute, second);
        return true;
    }
}
