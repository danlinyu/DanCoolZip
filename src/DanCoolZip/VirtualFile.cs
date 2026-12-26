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

    internal static bool Drag(string name, byte[] bytes)
    {
        var data = Create(name, bytes);
        try
        {
            Marshal.ThrowExceptionForHR(SHDoDragDrop(0, data, 0, 1, out uint effect));
            return (effect & 1) != 0;
        }
        finally { Marshal.ReleaseComObject(data); }
    }

    internal static DataObject Create(string name, byte[] bytes)
    {
        if (name.Length is < 1 or > 255 || name != Path.GetFileName(name)) throw new ArgumentException("Choose a single file.");
        // FILEGROUPDESCRIPTORW contains the count followed by a FILEDESCRIPTORW.
        byte[] descriptor = new byte[4 + 592];
        BitConverter.GetBytes(1).CopyTo(descriptor, 0);
        BitConverter.GetBytes(0x80000044u).CopyTo(descriptor, 4); // Unicode, attributes and file size
        BitConverter.GetBytes((uint)FileAttributes.Normal).CopyTo(descriptor, 40);
        BitConverter.GetBytes(bytes.Length).CopyTo(descriptor, 72);
        Encoding.Unicode.GetBytes(name, descriptor.AsSpan(76));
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
            Add(data, "FileContents", 0, TYMED.TYMED_ISTREAM, SHCreateMemStream(bytes, (uint)bytes.Length));
            return data;
        }
        catch { Marshal.ReleaseComObject(data); throw; }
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
