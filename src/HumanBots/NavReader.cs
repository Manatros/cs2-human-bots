using System.Numerics;
using System.Text;

namespace HumanBots;

// Background-only reader for the embedded maps/<map>.nav in single-file CS2 VPKs.
// NAV v36, only static player polygons. Unsupported versions fail closed.
internal static class NavReader
{
    internal static NavGraph Read(string file)
    {
        using var vpk = new BinaryReader(File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        if (vpk.ReadUInt32() != 0x55AA1234 || vpk.ReadInt32() != 2) throw new InvalidDataException();
        int size = Count(vpk, 16 << 20);
        Skip(vpk, 16);
        using var tree = new BinaryReader(new MemoryStream(vpk.ReadBytes(size)));
        string map = Path.GetFileNameWithoutExtension(file);
        for (string ext; (ext = Name(tree)) != "";)
        for (string dir; (dir = Name(tree)) != "";)
        for (string name; (name = Name(tree)) != "";)
        {
            Skip(tree, 4);
            int preload = tree.ReadUInt16(), archive = tree.ReadUInt16();
            long offset = tree.ReadUInt32();
            int length = tree.ReadInt32();
            if (tree.ReadUInt16() != 65535) throw new InvalidDataException();
            Skip(tree, preload);
            if (ext != "nav" || dir != "maps" || name != map) continue;
            if (archive != 32767 || preload != 0 || length is <= 0 or > 33554432) throw new InvalidDataException();
            Skip(vpk, offset);
            using var nav = new BinaryReader(new MemoryStream(vpk.ReadBytes(length)));
            return Parse(nav);
        }
        throw new InvalidDataException("No embedded navigation mesh");
    }

    private static string Name(BinaryReader r)
    {
        var s = new StringBuilder();
        for (byte b; (b = r.ReadByte()) != 0;)
        {
            if (s.Length >= 1024) throw new InvalidDataException();
            s.Append((char)b);
        }
        return s.ToString();
    }

    private static int Count(BinaryReader r, int limit = 100000)
    {
        int n = r.ReadInt32();
        return n >= 0 && n <= limit ? n : throw new InvalidDataException();
    }

    private static void Skip(BinaryReader r, long n)
    {
        var stream = r.BaseStream;
        if (n < 0 || n > stream.Length - stream.Position) throw new InvalidDataException();
        stream.Position += n;
    }

    private static void Metadata(BinaryReader r)
    {
        Skip(r, (-r.BaseStream.Position) & 7);
        if (r.ReadUInt32() != 0x4B563305) throw new InvalidDataException();
        Skip(r, 16);
        uint compression = r.ReadUInt32();
        Skip(r, 24);
        int raw = r.ReadInt32(), compressed = r.ReadInt32();
        if (compression > 2 || r.ReadInt32() != 0) throw new InvalidDataException();
        Skip(r, 60);
        Skip(r, compression == 0 ? raw : compressed);
    }

    private static NavGraph Parse(BinaryReader r)
    {
        if (r.ReadUInt32() != 0xFEEDFACE || r.ReadInt32() != 36) throw new InvalidDataException();
        Skip(r, 5);
        for (int n = r.ReadUInt16(); n > 0; n--) Skip(r, r.ReadUInt16());
        Skip(r, 1);
        Metadata(r);
        var vertices = new Vector3[Count(r, 500000)];
        for (int i = 0; i < vertices.Length; i++)
        {
            var v = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!(v.LengthSquared() < 1e11f)) throw new InvalidDataException();
            vertices[i] = v;
        }
        var polygons = new (Vector3[] Points, bool Fixed)[Count(r)];
        for (int i = 0; i < polygons.Length; i++)
        {
            var points = new Vector3[r.ReadByte()];
            if (points.Length < 3) throw new InvalidDataException();
            for (int j = 0; j < points.Length; j++) points[j] = vertices[r.ReadInt32()];
            polygons[i] = (points, r.ReadUInt32() == uint.MaxValue);
        }
        if ((r.ReadInt32() & 1) != 0) Skip(r, 12 * Count(r));
        for (int i = Count(r); i > 0; i--) { Name(r); Skip(r, 48); }
        Metadata(r);
        var graph = new NavGraph();
        for (int i = Count(r); i > 0; i--)
        {
            int id = r.ReadInt32();
            Skip(r, 8);
            int hull = r.ReadByte();
            var polygon = polygons[r.ReadInt32()];
            Skip(r, 4);
            var points = polygon.Points;
            var links = new List<NavLink>();
            for (int j = 0; j < points.Length; j++)
            {
                var portal = (points[j] + points[(j + 1) % points.Length]) / 2;
                for (int n = Count(r, 512); n > 0; n--)
                {
                    links.Add(new NavLink(r.ReadInt32(), portal));
                    Skip(r, 4);
                }
            }
            Skip(r, 17 * r.ReadByte());
            if (r.ReadInt32() != 0) throw new InvalidDataException();
            Skip(r, 4 * Count(r));
            Skip(r, 4 * Count(r));
            if (hull == 0 && polygon.Fixed) graph.Add(id, points, links.ToArray());
        }
        return graph;
    }
}
