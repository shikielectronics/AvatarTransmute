using System;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AvatarTransmute.ThirdParty.Newtonsoft.Json;
using AvatarTransmute.ThirdParty.Newtonsoft.Json.Linq;

namespace AvatarTransmute
{
    internal sealed class GlbBuildResult
    {
        internal byte[] Bytes;
        internal JObject Json;
    }

    internal sealed class GlbBuildSnapshot
    {
        private readonly JObject json;
        private readonly byte[] buffer;
        private readonly List<(int viewIndex, Task<byte[]> task)> deferredBlobs;

        internal GlbBuildSnapshot(JObject json, byte[] buffer,
            List<(int viewIndex, Task<byte[]> task)> deferredBlobs)
        {
            this.json = json;
            this.buffer = buffer;
            this.deferredBlobs = deferredBlobs;
        }

        internal bool HasDeferredBlobs => deferredBlobs.Count > 0;

        internal GlbBuildResult Build(CancellationToken cancellationToken = default(CancellationToken))
        {
            var resolvedBlobs = new byte[deferredBlobs.Count][];
            var views = (JArray)json["bufferViews"];
            int binPos = buffer.Length;
            for (int i = 0; i < deferredBlobs.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (viewIndex, task) = deferredBlobs[i];
                byte[] pngBytes = task.GetAwaiter().GetResult();
                cancellationToken.ThrowIfCancellationRequested();
                resolvedBlobs[i] = pngBytes;
                int alignPad = (4 - binPos % 4) % 4;
                binPos = checked(binPos + alignPad);
                var view = (JObject)views[viewIndex];
                view["byteOffset"] = binPos;
                view["byteLength"] = pngBytes.Length;
                binPos = checked(binPos + pngBytes.Length);
            }
            int tailPad = (4 - binPos % 4) % 4;
            int binLength = checked(binPos + tailPad);
            ((JObject)json["buffers"][0])["byteLength"] = binLength;
            var jsonBytes = Encoding.UTF8.GetBytes(json.ToString(Formatting.None));
            int jsonPadding = (4 - jsonBytes.Length % 4) % 4;
            int totalLength = checked(12 + 8 + jsonBytes.Length + jsonPadding + 8 + binLength);
            var glbBytes = new byte[totalLength];
            using (var memory = new MemoryStream(glbBytes, writable: true))
            using (var output = new BinaryWriter(memory))
            {
                output.Write(0x46546C67u);
                output.Write(2u);
                output.Write((uint)totalLength);
                output.Write((uint)(jsonBytes.Length + jsonPadding));
                output.Write(0x4E4F534Au);
                output.Write(jsonBytes);
                for (int i = 0; i < jsonPadding; i++)
                    output.Write((byte)32);
                output.Write((uint)binLength);
                output.Write(0x004E4942u);
                output.Write(buffer, 0, buffer.Length);
                int written = buffer.Length;
                for (int i = 0; i < resolvedBlobs.Length; i++)
                {
                    int alignPad = (4 - written % 4) % 4;
                    for (int p = 0; p < alignPad; p++) output.Write((byte)0);
                    written += alignPad;
                    var pngBytes = resolvedBlobs[i];
                    output.Write(pngBytes, 0, pngBytes.Length);
                    written += pngBytes.Length;
                }
                for (int p = 0; p < tailPad; p++) output.Write((byte)0);
            }
            return new GlbBuildResult { Bytes = glbBytes, Json = json };
        }
    }

