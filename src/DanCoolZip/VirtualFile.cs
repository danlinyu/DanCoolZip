using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.ComponentModel;
using DataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DanCoolZip;

internal static class VirtualFile
{
    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateDataObject(nint folder, uint count, nint children, nint inner, in Guid iid, out DataObject data);
    [DllImport("shlwapi.dll")]
    private static extern nint SHCreateMemStream(byte[] bytes, uint length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClipboardFormat(string name);
    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("shell32.dll")]
    private static extern int SHDoDragDrop(nint window, DataObject data, nint source, uint allowed, out uint effect);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint memory);

    internal static bool Drag(IReadOnlyList<(string Name, byte[] Bytes)> files)
    {
        var data = Create(files);
        try
        {
            Marshal.ThrowExceptionForHR(SHDoDragDrop(0, data, 0, 1, out uint effect));
            return (effect & 1) != 0;
        }
        finally { ((VirtualData)data).Dispose(); }
    }

    internal static DataObject Create(IReadOnlyList<(string Name, byte[] Bytes)> files)
    {
        if (files.Count == 0 || files.Count > 4096) throw new ArgumentException("Choose files to drag.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] descriptor = new byte[checked(4 + 592 * files.Count)];
        BitConverter.GetBytes(files.Count).CopyTo(descriptor, 0);
        for (int i = 0; i < files.Count; i++)
        {
            var (name, bytes) = files[i];
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (name.Length is < 1 or > 255 || name is "." or ".." || name.EndsWith(' ') || name.EndsWith('.') ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\') ||
                stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3])) || !names.Add(name))
                throw new ArgumentException("Invalid or duplicate file name.");
            int offset = 4 + 592 * i;
            BitConverter.GetBytes(0x80000044u).CopyTo(descriptor, offset);
            BitConverter.GetBytes((uint)FileAttributes.Normal).CopyTo(descriptor, offset + 36);
            BitConverter.GetBytes(bytes.Length).CopyTo(descriptor, offset + 68);
            Encoding.Unicode.GetBytes(name, descriptor.AsSpan(offset + 72, 520));
        }
        SHCreateDataObject(0, 0, 0, 0, typeof(DataObject).GUID, out var data);
        try
        {
            nint group = GlobalAlloc(2, (nuint)descriptor.Length); // GMEM_MOVEABLE for OLE
            if (group == 0) throw new OutOfMemoryException();
            try
            {
                nint address = GlobalLock(group);
                if (address == 0) throw new Win32Exception();
                try { Marshal.Copy(descriptor, 0, address, descriptor.Length); }
                finally { GlobalUnlock(group); }
            }
            catch { GlobalFree(group); throw; }
            Add(data, "FileGroupDescriptorW", -1, TYMED.TYMED_HGLOBAL, group);
            Add(data, "FileContents", 0, TYMED.TYMED_ISTREAM, SHCreateMemStream(Array.Empty<byte>(), 0));
            return new VirtualData(data, files);
        }
        catch { Marshal.ReleaseComObject(data); throw; }
    }

    private sealed class VirtualData(DataObject inner, IReadOnlyList<(string Name, byte[] Bytes)> files) : DataObject, IDisposable
    {
        readonly short contents = (short)RegisterClipboardFormat("FileContents");
        public void Dispose() => Marshal.ReleaseComObject(inner);
        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            if (format.cfFormat != contents) { inner.GetData(ref format, out medium); return; }
            if (QueryGetData(ref format) != 0) throw new COMException("Invalid virtual file request", unchecked((int)0x80040064));
            var bytes = files[format.lindex].Bytes;
            nint stream = SHCreateMemStream(bytes, (uint)bytes.Length);
            if (stream == 0) throw new OutOfMemoryException();
            medium = new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = stream };
        }
        public int QueryGetData(ref FORMATETC f) => f.cfFormat == contents
            ? (f.lindex >= 0 && f.lindex < files.Count && (f.tymed & TYMED.TYMED_ISTREAM) != 0 ? 0 : unchecked((int)0x80040064))
            : inner.QueryGetData(ref f);
        public void GetDataHere(ref FORMATETC f, ref STGMEDIUM m)
        {
            if (f.cfFormat == contents) throw new COMException("Request a new file stream.", unchecked((int)0x80040069));
            inner.GetDataHere(ref f, ref m);
        }
        public int GetCanonicalFormatEtc(ref FORMATETC f, out FORMATETC o) => inner.GetCanonicalFormatEtc(ref f, out o);
        public void SetData(ref FORMATETC f, ref STGMEDIUM m, bool release) => inner.SetData(ref f, ref m, release);
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => inner.EnumFormatEtc(direction);
        public int DAdvise(ref FORMATETC f, ADVF flags, IAdviseSink sink, out int connection) => inner.DAdvise(ref f, flags, sink, out connection);
        public void DUnadvise(int connection) => inner.DUnadvise(connection);
        public int EnumDAdvise(out IEnumSTATDATA? e) => inner.EnumDAdvise(out e);
    }

    private static void Add(DataObject data, string name, int index, TYMED storage, nint value)
    {
        if (value == 0) throw new OutOfMemoryException();
        var medium = new STGMEDIUM { tymed = storage, unionmember = value };
        try
        {
            short id = (short)RegisterClipboardFormat(name);
            if (id == 0) throw new Win32Exception();
            var format = new FORMATETC { cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index, tymed = storage };
            data.SetData(ref format, ref medium, true);
        }
        catch { ReleaseStgMedium(ref medium); throw; }
    }
}
