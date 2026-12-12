using PPDPlacement;
using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace PPDEditor.Models
{
    /// <summary>
    /// 自動配置のモデル（学習済みの重み）のファイルです。初めて使うときに公式サイトからダウンロードして、アプリのフォルダーの placement に置きます。
    /// </summary>
    /// <remarks>
    /// 手元のファイルは大きさと SHA-256 で確かめる。モデルを新しくするときは、サイトの新しいフォルダー（v16 など）にファイルを置いて、
    /// <see cref="Default"/> の URL、大きさ、SHA-256、版を変える。エディターを新しくすると、手元の古いモデルは SHA-256 が合わなくなるので、ダウンロードし直す。
    /// 古いエディターは古い URL からダウンロードするので、サイトの古いファイルは消さない。
    /// </remarks>
    public sealed class PlacementModelFile(string path, Uri uri, long size, string sha256, string version = "")
    {
        /// <summary>
        /// 配っているモデルです（int8 の重み。v17：フレーズ参照と、生成のときの補正をファイルのメタデータに入れたもの）。
        /// </summary>
        public static PlacementModelFile Default { get; } = new(
            System.IO.Path.Combine(Utility.AppDir, "placement", "placement_v3.safetensors"),
            new Uri("https://projectdxxx.me/placement/v17/placement_v3.safetensors"),
            54120164,
            "7dd66d3866a832bc819fe58ba9c6960fec89974342999aef1b5797c2c54713e3",
            "v17");

        static readonly HttpClient client = new(new HttpClientHandler { UseCookies = false })
        {
            // 大きなファイルなので、時間では打ち切らない（取り消しで止める）
            Timeout = Timeout.InfiniteTimeSpan
        };

        readonly Lock gate = new();
        // 確かめたファイル（大きさと更新日時が同じなら、もう一度は読まない）
        (long Length, DateTime LastWriteTime) verified = (-1, default);
        // 読み込んだモデル（エディターを閉じるまで持っておき、2 回目からはすぐに生成する）
        PlacementModel model;
        (long Length, DateTime LastWriteTime) loaded = (-1, default);

        /// <summary>
        /// 手元のファイルのパスです。
        /// </summary>
        public string Path { get; } = path;

        public Uri Uri { get; } = uri;

        /// <summary>
        /// ファイルの大きさ（バイト）です。
        /// </summary>
        public long Size { get; } = size;

        /// <summary>
        /// ファイルの SHA-256（16 進数の小文字）です。
        /// </summary>
        public string Sha256 { get; } = sha256;

        /// <summary>
        /// モデルの版です（自動配置で置いたマークの印 <see cref="AutoPlacementFlag"/> の値にする）。
        /// </summary>
        public string Version { get; } = version;

        /// <summary>
        /// ファイルの大きさ（MB）です。
        /// </summary>
        public double SizeInMegabytes
        {
            get { return Size / (1024.0 * 1024.0); }
        }

        /// <summary>
        /// 手元にファイルがあり、配っているものと同じかを確かめます（初めは全体を読んで SHA-256 を比べる）。
        /// </summary>
        public bool IsValid()
        {
            var info = new FileInfo(Path);
            if (!info.Exists || info.Length != Size)
            {
                return false;
            }
            var stamp = (info.Length, info.LastWriteTimeUtc);
            lock (gate)
            {
                if (verified == stamp)
                {
                    return true;
                }
            }
            string hash;
            using (var stream = File.OpenRead(Path))
            {
                hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            }
            if (hash != Sha256)
            {
                return false;
            }
            lock (gate)
            {
                verified = stamp;
            }
            return true;
        }

        /// <summary>
        /// ファイルをダウンロードします。一時ファイルに書いて、大きさと SHA-256 が合ったときだけ置き換えます。
        /// </summary>
        /// <param name="progress">終わった割合（0～1）。</param>
        /// <exception cref="InvalidDataException">ダウンロードしたファイルが配っているものと違うとき。</exception>
        public async Task DownloadAsync(IProgress<double> progress, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
            var temp = Path + ".download";
            try
            {
                using (var response = await client.GetAsync(Uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using var destination = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[81920];
                    long received = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        received += read;
                        if (received > Size)
                        {
                            throw new InvalidDataException(Utility.Language["APInvalidDownload"]);
                        }
                        await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, read);
                        progress?.Report((double)received / Size);
                    }
                    if (received != Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != Sha256)
                    {
                        throw new InvalidDataException(Utility.Language["APInvalidDownload"]);
                    }
                }
                File.Move(temp, Path, true);
                var info = new FileInfo(Path);
                lock (gate)
                {
                    verified = (info.Length, info.LastWriteTimeUtc);
                }
            }
            finally
            {
                // 失敗したときや取り消したときの書きかけのファイル
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        /// <summary>
        /// モデルを読み込みます。前に読み込んだときからファイルが変わっていなければ、同じものを返します。
        /// </summary>
        public PlacementModel Load()
        {
            var info = new FileInfo(Path);
            var stamp = (info.Length, info.LastWriteTimeUtc);
            lock (gate)
            {
                if (model == null || loaded != stamp)
                {
                    model = PlacementModel.Load(Path);
                    loaded = stamp;
                }
                return model;
            }
        }
    }
}
