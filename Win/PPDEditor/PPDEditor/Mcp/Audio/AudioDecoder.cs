using DirectShow;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PPDEditor.Mcp.Audio
{
    /// <summary>
    /// 曲の音を、解析のためにモノラルの float にします（TargetRate に近くなるように間引く）。
    /// </summary>
    /// <remarks>
    /// WAV はそのまま読む。ほかの形式（動画を含む）は、ゲームと同じ LAV Filters で DirectShow のグラフを作り、時計を外して最後まで流す。
    /// </remarks>
    internal static class AudioDecoder
    {
        /// <summary>
        /// 解析する長さの上限（秒）です。
        /// </summary>
        public const double MaxSeconds = 30 * 60;

        /// <summary>
        /// 音を読みます。
        /// </summary>
        /// <returns>モノラルの音と、そのサンプリング周波数。</returns>
        public static (float[] Samples, int Rate) Decode(string path, CancellationToken cancellationToken)
        {
            if (string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(path);
                var wave = TryReadWave(stream);
                if (wave != null)
                {
                    return wave.Value;
                }
            }
            return DecodeWithDirectShow(path, cancellationToken);
        }

        /// <summary>
        /// 間引く数です（サンプリング周波数を TargetRate に近くする）。
        /// </summary>
        public static int DecimationFactor(int rate)
        {
            return Math.Max(1, (int)Math.Round((double)rate / AudioAnalyzer.TargetRate));
        }

        #region WAV

        /// <summary>
        /// PCM（8、16、24、32 ビット）と float の WAV を読みます。読めない形式なら null です。
        /// </summary>
        public static (float[] Samples, int Rate)? TryReadWave(Stream stream)
        {
            using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, true);
            if (stream.Length < 12 || ChunkId(reader) != "RIFF")
            {
                return null;
            }
            reader.ReadInt32();
            if (ChunkId(reader) != "WAVE")
            {
                return null;
            }
            int format = 0, channels = 0, rate = 0, bits = 0;
            while (stream.Position + 8 <= stream.Length)
            {
                var id = ChunkId(reader);
                var size = reader.ReadUInt32();
                var next = stream.Position + size + (size & 1);
                if (id == "fmt ")
                {
                    format = reader.ReadUInt16();
                    channels = reader.ReadUInt16();
                    rate = reader.ReadInt32();
                    reader.ReadInt32();
                    reader.ReadUInt16();
                    bits = reader.ReadUInt16();
                    if (format == 0xFFFE && size >= 40)
                    {
                        reader.ReadUInt16();
                        reader.ReadUInt16();
                        reader.ReadUInt32();
                        // SubFormat の最初の 2 バイトが形式（1 = PCM、3 = float）
                        format = reader.ReadUInt16();
                    }
                }
                else if (id == "data")
                {
                    if (channels <= 0 || rate <= 0 || !IsSupported(format, bits))
                    {
                        return null;
                    }
                    var length = (int)Math.Min(size, stream.Length - stream.Position);
                    var converter = new PcmConverter(format == 3, bits, channels, rate);
                    var buffer = new byte[Math.Min(length, 1 << 20)];
                    var remaining = length;
                    while (remaining > 0)
                    {
                        var read = stream.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                        if (read <= 0)
                        {
                            break;
                        }
                        converter.Add(buffer, read);
                        remaining -= read;
                    }
                    return (converter.ToArray(), converter.Rate);
                }
                if (next > stream.Length)
                {
                    break;
                }
                stream.Position = next;
            }
            return null;
        }

        private static string ChunkId(BinaryReader reader)
        {
            return System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));
        }

        private static bool IsSupported(int format, int bits)
        {
            return (format == 1 && bits is 8 or 16 or 24 or 32) || (format == 3 && bits == 32);
        }

        #endregion

        #region DirectShow

        [ComImport, Guid("B98D13E7-55DB-4385-A33D-09FD1BA26338")]
        private class LavSplitterSource
        {
        }

        [ComImport, Guid("E8E73B6B-4CB3-44A4-BE99-4F7BCB96E491")]
        private class LavAudioDecoder
        {
        }

        [ComImport, Guid("C1F400A4-3F08-11D3-9F0B-006008039E37")]
        private class NullRenderer
        {
        }

        // VFW_E_WRONG_STATE / E_ABORT（WaitForCompletion がまだ終わっていないとき）
        const int Timeout = unchecked((int)0x80004004);

        private static (float[] Samples, int Rate) DecodeWithDirectShow(string path, CancellationToken cancellationToken)
        {
            var created = new List<object>();
            T Create<T>(Func<object> factory)
            {
                var value = factory();
                created.Add(value);
                return (T)value;
            }
            try
            {
                IFilterGraph2 graph;
                IBaseFilter splitter, decoder, grabberFilter, renderer;
                try
                {
                    graph = Create<IFilterGraph2>(() => new FilterGraph());
                    splitter = Create<IBaseFilter>(() => new LavSplitterSource());
                    decoder = Create<IBaseFilter>(() => new LavAudioDecoder());
                    grabberFilter = Create<IBaseFilter>(() => new SampleGrabber());
                    renderer = Create<IBaseFilter>(() => new NullRenderer());
                }
                catch (COMException e)
                {
                    throw new AudioDecodeException(e.Message, true);
                }
                Check(((IFileSourceFilter)splitter).Load(path, null));
                Check(graph.AddFilter(splitter, "LAV Splitter Source"));
                Check(graph.AddFilter(decoder, "LAV Audio Decoder"));
                Check(graph.AddFilter(grabberFilter, "Sample Grabber"));
                Check(graph.AddFilter(renderer, "Null Renderer"));
                var grabber = (ISampleGrabber)grabberFilter;
                var wanted = new AMMediaType { majorType = MediaType.Audio };
                Check(grabber.SetMediaType(wanted));
                DsUtils.FreeAMMediaType(wanted);

                var decoderInput = Pin(decoder, PinDirection.Input);
                var connected = false;
                foreach (var output in Pins(splitter, PinDirection.Output))
                {
                    if (!connected && graph.Connect(output, decoderInput) >= 0)
                    {
                        connected = true;
                    }
                }
                if (!connected)
                {
                    throw new AudioDecodeException("no audio stream", false);
                }
                Check(graph.Connect(Pin(decoder, PinDirection.Output), Pin(grabberFilter, PinDirection.Input)));
                Check(graph.Connect(Pin(grabberFilter, PinDirection.Output), Pin(renderer, PinDirection.Input)));

                var mediaType = new AMMediaType();
                Check(grabber.GetConnectedMediaType(mediaType));
                var (isFloat, bits, channels, rate) = ReadFormat(mediaType);
                DsUtils.FreeAMMediaType(mediaType);
                if (channels <= 0 || rate <= 0 || !IsSupported(isFloat ? 3 : 1, bits))
                {
                    throw new AudioDecodeException($"unsupported format: {(isFloat ? "float" : "pcm")} {bits} bit, {channels} ch, {rate} Hz", false);
                }
                var callback = new GrabberCallback(new PcmConverter(isFloat, bits, channels, rate));
                Check(grabber.SetBufferSamples(false));
                Check(grabber.SetOneShot(false));
                Check(grabber.SetCallback(callback, 1));

                // 時計を外すと、再生の速さではなく、できるだけ速く流れる
                Check(((IMediaFilter)graph).SetSyncSource(null));
                var control = (IMediaControl)graph;
                var events = (IMediaEvent)graph;
                Check(control.Run());
                try
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var hr = events.WaitForCompletion(200, out _);
                        if (hr != Timeout)
                        {
                            Check(hr);
                            break;
                        }
                        if (callback.Converter.Seconds > MaxSeconds)
                        {
                            break;
                        }
                    }
                }
                finally
                {
                    control.Stop();
                }
                callback.Error?.Throw();
                return (callback.Converter.ToArray(), callback.Converter.Rate);
            }
            finally
            {
                for (int i = created.Count - 1; i >= 0; i--)
                {
                    Marshal.ReleaseComObject(created[i]);
                }
            }
        }

        private static void Check(int hr)
        {
            if (hr < 0)
            {
                throw new AudioDecodeException($"DirectShow error 0x{hr:X8}", false);
            }
        }

        private static (bool IsFloat, int Bits, int Channels, int Rate) ReadFormat(AMMediaType mediaType)
        {
            WaveFormatEx format = mediaType;
            if (format == null)
            {
                return (false, 0, 0, 0);
            }
            var isFloat = format.wFormatTag == 3;
            if (format.wFormatTag == 0xFFFE && mediaType.formatSize >= Marshal.SizeOf<WaveFormatExtensible>())
            {
                var extensible = Marshal.PtrToStructure<WaveFormatExtensible>(mediaType.formatPtr);
                isFloat = extensible.SubFormat == MediaSubType.IEEE_FLOAT;
                if (!isFloat && extensible.SubFormat != MediaSubType.PCM)
                {
                    return (false, 0, 0, 0);
                }
            }
            else if (format.wFormatTag != 1 && !isFloat)
            {
                return (false, 0, 0, 0);
            }
            return (isFloat, format.wBitsPerSample, format.nChannels, format.nSamplesPerSec);
        }

        private static IEnumerable<IPin> Pins(IBaseFilter filter, PinDirection direction)
        {
            Check(filter.EnumPins(out var enumerator));
            var pins = new IPin[1];
            while (enumerator.Next(1, pins, IntPtr.Zero) == 0 && pins[0] != null)
            {
                pins[0].QueryDirection(out var pinDirection);
                if (pinDirection == direction)
                {
                    yield return pins[0];
                }
            }
        }

        private static IPin Pin(IBaseFilter filter, PinDirection direction)
        {
            foreach (var pin in Pins(filter, direction))
            {
                return pin;
            }
            throw new AudioDecodeException("pin not found", false);
        }

        /// <summary>
        /// Sample Grabber から音を受け取ります（DirectShow のスレッドから呼ばれる）。
        /// </summary>
        private sealed class GrabberCallback(PcmConverter converter) : ISampleGrabberCB
        {
            byte[] buffer = [];
            bool started;

            public PcmConverter Converter
            {
                get { return converter; }
            }

            public System.Runtime.ExceptionServices.ExceptionDispatchInfo Error { get; private set; }

            public int SampleCB(double sampleTime, IntPtr sample)
            {
                return 0;
            }

            public int BufferCB(double sampleTime, IntPtr data, int length)
            {
                try
                {
                    if (!started)
                    {
                        // 最初の音が 0 秒から始まらない形式（前に無音を置くなど）に合わせる
                        started = true;
                        converter.StartAt(sampleTime);
                    }
                    if (buffer.Length < length)
                    {
                        buffer = new byte[length];
                    }
                    Marshal.Copy(data, buffer, 0, length);
                    converter.Add(buffer, length);
                }
                catch (Exception e)
                {
                    Error ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
                }
                return 0;
            }
        }

        #endregion

        /// <summary>
        /// PCM のバイト列を、モノラルにして間引きます。
        /// </summary>
        internal sealed class PcmConverter(bool isFloat, int bits, int channels, int rate)
        {
            readonly int factor = DecimationFactor(rate);
            readonly List<float> samples = [];
            readonly byte[] pending = new byte[bits / 8 * channels];
            int pendingLength;
            double sum;
            int summed;
            int skip;

            public int Rate
            {
                get { return rate / factor; }
            }

            public double Seconds
            {
                get { return (double)samples.Count / Rate; }
            }

            /// <summary>
            /// 最初の音の時間です。正なら前に無音を足し、負なら前を捨てます。
            /// </summary>
            public void StartAt(double seconds)
            {
                if (seconds > 0 && seconds < 10)
                {
                    samples.AddRange(new float[(int)Math.Round(seconds * Rate)]);
                }
                else if (seconds < 0)
                {
                    skip = (int)Math.Round(-seconds * rate);
                }
            }

            public void Add(byte[] data, int length)
            {
                var frameBytes = pending.Length;
                var offset = 0;
                // 前のバッファの途中のフレーム
                if (pendingLength > 0)
                {
                    var take = Math.Min(frameBytes - pendingLength, length);
                    Array.Copy(data, 0, pending, pendingLength, take);
                    pendingLength += take;
                    offset = take;
                    if (pendingLength < frameBytes)
                    {
                        return;
                    }
                    AddFrame(pending, 0);
                    pendingLength = 0;
                }
                for (; offset + frameBytes <= length; offset += frameBytes)
                {
                    AddFrame(data, offset);
                }
                if (offset < length)
                {
                    pendingLength = length - offset;
                    Array.Copy(data, offset, pending, 0, pendingLength);
                }
            }

            private void AddFrame(byte[] data, int offset)
            {
                if (skip > 0)
                {
                    skip--;
                    return;
                }
                double value = 0;
                var bytes = bits / 8;
                for (int c = 0; c < channels; c++)
                {
                    value += Read(data, offset + c * bytes);
                }
                sum += value / channels;
                summed++;
                if (summed == factor)
                {
                    samples.Add((float)(sum / factor));
                    sum = 0;
                    summed = 0;
                }
            }

            private double Read(byte[] data, int offset)
            {
                if (isFloat)
                {
                    return BitConverter.ToSingle(data, offset);
                }
                return bits switch
                {
                    8 => (data[offset] - 128) / 128.0,
                    16 => BitConverter.ToInt16(data, offset) / 32768.0,
                    24 => ((data[offset] | data[offset + 1] << 8 | (sbyte)data[offset + 2] << 16)) / 8388608.0,
                    _ => BitConverter.ToInt32(data, offset) / 2147483648.0,
                };
            }

            public float[] ToArray()
            {
                return [.. samples];
            }
        }
    }

    /// <summary>
    /// 音を読めなかったときの例外です。
    /// </summary>
    /// <param name="missingDecoder">LAV Filters がないなど、読むための部品がない。</param>
    internal sealed class AudioDecodeException(string message, bool missingDecoder) : Exception(message)
    {
        public bool MissingDecoder
        {
            get { return missingDecoder; }
        }
    }
}
