namespace Spanreed.Core.Wow;

/// <summary>One entry of Battle.net's Agent\product.db.</summary>
public sealed record BattleNetProduct(string Uid, string ProductCode, string Family, string Location, string FolderName, string Version);

/// <summary>
/// Reads product.db, the protobuf file the Battle.net agent keeps for every installed game.
/// Field numbers match WowUp's decoder (ProductDb.products = 1; Product.name = 1, alias = 2,
/// client = 3 {location = 1, name = 13}, installInfo = 4 {versionInfo = 1 {version = 7}}, family = 6).
/// </summary>
public static class ProductDb
{
    public static IReadOnlyList<BattleNetProduct> Parse(ReadOnlySpan<byte> data)
    {
        var products = new List<BattleNetProduct>();
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out int field, out int wire))
        {
            if (field == 1 && wire == 2) products.Add(ParseProduct(reader.ReadBytes()));
            else reader.Skip(wire);
        }
        return products;
    }

    private static BattleNetProduct ParseProduct(ReadOnlySpan<byte> data)
    {
        string uid = "", code = "", family = "", location = "", folder = "", version = "";
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 2: uid = reader.ReadString(); break;
                case 2 when wire == 2: code = reader.ReadString(); break;
                case 3 when wire == 2: (location, folder) = ParseClient(reader.ReadBytes()); break;
                case 4 when wire == 2: version = ParseInstallInfo(reader.ReadBytes()); break;
                case 6 when wire == 2: family = reader.ReadString(); break;
                default: reader.Skip(wire); break;
            }
        }
        return new BattleNetProduct(uid, code, family, location, folder, version);
    }

    private static (string Location, string Folder) ParseClient(ReadOnlySpan<byte> data)
    {
        string location = "", folder = "";
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out int field, out int wire))
        {
            if (field == 1 && wire == 2) location = reader.ReadString();
            else if (field == 13 && wire == 2) folder = reader.ReadString();
            else reader.Skip(wire);
        }
        return (location, folder);
    }

    private static string ParseInstallInfo(ReadOnlySpan<byte> data)
    {
        var reader = new ProtoReader(data);
        while (reader.TryReadTag(out int field, out int wire))
        {
            if (field == 1 && wire == 2)
            {
                var inner = new ProtoReader(reader.ReadBytes());
                while (inner.TryReadTag(out int f2, out int w2))
                {
                    if (f2 == 7 && w2 == 2) return inner.ReadString();
                    inner.Skip(w2);
                }
            }
            else reader.Skip(wire);
        }
        return "";
    }
}

internal ref struct ProtoReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _s = data;
    private int _i;

    public bool TryReadTag(out int field, out int wire)
    {
        if (_i >= _s.Length) { field = wire = 0; return false; }
        ulong tag = ReadVarint();
        field = (int)(tag >> 3);
        wire = (int)(tag & 7);
        return true;
    }

    public ulong ReadVarint()
    {
        ulong result = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (_i >= _s.Length) throw new FormatException("product.db: truncated varint");
            byte b = _s[_i++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
        }
        throw new FormatException("product.db: varint too long");
    }

    public ReadOnlySpan<byte> ReadBytes()
    {
        ulong length = ReadVarint();
        if (length > (ulong)(_s.Length - _i)) throw new FormatException("product.db: field runs past the end");
        var slice = _s.Slice(_i, (int)length);
        _i += (int)length;
        return slice;
    }

    public string ReadString() => System.Text.Encoding.UTF8.GetString(ReadBytes());

    public void Skip(int wire)
    {
        switch (wire)
        {
            case 0: ReadVarint(); break;
            case 1: Advance(8); break;
            case 2: ReadBytes(); break;
            case 5: Advance(4); break;
            default: throw new FormatException($"product.db: unsupported wire type {wire}");
        }
    }

    private void Advance(int count)
    {
        if (count > _s.Length - _i) throw new FormatException("product.db: truncated field");
        _i += count;
    }
}
