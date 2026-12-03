using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DigitalClock
{
    public class TrayIconManager : IDisposable
    {
        private readonly InstanceCoordinator _coordinator;
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Font _regularMenuFont;
        private readonly Font _boldMenuFont;
        private string _latestTimeText = string.Empty;

        public TrayIconManager(InstanceCoordinator coordinator)
        {
            _coordinator = coordinator;
            var baseFont = SystemFonts.MenuFont ?? new Font("Segoe UI", 9f);
            _regularMenuFont = new Font(baseFont, FontStyle.Regular);
            _boldMenuFont = new Font(baseFont, FontStyle.Bold);

            Icon? appIcon = LoadTrayIcon();

            _notifyIcon = new NotifyIcon
            {
                Icon = appIcon,
                Text = "Digital Clock",
                Visible = SettingsManager.Current.ShowTrayIcon
            };

            _menu = new ContextMenuStrip();
            _menu.Opening += (_, _) => RebuildContextMenu();
            RebuildContextMenu();

            _notifyIcon.ContextMenuStrip = _menu;

            _notifyIcon.DoubleClick += (_, _) => _coordinator.ShowAllOpenInstances();
            _notifyIcon.Click += (_, e) =>
            {
                if (e is MouseEventArgs me && me.Button == MouseButtons.Left)
                {
                    _coordinator.ShowAllOpenInstances();
                }
            };
        }

        private static Icon LoadTrayIcon()
        {
            try
            {
                var iconUri = new Uri("pack://application:,,,/accessories-clock.ico");
                var streamInfo = System.Windows.Application.GetResourceStream(iconUri);
                if (streamInfo != null)
                {
                    using var stream = streamInfo.Stream;
                    return new Icon(stream);
                }
            }
            catch { }

            try
            {
                string directIco = Path.Combine(AppContext.BaseDirectory, "accessories-clock.ico");
                if (File.Exists(directIco))
                {
                    return new Icon(directIco);
                }
            }
            catch { }

            try
            {
                string? exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DigitalClock.exe");
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    var extracted = Icon.ExtractAssociatedIcon(exePath);
                    if (extracted != null) return extracted;
                }
            }
            catch { }

            return SystemIcons.Application;
        }

        private void RebuildContextMenu()
        {
            _menu.Items.Clear();

            string headerLabel = string.IsNullOrEmpty(_latestTimeText)
                ? "🕒 Digital Clock"
                : $"🕒 Digital Clock  ({_latestTimeText})";

            var headerItem = new ToolStripMenuItem(headerLabel)
            {
                Font = _boldMenuFont
            };
            headerItem.Click += (_, _) => _coordinator.ShowAllOpenInstances();
            _menu.Items.Add(headerItem);

            _menu.Items.Add(new ToolStripSeparator());

            var newInstanceItem = new ToolStripMenuItem("➕ New Clock Instance", null, (_, _) => _coordinator.CreateAndOpenNewInstance());
            _menu.Items.Add(newInstanceItem);

            var duplicateSource = SettingsManager.Current.Instances.FirstOrDefault(i => _coordinator.OpenWindows.ContainsKey(i.Id))
                                  ?? SettingsManager.Current.DefaultInstance;
            var duplicateItem = new ToolStripMenuItem($"📋 Duplicate \"{duplicateSource.Name}\"", null, (_, _) => _coordinator.DuplicateAndOpenInstance(duplicateSource.Id));
            _menu.Items.Add(duplicateItem);

            _menu.Items.Add(new ToolStripSeparator());

            var instances = SettingsManager.Current.Instances;
            bool canDelete = instances.Count > 1;

            foreach (var inst in instances)
            {
                bool isOpen = _coordinator.OpenWindows.TryGetValue(inst.Id, out var openWin) && openWin.IsVisible;
                string statusPrefix = isOpen ? "●" : "○";
                var instanceMenu = new ToolStripMenuItem($"{statusPrefix} {inst.Name}");
                if (isOpen)
                {
                    instanceMenu.Font = _boldMenuFont;
                    instanceMenu.DropDown.Font = _regularMenuFont;
                }

                string instId = inst.Id;

                var showHideItem = new ToolStripMenuItem(
                    isOpen ? "🙈 Hide / Close Clock" : "👁 Show Clock",
                    null,
                    (_, _) => _coordinator.ToggleInstance(instId));
                instanceMenu.DropDownItems.Add(showHideItem);

                var settingsItem = new ToolStripMenuItem(
                    "⚙ Settings...",
                    null,
                    (_, _) => _coordinator.OpenSettingsForInstance(instId));
                instanceMenu.DropDownItems.Add(settingsItem);

                var dupInstItem = new ToolStripMenuItem(
                    "📋 Duplicate Instance",
                    null,
                    (_, _) => _coordinator.DuplicateAndOpenInstance(instId));
                instanceMenu.DropDownItems.Add(dupInstItem);

                instanceMenu.DropDownItems.Add(new ToolStripSeparator());

                var alwaysOnTopItem = new ToolStripMenuItem("📌 Always on Top", null, (_, _) =>
                    UpdateInstance(instId, t => t.Behavior.AlwaysOnTop = !t.Behavior.AlwaysOnTop))
                {
                    Checked = inst.Behavior.AlwaysOnTop
                };
                instanceMenu.DropDownItems.Add(alwaysOnTopItem);

                var lockPosItem = new ToolStripMenuItem("🔒 Lock Position", null, (_, _) =>
                    UpdateInstance(instId, t => t.Behavior.LockPosition = !t.Behavior.LockPosition))
                {
                    Checked = inst.Behavior.LockPosition
                };
                instanceMenu.DropDownItems.Add(lockPosItem);

                var clickThroughItem = new ToolStripMenuItem("👻 Click-Through Mode", null, (_, _) =>
                    UpdateInstance(instId, t => t.Behavior.ClickThrough = !t.Behavior.ClickThrough))
                {
                    Checked = inst.Behavior.ClickThrough
                };
                instanceMenu.DropDownItems.Add(clickThroughItem);

                // Time Format Submenu
                var formatMenu = new ToolStripMenuItem("⏱ Time Format");
                formatMenu.DropDownItems.Add(new ToolStripMenuItem("12-Hour Format (AM/PM)", null, (_, _) =>
                    UpdateInstance(instId, t => t.General.Is24HourFormat = false))
                {
                    Checked = !inst.General.Is24HourFormat
                });

                formatMenu.DropDownItems.Add(new ToolStripMenuItem("24-Hour Format", null, (_, _) =>
                    UpdateInstance(instId, t => t.General.Is24HourFormat = true))
                {
                    Checked = inst.General.Is24HourFormat
                });

                formatMenu.DropDownItems.Add(new ToolStripSeparator());
                formatMenu.DropDownItems.Add(new ToolStripMenuItem("Show Seconds", null, (_, _) =>
                    UpdateInstance(instId, t => t.General.ShowSeconds = !t.General.ShowSeconds))
                {
                    Checked = inst.General.ShowSeconds
                });
                instanceMenu.DropDownItems.Add(formatMenu);

                // Position & Snap Submenu
                var posMenu = new ToolStripMenuItem("🖥 Position & Snap");
                posMenu.DropDownItems.Add(new ToolStripMenuItem("🎯 Snap to Primary Screen", null, (_, _) =>
                    _coordinator.OpenInstance(instId).SnapTo(SnapPosition.Center, Screen.PrimaryScreen)));
                posMenu.DropDownItems.Add(new ToolStripSeparator());
                posMenu.DropDownItems.Add(new ToolStripMenuItem("↺ Reset Size to Screen Border", null, (_, _) =>
                    _coordinator.OpenInstance(instId).ResetSizeToScreenDefault()));
                posMenu.DropDownItems.Add(new ToolStripSeparator());
                posMenu.DropDownItems.Add(new ToolStripMenuItem("✛ Center Screen", null, (_, _) => _coordinator.OpenInstance(instId).SnapTo(SnapPosition.Center)));
                posMenu.DropDownItems.Add(new ToolStripMenuItem("↗ Snap Top-Right", null, (_, _) => _coordinator.OpenInstance(instId).SnapTo(SnapPosition.TopRight)));
                posMenu.DropDownItems.Add(new ToolStripMenuItem("↘ Snap Bottom-Right", null, (_, _) => _coordinator.OpenInstance(instId).SnapTo(SnapPosition.BottomRight)));
                posMenu.DropDownItems.Add(new ToolStripMenuItem("↖ Snap Top-Left", null, (_, _) => _coordinator.OpenInstance(instId).SnapTo(SnapPosition.TopLeft)));
                posMenu.DropDownItems.Add(new ToolStripMenuItem("↙ Snap Bottom-Left", null, (_, _) => _coordinator.OpenInstance(instId).SnapTo(SnapPosition.BottomLeft)));
                instanceMenu.DropDownItems.Add(posMenu);

                var startWithWindowsItem = new ToolStripMenuItem("🚀 Start with Windows", null, (_, _) =>
                    UpdateInstance(instId, t => t.Behavior.StartWithWindows = !t.Behavior.StartWithWindows))
                {
                    Checked = inst.Behavior.StartWithWindows
                };
                instanceMenu.DropDownItems.Add(startWithWindowsItem);

                instanceMenu.DropDownItems.Add(new ToolStripSeparator());

                var deleteItem = new ToolStripMenuItem("🗑 Delete Instance", null, (_, _) => _coordinator.DeleteInstance(instId))
                {
                    Enabled = canDelete
                };
                instanceMenu.DropDownItems.Add(deleteItem);

                _menu.Items.Add(instanceMenu);
            }

            _menu.Items.Add(new ToolStripSeparator());

            var exitItem = new ToolStripMenuItem("❌ Exit DigitalClock", null, (_, _) => _coordinator.ExitAll());
            _menu.Items.Add(exitItem);
        }

        private void UpdateInstance(string instId, Action<AppSettings> mutate)
        {
            var target = SettingsManager.Current.FindInstance(instId);
            if (target == null) return;
            mutate(target);
            SettingsManager.Current.Save();
            if (_coordinator.OpenWindows.TryGetValue(instId, out var w))
            {
                w.ApplySettings(target);
            }
        }

        public void RefreshState()
        {
            _notifyIcon.Visible = SettingsManager.Current.ShowTrayIcon;
            if (_menu.Visible)
            {
                RebuildContextMenu();
            }
        }

        public void UpdateTimeText(string timeText, int activeCount)
        {
            _latestTimeText = timeText;
            string suffix = activeCount > 1 ? $" ({activeCount} clocks)" : string.Empty;
            string tip = $"Digital Clock - {timeText}{suffix}";
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (_notifyIcon.Text != tip)
            {
                _notifyIcon.Text = tip;
            }
        }

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _regularMenuFont.Dispose();
            _boldMenuFont.Dispose();
        }
    }
}
