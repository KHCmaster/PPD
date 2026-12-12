using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace PPDPlacement
{
    /// <summary>
    /// safetensors 形式のファイルを読む（先頭 8 バイトがヘッダーの長さ、続いて JSON のヘッダー、残りがテンソルのデータ）。
    /// 必要なテンソルだけをファイルから直接配列に読み込む。
    /// </summary>
    public sealed class SafeTensorsReader : IDisposable
    {
        public sealed class TensorInfo
        {
            public string Name { get; init; }
            public string DType { get; init; }
            public long[] Shape { get; init; }
            public long Begin { get; init; }
            public long End { get; init; }

            public long Count
            {
                get
                {
                    long n = 1;
                    foreach (var d in Shape) n *= d;
                    return n;
                }
            }
        }

        readonly SafeFileHandle handle;
        readonly long dataStart;
        readonly Dictionary<string, TensorInfo> tensors = [];
        readonly Dictionary<string, string> metadata = [];

        public IReadOnlyDictionary<string, TensorInfo> Tensors => tensors;
        public IReadOnlyDictionary<string, string> Metadata => metadata;
        public string Path { get; }

        public SafeTensorsReader(string path)
        {
            Path = path;
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                Span<byte> lenBytes = stackalloc byte[8];
                ReadExactly(lenBytes, 0);
                long headerLen = BitConverter.ToInt64(lenBytes);
                long fileLen = RandomAccess.GetLength(handle);
                if (headerLen <= 0 || headerLen > 100_000_000 || 8 + headerLen > fileLen)
                {
                    throw new InvalidDataException($"{path} is not a safetensors file");
                }
                var header = new byte[headerLen];
                ReadExactly(header, 8);
                dataStart = 8 + headerLen;
                using var doc = JsonDocument.Parse(header);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Name == "__metadata__")
                    {
                        foreach (var m in prop.Value.EnumerateObject())
                        {
                            metadata[m.Name] = m.Value.GetString();
                        }
                        continue;
                    }
                    var shape = new List<long>();
                    foreach (var d in prop.Value.GetProperty("shape").EnumerateArray()) shape.Add(d.GetInt64());
                    var offsets = prop.Value.GetProperty("data_offsets");
                    var info = new TensorInfo
                    {
                        Name = prop.Name,
                        DType = prop.Value.GetProperty("dtype").GetString(),
                        Shape = shape.ToArray(),
                        Begin = offsets[0].GetInt64(),
                        End = offsets[1].GetInt64(),
                    };
                    if (info.Begin < 0 || info.End < info.Begin || dataStart + info.End > fileLen
                        || info.End - info.Begin != info.Count * ElementSize(info.DType))
                    {
                        throw new InvalidDataException($"{path}: tensor {info.Name} has an invalid size");
                    }
                    tensors[info.Name] = info;
                }
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        public bool Contains(string name) => tensors.ContainsKey(name);

        public TensorInfo Info(string name)
        {
            if (!tensors.TryGetValue(name, out var info))
            {
                throw new KeyNotFoundException($"{Path}: tensor {name} not found");
            }
            return info;
        }

        static int ElementSize(string dtype) => dtype switch
        {
            "F64" or "I64" or "U64" => 8,
            "F32" or "I32" or "U32" => 4,
            "F16" or "BF16" or "I16" or "U16" => 2,
            "I8" or "U8" or "BOOL" => 1,
            _ => throw new InvalidDataException($"unsupported dtype {dtype}"),
        };

        void ReadExactly(Span<byte> dst, long offset)
        {
            while (dst.Length > 0)
            {
                int n = RandomAccess.Read(handle, dst, offset);
                if (n <= 0) throw new EndOfStreamException(Path);
                dst = dst.Slice(n);
                offset += n;
            }
        }

        void ReadRaw<T>(TensorInfo info, Span<T> dst) where T : unmanaged
        {
            ReadExactly(MemoryMarshal.AsBytes(dst), dataStart + info.Begin);
        }

        /// <summary>浮動小数点のテンソルを float の配列で返す（F32 / F16 / BF16 / F64 に対応）。</summary>
        public float[] ReadFloat(string name)
        {
            var info = Info(name);
            var n = checked((int)info.Count);
            var result = new float[n];
            switch (info.DType)
            {
                case "F32":
                    ReadRaw<float>(info, result);
                    break;
                case "F16":
                    {
                        var tmp = new Half[n];
                        ReadRaw<Half>(info, tmp);
                        for (int i = 0; i < n; i++) result[i] = (float)tmp[i];
                        break;
                    }
                case "BF16":
                    {
                        var tmp = new ushort[n];
                        ReadRaw<ushort>(info, tmp);
                        for (int i = 0; i < n; i++) result[i] = BitConverter.Int32BitsToSingle(tmp[i] << 16);
                        break;
                    }
                case "F64":
                    {
                        var tmp = new double[n];
                        ReadRaw<double>(info, tmp);
                        for (int i = 0; i < n; i++) result[i] = (float)tmp[i];
                        break;
                    }
                default:
                    throw new InvalidDataException($"{Path}: tensor {name} is {info.DType}, not a float tensor");
            }
            return result;
        }

        public double[] ReadDouble(string name)
        {
            var info = Info(name);
            if (info.DType != "F64") return Array.ConvertAll(ReadFloat(name), v => (double)v);
            var result = new double[checked((int)info.Count)];
            ReadRaw<double>(info, result);
            return result;
        }

        public sbyte[] ReadInt8(string name)
        {
            var info = Info(name);
            if (info.DType != "I8") throw new InvalidDataException($"{Path}: tensor {name} is {info.DType}, not I8");
            var result = new sbyte[checked((int)info.Count)];
            ReadRaw<sbyte>(info, result);
            return result;
        }

        public long[] ReadInt64(string name)
        {
            var info = Info(name);
            var n = checked((int)info.Count);
            var result = new long[n];
            switch (info.DType)
            {
                case "I64":
                    ReadRaw<long>(info, result);
                    break;
                case "I32":
                    {
                        var tmp = new int[n];
                        ReadRaw<int>(info, tmp);
                        for (int i = 0; i < n; i++) result[i] = tmp[i];
                        break;
                    }
                default:
                    throw new InvalidDataException($"{Path}: tensor {name} is {info.DType}, not an integer tensor");
            }
            return result;
        }

        public void Dispose() => handle.Dispose();
    }
}
