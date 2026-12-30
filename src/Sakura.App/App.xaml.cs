using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Sakura.App.Dialogs;
using Sakura.App.Services;
using Sakura.Core.Configuration;

namespace Sakura.App
{
    public partial class App : Application
    {
        private ConfigStore _config;
        private AppServices _services;
        private ThemeManager _themeManager;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try { SetCurrentProcessExplicitAppUserModelID("sakura.desktop"); } catch { }

            _config = new ConfigStore();
            _services = new AppServices(_config);
            _themeManager = new ThemeManager(_config);
            _themeManager.Apply();

            var window = new MainWindow(_themeManager, _services);
            MainWindow = window;
            window.Show();

            if (_config.RecoveredFromCorruptFile)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    MessageDialog.Show(window, new MessageDialogOptions
                    {
                        Kind = MessageKind.Warning,
                        Title = "配置文件已重置",
                        Text = "配置文件无法解析，已使用默认设置启动。",
                        InformativeText = string.IsNullOrEmpty(_config.RecoveredBackupPath)
                            ? _config.LoadError
                            : "原文件已备份为：" + _config.RecoveredBackupPath
                    });
                }), DispatcherPriority.ApplicationIdle);
            }
        }
    }
}
