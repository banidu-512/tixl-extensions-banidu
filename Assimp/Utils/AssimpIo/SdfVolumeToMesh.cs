#nullable enable
using System.Numerics;
using System.Runtime.CompilerServices;
using T3.Core.Rendering;
using T3.Core.Utils;
using T3.Graphics.Compat;

namespace Lib.Utils.AssimpIo;

/// <summary>
/// Reads a baked SDF volume (e.g. the Texture3D of [MeshToSDF]) back to the CPU and extracts the
/// zero-crossing surface with Naive Surface Nets, producing triangle soup for the Assimp exporter.
/// All GPU work runs on the render thread; the sampled volume is then handed to a worker.
/// </summary>
public static class SdfVolumeToMesh
{
    /// <summary>Marching over a 256³ volume costs seconds, not minutes; larger volumes are rejected.</summary>
    public const int MaxResolution = 256;

    /// <summary>
    /// Reads <paramref name="volume"/> fully into sample memory. Distances follow the [MeshToSDF]
    /// convention: stored in units of the volume's longest axis, so the zero crossing is scale
    /// independent and a voxel's world position is center + (voxel - dims / 2) * size / dims.
    /// </summary>
    public static bool TryReadVolume(Texture3dWithViews volume, out float[] samples, out Int3 dims,
                                     [NotNullWhen(false)] out string? error)
    {
        samples = [];
        dims = default;
        error = null;

        var texture = volume.Texture;
        if (texture == null || texture.IsDisposed)
        {
            error = "The SDF volume has no texture";
            return false;
        }

        var description = texture.Description;
        dims = new Int3(description.Width, description.Height, description.Depth);
        if (dims.X < 2 || dims.Y < 2 || dims.Z < 2 || (long)dims.X * dims.Y * dims.Z > 256L * 256 * 256)
        {
            error = $"SDF volume is empty or oversized ({dims.X}x{dims.Y}x{dims.Z})";
            return false;
        }

        var device = ResourceManager.Device;
        if (device == null)
        {
            error = "No graphics device";
            return false;
        }

        if (description.Format != Format.R16_Float)
        {
            error = $"SDF volume format is {description.Format}, expected R16_Float ([MeshToSDF] volume)";
            return false;
        }

        var staging = Texture3D.CreateTexture3D(new Texture3DDescription
                                                {
                                                    Width = dims.X,
                                                    Height = dims.Y,
                                                    Depth = dims.Z,
                                                    MipLevels = 1,
                                                    Format = Format.R16_Float,
                                                    Usage = ResourceUsage.Staging,
                                                    BindFlags = BindFlags.None,
                                                    CpuAccessFlags = CpuAccessFlags.Read,
                                                    OptionFlags = ResourceOptionFlags.None,
                                                });
        try
        {
            var context = device.ImmediateContext;
            context.CopyResource(texture, staging);

            // A Texture3D maps as ONE subresource per mip: all z slices live in the mapped block,
            // each slice starting at DepthPitch, each row at RowPitch.
            samples = new float[dims.X * dims.Y * dims.Z];
            var mapped = context.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
            var rowPitch = 0;
            var slicePitch = 0;
            try
            {
                rowPitch = mapped.RowPitch;
                slicePitch = rowPitch * dims.Y; // the compat DataBox carries no depth pitch: D3D11 guarantees rowPitch * height
                var data = mapped.DataPointer;
                for (var z = 0; z < dims.Z; z++)
                {
                    var sliceOffset = z * slicePitch;
                    for (var y = 0; y < dims.Y; y++)
                    {
                        var rowOffset = sliceOffset + y * rowPitch;
                        var targetRow = (z * dims.Y + y) * dims.X;
                        for (var x = 0; x < dims.X; x++)
                        {
                            var offset = rowOffset + x * 2;
                            var bits = (ushort)(System.Runtime.InteropServices.Marshal.ReadByte(data, offset)
                                                | System.Runtime.InteropServices.Marshal.ReadByte(data, offset + 1) << 8);
                            samples[targetRow + x] = HalfBitsToSingle(bits);
                        }
                    }
                }
            }
            finally
            {
                context.UnmapSubresource(staging, 0);
            }

            // One line per user-triggered export documents the volume that was read.
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            var nonZero = 0;
            foreach (var s in samples)
            {
                if (float.IsFinite(s))
                {
                    if (s < min) min = s;
                    if (s > max) max = s;
                    if (s != 0) nonZero++;
                }
            }
            T3.Core.Logging.Log.Info($"[AssimpSdf] readback {dims.X}x{dims.Y}x{dims.Z}, rowPitch {rowPitch}, slicePitch {slicePitch}, samples in [{min:0.000}..{max:0.000}], {nonZero} non-zero");

            return true;
        }
        catch (Exception e)
        {
            error = $"Reading the SDF volume failed: {e.Message}";
            return false;
        }
        finally
        {
            staging.Dispose();
        }
    }

