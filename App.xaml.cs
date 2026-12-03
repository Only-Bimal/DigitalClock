// Ignore Spelling: App

using System;
using System.Windows;

namespace DigitalClock
{
    public partial class App : Application
    {
        private InstanceCoordinator? _coordinator;

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += (s, args) =>
            {
                MessageBox.Show($"An unexpected error occurred:\n{args.Exception.Message}", "Digital Clock", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            base.OnStartup(e);

            _coordinator = new InstanceCoordinator();
            if (!_coordinator.TryAcquireSingleInstanceOrForward(e.Args))
            {
                Shutdown();
                return;
            }

            _coordinator.Start(e.Args);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _coordinator?.Dispose();
            _coordinator = null;
            base.OnExit(e);
        }
    }
}
