using System.Buffers.Binary;
using System.Text;

namespace OpenATC.Server.SimConnect;

/// <summary>Reads SimConnect's packed little-endian structures field by field.</summary>
internal ref struct PayloadReader(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> _data = data;

    public int Remaining => _data.Length;

    public double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
    public float Float() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint UInt() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    public string Text(int length)
    {
        var bytes = Take(length);
        var end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        var taken = _data[..count];
        _data = _data[count..];
        return taken;
    }
}
