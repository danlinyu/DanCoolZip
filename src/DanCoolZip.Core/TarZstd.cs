using System.Formats.Tar;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    private static void WriteTarZstd(string path, List<CreationEntry> entries, PackingLevel level,
        IProgress<ArchiveProgress>? progress, CancellationToken token, int? threads)
    {
        int compressionLevel = level switch
        {
            PackingLevel.Store => throw new ArgumentException("Choose TAR to store files without compression."),
            PackingLevel.Fast => 1,
            PackingLevel.Normal => 3,
            PackingLevel.Maximum => 19,
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072);
        using var compressor = new CompressionStream(output, compressionLevel, leaveOpen: true);
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_nbWorkers, threads ?? Math.Min(Environment.ProcessorCount, 8));
        compressor.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
        using var tar = new TarWriter(compressor, TarEntryFormat.Pax, leaveOpen: true);
        for (int index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[index];
            var name = entry.RelativePath.Replace('\\', '/');
            var attributes = File.GetAttributes(entry.Source);
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                ((attributes & FileAttributes.Directory) != 0) != entry.IsDirectory ||
                File.GetLastWriteTimeUtc(entry.Source) != entry.LastWriteTimeUtc)
                throw new IOException($"Input changed while creating the archive: {name}");
            var member = new PaxTarEntry(entry.IsDirectory ? TarEntryType.Directory : TarEntryType.RegularFile,
                name + (entry.IsDirectory ? "/" : ""))
            {
                ModificationTime = new DateTimeOffset(entry.LastWriteTimeUtc)
            };
            if (entry.IsDirectory)
            {
                tar.WriteEntry(member);
            }
            else
            {
                using var source = new FileStream(entry.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
                long size = source.Length;
                using var checkedSource = new TarInputStream(source, token);
                member.DataStream = checkedSource;
                tar.WriteEntry(member);
                if (source.Position != size || source.Length != size ||
                    File.GetLastWriteTimeUtc(entry.Source) != entry.LastWriteTimeUtc)
                    throw new IOException($"Input changed while creating the archive: {name}");
            }
            progress?.Report(new(name, (int)((index + 1) * 100L / entries.Count)));
        }
        token.ThrowIfCancellationRequested();
    }

    private sealed class TarInputStream(Stream source, CancellationToken token) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            return source.Read(buffer, offset, count);
        }
        public override int Read(Span<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            return source.Read(buffer);
        }
        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
