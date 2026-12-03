using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace DigitalClock
{
    public class InstanceCoordinator : IDisposable
    {
        private record IpcMessage(string Command, string? Argument = null);

        private readonly Dictionary<string, MainWindow> _openWindows = new(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _pipeCts = new();
        private Mutex? _singleInstanceMutex;
        private TrayIconManager? _trayIconManager;
        private HotkeyMessageWindow? _hotkeyWindow;
        private string _pipeName = string.Empty;
        private bool _isExitingAll;
        private bool _isDisposed;

        public IReadOnlyDictionary<string, MainWindow> OpenWindows => _openWindows;

        public bool TryAcquireSingleInstanceOrForward(string[] args)
        {
            string scopeHash = ComputeConfigScopeHash(SettingsManager.Current.ConfigFilePath);
            string mutexName = $"Local\\DigitalClock_Mutex_{scopeHash}";
            _pipeName = $"DigitalClock_Pipe_{scopeHash}";

            _singleInstanceMutex = new Mutex(true, mutexName, out bool createdNew);
            if (createdNew)
            {
                return true;
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;

            var parsed = ParseArgs(args);
            var msg = parsed switch
            {
                { IsStartup: true } => new IpcMessage("STARTUP"),
                { CreateNew: true } => new IpcMessage("NEW"),
                { TargetInstanceId: { Length: > 0 } id } => new IpcMessage("INSTANCE", id),
                _ => new IpcMessage("SHOW_ALL")
            };

            SendIpcCommand(_pipeName, msg);
            return false;
        }

        public void Start(string[] args)
        {
            if (!SettingsManager.Current.ShowTrayIcon && SettingsManager.Current.AnyInstanceHasClickThrough())
            {
                SettingsManager.Current.ShowTrayIcon = true;
                SettingsManager.Current.Save();
            }

            _trayIconManager = new TrayIconManager(this);
            _hotkeyWindow = new HotkeyMessageWindow(this);
            SettingsManager.Current.ConfigChanged += OnConfigChanged;

            StartPipeServer();

            var parsed = ParseArgs(args);
            if (parsed.IsStartup)
            {
                var startupInstances = SettingsManager.Current.Instances
                    .Where(i => i.Behavior.StartWithWindows)
                    .ToList();

                if (startupInstances.Count == 0)
                {
                    ExitAll(force: true);
                    return;
                }

                foreach (var inst in startupInstances)
                {
                    OpenInstance(inst.Id, activate: false);
                }
            }
            else if (parsed.CreateNew)
            {
                foreach (var inst in SettingsManager.Current.Instances.Where(i => i.IsOpen).ToList())
                {
                    OpenInstance(inst.Id, activate: false);
                }

                var created = SettingsManager.Current.CreateNewInstance();
                OpenInstance(created.Id, activate: true);
            }
            else if (!string.IsNullOrWhiteSpace(parsed.TargetInstanceId))
            {
                OpenOrCreateByTarget(parsed.TargetInstanceId);
            }
            else
            {
                var openInstances = SettingsManager.Current.Instances.Where(i => i.IsOpen).ToList();
                if (openInstances.Count == 0 && SettingsManager.Current.Instances.Count > 0)
                {
                    var first = SettingsManager.Current.DefaultInstance;
                    first.IsOpen = true;
                    SettingsManager.Current.Save();
                    openInstances.Add(first);
                }

                foreach (var inst in openInstances)
                {
                    OpenInstance(inst.Id, activate: false);
                }
            }

            RefreshTray();
        }

        private void OnConfigChanged()
        {
            Application.Current?.Dispatcher.BeginInvoke(() => RefreshTray());
        }

        public void RefreshTray()
        {
            _trayIconManager?.RefreshState();
        }

        public void UpdateTrayClockText(string sourceInstanceId, string timeText)
        {
            // Prefer showing the first open instance's time on the single tray tooltip
            var firstOpen = SettingsManager.Current.Instances.FirstOrDefault(i => _openWindows.ContainsKey(i.Id));
            if (firstOpen == null || string.Equals(firstOpen.Id, sourceInstanceId, StringComparison.OrdinalIgnoreCase))
            {
                _trayIconManager?.UpdateTimeText(timeText, _openWindows.Count);
            }
        }

        public MainWindow OpenInstance(string id, bool activate = true)
        {
            var inst = SettingsManager.Current.FindInstance(id) ?? SettingsManager.Current.DefaultInstance;
            if (!inst.IsOpen)
            {
                inst.IsOpen = true;
                SettingsManager.Current.Save();
            }

            if (_openWindows.TryGetValue(inst.Id, out var existing))
            {
                if (existing.Visibility != Visibility.Visible)
                {
                    existing.Show();
                }
                existing.WindowState = WindowState.Normal;
                if (activate)
                {
                    existing.Activate();
                }
                RefreshTray();
                return existing;
            }

            var window = new MainWindow(inst, this);
            _openWindows[inst.Id] = window;
            window.Closed += (_, _) =>
            {
                _openWindows.Remove(inst.Id);
                if (!_isExitingAll)
                {
                    RefreshTray();
                }
            };

            window.Show();
            if (activate)
            {
                window.Activate();
            }

            RefreshTray();
            return window;
        }

        public void OpenOrCreateByTarget(string targetIdOrName)
        {
            var existing = SettingsManager.Current.FindInstance(targetIdOrName);
            if (existing == null)
            {
                existing = SettingsManager.Current.CreateNewInstance(
                    requestedId: targetIdOrName,
                    requestedName: targetIdOrName);
            }

            OpenInstance(existing.Id, activate: true);
        }

        public void CreateAndOpenNewInstance()
        {
            var created = SettingsManager.Current.CreateNewInstance();
            OpenInstance(created.Id, activate: true);
        }

        public void DuplicateAndOpenInstance(string sourceId)
        {
            var duplicated = SettingsManager.Current.DuplicateInstance(sourceId);
            OpenInstance(duplicated.Id, activate: true);
        }

        public void CloseOrHideInstance(string id)
        {
            var inst = SettingsManager.Current.FindInstance(id);
            if (inst == null) return;

            if (!_openWindows.TryGetValue(inst.Id, out var win))
            {
                inst.IsOpen = false;
                SettingsManager.Current.Save();
                RefreshTray();
                return;
            }

            // Prevent trapping the user with zero visible clocks and no tray icon
            if (!SettingsManager.Current.ShowTrayIcon && _openWindows.Count <= 1)
            {
                var choice = MessageBox.Show(
                    win,
                    "The notification area (tray) icon is currently disabled.\n\nClosing this last clock window will exit Digital Clock. Do you want to exit?",
                    "Digital Clock",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Yes)
                {
                    ExitAll();
                }
                return;
            }

            if (!win.TryCloseSettingsForRemoval())
            {
                return;
            }

            inst.IsOpen = false;
            SettingsManager.Current.Save();
            win.CloseFromInstanceAction(savePlacement: true);
            RefreshTray();
        }

        public void ToggleInstance(string id)
        {
            if (_openWindows.TryGetValue(id, out var win) && win.IsVisible)
            {
                CloseOrHideInstance(id);
            }
            else
            {
                OpenInstance(id, activate: true);
            }
        }

        public void ShowAllOpenInstances()
        {
            if (_openWindows.Count == 0)
            {
                var toOpen = SettingsManager.Current.Instances.Where(i => i.IsOpen).ToList();
                if (toOpen.Count == 0 && SettingsManager.Current.Instances.Count > 0)
                {
                    toOpen.Add(SettingsManager.Current.DefaultInstance);
                }

                foreach (var inst in toOpen)
                {
                    OpenInstance(inst.Id, activate: true);
                }
                return;
            }

            foreach (var win in _openWindows.Values.ToList())
            {
                if (win.Visibility != Visibility.Visible)
                {
                    win.Show();
                }
                win.WindowState = WindowState.Normal;
                win.Activate();
            }
        }

        public void OpenSettingsForInstance(string id)
        {
            var win = OpenInstance(id, activate: true);
            win.OpenSettings();
        }

        public void DeleteInstance(string id)
        {
            if (SettingsManager.Current.Instances.Count <= 1)
            {
                MessageBox.Show(
                    "At least one clock instance must remain.",
                    "Digital Clock",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var inst = SettingsManager.Current.FindInstance(id);
            if (inst == null) return;

            var confirm = MessageBox.Show(
                $"Delete clock instance \"{inst.Name}\"?\nIts saved settings will be permanently removed.",
                "Delete Clock Instance",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            if (_openWindows.TryGetValue(inst.Id, out var win))
            {
                if (!win.TryCloseSettingsForRemoval())
                {
                    return;
                }
                win.CloseFromInstanceAction(savePlacement: false);
            }

            SettingsManager.Current.DeleteInstance(inst.Id);
            RefreshTray();
        }

        public void ExitAll(bool force = false)
        {
            if (_isExitingAll) return;
            _isExitingAll = true;

            try
            {
                var windows = _openWindows.Values.ToList();
                if (!force)
                {
                    foreach (var win in windows)
                    {
                        if (!win.PrepareForAppExit())
                        {
                            _isExitingAll = false;
                            return;
                        }
                    }
                }

                foreach (var win in windows)
                {
                    win.ForceCloseForAppExit();
                }
                _openWindows.Clear();

                Dispose();
                Application.Current?.Shutdown();
            }
            catch
            {
                _isExitingAll = false;
                throw;
            }
        }

        private void StartPipeServer()
        {
            Task.Run(async () =>
            {
                while (!_pipeCts.Token.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.In,
                            4,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous);

                        await server.WaitForConnectionAsync(_pipeCts.Token);
                        using var reader = new StreamReader(server, Encoding.UTF8);
                        string? line = await reader.ReadLineAsync(_pipeCts.Token);

                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            var msg = JsonSerializer.Deserialize<IpcMessage>(line);
                            if (msg != null)
                            {
                                Application.Current?.Dispatcher.BeginInvoke(() => HandleIpcMessage(msg));
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // Continue listening on transient pipe errors
                    }
                }
            }, _pipeCts.Token);
        }

        private void HandleIpcMessage(IpcMessage msg)
        {
            switch (msg.Command)
            {
                case "STARTUP":
                    foreach (var inst in SettingsManager.Current.Instances.Where(i => i.Behavior.StartWithWindows).ToList())
                    {
                        OpenInstance(inst.Id, activate: false);
                    }
                    break;

                case "NEW":
                    CreateAndOpenNewInstance();
                    break;

                case "INSTANCE":
                    if (!string.IsNullOrWhiteSpace(msg.Argument))
                    {
                        OpenOrCreateByTarget(msg.Argument);
                    }
                    break;

                case "SHOW_ALL":
                default:
                    ShowAllOpenInstances();
                    break;
            }
        }

        private static void SendIpcCommand(string pipeName, IpcMessage message)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                client.Connect(2000);
                using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                writer.WriteLine(JsonSerializer.Serialize(message));
            }
            catch
            {
                // Ignore if primary instance is exiting
            }
        }

        private sealed class ParsedArgs
        {
            public bool IsStartup { get; set; }
            public bool CreateNew { get; set; }
            public string? TargetInstanceId { get; set; }
        }

        private static ParsedArgs ParseArgs(string[] args)
        {
            var result = new ParsedArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--startup", StringComparison.OrdinalIgnoreCase))
                {
                    result.IsStartup = true;
                }
                else if (string.Equals(arg, "--new", StringComparison.OrdinalIgnoreCase))
                {
                    result.CreateNew = true;
                }
                else if (string.Equals(arg, "--instance", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    result.TargetInstanceId = args[++i];
                }
                else if (arg.StartsWith("--instance=", StringComparison.OrdinalIgnoreCase))
                {
                    result.TargetInstanceId = arg.Substring("--instance=".Length).Trim('"');
                }
            }
            return result;
        }

        private static string ComputeConfigScopeHash(string configPath)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(configPath.ToLowerInvariant()));
            return Convert.ToHexString(bytes)[..16];
        }

        public void OpenSettingsFromHotkey()
        {
            var target = SettingsManager.Current.Instances.FirstOrDefault(i => _openWindows.ContainsKey(i.Id))
                         ?? SettingsManager.Current.DefaultInstance;
            OpenSettingsForInstance(target.Id);
        }

        public void ToggleClickThroughFromHotkey()
        {
            var openList = SettingsManager.Current.Instances
                .Where(i => _openWindows.ContainsKey(i.Id))
                .ToList();

            var targets = openList.Count > 0
                ? openList
                : new List<AppSettings> { SettingsManager.Current.DefaultInstance };

            bool anyClickThrough = targets.Any(t => t.Behavior.ClickThrough);
            if (anyClickThrough)
            {
                foreach (var target in targets)
                {
                    if (target.Behavior.ClickThrough)
                    {
                        target.Behavior.ClickThrough = false;
                        if (_openWindows.TryGetValue(target.Id, out var win))
                        {
                            win.ApplySettings(target);
                        }
                    }
                }
            }
            else
            {
                var first = targets[0];
                first.Behavior.ClickThrough = true;
                if (!SettingsManager.Current.ShowTrayIcon)
                {
                    SettingsManager.Current.ShowTrayIcon = true;
                }
                if (_openWindows.TryGetValue(first.Id, out var win))
                {
                    win.ApplySettings(first);
                }
            }

            SettingsManager.Current.Save();
            RefreshTray();
        }

        public bool OpenSettingsHotkeyRegistered => _hotkeyWindow?.OpenSettingsRegistered ?? false;
        public bool ToggleClickThroughHotkeyRegistered => _hotkeyWindow?.ToggleClickThroughRegistered ?? false;

        public (bool OpenSettingsOk, bool ToggleClickThroughOk) ReloadHotkeys()
        {
            if (_hotkeyWindow == null) return (false, false);
            return _hotkeyWindow.RegisterConfiguredHotkeys();
        }

        private sealed class HotkeyMessageWindow : System.Windows.Forms.NativeWindow, IDisposable
        {
            private const int HotkeyOpenSettingsId = 1;
            private const int HotkeyToggleClickThroughId = 2;

            private readonly InstanceCoordinator _coordinator;
            public bool OpenSettingsRegistered { get; private set; }
            public bool ToggleClickThroughRegistered { get; private set; }

            public HotkeyMessageWindow(InstanceCoordinator coordinator)
            {
                _coordinator = coordinator;
                CreateHandle(new System.Windows.Forms.CreateParams
                {
                    Parent = new IntPtr(-3) // HWND_MESSAGE
                });

                RegisterConfiguredHotkeys();
            }

            public (bool OpenSettingsOk, bool ToggleClickThroughOk) RegisterConfiguredHotkeys()
            {
                UnregisterAll();

                OpenSettingsRegistered = TryRegister(HotkeyOpenSettingsId, SettingsManager.Current.Config.OpenSettingsHotkey);
                ToggleClickThroughRegistered = TryRegister(HotkeyToggleClickThroughId, SettingsManager.Current.Config.ToggleClickThroughHotkey);

                return (OpenSettingsRegistered, ToggleClickThroughRegistered);
            }

            private bool TryRegister(int id, HotkeyBinding? binding)
            {
                if (Handle == IntPtr.Zero || binding == null || !binding.IsConfigured)
                {
                    return false;
                }

                if (!Enum.TryParse<System.Windows.Input.Key>(binding.Key, true, out var key))
                {
                    return false;
                }

                int vk = System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
                if (vk <= 0)
                {
                    return false;
                }

                uint mods = NativeMethods.MOD_NOREPEAT;
                if (binding.Win) mods |= NativeMethods.MOD_WIN;
                if (binding.Ctrl) mods |= NativeMethods.MOD_CONTROL;
                if (binding.Alt) mods |= NativeMethods.MOD_ALT;
                if (binding.Shift) mods |= NativeMethods.MOD_SHIFT;

                return NativeMethods.RegisterHotKey(Handle, id, mods, (uint)vk);
            }

            private void UnregisterAll()
            {
                if (Handle == IntPtr.Zero) return;
                if (OpenSettingsRegistered)
                {
                    NativeMethods.UnregisterHotKey(Handle, HotkeyOpenSettingsId);
                    OpenSettingsRegistered = false;
                }
                if (ToggleClickThroughRegistered)
                {
                    NativeMethods.UnregisterHotKey(Handle, HotkeyToggleClickThroughId);
                    ToggleClickThroughRegistered = false;
                }
            }

            protected override void WndProc(ref System.Windows.Forms.Message m)
            {
                if (m.Msg == NativeMethods.WM_HOTKEY)
                {
                    int id = m.WParam.ToInt32();
                    if (id == HotkeyOpenSettingsId)
                    {
                        Application.Current?.Dispatcher.BeginInvoke(() => _coordinator.OpenSettingsFromHotkey());
                    }
                    else if (id == HotkeyToggleClickThroughId)
                    {
                        Application.Current?.Dispatcher.BeginInvoke(() => _coordinator.ToggleClickThroughFromHotkey());
                    }
                }

                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    UnregisterAll();
                    DestroyHandle();
                }
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            SettingsManager.Current.ConfigChanged -= OnConfigChanged;
            _pipeCts.Cancel();
            _pipeCts.Dispose();

            _hotkeyWindow?.Dispose();
            _hotkeyWindow = null;

            _trayIconManager?.Dispose();
            _trayIconManager = null;

            try
            {
                _singleInstanceMutex?.ReleaseMutex();
            }
            catch { }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
    }
}
