using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Lumora
{
    public partial class App : Application
    {
        private static Mutex _singleInstanceMutex;
        private static EventWaitHandle _showEvent;
        private Thread _wakeListenerThread;
        private volatile bool _stopListener;

        private const string MutexName = @"Local\Lumora_DesktopDashboard_SingleInstance";
        private const string ShowEventName = @"Local\Lumora_DesktopDashboard_ShowEvent";

        protected override void OnStartup(StartupEventArgs e)
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, MutexName, out createdNew);

            if (!createdNew)
            {
                // Signal the existing running Lumora instance to show itself, then exit cleanly
                try
                {
                    EventWaitHandle existingEvent = EventWaitHandle.OpenExisting(ShowEventName);
                    existingEvent.Set();
                    existingEvent.Dispose();
                }
                catch
                {
                }
                this.Shutdown(0);
                return;
            }

            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _wakeListenerThread = new Thread(ListenForWakeSignal);
            _wakeListenerThread.IsBackground = true;
            _wakeListenerThread.Start();

            base.OnStartup(e);
            this.DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        }

        private void ListenForWakeSignal()
        {
            while (!_stopListener)
            {
                try
                {
                    if (_showEvent != null && _showEvent.WaitOne(500))
                    {
                        if (_stopListener) break;
                        this.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            MainWindow win = this.MainWindow as MainWindow;
                            if (win != null)
                            {
                                win.BringDashboardToFront();
                            }
                        }));
                    }
                }
                catch
                {
                    break;
                }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _stopListener = true;
            try
            {
                if (_showEvent != null)
                {
                    _showEvent.Set();
                    _showEvent.Dispose();
                    _showEvent = null;
                }
            }
            catch { }
            try
            {
                if (_singleInstanceMutex != null)
                {
                    _singleInstanceMutex.ReleaseMutex();
                    _singleInstanceMutex.Dispose();
                    _singleInstanceMutex = null;
                }
            }
            catch { }
            base.OnExit(e);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogCrash(e.Exception);
            MessageBox.Show(
                "Lumora encountered an unexpected error:\n\n" + e.Exception.Message,
                "Lumora",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception ex = e.ExceptionObject as Exception;
            if (ex != null)
            {
                LogCrash(ex);
            }
        }

        private static void LogCrash(Exception ex)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Lumora");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(
                    Path.Combine(dir, "error.log"),
                    string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}{2}{2}", DateTime.Now, ex, Environment.NewLine));
            }
            catch { }
        }
    }
}
