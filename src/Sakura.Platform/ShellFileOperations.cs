using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Sakura.Core.FileOps;

namespace Sakura.Platform
{
    /// <summary>本地磁盘文件/文件夹移入回收站（IFileOperation + FOF_ALLOWUNDO），不依赖 WinForms / VB。</summary>
    public static class ShellFileOperations
    {
        private const uint FOF_SILENT = 0x0004;
        private const uint FOF_NOCONFIRMATION = 0x0010;
        private const uint FOF_ALLOWUNDO = 0x0040;
        private const uint FOF_NOCONFIRMMKDIR = 0x0200;
        private const uint FOF_NOERRORUI = 0x0400;
        private const uint FOFX_RECYCLEONDELETE = 0x00080000;

        private const int MaxLegacyPath = 248; // MAX_PATH 留有目录/文件名余量

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport]
        [Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOperation
        {
            [PreserveSig] int Advise(IntPtr pfops, out uint pdwCookie);
            [PreserveSig] int Unadvise(uint dwCookie);
            [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
            [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
            [PreserveSig] int SetProgressDialog(IntPtr popd);
            [PreserveSig] int SetProperties(IntPtr pproparray);
            [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
            [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
            [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
            [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
            [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
            [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
            [PreserveSig] int MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
            [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IntPtr pfopsItem);
            [PreserveSig] int CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
            [PreserveSig] int DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
            [PreserveSig] int DeleteItems(IntPtr punkItems);
            [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IntPtr pfopsItem);
            [PreserveSig] int PerformOperations();
            [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
        }

        [ComImport]
        [Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
        [ClassInterface(ClassInterfaceType.None)]
        private class FileOperationRCW
        {
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        public static Tuple<bool, string> MoveToTrash(string path)
        {
            if (string.IsNullOrEmpty(path) || !Fs.DirectoryExists(path))
                return Tuple.Create(false, "文件夹不存在或已不是目录");
            return DeleteWithUndo(path);
        }

        /// <summary>本地文件移入回收站（可恢复）。</summary>
        public static Tuple<bool, string> MoveFileToTrash(string path)
        {
            if (string.IsNullOrEmpty(path) || !Fs.FileExists(path))
                return Tuple.Create(false, "文件不存在或已被移除");
            return DeleteWithUndo(path);
        }

        private static Tuple<bool, string> DeleteWithUndo(string path)
        {
            // Shell 文件操作要求 STA；测试或后台线程可能在 MTA 下调用。
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return DeleteOnSta(path);
            Tuple<bool, string> result = null;
            var thread = new Thread(() => { result = DeleteOnSta(path); }, 0);
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join();
            return result ?? Tuple.Create(false, "移入回收站失败：回收站线程未返回结果");
        }

        private static Tuple<bool, string> DeleteOnSta(string path)
        {
            string normal = path.Replace('/', '\\');
            IShellItem item;
            int hr = CreateShellItem(normal, out item);
            if (hr != 0)
                return Tuple.Create(false, DescribeItemFailure(normal, hr));

            IFileOperation operation = null;
            try
            {
                operation = (IFileOperation)new FileOperationRCW();
                hr = operation.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR | FOFX_RECYCLEONDELETE);
                if (hr != 0) return Tuple.Create(false, "移入回收站失败（错误码 0x" + hr.ToString("X8") + "）");
                hr = operation.DeleteItem(item, IntPtr.Zero);
                if (hr != 0) return Tuple.Create(false, "移入回收站失败（错误码 0x" + hr.ToString("X8") + "）");
                hr = operation.PerformOperations();
                if (hr != 0) return Tuple.Create(false, "移入回收站失败（错误码 0x" + hr.ToString("X8") + "）");
                bool aborted;
                if (operation.GetAnyOperationsAborted(out aborted) == 0 && aborted)
                    return Tuple.Create(false, "移入回收站已取消");
                return Tuple.Create(true, "");
            }
            catch (Exception ex)
            {
                return Tuple.Create(false, ex.Message);
            }
            finally
            {
                if (operation != null)
                {
                    try { Marshal.FinalReleaseComObject(operation); } catch (Exception) { }
                }
                if (item != null)
                {
                    try { Marshal.FinalReleaseComObject(item); } catch (Exception) { }
                }
            }
        }

        private static int CreateShellItem(string normalPath, out IShellItem item)
        {
            Guid iid = typeof(IShellItem).GUID;
            int hr = SHCreateItemFromParsingName(normalPath, IntPtr.Zero, ref iid, out item);
            if (hr == 0 && item != null) return 0;
            // 超长路径：再尝试扩展前缀解析（部分系统版本支持）
            if (normalPath.Length >= MaxLegacyPath && !normalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                item = null;
                return SHCreateItemFromParsingName(Fs.ToExtended(normalPath), IntPtr.Zero, ref iid, out item);
            }
            item = null;
            return hr;
        }

        private static string DescribeItemFailure(string normalPath, int hr)
        {
            if (normalPath.Length >= MaxLegacyPath)
                return "路径超过系统回收站接口的长度限制，无法移入回收站（未删除任何文件；错误码 0x" + hr.ToString("X8") + "）";
            return "移入回收站失败（错误码 0x" + hr.ToString("X8") + "）";
        }
    }
}
