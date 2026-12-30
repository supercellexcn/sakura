using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Sakura.Core.Features;
using Sakura.Core.FileOps;
using Sakura.Core.Imaging;
using Sakura.Core.Networking;
using Sakura.Platform;
using Sakura.Platform.Imaging;

namespace Sakura.Tests
{
    /// <summary>P5：长路径（>260 字符）与 UNC 的行为断言。</summary>
    internal static class P5Tests
    {
        private const string Segment = "longsegment_0123456789_abcdefghij_0123456789";
        private const int DeepLevels = 8;

        public static void Run(string goldenDir, string tempRoot)
        {
            TestRunner.Section("P5 路径前缀转换、UNC 分类与进程参数");
            RunPathConversion();
            TestRunner.Section("P5 应用清单 longPathAware");
            RunManifest();
            TestRunner.Section("P5 超长路径基础文件操作（>260 字符）");
            RunDeepFs(tempRoot, goldenDir);
            TestRunner.Section("P5 超长路径功能集成");
            RunDeepFeatures(tempRoot, goldenDir);
            TestRunner.Section("P5 回收站（短路径可用；超长路径安全回退）");
            RunRecycleBin(tempRoot);
            TestRunner.Section("P5 真实 UNC 路径（回环管理共享，可用时）");
            RunLoopbackUnc(tempRoot);
        }

        // ---------------- 路径转换 / 分类 ----------------

