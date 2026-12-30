using System;
using System.Collections.Generic;
using System.Linq;

namespace Sakura.Core.Imaging
{
    /// <summary>图片查重的扫描配置（对应旧版 ScanConfig）。</summary>
    public sealed class DuplicateScanConfig
    {
        public string FolderA { get; set; } = "";
        public string FolderB { get; set; } = "";
        public bool Recursive { get; set; } = true;
        public HashSet<string> Extensions { get; set; } = new HashSet<string>(DuplicateFileTools.DefaultExtensions, StringComparer.OrdinalIgnoreCase);
        public int Workers { get; set; } = Math.Min(8, Math.Max(1, Environment.ProcessorCount));
        public bool UseCache { get; set; } = true;
        public string CachePath { get; set; } = "";
        public int CacheLimit { get; set; } = DuplicateFileTools.DefaultCacheLimit;
        public Thresholds Thresholds { get; set; } = new Thresholds();
    }

    public sealed class PairDiagnostic
    {
        public string Left { get; set; } = "";
        public string Right { get; set; } = "";
        public double MeanSsim { get; set; }
        public double MinSsim { get; set; }
        public int MaxArea { get; set; }
        public bool MeanPass { get; set; }
        public bool MinPass { get; set; }
        public bool AreaPass { get; set; }
    }

    public sealed class DuplicateGroup
    {
        public List<ImageInfo> Images { get; set; } = new List<ImageInfo>();
        public int Keep { get; set; }
        public List<PairDiagnostic> Diagnostics { get; set; } = new List<PairDiagnostic>();

        public ImageInfo KeepImage => Keep >= 0 && Keep < Images.Count ? Images[Keep] : null;

        public List<ImageInfo> Duplicates()
        {
            var result = new List<ImageInfo>();
            for (int i = 0; i < Images.Count; i++)
                if (i != Keep) result.Add(Images[i]);
            return result;
        }

        public double MeanSsim()
        {
            if (Diagnostics.Count == 0) return 0.0;
            double sum = 0.0;
            foreach (PairDiagnostic d in Diagnostics) sum += d.MeanSsim;
            return sum / Diagnostics.Count;
        }

        public double MinSsim()
        {
            if (Diagnostics.Count == 0) return 0.0;
            double value = double.PositiveInfinity;
            foreach (PairDiagnostic d in Diagnostics) if (d.MinSsim < value) value = d.MinSsim;
            return value;
        }

        public int MaxArea()
        {
            if (Diagnostics.Count == 0) return 0;
            int value = 0;
            foreach (PairDiagnostic d in Diagnostics) if (d.MaxArea > value) value = d.MaxArea;
            return value;
        }
    }

    public sealed class FolderStat
    {
        public string Path { get; set; } = "";
        public string Label { get; set; } = "";
        public int Total { get; set; }
        public int Duplicated { get; set; }
        public double Ratio => Total > 0 ? (double)Duplicated / Total : 0.0;
    }

    public sealed class DuplicateScanResult
    {
        public List<DuplicateGroup> Groups { get; set; } = new List<DuplicateGroup>();
        public List<FolderStat> FolderStats { get; set; } = new List<FolderStat>();
        public string FolderSummary { get; set; } = "";
        public string FolderScope { get; set; } = ""; // roots 或 subdirs
        public Dictionary<string, FolderStat> PathToStat { get; set; } = new Dictionary<string, FolderStat>();
        public List<string> Roots { get; set; } = new List<string>();
        public Dictionary<string, List<string>> FolderDuplicates { get; set; } = new Dictionary<string, List<string>>();
        public int TotalFiles { get; set; }
        public int CacheHits { get; set; }
        public int Computed { get; set; }
        public int CandidatePairs { get; set; }
        public int FilteredPairs { get; set; }
        public int ConfirmedPairs { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public int WarningTotal { get; set; }
        public string Error { get; set; } = "";
        public bool Cancelled { get; set; }
        public double Elapsed { get; set; }
    }

    public sealed class DuplicateReportRow
    {
        public int Group { get; set; }
        public string Role { get; set; } = "";
        public string Path { get; set; } = "";
        public string Resolution { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public long SizeBytes { get; set; }
        public string Size { get; set; } = "";
        public string Modified { get; set; } = "";
        public string MeanSsim { get; set; } = "";
        public string MinSsim { get; set; } = "";
        public int MaxDiffArea { get; set; }
        public string KeepPath { get; set; } = "";
    }

    public static class DuplicateGroups
    {
        /// <summary>画质最低的图片索引：文件体积小者优先，体积相同再比像素数，最后按路径。</summary>
        public static int LowestQualityIndex(IList<ImageInfo> images)
        {
            if (images == null || images.Count == 0) return -1;
            int best = 0;
            for (int i = 1; i < images.Count; i++)
            {
                ImageInfo a = images[i];
                ImageInfo b = images[best];
                int cmp = a.FileSize.CompareTo(b.FileSize);
                if (cmp > 0) continue;
                if (cmp == 0)
                {
                    int px = a.Pixels.CompareTo(b.Pixels);
                    if (px > 0) continue;
                    if (px == 0 && string.CompareOrdinal(a.Path, b.Path) >= 0) continue;
                }
                best = i;
            }
            return best;
        }

        /// <summary>删除若干路径后重建组：不足 2 张的组剔除，保留项仍按原 keep 跟踪。</summary>
        public static List<DuplicateGroup> RemovePaths(IList<DuplicateGroup> groups, ISet<string> removed)
        {
            var rebuilt = new List<DuplicateGroup>();
            if (groups == null) return rebuilt;
            foreach (DuplicateGroup group in groups)
            {
                ImageInfo keep = group.KeepImage;
                string keepPath = keep != null ? keep.Path : "";
                var images = new List<ImageInfo>();
                foreach (ImageInfo image in group.Images)
                    if (!removed.Contains(image.Path)) images.Add(image);
                if (images.Count < 2) continue;
                int keepIndex = 0;
                for (int i = 0; i < images.Count; i++)
                    if (images[i].Path == keepPath) { keepIndex = i; break; }
                var diagnostics = new List<PairDiagnostic>();
                foreach (PairDiagnostic diag in group.Diagnostics)
                    if (!removed.Contains(diag.Left) && !removed.Contains(diag.Right)) diagnostics.Add(diag);
                rebuilt.Add(new DuplicateGroup { Images = images, Keep = keepIndex, Diagnostics = diagnostics });
            }
            return rebuilt;
        }
    }
}
