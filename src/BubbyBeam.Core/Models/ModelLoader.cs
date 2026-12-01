using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace BubbyBeam.Core.Models;

/// <summary>
/// A triangle mesh ready for the GPU: interleaved per-vertex position, normal and colour, centred on the origin and
/// scaled so the model fits a sphere of radius 1.
/// </summary>
public sealed class ModelMesh
{
    public required float[] Positions { get; init; }   // x y z
    public required float[] Normals { get; init; }     // x y z
    public required float[] Colors { get; init; }      // r g b
    public required int[] Indices { get; init; }
    public int VertexCount => Positions.Length / 3;
    public int TriangleCount => Indices.Length / 3;
}

/// <summary>
/// Loads 3D models for the projector: Wavefront OBJ, STL (binary and ASCII) and glTF binary (.glb: meshes, node
/// transforms and base colours; textures, skins and animations are not used). Pure C#, no native libraries.
/// </summary>
public static class ModelLoader
{
    public const int MaxTriangles = 400_000;
    public static readonly string[] Extensions = [".obj", ".stl", ".glb"];

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static ModelMesh Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".obj" => ParseObj(Encoding.UTF8.GetString(bytes)),
            ".stl" => ParseStl(bytes),
            ".glb" => ParseGlb(bytes),
            _ => throw new NotSupportedException("Only .obj, .stl and .glb 3D models are supported."),
        };
    }

    // ------------------------------------------------------------------ OBJ

    public static ModelMesh ParseObj(string text)
    {
        var v = new List<Vector3>(); var vn = new List<Vector3>();
        var pos = new List<Vector3>(); var nrm = new List<Vector3?>(); var idx = new List<int>();
        var cache = new Dictionary<(int, int), int>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 2 || line[0] == '#') continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "v" when parts.Length >= 4: v.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                case "vn" when parts.Length >= 4: vn.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                case "f" when parts.Length >= 4:
                {
                    var face = new int[parts.Length - 1];
                    for (int i = 1; i < parts.Length; i++)
                    {
                        var c = parts[i].Split('/');
                        int vi = Ref(c[0], v.Count);
                        int ni = c.Length >= 3 && c[2].Length > 0 ? Ref(c[2], vn.Count) : -1;
                        if (!cache.TryGetValue((vi, ni), out int k))
                        {
                            k = pos.Count; pos.Add(v[vi]); nrm.Add(ni >= 0 ? vn[ni] : null);
                            cache[(vi, ni)] = k;
                        }
                        face[i - 1] = k;
                    }
                    for (int i = 1; i + 1 < face.Length; i++) { idx.Add(face[0]); idx.Add(face[i]); idx.Add(face[i + 1]); }
                    if (idx.Count / 3 > MaxTriangles) throw new InvalidDataException($"The model has more than {MaxTriangles:N0} triangles.");
                    break;
                }
            }
        }
        if (idx.Count == 0) throw new InvalidDataException("No faces found in the OBJ file.");
        var normals = nrm.All(n => n != null) ? nrm.Select(n => n!.Value).ToArray() : SmoothNormals(pos, idx);
        return Build(pos, normals, null, idx);

        static int Ref(string s, int count)
        {
            int i = int.Parse(s, CultureInfo.InvariantCulture);
            int r = i < 0 ? count + i : i - 1;
            if (r < 0 || r >= count) throw new InvalidDataException("The OBJ file refers to a point that does not exist.");
            return r;
        }
    }

    private static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ STL

    public static ModelMesh ParseStl(byte[] b)
    {
        bool binary = b.Length >= 84 && 84 + 50L * BitConverter.ToUInt32(b, 80) == b.Length;
        var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var idx = new List<int>();
        if (binary)
        {
            uint n = BitConverter.ToUInt32(b, 80);
            if (n > MaxTriangles) throw new InvalidDataException($"The model has more than {MaxTriangles:N0} triangles.");
            for (int t = 0; t < n; t++)
            {
                int o = 84 + t * 50;
                var p0 = V(o + 12); var p1 = V(o + 24); var p2 = V(o + 36);
                AddTri(p0, p1, p2);
            }
        }
        else
        {
            var verts = new List<Vector3>();
            foreach (var raw in Encoding.ASCII.GetString(b).Split('\n'))
            {
                var parts = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 && parts[0] == "vertex") verts.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3])));
                if (verts.Count == 3) { AddTri(verts[0], verts[1], verts[2]); verts.Clear(); }
                if (idx.Count / 3 > MaxTriangles) throw new InvalidDataException($"The model has more than {MaxTriangles:N0} triangles.");
            }
        }
        if (idx.Count == 0) throw new InvalidDataException("No triangles found in the STL file.");
        return Build(pos, nrm.ToArray(), null, idx);

        Vector3 V(int o) => new(BitConverter.ToSingle(b, o), BitConverter.ToSingle(b, o + 4), BitConverter.ToSingle(b, o + 8));
        void AddTri(Vector3 a, Vector3 c, Vector3 d)
        {
            var n = Vector3.Cross(c - a, d - a);
            n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitZ;
            foreach (var p in new[] { a, c, d }) { idx.Add(pos.Count); pos.Add(p); nrm.Add(n); }
        }
    }

    // ------------------------------------------------------------------ GLB

    public static ModelMesh ParseGlb(byte[] b)
    {
        if (b.Length < 20 || BitConverter.ToUInt32(b, 0) != 0x46546C67) throw new InvalidDataException("Not a .glb (binary glTF) file.");
        int o = 12; string? json = null; ReadOnlyMemory<byte> bin = default;
        while (o + 8 <= b.Length)
        {
            int len = BitConverter.ToInt32(b, o); uint type = BitConverter.ToUInt32(b, o + 4);
            if (len < 0 || o + 8 + len > b.Length) throw new InvalidDataException("The .glb file is damaged.");
            if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(b, o + 8, len);
            else if (type == 0x004E4942) bin = new ReadOnlyMemory<byte>(b, o + 8, len);
            o += 8 + len;
        }
        if (json == null) throw new InvalidDataException("The .glb file has no scene description.");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var col = new List<Vector3>(); var idx = new List<int>();

        void AddMesh(int meshIndex, Matrix4x4 world)
        {
            var mesh = root.GetProperty("meshes")[meshIndex];
            Matrix4x4.Invert(world, out var inv);
            var nm = Matrix4x4.Transpose(inv);
            foreach (var prim in mesh.GetProperty("primitives").EnumerateArray())
            {
                if (prim.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) continue;   // triangles only
                var attrs = prim.GetProperty("attributes");
                var p = ReadVec3(attrs.GetProperty("POSITION").GetInt32());
                var n = attrs.TryGetProperty("NORMAL", out var na) ? ReadVec3(na.GetInt32()) : null;
                var color = new Vector3(0.8f, 0.8f, 0.8f);
                if (prim.TryGetProperty("material", out var mi) && root.TryGetProperty("materials", out var mats)
                    && mats[mi.GetInt32()].TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.TryGetProperty("baseColorFactor", out var bc))
                    color = new Vector3(bc[0].GetSingle(), bc[1].GetSingle(), bc[2].GetSingle());
                int[] ind = prim.TryGetProperty("indices", out var ia) ? ReadIndices(ia.GetInt32()) : Enumerable.Range(0, p.Length).ToArray();
                int baseV = pos.Count;
                var local = new List<Vector3>(p.Length);
                foreach (var v in p) { var w = Vector3.Transform(v, world); pos.Add(w); local.Add(w); col.Add(color); }
                var localIdx = ind.Select(i => i).ToList();
                var nn = n != null ? n.Select(x => Vector3.Normalize(Vector3.TransformNormal(x, nm))).ToArray() : SmoothNormals(local, localIdx);
                nrm.AddRange(nn);
                foreach (var i in ind)
                {
                    if (i < 0 || i >= p.Length) throw new InvalidDataException("The .glb file refers to a point that does not exist.");
                    idx.Add(baseV + i);
                }
                if (idx.Count / 3 > MaxTriangles) throw new InvalidDataException($"The model has more than {MaxTriangles:N0} triangles.");
            }
        }

        void Visit(int nodeIndex, Matrix4x4 parent, int depth)
        {
            if (depth > 64) return;
            var node = root.GetProperty("nodes")[nodeIndex];
            var local = Matrix4x4.Identity;
            if (node.TryGetProperty("matrix", out var m))
            {
                var a = m.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                local = new Matrix4x4(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);
            }
            else
            {
                var s = node.TryGetProperty("scale", out var sc) ? new Vector3(sc[0].GetSingle(), sc[1].GetSingle(), sc[2].GetSingle()) : Vector3.One;
                var r = node.TryGetProperty("rotation", out var ro) ? new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle()) : Quaternion.Identity;
                var t = node.TryGetProperty("translation", out var tr) ? new Vector3(tr[0].GetSingle(), tr[1].GetSingle(), tr[2].GetSingle()) : Vector3.Zero;
                local = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
            }
            var world = local * parent;
            if (node.TryGetProperty("mesh", out var mesh)) AddMesh(mesh.GetInt32(), world);
            if (node.TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) Visit(c.GetInt32(), world, depth + 1);
        }

        if (root.TryGetProperty("nodes", out var nodes))
        {
            IEnumerable<int> top;
            if (root.TryGetProperty("scenes", out var scenes) && scenes.GetArrayLength() > 0)
            {
                int si = root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0;
                top = scenes[si].TryGetProperty("nodes", out var sn) ? sn.EnumerateArray().Select(x => x.GetInt32()).ToList() : [];
            }
            else top = Enumerable.Range(0, nodes.GetArrayLength());
            foreach (var n in top) Visit(n, Matrix4x4.Identity, 0);
        }
        else if (root.TryGetProperty("meshes", out var meshes))
            for (int i = 0; i < meshes.GetArrayLength(); i++) AddMesh(i, Matrix4x4.Identity);
        if (idx.Count == 0) throw new InvalidDataException("No triangles found in the .glb file.");
        return Build(pos, nrm.ToArray(), col, idx);

        (ReadOnlyMemory<byte> Data, int Stride, int Count, int Comp) View(int accessor, int compCount)
        {
            var acc = root.GetProperty("accessors")[accessor];
            int count = acc.GetProperty("count").GetInt32();
            int comp = acc.GetProperty("componentType").GetInt32();
            var bv = root.GetProperty("bufferViews")[acc.GetProperty("bufferView").GetInt32()];
            int off = (bv.TryGetProperty("byteOffset", out var bo) ? bo.GetInt32() : 0) + (acc.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
            int size = comp switch { 5126 or 5125 => 4, 5123 or 5122 => 2, _ => 1 };
            int stride = bv.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : size * compCount;
            if (off < 0 || count < 0 || (long)off + (long)stride * Math.Max(0, count - 1) + size * compCount > bin.Length)
                throw new InvalidDataException("The .glb file is damaged (data out of range).");
            return (bin[off..], stride, count, comp);
        }

        Vector3[] ReadVec3(int accessor)
        {
            var (d, stride, count, comp) = View(accessor, 3);
            if (comp != 5126) throw new NotSupportedException("Compressed/quantised glTF positions are not supported.");
            var s = d.Span; var r = new Vector3[count];
            for (int i = 0; i < count; i++)
                r[i] = new Vector3(BitConverter.ToSingle(s[(i * stride)..]), BitConverter.ToSingle(s[(i * stride + 4)..]), BitConverter.ToSingle(s[(i * stride + 8)..]));
            return r;
        }

        int[] ReadIndices(int accessor)
        {
            var (d, stride, count, comp) = View(accessor, 1);
            var s = d.Span; var r = new int[count];
            for (int i = 0; i < count; i++)
                r[i] = comp switch
                {
                    5125 => (int)BitConverter.ToUInt32(s[(i * stride)..]),
                    5123 => BitConverter.ToUInt16(s[(i * stride)..]),
                    5121 => s[i * stride],
                    _ => throw new InvalidDataException("Unknown glTF index type."),
                };
            return r;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static Vector3[] SmoothNormals(IReadOnlyList<Vector3> pos, IReadOnlyList<int> idx)
    {
        var n = new Vector3[pos.Count];
        for (int i = 0; i + 2 < idx.Count; i += 3)
        {
            var f = Vector3.Cross(pos[idx[i + 1]] - pos[idx[i]], pos[idx[i + 2]] - pos[idx[i]]);
            n[idx[i]] += f; n[idx[i + 1]] += f; n[idx[i + 2]] += f;
        }
        for (int i = 0; i < n.Length; i++) n[i] = n[i].LengthSquared() > 0 ? Vector3.Normalize(n[i]) : Vector3.UnitZ;
        return n;
    }

    /// <summary>Centres the model and scales it into the unit sphere.</summary>
    private static ModelMesh Build(List<Vector3> pos, Vector3[] nrm, List<Vector3>? col, List<int> idx)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in pos)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) throw new InvalidDataException("The model contains invalid numbers.");
            min = Vector3.Min(min, p); max = Vector3.Max(max, p);
        }
        var c = (min + max) / 2;
        float r = 0;
        foreach (var p in pos) r = Math.Max(r, (p - c).Length());
        if (r <= 0) r = 1;
        var P = new float[pos.Count * 3]; var N = new float[pos.Count * 3]; var C = new float[pos.Count * 3];
        for (int i = 0; i < pos.Count; i++)
        {
            var p = (pos[i] - c) / r; var n = nrm[i]; var k = col?[i] ?? new Vector3(0.8f, 0.8f, 0.8f);
            P[i * 3] = p.X; P[i * 3 + 1] = p.Y; P[i * 3 + 2] = p.Z;
            N[i * 3] = n.X; N[i * 3 + 1] = n.Y; N[i * 3 + 2] = n.Z;
            C[i * 3] = k.X; C[i * 3 + 1] = k.Y; C[i * 3 + 2] = k.Z;
        }
        return new ModelMesh { Positions = P, Normals = N, Colors = C, Indices = idx.ToArray() };
    }
}