    internal sealed class GlbBuilder : IDisposable
    {
        public readonly JObject Json =
            new JObject { ["asset"] = new JObject { ["version"] = "2.0",
                                                    ["generator"] = "Avatar Transmute " + AvatarTransmuteApi.PackageVersion },
                          ["scene"] = 0,
                          ["scenes"] = new JArray(new JObject { ["nodes"] = new JArray(0) }) };
        public readonly JArray Nodes = new JArray(), Meshes = new JArray(),
                               Materials = new JArray(), Skins = new JArray();
        private readonly JArray views = new JArray(), accessors = new JArray(),
                                images = new JArray(), textures = new JArray(),
                                samplers = new JArray();
        private readonly Dictionary<string, int> textureCache = new Dictionary<string, int>();
        private readonly List<(int viewIndex, System.Threading.Tasks.Task<byte[]> task)> deferredBlobs =
            new List<(int viewIndex, System.Threading.Tasks.Task<byte[]> task)>();
        private readonly MemoryStream stream = new MemoryStream();
        private readonly BinaryWriter writer;
        public GlbBuilder()
        {
            writer = new BinaryWriter(stream);
        }
        private void Align()
        {
            while (stream.Position % 4 != 0)
                writer.Write((byte)0);
        }
        public int Blob(byte[] bytes, int? target = null)
        {
            Align();
            int offset = checked((int)stream.Position);
            writer.Write(bytes);
            var view = new JObject { ["buffer"] = 0, ["byteOffset"] = offset,
                                     ["byteLength"] = bytes.Length };
            if (target.HasValue) view["target"] = target.Value;
            views.Add(view);
            return views.Count - 1;
        }
        public int Floats(float[] values, int components, string type, bool bounds = false)
        {
            if (values == null || values.Length == 0 || components <= 0 || values.Length % components != 0)
                throw new InvalidDataException("Accessorの要素数が不正です。");
            for (int i = 0; i < values.Length; i++)
            {
                float value = values[i];
                if (float.IsNaN(value) || float.IsInfinity(value))
                    throw new InvalidDataException("Non-finite mesh data.");
            }
            byte[] bytes = new byte[values.Length * sizeof(float)];
            if (BitConverter.IsLittleEndian)
            {
                Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            }
            else
            {
                using (var memory = new MemoryStream(bytes)) using (var w = new BinaryWriter(memory))
                    for (int i = 0; i < values.Length; i++) w.Write(values[i]);
            }
            var a =
                new JObject { ["bufferView"] = Blob(bytes, type == "MAT4" ? (int?)null : 34962), ["componentType"] = 5126,
                              ["count"] = values.Length / components, ["type"] = type };
            if (bounds)
            {
                var min = new JArray();
                var max = new JArray();
                for (int c = 0; c < components; c++)
                {
                    float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                    for (int i = c; i < values.Length; i += components)
                    {
                        lo = Math.Min(lo, values[i]);
                        hi = Math.Max(hi, values[i]);
                    }
                    min.Add(lo);
                    max.Add(hi);
                }
                a["min"] = min;
                a["max"] = max;
            }
            accessors.Add(a);
            return accessors.Count - 1;
        }
        public int Indices(int[] values, bool joints = false)
        {
            byte[] bytes;
            if (joints)
            {
                var shorts = new ushort[values.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    int value = values[i];
                    if (value < 0) throw new InvalidDataException("Negative index.");
                    shorts[i] = checked((ushort)value);
                }
                bytes = new byte[shorts.Length * sizeof(ushort)];
                if (BitConverter.IsLittleEndian)
                {
                    Buffer.BlockCopy(shorts, 0, bytes, 0, bytes.Length);
                }
                else
                {
                    using (var memory = new MemoryStream(bytes)) using (var w = new BinaryWriter(memory))
                        for (int i = 0; i < shorts.Length; i++) w.Write(shorts[i]);
                }
            }
            else
            {
                var uints = new uint[values.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    int value = values[i];
                    if (value < 0) throw new InvalidDataException("Negative index.");
                    uints[i] = (uint)value;
                }
                bytes = new byte[uints.Length * sizeof(uint)];
                if (BitConverter.IsLittleEndian)
                {
                    Buffer.BlockCopy(uints, 0, bytes, 0, bytes.Length);
                }
                else
                {
                    using (var memory = new MemoryStream(bytes)) using (var w = new BinaryWriter(memory))
                        for (int i = 0; i < uints.Length; i++) w.Write(uints[i]);
                }
            }
            accessors.Add(new JObject { ["bufferView"] = Blob(bytes, joints ? 34962 : 34963),
                                        ["componentType"] = joints ? 5123 : 5125,
                                        ["count"] = values.Length / (joints ? 4 : 1),
                                        ["type"] = joints ? "VEC4" : "SCALAR" });
            return accessors.Count - 1;
        }
        private static (ulong h1, ulong h2) HashBytes128(byte[] data)
        {
            unchecked
            {
                ulong h1 = 14695981039346656037UL;
                ulong h2 = 0x9E3779B97F4A7C15UL ^ (ulong)data.Length;
                const ulong p1 = 1099511628211UL;
                const ulong p2 = 0xBF58476D1CE4E5B9UL;
                var span64 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(data.AsSpan());
                for (int i = 0; i < span64.Length; i++)
                {
                    ulong v = span64[i];
                    h1 = (h1 ^ v) * p1;
                    h2 = ((h2 + v) * p2) ^ (h2 >> 27);
                }
                int tailStart = span64.Length * 8;
                for (int i = tailStart; i < data.Length; i++)
                {
                    ulong v = data[i];
                    h1 = (h1 ^ v) * p1;
                    h2 = ((h2 + v) * p2) ^ (h2 >> 27);
                }
                h2 ^= h2 >> 31;
                h2 *= 0x94D049BB133111EBUL;
                h2 ^= h2 >> 31;
                return (h1, h2);
            }
        }

