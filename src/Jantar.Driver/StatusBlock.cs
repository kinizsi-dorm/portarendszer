using System.Text;

namespace Jantar.Driver;

/// <summary>The 32-byte status block at 028010.</summary>
public sealed record StatusBlock(
    byte[] Raw,
    byte RelayMask,
    byte DisabledMask,
    byte HeldOpenMask,
    DateTime ControllerClock,
    string Model,
    int LastCardRfid,
    int LastCardReader)
{
    internal const int Address = 0x028010;
    internal const int Size = 32;

    internal static StatusBlock Parse(byte[] data, DateTime now)
    {
        if (data.Length != Size)
            throw new JantarProtocolException($"Status block has {data.Length} bytes instead of {Size}.");
        return new StatusBlock(
            Raw: data,
            RelayMask: data[2],
            DisabledMask: data[3],
            HeldOpenMask: data[5],
            ControllerClock: PackedTime.Decode(data.AsSpan(10, 4), now).Time,
            Model: Encoding.ASCII.GetString(data, 16, 4).TrimEnd('\0', ' '),
            LastCardRfid: (data[23] << 16) | (data[24] << 8) | data[25],
            LastCardReader: data[26]);
    }
}