    /// <summary>
    /// Naive Surface Nets over the samples at iso level 0. Vertices are edge-crossing centroids in
    /// voxel coordinates; <see cref="VoxelToWorld"/> maps them into the volume's world box. Normals
    /// are the negative sampled gradient, so they point from inside (negative) to outside.
    /// </summary>
    public static bool TryExtractSurface(float[] samples, Int3 dims, out PbrVertex[] vertices, out Int3[] triangles,
                                         [NotNullWhen(false)] out string? error)
    {
        vertices = [];
        triangles = [];
        error = null;

        if (samples.Length < dims.X * dims.Y * dims.Z)
        {
            error = "Sample buffer smaller than the volume";
            return false;
        }

        var vertexCache = new Dictionary<long, int>(1 << 12);
        var vertexPositions = new List<Vector3>(4096);
        var dx = dims.X;
        var dxy = dims.X * dims.Y;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        float Sample(int x, int y, int z) => samples[z * dxy + y * dx + x];

        for (var z = 0; z + 1 < dims.Z; z++)
        {
            for (var y = 0; y + 1 < dims.Y; y++)
            {
                for (var x = 0; x + 1 < dims.X; x++)
                {
                    var v0 = Sample(x, y, z);
                    var v1 = Sample(x + 1, y, z);
                    var v2 = Sample(x + 1, y + 1, z);
                    var v3 = Sample(x, y + 1, z);
                    var v4 = Sample(x, y, z + 1);
                    var v5 = Sample(x + 1, y, z + 1);
                    var v6 = Sample(x + 1, y + 1, z + 1);
                    var v7 = Sample(x, y + 1, z + 1);

                    var mask = 0;
                    if (v0 < 0) mask |= 1;
                    if (v1 < 0) mask |= 2;
                    if (v2 < 0) mask |= 4;
                    if (v3 < 0) mask |= 8;
                    if (v4 < 0) mask |= 16;
                    if (v5 < 0) mask |= 32;
                    if (v6 < 0) mask |= 64;
                    if (v7 < 0) mask |= 128;

                    if (mask == 0 || mask == 255)
                        continue;

                    // Vertex = centroid of the edge crossings on the cube's 12 edges.
                    var sum = Vector3.Zero;
                    var count = 0;
                    AddEdge(v0, v1, x, y, z, ref sum, ref count);
                    AddEdge(v1, v2, x + 1, y, z, ref sum, ref count);
                    AddEdge(v2, v3, x + 1, y + 1, z, ref sum, ref count);
                    AddEdge(v3, v0, x, y + 1, z, ref sum, ref count);
                    AddEdge(v4, v5, x, y, z + 1, ref sum, ref count);
                    AddEdge(v5, v6, x + 1, y, z + 1, ref sum, ref count);
                    AddEdge(v6, v7, x + 1, y + 1, z + 1, ref sum, ref count);
                    AddEdge(v7, v4, x, y + 1, z + 1, ref sum, ref count);
                    AddEdge(v0, v4, x, y, z, ref sum, ref count);
                    AddEdge(v1, v5, x + 1, y, z, ref sum, ref count);
                    AddEdge(v2, v6, x + 1, y + 1, z, ref sum, ref count);
                    AddEdge(v3, v7, x, y + 1, z, ref sum, ref count);

                    if (count == 0)
                        continue;

                    vertexCache[CellKey(x, y, z)] = vertexPositions.Count;
                    vertexPositions.Add(sum / count);
                }
            }
        }

        if (vertexPositions.Count == 0)
        {
            error = "The volume contains no surface (all samples share one sign)";
            return false;
        }

        // Quads connect the four cells sharing each signed grid edge. Winding points from the
        // negative (inside) corner toward the positive one, matching the gradient normals.
        var faces = new List<Int3>(vertexPositions.Count);
        int CellIndexOf(int x, int y, int z) => vertexCache.TryGetValue(CellKey(x, y, z), out var index) ? index : -1;

        void EmitQuad(int axis, int x, int y, int z, bool insideAtLowCorner)
        {
            int a, b, c, d;
            switch (axis)
            {
                case 0:
                    a = CellIndexOf(x, y - 1, z - 1);
                    b = CellIndexOf(x, y, z - 1);
                    c = CellIndexOf(x, y, z);
                    d = CellIndexOf(x, y - 1, z);
                    break;
                case 1:
                    a = CellIndexOf(x - 1, y, z - 1);
                    b = CellIndexOf(x, y, z - 1);
                    c = CellIndexOf(x, y, z);
                    d = CellIndexOf(x - 1, y, z);
                    break;
                default:
                    a = CellIndexOf(x - 1, y - 1, z);
                    b = CellIndexOf(x, y - 1, z);
                    c = CellIndexOf(x, y, z);
                    d = CellIndexOf(x - 1, y, z);
                    break;
            }

            if (a < 0 || b < 0 || c < 0 || d < 0)
                return;

            if (!insideAtLowCorner)
                (a, b, c, d) = (d, c, b, a);

            faces.Add(new Int3(a, b, c));
            faces.Add(new Int3(a, c, d));
        }

        for (var z = 1; z < dims.Z - 1; z++)
        {
            for (var y = 1; y < dims.Y - 1; y++)
            {
                for (var x = 1; x < dims.X - 1; x++)
                {
                    // Quads live at signed grid edges: the four cells sharing the edge connect.
                    // The cells around an edge keep the edge's low coordinates.
                    if ((Sample(x, y, z) < 0) != (Sample(x + 1, y, z) < 0))
                    {
                        EmitQuad(0, x, y, z, Sample(x, y, z) < 0);
                    }

                    if ((Sample(x, y, z) < 0) != (Sample(x, y + 1, z) < 0))
                    {
                        EmitQuad(1, x, y, z, Sample(x, y, z) < 0);
                    }

                    if ((Sample(x, y, z) < 0) != (Sample(x, y, z + 1) < 0))
                    {
                        EmitQuad(2, x, y, z, Sample(x, y, z) < 0);
                    }
                }
            }
        }

        vertices = new PbrVertex[vertexPositions.Count];
        for (var i = 0; i < vertexPositions.Count; i++)
        {
            var world = vertexPositions[i];
            // The field is negative inside and increases outward, so the gradient points outward.
            var normal = SampleGradient(samples, dims, world);
            var length = normal.Length();
            vertices[i] = new PbrVertex
                              {
                                  Position = world,
                                  Normal = length > 0.0001f ? normal / length : Vector3.UnitZ,
                              };
        }

        triangles = faces.ToArray();
        error = null;
        return true;
    }

