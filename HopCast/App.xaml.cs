// HopCast - Copyright (C) 2026 Bogdan Tanas
// SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace HopCast
{
    public partial class App : Application
    {
        private Mutex _single;

        public App()
        {
            Crash.Trace("---- HopCast starting");
            DispatcherUnhandledException += (s, e) =>
            {
                Crash.Report(e.Exception, "while running");
                e.Handled = true;   // keep the window alive; the problem is in the log
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash.Report(e.ExceptionObject as Exception, "(fatal)");
            TaskScheduler.UnobservedTaskException += (s, e) => { Crash.Log(e.Exception, "background task"); e.SetObserved(); };
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                bool first;
                _single = new Mutex(true, "HopCast.SingleInstance", out first);
                Crash.Trace("single-instance check: first=" + first);
                if (!first)
                {
                    MessageBox.Show("HopCast is already running. If you cannot see its window, open Task Manager, end \"HopCast\" and \"uxplay\", and try again.",
                                    "HopCast", MessageBoxButton.OK, MessageBoxImage.Information);
                    Shutdown();
                    return;
                }
                AppSettings settings = AppSettings.Load();
                Crash.Trace("settings loaded");
                ThemeManager.Apply(settings.Theme);
                Crash.Trace("theme applied: " + settings.Theme);
                var window = new MainWindow(settings);
                Crash.Trace("window created");
                MainWindow = window;
                window.Show();
                Crash.Trace("window shown");
            }
            catch (Exception ex)
            {
                Crash.Report(ex, "while starting");
                Shutdown(1);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Crash.Trace("exit");
            if (_single != null) _single.Dispose();
            base.OnExit(e);
        }
    }
}
