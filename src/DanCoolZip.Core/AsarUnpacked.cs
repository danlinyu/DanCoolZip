using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DanCoolZip.Core;

public static partial class ArchiveEngine
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle AsarCreateFile(string path, uint access, FileShare share, IntPtr security, FileMode creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out AsarAttributes info, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct AsarAttributes { public FileAttributes Attributes; public uint Tag; }

    private static Stream OpenAsarUnpacked(string root, string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Unpacked ASAR files require Windows.");
        const uint openReparsePoint = 0x00200000, backupSemantics = 0x02000000, genericRead = 0x80000000;
        const int attributeTagInfo = 9;
        // Hold each directory without delete sharing until we have the checked file handle.
        var handles = new List<SafeFileHandle>();
        try
        {
            string current = Path.GetFullPath(root);
            string[] parts = path.Split('/');
            for (int i = -1; i < parts.Length; i++)
            {
                if (i >= 0) current = Path.Combine(current, parts[i]);
                bool directory = i < parts.Length - 1;
                var handle = AsarCreateFile(current, directory ? 0u : genericRead, directory ? FileShare.ReadWrite : FileShare.Read,
                    IntPtr.Zero, FileMode.Open, openReparsePoint | (directory ? backupSemantics : 0u), IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new IOException("Cannot open ASAR unpacked member.", new Win32Exception(error));
                }
                handles.Add(handle);
                if (!GetFileInformationByHandleEx(handle, attributeTagInfo, out var info, (uint)Marshal.SizeOf<AsarAttributes>()))
                    throw new IOException("Cannot inspect ASAR unpacked member.", new Win32Exception(Marshal.GetLastWin32Error()));
                if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 ||
                    ((info.Attributes & FileAttributes.Directory) != 0) != directory)
                    throw new InvalidDataException("ASAR unpacked member is not a regular file or directory.");
            }
            var file = new FileStream(handles[^1], FileAccess.Read);
            handles.RemoveAt(handles.Count - 1);
            return file;
        }
        finally { foreach (var handle in handles) handle.Dispose(); }
    }
}
