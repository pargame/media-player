using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace RoboaViewer.Plugin.Documents;

/// <summary>
/// HWP 5.0이 담겨 있는 MS 복합 파일(Compound File Binary) 읽기 전용 구현.
/// 스트림 이름은 "BodyText/Section0"처럼 저장소 경로를 /로 이어서 찾는다.
/// </summary>
internal sealed class CompoundFile
{
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint NoStream = 0xFFFFFFFF;

    private readonly byte[] _data;
    private readonly int _sectorSize;
    private readonly int _miniSectorSize;
    private readonly uint _miniCutoff;
    private readonly uint[] _fat;
    private readonly uint[] _miniFat;
    private readonly List<Entry> _entries = [];
    private readonly byte[] _miniStream;

    private sealed record Entry(string Name, int Type, uint Left, uint Right, uint Child, uint Start, long Size);

    public CompoundFile(byte[] data)
    {
        _data = data;
        if (data.Length < 512 || BinaryPrimitives.ReadUInt64LittleEndian(data) != 0xE11AB1A1E011CFD0)
            throw new InvalidDataException("한글 문서 파일이 아니에요");

        _sectorSize = 1 << U16(0x1E);
        _miniSectorSize = 1 << U16(0x20);
        _miniCutoff = U32(0x38);

        var difat = new List<uint>();
        for (var i = 0; i < 109; i++) difat.Add(U32(0x4C + i * 4));
        for (uint sector = U32(0x44), n = U32(0x48); n > 0 && sector < EndOfChain; n--)
        {
            var offset = SectorOffset(sector);
            for (var i = 0; i < _sectorSize / 4 - 1; i++) difat.Add(U32(offset + i * 4));
            sector = U32(offset + _sectorSize - 4);
        }

        var fatSectors = difat.Where(s => s < EndOfChain).Take((int)U32(0x2C)).ToList();
        _fat = new uint[fatSectors.Count * _sectorSize / 4];
        for (var i = 0; i < fatSectors.Count; i++)
        {
            var offset = SectorOffset(fatSectors[i]);
            for (var j = 0; j < _sectorSize / 4; j++) _fat[i * _sectorSize / 4 + j] = U32(offset + j * 4);
        }

        var dir = ReadChain(U32(0x30), long.MaxValue, mini: false);
        for (var i = 0; i + 128 <= dir.Length; i += 128)
        {
            var nameLength = Math.Max(0, BinaryPrimitives.ReadUInt16LittleEndian(dir.AsSpan(i + 64)) - 2);
            _entries.Add(new Entry(
                Encoding.Unicode.GetString(dir, i, Math.Min(nameLength, 64)),
                dir[i + 66],
                BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(i + 68)),
                BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(i + 72)),
                BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(i + 76)),
                BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(i + 116)),
                (long)BinaryPrimitives.ReadUInt64LittleEndian(dir.AsSpan(i + 120)) & 0xFFFFFFFF));
        }

        var miniFatBytes = U32(0x40) > 0 ? ReadChain(U32(0x3C), long.MaxValue, mini: false) : [];
        _miniFat = new uint[miniFatBytes.Length / 4];
        for (var i = 0; i < _miniFat.Length; i++) _miniFat[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(i * 4));
        _miniStream = ReadChain(_entries[0].Start, _entries[0].Size, mini: false);
    }

    /// <summary>저장소 안의 자식 이름 목록. path가 빈 문자열이면 최상위.</summary>
    public IEnumerable<string> List(string path) =>
        Find(path) is { } entry ? Children(entry).Select(e => e.Name) : [];

    public bool Exists(string path) => Find(path) is not null;

    public byte[] Read(string path)
    {
        var entry = Find(path) ?? throw new FileNotFoundException($"{path} 스트림이 없어요");
        return ReadChain(entry.Start, entry.Size, mini: entry.Size < _miniCutoff);
    }

    private Entry? Find(string path)
    {
        var entry = _entries[0];
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            entry = Children(entry).FirstOrDefault(e => string.Equals(e.Name, part, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;
        }
        return entry;
    }

    // 자식들은 child를 뿌리로 하는 left/right 트리에 들어 있다.
    private IEnumerable<Entry> Children(Entry parent)
    {
        var stack = new Stack<uint>();
        if (parent.Child != NoStream) stack.Push(parent.Child);
        var seen = new HashSet<uint>();
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (id >= _entries.Count || !seen.Add(id)) continue;
            var entry = _entries[(int)id];
            yield return entry;
            if (entry.Left != NoStream) stack.Push(entry.Left);
            if (entry.Right != NoStream) stack.Push(entry.Right);
        }
    }

    private byte[] ReadChain(uint start, long size, bool mini)
    {
        var table = mini ? _miniFat : _fat;
        var unit = mini ? _miniSectorSize : _sectorSize;
        using var output = new MemoryStream();
        var seen = new HashSet<uint>();
        for (var sector = start; sector < EndOfChain && output.Length < size && seen.Add(sector); sector = sector < table.Length ? table[sector] : EndOfChain)
        {
            if (mini)
            {
                var offset = (int)(sector * unit);
                if (offset >= _miniStream.Length) break;
                output.Write(_miniStream, offset, Math.Min(unit, _miniStream.Length - offset));
            }
            else
            {
                var offset = SectorOffset(sector);
                if (offset >= _data.Length) break;
                output.Write(_data, offset, Math.Min(unit, _data.Length - offset));
            }
        }
        var bytes = output.ToArray();
        return size < bytes.Length ? bytes[..(int)size] : bytes;
    }

    private int SectorOffset(uint sector) => (int)((sector + 1) * _sectorSize);
    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(offset));
    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(offset));
}
