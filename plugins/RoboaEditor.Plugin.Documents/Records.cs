using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace RoboaEditor.Plugin.Documents;

/// <summary>HWP 5.0 레코드 하나. Level은 앞 레코드와의 부모·자식 관계를 나타낸다.</summary>
internal readonly record struct HwpRecord(int Tag, int Level, byte[] Data)
{
    public ushort U16(int offset) => offset + 2 <= Data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(offset)) : (ushort)0;
    public uint U32(int offset) => offset + 4 <= Data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(offset)) : 0;
    public int I32(int offset) => (int)U32(offset);
    public short I16(int offset) => (short)U16(offset);
    public byte U8(int offset) => offset < Data.Length ? Data[offset] : (byte)0;
}

internal static class Tags
{
    private const int Begin = 0x10;
    public const int BinData = Begin + 2;
    public const int FaceName = Begin + 3;
    public const int BorderFill = Begin + 4;
    public const int CharShape = Begin + 5;
    public const int Numbering = Begin + 7;
    public const int Bullet = Begin + 8;
    public const int ParaShape = Begin + 9;
    public const int IdMappings = Begin + 1;

    public const int ParaHeader = Begin + 50;
    public const int ParaText = Begin + 51;
    public const int ParaCharShape = Begin + 52;
    public const int CtrlHeader = Begin + 55;
    public const int ListHeader = Begin + 56;
    public const int PageDef = Begin + 57;
    public const int ShapeComponent = Begin + 60;
    public const int Table = Begin + 61;
    public const int ShapePicture = Begin + 69;
}

internal static class RecordReader
{
    public static List<HwpRecord> Read(byte[] data)
    {
        var records = new List<HwpRecord>();
        var pos = 0;
        while (pos + 4 <= data.Length)
        {
            var header = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            pos += 4;
            var size = (int)(header >> 20);
            if (size == 0xFFF)
            {
                if (pos + 4 > data.Length) break;
                size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
                pos += 4;
            }
            if (size < 0 || pos + size > data.Length) break;
            records.Add(new HwpRecord((int)(header & 0x3FF), (int)((header >> 10) & 0x3FF), data[pos..(pos + size)]));
            pos += size;
        }
        return records;
    }

    /// <summary>HWP의 압축은 zlib 머리말이 없는 raw deflate다.</summary>
    public static byte[] Inflate(byte[] data)
    {
        using var input = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }
}