    /// <summary>Maps a voxel-space position into the volume's world box.</summary>
    public static Vector3 VoxelToWorld(Vector3 voxel, Int3 dims, Vector3 center, Vector3 size)
    {
        var scale = new Vector3(dims.X, dims.Y, dims.Z);
        return center + (voxel - scale / 2f) * (size / scale);
    }

    /// <summary>
    /// Appends the volume's bounding box as 12 thin edge tubes (ends extended so corners meet) to
    /// a triangle soup. Pure triangles, so every export format carries the box; at ~1% of the box
    /// diagonal the tubes read as a wireframe.
    /// </summary>
    public static void AppendBoundingBox(List<PbrVertex> vertices, List<Int3> triangles, Vector3 center, Vector3 size)
    {
        var half = size / 2f;
        var min = center - half;
        var max = center + half;
        var w = size.Length() * 0.004f;

        var corners = new Vector3[8];
        for (var i = 0; i < 8; i++)
        {
            corners[i] = new Vector3((i & 1) == 0 ? min.X : max.X,
                                     (i & 2) == 0 ? min.Y : max.Y,
                                     (i & 4) == 0 ? min.Z : max.Z);
        }

        // Corner index bits: x = bit 0, y = bit 1, z = bit 2. Pairs of an edge.
        var edges = new[]
                        {
                            (0b000, 0b001), (0b011, 0b010), (0b100, 0b101), (0b111, 0b110),   // along x
                            (0b000, 0b011), (0b001, 0b010), (0b100, 0b111), (0b101, 0b110),   // along y
                            (0b000, 0b100), (0b001, 0b101), (0b010, 0b110), (0b011, 0b111),   // along z
                        };

        foreach (var (a, b) in edges)
        {
            AppendEdgeTube(vertices, triangles, corners[a], corners[b], w);
        }
    }

