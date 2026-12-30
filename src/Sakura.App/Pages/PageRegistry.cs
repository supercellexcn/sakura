using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Sakura.App.Services;

namespace Sakura.App.Pages
{
    public sealed class PageSpec
    {
        public string Key { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public string Icon { get; }
        public Func<AppServices, FrameworkElement> Factory { get; }

        public PageSpec(string key, string title, string subtitle, string icon, Func<AppServices, FrameworkElement> factory = null)
        {
            Key = key;
            Title = title;
            Subtitle = subtitle;
            Icon = icon;
            Factory = factory;
        }
    }

    public sealed class CategorySpec
    {
        public string Key { get; }
        public string Title { get; }
        public string Icon { get; }
        public IList<PageSpec> Pages { get; }

        public CategorySpec(string key, string title, string icon, IList<PageSpec> pages)
        {
            Key = key;
            Title = title;
            Icon = icon;
            Pages = pages;
        }
    }

    /// <summary>页面接口：后续阶段的真实功能页实现相同的忙碌/收尾契约。</summary>
    public interface IAppPage
    {
        bool IsBusy { get; }
        void Shutdown();
        Task<bool> ShutdownAndWaitAsync(TimeSpan timeout);
    }

    /// <summary>Segoe MDL2 Assets 线性图标名 → 字形（系统自带字体，不引入图标库）。</summary>
    public static class Icons
    {
        private static readonly Dictionary<string, string> Glyphs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "audio", "\uE8D6" }, { "info", "\uE946" }, { "classify", "\uE716" }, { "garbled", "\uE72C" },
            { "integrity", "\uE930" }, { "flac", "\uE8F1" }, { "trash", "\uE74D" }, { "image", "\uE91B" },
            { "duplicate", "\uE8C8" }, { "file", "\uE8B7" }, { "rename", "\uE70F" }, { "search", "\uE721" },
            { "gear", "\uE713" }, { "tool", "\uE90F" }, { "palette", "\uE790" }, { "opacity", "\uE71C" },
            { "power", "\uE7E8" }, { "log", "\uE8A5" }, { "imagefile", "\uE8B9" }, { "close", "\uE8BB" },
            { "minimize", "\uE921" }, { "maximize", "\uE922" }, { "restore", "\uE923" },
            { "chevron_down", "\uE70D" }, { "chevron_left", "\uE76B" }, { "chevron_right", "\uE76C" }, { "check", "\uE73E" }
        };

        public static string Glyph(string name)
        {
            if (!string.IsNullOrEmpty(name) && Glyphs.TryGetValue(name, out string glyph)) return glyph;
            return Glyphs["file"];
        }

        public static TextBlock Make(string name, double size = 16, string brushKey = "Brush.TextMuted")
        {
            var text = new TextBlock
            {
                Text = Glyph(name),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = size,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            if (!string.IsNullOrEmpty(brushKey)) text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            return text;
        }
    }

    public static class PageRegistry
    {
        public static readonly IList<CategorySpec> Categories = Build();

        private static IList<CategorySpec> Build()
        {
            return new List<CategorySpec>
            {
                new CategorySpec("audio", "音声", "audio", new List<PageSpec>
                {
                    new PageSpec("audio.info", "信息补全", "补全编号、全年龄、声优与标题文件夹", "info", s => new InfoCompletionPage(s)),
                    new PageSpec("audio.classify", "按声优归类", "按固定声优优先级把作品移动到声优文件夹", "classify", s => new ClassifyPage(s)),
                    new PageSpec("audio.garbled", "乱码恢复", "测试并修复解压后的乱码文件名", "garbled", s => new GarbledRestorePage(s)),
                    new PageSpec("audio.integrity", "完整性校验", "用 FFmpeg 检查图片/音频是否损坏，支持 FLAC", "integrity", s => new IntegrityCheckPage(s)),
                    new PageSpec("audio.flac", "转为 FLAC 并校验", "WAV 转 FLAC 并校验，或仅校验目标路径中的 FLAC", "flac", s => new FlacConvertPage(s)),
                    new PageSpec("audio.no_sound", "删除无音效文件", "查找名称含无音效关键词的文件夹，逐个审核或一键删除全部", "trash", s => new NoSoundFoldersPage(s))
                }),
                new CategorySpec("image", "图片", "image", new List<PageSpec>
                {
                    new PageSpec("image.duplicate", "重复图片查找", "在单个或两个文件夹中查找重复图片，支持缓存、工作线程与应用内预览", "duplicate", s => new ImageDuplicatePage(s))
                }),
                new CategorySpec("file", "文件", "file", new List<PageSpec>
                {
                    new PageSpec("file.rename", "批量重命名", "规则链批量重命名：范围筛选、模板命名、冲突处理与撤销", "rename", s => new BatchRenamePage(s)),
                    new PageSpec("file.compare", "文件夹对比", "对比两个目录的子文件夹结构，双向移动或复制对方缺失的文件夹", "search", s => new FolderComparePage(s))
                })
            };
        }

        public static Dictionary<string, PageSpec> Map()
        {
            var map = new Dictionary<string, PageSpec>(StringComparer.Ordinal);
            foreach (CategorySpec category in Categories)
                foreach (PageSpec page in category.Pages) map[page.Key] = page;
            return map;
        }
    }

    /// <summary>P1 占位页：只展示功能说明卡片，真实页面在 P2-P4 替换。</summary>
    public sealed class PlaceholderPage : UserControl, IAppPage
    {
        public bool IsBusy => false;

        public PlaceholderPage(PageSpec spec)
        {
            Margin = new Thickness(24, 20, 24, 24);
            var card = new Border { VerticalAlignment = VerticalAlignment.Top };
            card.SetResourceReference(StyleProperty, "Card");

            var stack = new StackPanel();
            var title = new TextBlock { Text = spec.Title };
            title.SetResourceReference(TextBlock.StyleProperty, "SectionTitle");
            var subtitle = new TextBlock
            {
                Text = spec.Subtitle,
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            subtitle.SetResourceReference(TextBlock.StyleProperty, "Caption");
            var state = new TextBlock
            {
                Text = "界面框架已就绪，功能逻辑将在后续阶段移植。",
                Margin = new Thickness(0, 16, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            state.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            state.FontSize = 13;
            stack.Children.Add(title);
            stack.Children.Add(subtitle);
            stack.Children.Add(state);
            card.Child = stack;
            Content = card;
        }

        public void Shutdown() { }
        public Task<bool> ShutdownAndWaitAsync(TimeSpan timeout) { Shutdown(); return Task.FromResult(true); }
    }
}
