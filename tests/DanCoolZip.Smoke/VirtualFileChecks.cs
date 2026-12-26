using System.IO;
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
        var data = VirtualFile.Create(name, bytes);
        try
        {
            uint effect = 1;
            target.DragEnter(data, 1, 0, ref effect);
            if (effect != 1) { target.DragLeave(); throw new IOException("Windows refused the virtual file."); }
            target.Drop(data, 0, 0, ref effect);
            Check(effect == 1 && File.ReadAllBytes(Path.Combine(folder.FullName, name)).SequenceEqual(bytes),
                "Windows folder accepts the virtual file with its Unicode name and exact bytes");
        }
        finally
        {
            Marshal.ReleaseComObject(data);
            Marshal.ReleaseComObject(target);
            Marshal.ReleaseComObject(item);
        }
    }
}
