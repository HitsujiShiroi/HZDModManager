using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HZDModManager.Services;

namespace HZDModManager
{
    public partial class App : Application
    {
        private const string InstanceMutexName = "Local\\HZDModManager.SingleInstance";
        private Mutex? _instanceMutex;
        private bool _ownsInstanceMutex;

        public App()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            ModManagerLogger.LogError("dispatcher-unhandled-exception", e.Exception);
            e.Handled = true;
            MessageBox.Show(
                $"Ocurrió un error inesperado. El detalle se guardó en Data\\modmanager.log.{Environment.NewLine}{Environment.NewLine}{e.Exception.Message}",
                "Error inesperado", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            ModManagerLogger.LogError("unobserved-task-exception", e.Exception);
            e.SetObserved();
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            Dispatcher.BeginInvoke(new Action(() => MessageBox.Show(
                $"Una tarea en segundo plano encontró un error. El detalle se guardó en Data\\modmanager.log.{Environment.NewLine}{Environment.NewLine}{e.Exception.GetBaseException().Message}",
                "Error en segundo plano", MessageBoxButton.OK, MessageBoxImage.Warning)));
        }

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out bool createdNew);
            _ownsInstanceMutex = createdNew;

            string? incomingArg = e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0])
                ? e.Args[0]
                : null;

            if (!createdNew)
            {
                bool isNxmUrl = incomingArg?.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase) == true;
                bool forwarded = incomingArg != null &&
                    await NxmProtocolService.TryForwardArgumentToRunningInstanceAsync(incomingArg);
                if (!isNxmUrl && (incomingArg == null || !forwarded))
                {
                    MessageBox.Show(
                        "HZD Mod Manager ya está abierto.",
                        "Instancia existente", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                Shutdown();
                return;
            }

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            mainWindow.Show();

            // Escuchar futuros enlaces nxm:// mientras la app sigue abierta
            NxmProtocolService.StartListening(arg =>
            {
                Dispatcher.Invoke(async () =>
                {
                    if (mainWindow.WindowState == WindowState.Minimized)
                        mainWindow.WindowState = WindowState.Normal;
                    mainWindow.Activate();
                    await mainWindow.ProcessExternalArgumentAsync(arg);
                });
            });

            if (incomingArg != null)
            {
                await mainWindow.ProcessExternalArgumentAsync(incomingArg);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_ownsInstanceMutex)
                _instanceMutex?.ReleaseMutex();

            _instanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}