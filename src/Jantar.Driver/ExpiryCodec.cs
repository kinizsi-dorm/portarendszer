namespace Jantar.Driver;

/// <summary>Card expiry date as stored in a card record: <c>((year - 2000) &lt;&lt; 9) | (month &lt;&lt; 5) | day</c>.</summary>
public static class ExpiryCodec
{
    public static ushort Encode(DateOnly d)
    {
        if (d.Year < 2000 || d.Year > 2127)
            throw new ArgumentOutOfRangeException(nameof(d), d, "Expiry year must be 2000-2127.");
        return (ushort)(((d.Year - 2000) << 9) | (d.Month << 5) | d.Day);
    }

    public static DateOnly Decode(ushort v) => new(2000 + (v >> 9), (v >> 5) & 0x0F, v & 0x1F);
}
