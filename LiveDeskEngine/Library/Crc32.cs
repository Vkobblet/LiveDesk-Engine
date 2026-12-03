namespace LiveDeskEngine.Library;

internal static class Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(value =>
    {
        uint crc = (uint)value;
        for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320);
        return crc;
    }).ToArray();

    public static uint Append(uint seed, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) seed = Table[(seed ^ value) & 255] ^ (seed >> 8);
        return seed;
    }
}
