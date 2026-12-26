using System.IO;
using System.IO.Compression;
using DanCoolZip.Core;
using System.Runtime.InteropServices;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace DanCoolZip.Smoke;

static partial class Program
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string name, nint context, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid bhid, in Guid iid, out IDropTarget drop);
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        void DragEnter(ComDataObject data, int key, long position, ref uint effect);
        void DragOver(int key, long position, ref uint effect);
        void DragLeave();
        void Drop(ComDataObject data, int key, long position, ref uint effect);
    }

    // Exercise the Windows folder drop target without moving the pointer or touching the clipboard.
    static void CheckVirtualFile(string root, byte[] bytes)
    {
        string name = "保存 — notes.txt";
        var folder = Directory.CreateDirectory(Path.Combine(root, "virtual-file"));
        SHCreateItemFromParsingName(folder.FullName, 0, typeof(IShellItem).GUID, out var item);
        var handler = new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5");
        item.BindToHandler(0, handler, typeof(IDropTarget).GUID, out var target);
        var expected = new (string Name, byte[] Bytes)[] { (name, bytes), ("空.txt", []), ("second.bin", [0, 1, 255]) };
        string zipPath = Path.Combine(root, "virtual-source.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var file in expected)
                using (var stream = zip.CreateEntry(file.Name).Open()) stream.Write(file.Bytes);
        using var archive = ArchiveEngine.Open(zipPath);
        var files = archive.Items.Select(entry => (entry.Path, ArchiveEngine.Preview(archive, entry.Id))).ToArray();
        var data = VirtualFile.Create(files);
        try
        {
            uint effect = 1;
            target.DragEnter(data, 1, 0, ref effect);
            if (effect != 1) { target.DragLeave(); throw new IOException("Windows refused the virtual file."); }
            target.Drop(data, 0, 0, ref effect);
            Check(effect == 1 && File.ReadAllBytes(Path.Combine(folder.FullName, name)).SequenceEqual(bytes) &&
                File.ReadAllBytes(Path.Combine(folder.FullName, "空.txt")).Length == 0 &&
                File.ReadAllBytes(Path.Combine(folder.FullName, "second.bin")).SequenceEqual(new byte[] { 0, 1, 255 }),
                "Windows folder accepts multiple virtual files with Unicode names and exact bytes");
        }
        finally
        {
            ((IDisposable)data).Dispose();
            Marshal.ReleaseComObject(target);
            Marshal.ReleaseComObject(item);
        }
    }
}