        public int Texture(byte[] png, int wrapS, int wrapT, int filter)
        {
            if (MaterialTiming.TryGetDeferredPng(png, out ulong dh1, out ulong dh2, out int dw, out int dh, out var task))
            {
                string dkey = "D:" + dh1.ToString("X16") + dh2.ToString("X16") + ":" + dw + "x" + dh + ":" + wrapS + ":" + wrapT + ":" + filter;
                if (textureCache.TryGetValue(dkey, out int dcached)) return dcached;
                textureCache[dkey] = textures.Count;
                int viewIndex = views.Count;
                views.Add(new JObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = 0 });
                deferredBlobs.Add((viewIndex, task));
                images.Add(new JObject { ["bufferView"] = viewIndex, ["mimeType"] = "image/png" });
                samplers.Add(new JObject { ["magFilter"] = filter, ["minFilter"] = filter,
                                           ["wrapS"] = wrapS, ["wrapT"] = wrapT });
                textures.Add(new JObject { ["source"] = images.Count - 1, ["sampler"] = samplers.Count - 1 });
                return textures.Count - 1;
            }
            var (h1, h2) = HashBytes128(png);
            string key = "P:" + h1.ToString("X16") + h2.ToString("X16") + ":" + png.Length + ":" + wrapS + ":" + wrapT + ":" + filter;
            if (textureCache.TryGetValue(key, out int cached)) return cached;
            textureCache[key] = textures.Count;
            images.Add(new JObject { ["bufferView"] = Blob(png), ["mimeType"] = "image/png" });
            samplers.Add(new JObject { ["magFilter"] = filter, ["minFilter"] = filter,
                                       ["wrapS"] = wrapS, ["wrapT"] = wrapT });
            textures.Add(
                new JObject { ["source"] = images.Count - 1, ["sampler"] = samplers.Count - 1 });
            return textures.Count - 1;
        }
        internal int ReplaceFloats(int index, float[] values, bool bounds = false)
        {
            var a=(JObject)accessors[index];var v=(JObject)views[(int)a["bufferView"]];
            if((int)a["componentType"]!=5126 || values.Length*4!=(int)v["byteLength"])
                throw new InvalidDataException("Unexpected normalization buffer layout.");
            long end=stream.Position; stream.Position=(int?)v["byteOffset"] ?? 0;
            foreach(float value in values) { if(float.IsNaN(value)||float.IsInfinity(value)) throw new InvalidDataException("Non-finite normalized value.");writer.Write(value); }
            stream.Position=end;
            if(bounds) { var lo=new JArray();var hi=new JArray();for(int c=0;c<3;c++){float min=float.PositiveInfinity,max=float.NegativeInfinity;for(int i=c;i<values.Length;i+=3){min=Math.Min(min,values[i]);max=Math.Max(max,values[i]);}lo.Add(min);hi.Add(max);}a["min"]=lo;a["max"]=hi; }
            return index;
        }
        internal int AccessorCount(int index) => (int)accessors[index]["count"];

        internal float[] ReadValues(int index, int width)
        {
            var a = (JObject)accessors[index]; var v = (JObject)views[(int)a["bufferView"]];
            int component = (int)a["componentType"], size = component == 5123 ? 2 : 4;
            int count = (int)a["count"], start = (int?)v["byteOffset"] ?? 0;
            start += (int?)a["byteOffset"] ?? 0;
            int stride = (int?)v["byteStride"] ?? width * size;
            var data = stream.GetBuffer().AsSpan(0, checked((int)stream.Length));
            var result = new float[count * width];
            for (int i=0;i<count;i++) for(int c=0;c<width;c++)
            {
                int at=start+i*stride+c*size;
                result[i*width+c] = component == 5126 ? BitConverter.ToSingle(data.Slice(at, 4)) :
                    component == 5123 ? BitConverter.ToUInt16(data.Slice(at, 2)) : throw new InvalidDataException("Unsupported normalization accessor.");
            }
            return result;
        }
        internal GlbBuildSnapshot CreateSnapshot()
        {
            Json["nodes"] = Nodes;
            Json["meshes"] = Meshes;
            Json["materials"] = Materials;
            if (Skins.Count > 0)
                Json["skins"] = Skins;
            Json["bufferViews"] = views;
            Json["accessors"] = accessors;
            Json["buffers"] = new JArray(new JObject { ["byteLength"] = 0 });
            if (images.Count > 0)
            {
                Json["images"] = images;
                Json["textures"] = textures;
                Json["samplers"] = samplers;
            }
            var snapshotJson = (JObject)Json.DeepClone();
            var snapshotBuffer = stream.ToArray();
            var snapshotDeferred = new List<(int viewIndex, Task<byte[]> task)>(deferredBlobs);
            deferredBlobs.Clear();
            return new GlbBuildSnapshot(snapshotJson, snapshotBuffer, snapshotDeferred);
        }

        public byte[] Build()
        {
            var snapshot = CreateSnapshot();
            GlbBuildResult result;
            if (snapshot.HasDeferredBlobs)
            {
                using (MaterialTiming.Measure("pngEncode"))
                    result = snapshot.Build();
            }
            else
            {
                result = snapshot.Build();
            }
            var builtViews = (JArray)result.Json["bufferViews"];
            for (int i = 0; i < views.Count && i < builtViews.Count; i++)
            {
                views[i]["byteOffset"] = builtViews[i]["byteOffset"];
                views[i]["byteLength"] = builtViews[i]["byteLength"];
            }
            Json["buffers"] = result.Json["buffers"].DeepClone();
            return result.Bytes;
        }
        public void Dispose()
        {
            writer.Dispose();
            stream.Dispose();
        }
    }
}