    /// <summary>One square-section tube along an axis-aligned segment; ends extended by the width so corners close.</summary>
    private static void AppendEdgeTube(List<PbrVertex> vertices, List<Int3> triangles, Vector3 a, Vector3 b, float w)
    {
        var delta = b - a;
        var axis = Math.Abs(delta.X) > 0.0001f ? 0 : Math.Abs(delta.Y) > 0.0001f ? 1 : 2;
        var direction = Vector3.Normalize(delta);

        var u = axis == 0 ? Vector3.UnitY : Vector3.UnitX;
        var v = axis == 2 ? Vector3.UnitY : Vector3.UnitZ;

        var start = a - direction * w;
        var end = b + direction * w;
        var baseIndex = vertices.Count;

        var offsets = new[]
                          {
                              u * w + v * w,
                              -u * w + v * w,
                              -u * w - v * w,
                              u * w - v * w,
                          };

        foreach (var offset in offsets)
        {
            vertices.Add(new PbrVertex { Position = start + offset, Normal = Vector3.Normalize(offset) });
        }

        foreach (var offset in offsets)
        {
            vertices.Add(new PbrVertex { Position = end + offset, Normal = Vector3.Normalize(offset) });
        }

        for (var i = 0; i < 4; i++)
        {
            var i0 = baseIndex + i;
            var i1 = baseIndex + (i + 1) % 4;
            var i2 = baseIndex + 4 + (i + 1) % 4;
            var i3 = baseIndex + 4 + i;
            triangles.Add(new Int3(i0, i1, i2));
            triangles.Add(new Int3(i0, i2, i3));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddEdge(float a, float b, int x, int y, int z, ref Vector3 sum, ref int count)
    {
        if ((a < 0) == (b < 0))
            return;

        var t = a / (a - b);
        sum += new Vector3(x + t, y + t, z + t);
        count++;
    }

    private static long CellKey(int x, int y, int z) => x + (long)512 * y + (long)512 * 512 * z;

    private static Vector3 SampleGradient(float[] samples, Int3 dims, Vector3 p)
    {
        var x = Math.Clamp((int)p.X, 1, dims.X - 2);
        var y = Math.Clamp((int)p.Y, 1, dims.Y - 2);
        var z = Math.Clamp((int)p.Z, 1, dims.Z - 2);
        var dx = dims.X;
        var dxy = dims.X * dims.Y;
        var gx = samples[z * dxy + y * dx + x + 1] - samples[z * dxy + y * dx + x - 1];
        var gy = samples[z * dxy + (y + 1) * dx + x] - samples[z * dxy + (y - 1) * dx + x];
        var gz = samples[(z + 1) * dxy + y * dx + x] - samples[(z - 1) * dxy + y * dx + x];
        return new Vector3(gx, gy, gz);
    }

    private static float HalfBitsToSingle(ushort bits)
    {
        var sign = (bits & 0x8000) << 16;
        var exp = (bits >> 10) & 0x1F;
        var man = bits & 0x3FF;

        int single;
        if (exp == 0)
        {
            single = sign | (man << 13);
        }
        else if (exp == 0x1F)
        {
            single = sign | 0x7F800000 | (man << 13);
        }
        else
        {
            single = sign | ((exp - 15 + 127) << 23) | (man << 13);
        }

        return BitConverter.Int32BitsToSingle(single);
    }
}