        private static void RunPathConversion()
        {
            TestRunner.Equal(Fs.ToExtended(@"C:\a\b"), @"\\?\C:\a\b", "本地路径转扩展前缀");
            TestRunner.Equal(Fs.ToExtended(@"C:\"), @"\\?\C:\", "盘符根目录保持反斜杠");
            TestRunner.Equal(Fs.ToExtended("C:/a/b"), @"\\?\C:\a\b", "正斜杠统一为反斜杠");
            TestRunner.Equal(Fs.ToExtended(@"\\server\share\dir"), @"\\?\UNC\server\share\dir", "UNC 路径转扩展前缀");
            TestRunner.Equal(Fs.ToExtended(@"\\?\C:\a\b"), @"\\?\C:\a\b", "已有扩展前缀保持不变");
            TestRunner.Equal(Fs.ToExtended(@"\\.\pipe\sakura"), @"\\.\pipe\sakura", "设备路径保持不变");
            string rel = Fs.ToExtended(Segment + "\\x");
            TestRunner.Check(rel.StartsWith(@"\\?\", StringComparison.Ordinal), "相对路径先转绝对再加前缀");

            TestRunner.Equal(Fs.StripExtended(@"\\?\C:\a\b"), @"C:\a\b", "去掉本地扩展前缀");
            TestRunner.Equal(Fs.StripExtended(@"\\?\UNC\server\share\dir"), @"\\server\share\dir", "去掉 UNC 扩展前缀");
            TestRunner.Equal(Fs.StripExtended(@"C:\plain"), @"C:\plain", "普通路径不受 StripExtended 影响");
            TestRunner.Equal(Fs.StripExtended(Fs.ToExtended(@"\\server\share\a b")), @"\\server\share\a b", "UNC 扩展前缀可逆");

            TestRunner.Equal(Fs.ForProcess(@"C:\short\a.wav"), @"C:\short\a.wav", "短路径传给外部进程保持原样");
            string longPath = @"C:\" + string.Join(@"\", Enumerable.Repeat(Segment, 7)) + @"\a.wav";
            TestRunner.Check(longPath.Length > 260, "构造的进程参数路径超过 260 字符");
            TestRunner.Equal(Fs.ForProcess(longPath), @"\\?\" + longPath, "超长路径传给外部进程加扩展前缀");
            string longUnc = @"\\server\share\" + string.Join(@"\", Enumerable.Repeat(Segment, 7)) + @"\a.wav";
            TestRunner.Check(Fs.ForProcess(longUnc).StartsWith(@"\\?\UNC\server\share\", StringComparison.Ordinal), "超长 UNC 传给外部进程转 UNC 扩展前缀");

            TestRunner.Check(PathUtil.IsNetworkPath(@"\\server\share\dir"), "UNC 路径判定为网络位置");
            TestRunner.Check(PathUtil.IsNetworkPath(@"\\?\UNC\server\share\dir"), "扩展 UNC 路径判定为网络位置");
            TestRunner.Check(!PathUtil.IsNetworkPath(@"C:\local\dir"), "本地路径不判定为网络位置");
            TestRunner.Check(!PathUtil.IsNetworkPath(Fs.ToExtended(@"C:\local\dir")), "扩展本地路径不判定为网络位置");
        }

        // ---------------- 清单 ----------------

        private const uint LoadLibraryAsDatafile = 0x00000002;
        private const int RtManifest = 24;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr FindResourceW(IntPtr hModule, IntPtr lpName, IntPtr lpType);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LoadResource(IntPtr hModule, IntPtr hResInfo);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr hResData);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr hModule);

        private static string ReadEmbeddedManifest(string exePath)
        {
            IntPtr module = LoadLibraryExW(exePath, IntPtr.Zero, LoadLibraryAsDatafile);
            if (module == IntPtr.Zero) return null;
            try
            {
                IntPtr res = FindResourceW(module, new IntPtr(1), new IntPtr(RtManifest));
                if (res == IntPtr.Zero) return null;
                uint size = SizeofResource(module, res);
                IntPtr handle = LoadResource(module, res);
                IntPtr ptr = LockResource(handle);
                if (ptr == IntPtr.Zero || size == 0) return null;
                var bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, (int)size);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                FreeLibrary(module);
            }
        }

        private static void RunManifest()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string root = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
            string[] candidates =
            {
                Path.Combine(baseDir, "sakura.exe"),
                Path.Combine(root, "src", "Sakura.App", "bin", "Release", "sakura.exe")
            };
            string exe = candidates.FirstOrDefault(File.Exists);
            if (exe == null)
            {
                TestRunner.Check(false, "未找到 sakura.exe，无法验证应用清单");
                return;
            }
            string manifest = ReadEmbeddedManifest(exe);
            TestRunner.Check(!string.IsNullOrEmpty(manifest), "sakura.exe 内嵌应用清单可读取");
            if (string.IsNullOrEmpty(manifest)) return;
            TestRunner.Check(manifest.IndexOf("longPathAware", StringComparison.Ordinal) >= 0, "应用清单包含 longPathAware");
            TestRunner.Check(manifest.IndexOf(">true<", StringComparison.Ordinal) >= 0, "longPathAware 值为 true");
            TestRunner.Check(manifest.IndexOf("8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a", StringComparison.OrdinalIgnoreCase) >= 0, "应用清单声明 Windows 10/11 supportedOS");
        }

        // ---------------- 深路径基础操作 ----------------

        private static string NewDeepRoot(string tempRoot, string label)
        {
            string path = Path.Combine(tempRoot, "p5-" + label + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            for (int i = 0; i < DeepLevels; i++) path = Path.Combine(path, Segment + i);
            return path;
        }

        private static void SafeDeleteTree(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (Fs.DirectoryExists(path)) NoSoundFolders.RemoveTreePermanently(path);
                else if (Fs.FileExists(path)) Fs.DeleteFile(path);
            }
            catch (Exception) { }
        }

        private static void RunDeepFs(string tempRoot, string goldenDir)
        {
            string deep = NewDeepRoot(tempRoot, "ops");
            TestRunner.Check(deep.Length > 300, "构造的测试路径超过 300 字符（实际 " + deep.Length + "）");
            try
            {
                Fs.CreateDirectory(deep);
                TestRunner.Check(Fs.DirectoryExists(deep), "超长路径创建并识别目录");
                TestRunner.Check(!Directory.Exists(deep), "普通 BCL 无法直接识别未加前缀的超长路径（确认测试有效）");

                string nestedDir = Path.Combine(deep, "子目录", "inner");
                Fs.CreateDirectory(nestedDir);
                string file = Path.Combine(nestedDir, "文本-长路径.txt");
                Fs.WriteAllText(file, "你好-long-path", new UTF8Encoding(false));
                TestRunner.Equal(Fs.ReadAllText(file, Encoding.UTF8), "你好-long-path", "超长路径写入并读回文本");
                TestRunner.Equal(Fs.GetFileLength(file), (long)Encoding.UTF8.GetByteCount("你好-long-path"), "超长路径读取文件长度");

                string[] files = Fs.GetFiles(nestedDir);
                TestRunner.Check(files.Length == 1 && files[0] == file, "超长路径枚举文件并还原为普通路径");
                TestRunner.Check(!files[0].StartsWith(@"\\?\", StringComparison.Ordinal), "枚举结果不带扩展前缀");
                string[] entries = Fs.GetFileSystemEntries(deep);
                TestRunner.Check(entries.Length == 1 && entries[0] == Path.Combine(deep, "子目录"), "超长路径枚举目录项并还原为普通路径");

                DateTime stamp = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                Fs.SetLastWriteTimeUtc(file, stamp);
                TestRunner.Equal(Fs.GetLastWriteTimeUtc(file), stamp, "超长路径设置并读取修改时间");
                TestRunner.Check(Fs.GetCreationTimeUtc(file).Year >= 2020, "超长路径读取创建时间");

                string renamed = Path.Combine(nestedDir, "重命名后.txt");
                PathUtil.MoveFileOrDirectory(file, renamed);
                TestRunner.Check(Fs.FileExists(renamed) && !Fs.FileExists(file), "超长路径同目录重命名文件");

                string copy = Path.Combine(deep, "复制.txt");
                Fs.CopyFile(renamed, copy, true);
                TestRunner.Equal(Fs.ReadAllText(copy, Encoding.UTF8), "你好-long-path", "超长路径复制文件内容一致");

                string movedDir = Path.Combine(deep, "已移动");
                Fs.MoveDirectory(nestedDir, movedDir);
                TestRunner.Check(Fs.FileExists(Path.Combine(movedDir, "重命名后.txt")) && !Fs.DirectoryExists(nestedDir), "超长路径移动目录");

                Fs.SetAttributes(copy, Fs.GetAttributes(copy) | FileAttributes.ReadOnly);
                TestRunner.Check(NoSoundFolders.RemoveTreePermanently(deep).Item1, "超长路径递归删除（含只读文件）成功");
                TestRunner.Check(!Fs.DirectoryExists(deep), "递归删除后超长目录不存在");
            }
            finally
            {
                SafeDeleteTree(deep);
            }

            // WIC 解码：经流读取超长路径，结果与短路径一致
            string deepImageRoot = NewDeepRoot(tempRoot, "wic");
            string shortImage = Path.Combine(goldenDir, "images", "grad_sunset.png");
            try
            {
                Fs.CreateDirectory(deepImageRoot);
                string deepImage = Path.Combine(deepImageRoot, "grad_sunset.png");
                Fs.CopyFile(shortImage, deepImage, true);
                string err;
                PixelBuffer shortBuf, deepBuf;
                bool shortOk = WicImageDecoder.TryDecodeRgb(shortImage, out shortBuf, out err);
                bool deepOk = WicImageDecoder.TryDecodeRgb(deepImage, out deepBuf, out err);
                TestRunner.Check(shortOk && deepOk, "超长路径图片可被 WIC 解码");
                if (shortOk && deepOk)
                {
                    TestRunner.Check(shortBuf.Width == deepBuf.Width && shortBuf.Height == deepBuf.Height, "超长路径解码尺寸一致");
                    TestRunner.Check(shortBuf.Data.SequenceEqual(deepBuf.Data), "超长路径解码像素与短路径逐字节一致");
                }
            }
            finally
            {
                SafeDeleteTree(deepImageRoot);
            }
        }

        // ---------------- 功能级长路径 ----------------

        private static void RunDeepFeatures(string tempRoot, string goldenDir)
        {
            RunDeepGarbled(tempRoot);
            RunDeepClassify(tempRoot);
            RunDeepFolderCompare(tempRoot);
            RunDeepNoSound(tempRoot);
            RunDeepBatchRename(tempRoot);
            RunDeepWorkFolderAndInfo(tempRoot);
            RunDeepDuplicateScan(tempRoot, goldenDir);
            RunDeepFfmpeg(tempRoot);
        }

        private static void RunDeepGarbled(string tempRoot)
        {
            string deep = NewDeepRoot(tempRoot, "garbled");
            try
            {
                Fs.CreateDirectory(deep);
                string garbled = Path.Combine(deep, "僥僗僩.txt");
                Fs.WriteAllText(garbled, "x", new UTF8Encoding(false));
                List<GarbledRenameItem> items = GarbledRestore.ApplyRenames(deep);
                TestRunner.Check(items.Count == 1 && items[0].Status == "成功", "超长路径乱码恢复成功");
                TestRunner.Check(Fs.FileExists(Path.Combine(deep, "テスト.txt")) && !Fs.FileExists(garbled), "超长路径乱码文件已改名");
            }
            finally { SafeDeleteTree(deep); }
        }

        private static void RunDeepClassify(string tempRoot)
        {
            string deepSource = NewDeepRoot(tempRoot, "classify-src");
            string deepTarget = NewDeepRoot(tempRoot, "classify-dst");
            try
            {
                Fs.CreateDirectory(deepSource);
                Fs.CreateDirectory(deepTarget);
                string workName = "作品名-柚木つばめ-秋野かえで";
                string workDir = Path.Combine(deepSource, workName);
                Fs.CreateDirectory(workDir);
                string category = AudioClassify.ClassifyFolderName(workName);
                TestRunner.Equal(category, "柚木つばめ+合作", "声优归类名称仍按固定优先级");
                string voiceDir = Path.Combine(deepTarget, category);
                Fs.CreateDirectory(voiceDir);
                Fs.WriteAllText(Path.Combine(workDir, "a.wav"), "x", new UTF8Encoding(false));
                string dest1 = AudioClassify.UniqueTargetPath(voiceDir, workName);
                PathUtil.MoveFileOrDirectory(workDir, dest1);
                TestRunner.Check(Fs.FileExists(Path.Combine(dest1, "a.wav")) && !Fs.DirectoryExists(workDir), "超长路径归类移动作品文件夹（含内容）");

                string workDir2 = Path.Combine(deepSource, workName);
                Fs.CreateDirectory(workDir2);
                string dest2 = AudioClassify.UniqueTargetPath(voiceDir, workName);
                TestRunner.Equal(Path.GetFileName(dest2), workName + "+同名", "超长路径目标重名追加 +同名");
                PathUtil.MoveFileOrDirectory(workDir2, dest2);
                TestRunner.Check(Fs.DirectoryExists(dest2), "超长路径重名归类成功");
            }
            finally
            {
                SafeDeleteTree(deepSource);
                SafeDeleteTree(deepTarget);
            }
        }

        private static void RunDeepFolderCompare(string tempRoot)
        {
            string rootA = NewDeepRoot(tempRoot, "cmp-a");
            string rootB = NewDeepRoot(tempRoot, "cmp-b");
            try
            {
                Fs.CreateDirectory(rootA);
                Fs.CreateDirectory(rootB);
                string relA = Path.Combine("only_a", Segment, "deep");
                string relB = Path.Combine("common", "child");
                Fs.CreateDirectory(Path.Combine(rootA, relA));
                Fs.CreateDirectory(Path.Combine(rootA, "common"));
                Fs.WriteAllText(Path.Combine(rootA, relA, "a.txt"), "a", new UTF8Encoding(false));
                Fs.CreateDirectory(Path.Combine(rootB, relB));
                Fs.CreateDirectory(Path.Combine(rootB, "only_b"));

                FolderComparison cmp = FolderCompare.CompareRoots(rootA, rootB);
                TestRunner.Check(cmp.Differences.Any(d => d.Side == "a" && d.Relative == relA), "超长路径对比识别 A 独有目录");
                TestRunner.Check(cmp.Differences.Any(d => d.Side == "b" && d.Relative == "only_b"), "超长路径对比识别 B 独有目录");
                TestRunner.Check(!cmp.Differences.Any(d => d.Side == "b" && d.Relative == "common"), "超长路径对比两端共有目录不算差异");

                TransferOutcome copy = FolderCompare.TransferFolder(rootA, rootB, relA, FolderCompare.ModeCopy);
                TestRunner.Check(copy.Ok && Fs.FileExists(Path.Combine(rootB, relA, "a.txt")), "超长路径复制搬运 A 独有目录到 B");

                TransferOutcome move = FolderCompare.TransferFolder(rootB, rootA, "only_b", FolderCompare.ModeMove);
                TestRunner.Check(move.Ok && Fs.DirectoryExists(Path.Combine(rootA, "only_b")) && !Fs.DirectoryExists(Path.Combine(rootB, "only_b")), "超长路径移动搬运 B 独有目录到 A");

                TransferOutcome missing = FolderCompare.TransferFolder(rootA, rootB, "not_there", FolderCompare.ModeMove);
                TestRunner.Check(!missing.Ok && missing.Status.Contains("源文件夹已不存在"), "超长路径搬运缺失目录返回失败");
            }
            finally
            {
                SafeDeleteTree(rootA);
                SafeDeleteTree(rootB);
            }
        }

        private static void RunDeepNoSound(string tempRoot)
        {
            string deepRoot = NewDeepRoot(tempRoot, "nosound");
            try
            {
                Fs.CreateDirectory(deepRoot);
                string hit = Path.Combine(deepRoot, "作品-无效果音");
                string nested = Path.Combine(hit, "sub");
                Fs.CreateDirectory(nested);
                string file = Path.Combine(nested, "readonly.txt");
                Fs.WriteAllText(file, "x", new UTF8Encoding(false));
                Fs.SetAttributes(file, Fs.GetAttributes(file) | FileAttributes.ReadOnly);
                string normal = Path.Combine(deepRoot, "normal", "child");
                Fs.CreateDirectory(normal);

                List<FolderMatch> matches = NoSoundFolders.FindMatchingFolders(deepRoot, NoSoundFolders.DefaultKeywords);
                TestRunner.Check(matches.Count == 1 && matches[0].Path == hit && matches[0].Keyword == "无效果音", "超长路径扫描命中无效果音文件夹");

                ContextTreeNode tree = NoSoundFolders.BuildContextTree(deepRoot, hit);
                TestRunner.Check(tree != null && tree.Path == PathUtil.NormalizeDirectory(deepRoot), "超长路径上下文树构建成功");

                string trashPath = null;
                DeleteOutcome claimed = NoSoundFolders.DeleteFolder(hit, deepRoot, p => { trashPath = p; return Tuple.Create(true, ""); });
                TestRunner.Check(claimed.Ok && claimed.Method == "已移入回收站" && trashPath == hit, "超长路径本地目录交给回收站实现（含完整普通路径）");
                TestRunner.Check(Fs.DirectoryExists(hit), "回收站回调未真正删除时目录保持存在");

                Tuple<bool, string> removed = NoSoundFolders.RemoveTreePermanently(hit);
                TestRunner.Check(removed.Item1 && !Fs.DirectoryExists(hit), "超长路径永久删除含只读文件的目录树");
                TestRunner.Check(Fs.DirectoryExists(normal), "超长路径未命中的目录保持不变");
            }
            finally { SafeDeleteTree(deepRoot); }
        }

        private static void RunDeepBatchRename(string tempRoot)
        {
            string deep = NewDeepRoot(tempRoot, "rename");
            try
            {
                Fs.CreateDirectory(deep);
                string dir = deep;
                Fs.WriteAllText(Path.Combine(dir, "a.txt"), "a", new UTF8Encoding(false));
                Fs.WriteAllText(Path.Combine(dir, "b.txt"), "b", new UTF8Encoding(false));
                List<Rule> rules = BatchRename.RulesFromJson("[{\"kind\":\"template\",\"enabled\":true,\"params\":{\"template\":\"img_{index:2}{ext}\"}}]");
                var options = new RenameOptions { Recursive = false, SortBy = "natural", ConflictPolicy = "skip" };
                List<RenameItem> plan = BatchRename.BuildPlan(deep, rules, options);
                TestRunner.Check(plan.Count == 2 && plan.All(i => i.Status == BatchRename.StatusOk), "超长路径生成重命名计划");
                TestRunner.Check(plan.Any(i => i.TargetName == "img_01.txt") && plan.Any(i => i.TargetName == "img_02.txt"), "超长路径重命名模板编号正确");

                ApplyResult applied = BatchRename.ApplyPlan(plan, options);
                TestRunner.Check(applied.Errors.Count == 0 && applied.Applied.Count == 2, "超长路径执行重命名成功");
                TestRunner.Check(Fs.FileExists(Path.Combine(dir, "img_01.txt")) && Fs.FileExists(Path.Combine(dir, "img_02.txt")), "超长路径重命名后文件存在");
                TestRunner.Check(!Fs.FileExists(Path.Combine(dir, "a.txt")) && !Fs.FileExists(Path.Combine(dir, "b.txt")), "超长路径重命名后旧文件消失");

                ApplyResult undone = BatchRename.UndoRename(applied.Applied, null, null);
                TestRunner.Check(undone.Errors.Count == 0, "超长路径撤销重命名成功");
                TestRunner.Check(Fs.FileExists(Path.Combine(dir, "a.txt")) && Fs.FileExists(Path.Combine(dir, "b.txt")), "超长路径撤销后恢复原文件名");

                string manifest = Path.Combine(dir, "manifest.json");
                BatchRename.ExportManifest(manifest, applied.Applied, deep, rules, options);
                TestRunner.Check(Fs.FileExists(manifest), "超长路径导出撤销清单");
                List<RenameItem> loaded = BatchRename.LoadManifest(manifest);
                TestRunner.Equal(loaded.Count, 2, "超长路径读取撤销清单条目数");
            }
            finally { SafeDeleteTree(deep); }
        }

        private static void RunDeepWorkFolderAndInfo(string tempRoot)
        {
            string deepWork = NewDeepRoot(tempRoot, "workfolder");
            string deepInfoParent = NewDeepRoot(tempRoot, "info");
            try
            {
                Fs.CreateDirectory(deepWork);
                Fs.CreateDirectory(Path.Combine(deepWork, "sub"));
                Fs.WriteAllText(Path.Combine(deepWork, "sub", "a.wav"), "a", new UTF8Encoding(false));
                Fs.WriteAllText(Path.Combine(deepWork, "readme.txt"), "r", new UTF8Encoding(false));
                TitleResult title = WorkFolder.OrganizeTitleFolder(deepWork, "作品标题");
                TestRunner.Check(title.Ok && title.Status == WorkFolder.StatusDone, "超长路径整理标题文件夹成功");
                string titleDir = Path.Combine(deepWork, "作品标题");
                TestRunner.Check(Fs.FileExists(Path.Combine(titleDir, "sub", "a.wav")) && Fs.FileExists(Path.Combine(titleDir, "readme.txt")), "超长路径标题文件夹收拢全部条目");

                Fs.CreateDirectory(deepInfoParent);
                string entry = Path.Combine(deepInfoParent, "RJ01234567-old");
                Fs.CreateDirectory(entry);
                var options = new InfoCompletionOptions { VoiceSeparator = "-", AllAgesSeparator = "+" };
                InfoEntryResult result = InfoCompletionWorkflow.ProcessEntry(
                    entry, options,
                    code => new WorkInfo
                    {
                        JpCode = "RJ01234567", CnCode = "", Title = "补全标题",
                        VoiceActors = new List<string> { "柚木つばめ" }, AgeKnown = true, AllAges = false
                    },
                    (action, items) => { });
                TestRunner.Check(result.Ok, "超长路径信息补全流程成功：" + result.Status);
                string renamed = Path.Combine(deepInfoParent, "RJ01234567-柚木つばめ");
                TestRunner.Check(Fs.DirectoryExists(renamed), "超长路径信息补全重命名作品文件夹");
                TestRunner.Check(Fs.DirectoryExists(Path.Combine(renamed, "补全标题")), "超长路径信息补全创建标题文件夹");
            }
            finally
            {
                SafeDeleteTree(deepWork);
                SafeDeleteTree(deepInfoParent);
            }
        }

        private static void RunDeepDuplicateScan(string tempRoot, string goldenDir)
        {
            string deep = NewDeepRoot(tempRoot, "scan");
            string srcImage = Path.Combine(goldenDir, "images", "grad_sunset.png");
            string noise = Path.Combine(goldenDir, "images", "noise_a.png");
            try
            {
                Fs.CreateDirectory(Path.Combine(deep, "sub"));
                Fs.CopyFile(srcImage, Path.Combine(deep, "one.png"), true);
                Fs.CopyFile(srcImage, Path.Combine(deep, "sub", "copy.png"), true);
                Fs.CopyFile(noise, Path.Combine(deep, "noise.png"), true);
                string cachePath = Path.Combine(deep, "cache", "image_hashes.json");
                var config = new DuplicateScanConfig
                {
                    FolderA = deep, Recursive = true, Workers = 2, UseCache = true, CachePath = cachePath
                };
                DuplicateScanResult first = DuplicateScanner.RunScan(config, WicImageDecoder.DecodeRgb);
                TestRunner.Check(string.IsNullOrEmpty(first.Error), "超长路径查重扫描无错误：" + first.Error);
                TestRunner.Equal(first.TotalFiles, 3, "超长路径查重扫描图片数");
                TestRunner.Equal(first.Groups.Count, 1, "超长路径查重得到 1 个重复组");
                if (first.Groups.Count == 1)
                {
                    TestRunner.Equal(first.Groups[0].Images.Count, 2, "超长路径重复组含 2 张图片");
                    TestRunner.Check(first.Groups[0].Images.All(i => i.Path.Length > 300), "重复组记录普通超长路径");
                }
                TestRunner.Check(Fs.FileExists(cachePath), "超长路径哈希缓存写入成功");

                DuplicateScanResult second = DuplicateScanner.RunScan(config, WicImageDecoder.DecodeRgb);
                TestRunner.Equal(second.CacheHits, 3, "超长路径二次扫描全部命中缓存");
                TestRunner.Equal(second.Groups.Count, 1, "超长路径缓存重扫组数一致");
            }
            finally { SafeDeleteTree(deep); }
        }

        private static string FindFfmpeg()
        {
            string[] fixedCandidates = { @"D:\ffmpeg\bin\ffmpeg.exe", @"C:\ffmpeg\bin\ffmpeg.exe" };
            foreach (string candidate in fixedCandidates) if (File.Exists(candidate)) return candidate;
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        private static void WritePcmWav(string path, double seconds)
        {
            const int sampleRate = 8000;
            int samples = (int)(sampleRate * seconds);
            using (var stream = Fs.OpenNewWrite(path))
            using (var writer = new BinaryWriter(stream))
            {
                int dataBytes = samples * 2;
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataBytes);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(sampleRate);
                writer.Write(sampleRate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataBytes);
                for (int i = 0; i < samples; i++)
                {
                    double t = (double)i / sampleRate;
                    short value = (short)(Math.Sin(2 * Math.PI * 440 * t) * 12000);
                    writer.Write(value);
                }
            }
        }

        private static void RunDeepFfmpeg(string tempRoot)
        {
            string ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                TestRunner.Check(false, "未找到 ffmpeg.exe，无法运行超长路径转码断言");
                return;
            }
            string deep = NewDeepRoot(tempRoot, "ffmpeg");
            try
            {
                Fs.CreateDirectory(deep);
                string wav = Path.Combine(deep, "长路径音频.wav");
                string flac = Path.Combine(deep, "长路径音频.flac");
                WritePcmWav(wav, 0.2);
                Tuple<bool, string> check = MediaCheck.CheckFile(ffmpeg, wav);
                TestRunner.Check(check.Item1, "超长路径 FFmpeg 完整性校验通过：" + check.Item2);
                Tuple<bool, string> convert = FlacConvert.ConvertToFlac(ffmpeg, wav, flac);
                TestRunner.Check(convert.Item1, "超长路径 WAV 转 FLAC 成功：" + convert.Item2);
                Tuple<bool, string> verify = FlacConvert.VerifyFlac(ffmpeg, flac);
                TestRunner.Check(verify.Item1, "超长路径 FLAC 校验通过：" + verify.Item2);
                TestRunner.Check(Fs.FileExists(flac) && Fs.GetFileLength(flac) > 0, "超长路径 FLAC 文件存在且非空");
            }
            finally { SafeDeleteTree(deep); }
        }

        // ---------------- 回收站 ----------------

        private static void RunRecycleBin(string tempRoot)
        {
            string shortFile = Path.Combine(tempRoot, "p5-trash-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
            File.WriteAllText(shortFile, "trash", Encoding.UTF8);
            Tuple<bool, string> shortResult = ShellFileOperations.MoveFileToTrash(shortFile);
            TestRunner.Check(shortResult.Item1 && !Fs.FileExists(shortFile), "短路径文件移入回收站成功：" + shortResult.Item2);

            string deep = NewDeepRoot(tempRoot, "trash");
            string deepFile = Path.Combine(deep, "超长路径回收站测试.txt");
            try
            {
                Fs.CreateDirectory(deep);
                Fs.WriteAllText(deepFile, "keep-safe", new UTF8Encoding(false));
                Tuple<bool, string> result = ShellFileOperations.MoveFileToTrash(deepFile);
                if (result.Item1)
                {
                    TestRunner.Check(!Fs.FileExists(deepFile), "超长路径文件移入回收站成功");
                    TestRunner.Info("超长路径回收站：系统接口支持，已直接移入回收站");
                }
                else
                {
                    TestRunner.Check(Fs.FileExists(deepFile), "超长路径无法进回收站时原文件保持不变（不静默删除）");
                    TestRunner.Check((result.Item2 ?? "").Contains("回收站"), "超长路径回收站失败返回明确原因：" + result.Item2);
                    TestRunner.Info("超长路径回收站：系统接口不支持，按已知限制明确报错：" + result.Item2);
                }
            }
            finally { SafeDeleteTree(deep); }
        }

        // ---------------- UNC ----------------

        private static void RunLoopbackUnc(string tempRoot)
        {
            string tempDriveRoot = Path.GetPathRoot(Path.GetFullPath(tempRoot));
            if (string.IsNullOrEmpty(tempDriveRoot) || tempDriveRoot.Length < 3)
            {
                TestRunner.Info("跳过回环 UNC：无法确定临时目录所在盘符");
                return;
            }
            string shareRoot = @"\\localhost\" + tempDriveRoot.Substring(0, 1) + "$";
            if (!Fs.DirectoryExists(shareRoot))
            {
                TestRunner.Info("跳过回环 UNC：本机管理共享不可访问（" + shareRoot + "），真实 UNC 由实机验收");
                return;
            }
            string uncBase = shareRoot + tempRoot.Substring(2) + "\\p5-unc-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string uncRoot = uncBase;
            for (int i = 0; i < DeepLevels; i++) uncRoot = Path.Combine(uncRoot, Segment + i);
            try
            {
                TestRunner.Check(PathUtil.IsNetworkPath(uncRoot), "回环 UNC 路径判定为网络位置");
                Fs.CreateDirectory(uncRoot);
                TestRunner.Check(Fs.DirectoryExists(uncRoot), "超长 UNC 路径创建目录成功");
                string file = Path.Combine(uncRoot, "unc.txt");
                Fs.WriteAllText(file, "unc-content", new UTF8Encoding(false));
                TestRunner.Equal(Fs.ReadAllText(file, Encoding.UTF8), "unc-content", "超长 UNC 路径读写文本一致");
                TestRunner.Check(Fs.GetFiles(uncRoot).Length == 1, "超长 UNC 路径枚举文件");

                string hit = Path.Combine(uncRoot, "作品-无效果音");
                Fs.CreateDirectory(Path.Combine(hit, "sub"));
                Fs.WriteAllText(Path.Combine(hit, "sub", "x.txt"), "x", new UTF8Encoding(false));
                bool trashCalled = false;
                DeleteOutcome outcome = NoSoundFolders.DeleteFolder(hit, uncRoot, p =>
                {
                    trashCalled = true;
                    return Tuple.Create(false, "网络位置不应调用回收站");
                });
                TestRunner.Check(outcome.Ok && outcome.Method == "已永久删除" && !trashCalled, "超长 UNC 目录走永久删除而非回收站");
                TestRunner.Check(!Fs.DirectoryExists(hit), "超长 UNC 目录永久删除后不存在");
            }
            finally
            {
                SafeDeleteTree(uncBase);
            }
        }
    }
}
