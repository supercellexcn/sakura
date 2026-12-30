using System;
using System.Runtime.InteropServices;
using System.Windows;

namespace Sakura.Platform
{
    /// <summary>
    /// 系统集成：深浅色、高对比度、Windows 11 圆角/Mica 与沉浸式深色。
    /// 不直接访问注册表；深浅色通过 uxtheme 的系统查询导出获取（不可用时返回 null 由调用方回退）。
    /// </summary>
    public static class SystemIntegration
    {
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwaSystemBackdropType = 38;
        private const int DwmwcpRound = 2;
        private const int DwmsbtMainWindow = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // uxtheme 的公开导出序号：ShouldAppsUseDarkMode（结果取反即“应用是否使用浅色”）。
        [DllImport("uxtheme.dll", EntryPoint = "#132")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShouldAppsUseDarkMode();

        public static bool IsWindows11 => Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22000;

        /// <summary>系统应用是否使用深色主题；无法判断时返回 null。</summary>
        public static bool? SystemPrefersDark()
        {
            try
            {
                return ShouldAppsUseDarkMode();
            }
            catch
            {
                return null;
            }
        }

        public static bool HighContrastEnabled()
        {
            try
            {
                return SystemParameters.HighContrast;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Windows 11 原生窗口圆角；旧系统静默失败保持直角。</summary>
        public static bool EnableRoundedCorners(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                int preference = DwmwcpRound;
                return DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int)) == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>请求 Mica 系统背景；仅记录属性是否被接受，窗口本身仍保持不透明。</summary>
        public static bool EnableMica(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                int backdrop = DwmsbtMainWindow;
                return DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) == 0;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetImmersiveDark(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                int value = dark ? 1 : 0;
                return DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref value, sizeof(int)) == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
