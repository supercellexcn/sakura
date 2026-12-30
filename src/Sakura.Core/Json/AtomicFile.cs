using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Sakura.Core.Json
{
    /// <summary>原子写文件：同目录临时文件落盘后 MoveFileEx(REPLACE_EXISTING | WRITE_THROUGH)。</summary>
    public static class AtomicFile
    {
        private const int MoveFileReplaceExisting = 0x1;
        private const int MoveFileWriteThrough = 0x8;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileExW(string existingFileName, string newFileName, int flags);

        public static void WriteAllText(string path, string text, Encoding encoding)
        {
            byte[] bytes = (encoding ?? new UTF8Encoding(false)).GetBytes(text ?? string.Empty);
            WriteAllBytes(path, bytes);
        }

        public static void WriteAllBytes(string path, byte[] bytes)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("路径为空", nameof(path));
            string full = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory)) FileOps.Fs.CreateDirectory(directory);
            string extFull = FileOps.Fs.ToExtended(full);
            string extTmp = extFull + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(extTmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (!MoveFileExW(extTmp, extFull, MoveFileReplaceExisting | MoveFileWriteThrough))
                    throw new IOException("替换目标文件失败，Win32 错误码 " + Marshal.GetLastWin32Error());
            }
            catch
            {
                try { if (File.Exists(extTmp)) File.Delete(extTmp); } catch { }
                throw;
            }
        }
    }
}
