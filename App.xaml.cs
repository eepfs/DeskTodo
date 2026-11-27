using System;
using System.Threading;
using System.Windows;
using DeskTodo.Services;
using DeskTodo.Views;

namespace DeskTodo
{
    public partial class App : Application
    {
        private Mutex? _mutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            ThemeManager.Apply(ThemeManager.Parse(Store.LoadSettings().Theme));

            DispatcherUnhandledException += (_, args) =>
            {
                MessageBox.Show("程序出现异常：" + args.Exception.Message, "DeskTodo",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            _mutex = new Mutex(true, "DeskTodo_App_9C41F7B2", out var isNew);
            if (!isNew)
            {
                MessageBox.Show("DeskTodo 已经在运行了，请在桌面右下角的托盘里查看。",
                    "DeskTodo", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            MainWindow = new MainWindow();
            MainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
                // ignore
            }
            _mutex?.Dispose();
            base.OnExit(e);
        }
    }
}