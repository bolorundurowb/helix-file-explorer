using System.Buffers.Binary;

namespace HelixExplorer.Core.Archives;

/// <summary>
/// The CRC-32 used by ZIP, 7z, RAR and gzip. The base library only exposes the different CRC-32C
/// polynomial. Eight lookup tables let large archives be tested without the checksum dominating.
/// </summary>
internal struct Crc32()
{
    private static readonly uint[][] Tables = BuildTables();

    private uint _state = uint.MaxValue;

    public readonly uint Value => ~_state;

    public void Append(ReadOnlySpan<byte> data)
    {
        var tables = Tables;
        var crc = _state;
        while (data.Length >= 8)
        {
            var low = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ crc;
            var high = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = tables[7][(byte)low] ^ tables[6][(byte)(low >> 8)] ^ tables[5][(byte)(low >> 16)] ^ tables[4][low >> 24]
                ^ tables[3][(byte)high] ^ tables[2][(byte)(high >> 8)] ^ tables[1][(byte)(high >> 16)] ^ tables[0][high >> 24];
            data = data[8..];
        }

        foreach (var value in data)
            crc = tables[0][(byte)(crc ^ value)] ^ (crc >> 8);

        _state = crc;
    }

    private static uint[][] BuildTables()
    {
        var tables = new uint[8][];
        for (var table = 0; table < tables.Length; table++)
            tables[table] = new uint[256];

        for (var index = 0u; index < 256; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            tables[0][index] = value;
        }

        for (var table = 1; table < tables.Length; table++)
        {
            for (var index = 0; index < 256; index++)
            {
                var previous = tables[table - 1][index];
                tables[table][index] = tables[0][(byte)previous] ^ (previous >> 8);
            }
        }

        return tables;
    }
}
