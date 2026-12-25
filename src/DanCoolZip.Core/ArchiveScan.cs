using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DanCoolZip.Core;

public sealed record ScanResult(int FilesScanned, string? BlockedPath = null, bool BlockedByPolicy = false);

public static partial class ArchiveEngine
{
    public static ScanResult Scan(ArchiveIndex archive, string? password = null, IProgress<ArchiveProgress>? progress = null,
        CancellationToken token = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Archive scanning requires Windows.");
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(archive.FilePath);
        EnsureUnchanged(archive);
        using var reader = Reader(archive, password);
        if (reader != null) CheckHeader(reader);
        using var scanner = new WindowsScanner();
        var entries = archive.Items.Where(i => !i.IsFolder && i.Size > 0).ToList();
        int count = 0;
        foreach (var item in entries)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(new(item.Path, (int)(count * 100L / entries.Count)));
            scanner.Begin(item.Path);
            ReadEntry(archive, password, reader, item, scanner, token);
            scanner.Flush();
            count++;
            if (scanner.Detection is int result) return new(count, item.Path, IsPolicyBlock(result));
        }
        token.ThrowIfCancellationRequested();
        EnsureUnchanged(archive);
        return new(count);
    }

    internal static bool IsPolicyBlock(int code) => code is >= 0x4000 and <= 0x4fff;
    internal static bool IsBlocked(int code) => IsPolicyBlock(code) || code >= 0x8000;

    // One AMSI session per entry lets the provider correlate chunks of a large file.
    private sealed class WindowsScanner : Stream
    {
        private readonly byte[] buffer = new byte[8 * 1024 * 1024];
        private IntPtr context, session;
        private int used;
        private string name = "";
        internal int? Detection { get; private set; }

        internal WindowsScanner()
        {
            Check(AmsiInitialize("DanCoolZip", out context));
        }

        internal void Begin(string file)
        {
            if (session != IntPtr.Zero) AmsiCloseSession(context, session);
            session = IntPtr.Zero;
            name = file;
            Check(AmsiOpenSession(context, out session));
        }

        private static void Check(int status)
        {
            if (status != 0)
                throw new InvalidOperationException($"Windows could not complete this scan (0x{status:X8}). Check that an AMSI antivirus provider is active.");
        }

        public override void Write(byte[] source, int offset, int count)
        {
            while (count > 0 && Detection == null)
            {
                int length = Math.Min(count, buffer.Length - used);
                Buffer.BlockCopy(source, offset, buffer, used, length);
                used += length;
                offset += length;
                count -= length;
                if (used == buffer.Length) Flush();
            }
        }

        public override void Flush()
        {
            if (used == 0) return;
            Check(AmsiScanBuffer(context, buffer, (uint)used, name, session, out int result));
            if (IsBlocked(result)) Detection = result;
            used = 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (session != IntPtr.Zero) AmsiCloseSession(context, session);
            if (context != IntPtr.Zero) AmsiUninitialize(context);
            context = session = IntPtr.Zero;
            CryptographicOperations.ZeroMemory(buffer);
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("amsi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int AmsiInitialize(string appName, out IntPtr context);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("amsi.dll", ExactSpelling = true)]
        static extern void AmsiUninitialize(IntPtr context);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("amsi.dll", ExactSpelling = true)]
        static extern int AmsiOpenSession(IntPtr context, out IntPtr session);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("amsi.dll", ExactSpelling = true)]
        static extern void AmsiCloseSession(IntPtr context, IntPtr session);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("amsi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int AmsiScanBuffer(IntPtr context, [In] byte[] buffer, uint length, string name, IntPtr session, out int result);
    }
}
