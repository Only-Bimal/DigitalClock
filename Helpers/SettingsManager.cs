using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace DigitalClock
{
    public class SettingsManager
    {
        private static readonly Lazy<SettingsManager> _lazy = new(() => new SettingsManager());
        public static SettingsManager Current => _lazy.Value;

        private const string RunRegistryKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "DigitalClock";

        public AppConfig Config { get; private set; } = new();
        public IReadOnlyList<AppSettings> Instances => Config.Instances;
        public AppSettings DefaultInstance => Config.Instances[0];
        public string ConfigFilePath { get; private set; } = string.Empty;
        public bool IsPortableMode { get; private set; }

        public bool ShowTrayIcon
        {
            get => Config.ShowTrayIcon;
            set => Config.ShowTrayIcon = value;
        }

        public event Action<AppSettings>? SettingsChanged;
        public event Action? ConfigChanged;

        private SettingsManager()
        {
            DetermineConfigPath();
            Load();
        }

        private void DetermineConfigPath()
        {
            string appDir = AppContext.BaseDirectory;
            if (HasWriteAccessToDirectory(appDir))
            {
                ConfigFilePath = Path.Combine(appDir, "settings.json");
                IsPortableMode = true;
            }
            else
            {
                string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DigitalClock");
                ConfigFilePath = Path.Combine(appDataDir, "settings.json");
                IsPortableMode = false;
            }
        }

        private static bool HasWriteAccessToDirectory(string directoryPath)
        {
            try
            {
                string testFile = Path.Combine(directoryPath, $".perm_test_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(testFile, "test");
                File.Delete(testFile);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void Load()
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    string json = File.ReadAllText(ConfigFilePath);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("Instances", out var instancesProp) &&
                        instancesProp.ValueKind == JsonValueKind.Array)
                    {
                        var loadedConfig = JsonSerializer.Deserialize<AppConfig>(json);
                        if (loadedConfig != null && loadedConfig.Instances.Count > 0)
                        {
                            Config = loadedConfig;
                            NormalizeInstances();
                            if (EnsureStartupConsistency())
                            {
                                Save();
                            }
                            return;
                        }
                    }
                    else
                    {
                        // Migrate legacy single-instance settings.json into Instances[0]
                        var legacy = JsonSerializer.Deserialize<AppSettings>(json);
                        if (legacy != null)
                        {
                            legacy.Id = "default";
                            legacy.Name = "Clock 1";
                            legacy.IsOpen = true;
                            Config = new AppConfig
                            {
                                Version = 2,
                                ShowTrayIcon = legacy.Behavior.ShowTrayIcon,
                                Instances = new List<AppSettings> { legacy }
                            };
                            EnsureStartupConsistency();
                            Save();
                            return;
                        }
                    }
                }
            }
            catch
            {
                // Fall through to first-run initialization / legacy registry migration
            }

            var firstInstance = new AppSettings
            {
                Id = "default",
                Name = "Clock 1",
                IsOpen = true
            };
            TryMigrateLegacyRegistrySettings(firstInstance);

            Config = new AppConfig
            {
                Version = 2,
                ShowTrayIcon = firstInstance.Behavior.ShowTrayIcon,
                Instances = new List<AppSettings> { firstInstance }
            };
            EnsureStartupConsistency();
            Save();
        }

        private bool EnsureStartupConsistency()
        {
            bool changed = false;

            // Never start trapped with Click-Through active and Tray Icon hidden
            if (!Config.ShowTrayIcon && AnyInstanceHasClickThrough())
            {
                Config.ShowTrayIcon = true;
                changed = true;
            }

            // Migrate old Outlook-conflicting default (Win+Ctrl+Alt+O) and paired default (Win+Ctrl+Alt+G)
            if (IsHotkeyMatch(Config.OpenSettingsHotkey, win: true, ctrl: true, alt: true, shift: false, key: "O"))
            {
                Config.OpenSettingsHotkey = HotkeyBinding.CreateDefaultOpenSettings();
                changed = true;
            }

            if (IsHotkeyMatch(Config.ToggleClickThroughHotkey, win: true, ctrl: true, alt: true, shift: false, key: "G"))
            {
                Config.ToggleClickThroughHotkey = HotkeyBinding.CreateDefaultToggleClickThrough();
                changed = true;
            }

            return changed;
        }

        private static bool IsHotkeyMatch(HotkeyBinding? binding, bool win, bool ctrl, bool alt, bool shift, string key)
        {
            return binding != null &&
                   binding.Win == win &&
                   binding.Ctrl == ctrl &&
                   binding.Alt == alt &&
                   binding.Shift == shift &&
                   string.Equals(binding.Key, key, StringComparison.OrdinalIgnoreCase);
        }

        private void NormalizeInstances()
        {
            Config.OpenSettingsHotkey ??= HotkeyBinding.CreateDefaultOpenSettings();
            Config.ToggleClickThroughHotkey ??= HotkeyBinding.CreateDefaultToggleClickThrough();

            if (Config.Instances.Count == 0)
            {
                Config.Instances.Add(new AppSettings
                {
                    Id = "default",
                    Name = "Clock 1",
                    IsOpen = true
                });
            }

            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Config.Instances.Count; i++)
            {
                var inst = Config.Instances[i];
                inst.General ??= new GeneralSettings();
                inst.Appearance ??= new AppearanceSettings();
                inst.Behavior ??= new BehaviorSettings();
                inst.Placement ??= new WindowPlacementSettings();

                if (string.IsNullOrWhiteSpace(inst.Id) || !usedIds.Add(inst.Id))
                {
                    inst.Id = i == 0 && !usedIds.Contains("default")
                        ? "default"
                        : GenerateUniqueId($"clock-{i + 1}", usedIds);
                    usedIds.Add(inst.Id);
                }

                if (string.IsNullOrWhiteSpace(inst.Name))
                {
                    inst.Name = $"Clock {i + 1}";
                }
            }
        }

        private static string GenerateUniqueId(string preferredBase, ISet<string> existingIds)
        {
            string sanitized = SanitizeId(preferredBase);
            if (!existingIds.Contains(sanitized))
            {
                return sanitized;
            }

            int index = 2;
            while (existingIds.Contains($"{sanitized}-{index}"))
            {
                index++;
            }
            return $"{sanitized}-{index}";
        }

        public static string SanitizeId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "clock";
            var chars = raw.Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-')
                .ToArray();
            string result = new string(chars).Trim('-');
            return string.IsNullOrEmpty(result) ? "clock" : result;
        }

        private static void TryMigrateLegacyRegistrySettings(AppSettings settings)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\DigitalClock\Release")
                             ?? Registry.CurrentUser.OpenSubKey(@"Software\DigitalClock\Debug");
                if (key != null)
                {
                    var onTopVal = key.GetValue("OnTop");
                    if (onTopVal != null) settings.Behavior.AlwaysOnTop = Convert.ToBoolean(onTopVal);

                    var notifyVal = key.GetValue("NotifyIconVisible");
                    if (notifyVal != null) settings.Behavior.ShowTrayIcon = Convert.ToBoolean(notifyVal);

                    var leftVal = key.GetValue("Left");
                    if (leftVal != null) settings.Placement.Left = Convert.ToDouble(leftVal);

                    var topVal = key.GetValue("Top");
                    if (topVal != null) settings.Placement.Top = Convert.ToDouble(topVal);

                    var widthVal = key.GetValue("Width");
                    if (widthVal != null) settings.Placement.Width = Convert.ToDouble(widthVal);

                    var heightVal = key.GetValue("Height");
                    if (heightVal != null) settings.Placement.Height = Convert.ToDouble(heightVal);
                }

                // Check Run key
                using var runKey = Registry.CurrentUser.OpenSubKey(RunRegistryKey);
                if (runKey?.GetValue(AppName) != null || runKey?.GetValue("DigitalClock\\Release") != null)
                {
                    settings.Behavior.StartWithWindows = true;
                }
            }
            catch
            {
                // Silently ignore migration issues
            }
        }

        public bool AnyInstanceHasClickThrough(string? excludeInstanceId = null)
        {
            return Config.Instances.Any(i =>
                i.Behavior.ClickThrough &&
                (string.IsNullOrEmpty(excludeInstanceId) ||
                 !string.Equals(i.Id, excludeInstanceId, StringComparison.OrdinalIgnoreCase)));
        }

        public AppSettings? FindInstance(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName)) return null;

            return Config.Instances.FirstOrDefault(i =>
                       string.Equals(i.Id, idOrName, StringComparison.OrdinalIgnoreCase))
                   ?? Config.Instances.FirstOrDefault(i =>
                       string.Equals(i.Name, idOrName, StringComparison.OrdinalIgnoreCase));
        }

        public AppSettings CreateNewInstance(string? requestedId = null, string? requestedName = null)
        {
            var existingIds = new HashSet<string>(Config.Instances.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
            int nextNum = Config.Instances.Count + 1;
            while (Config.Instances.Any(i => string.Equals(i.Name, $"Clock {nextNum}", StringComparison.OrdinalIgnoreCase)))
            {
                nextNum++;
            }

            string name = string.IsNullOrWhiteSpace(requestedName) ? $"Clock {nextNum}" : requestedName.Trim();
            string id = GenerateUniqueId(string.IsNullOrWhiteSpace(requestedId) ? $"clock-{nextNum}" : requestedId, existingIds);

            var instance = new AppSettings
            {
                Id = id,
                Name = name,
                IsOpen = true
            };

            Config.Instances.Add(instance);
            Save();
            ConfigChanged?.Invoke();
            return instance;
        }

        public AppSettings DuplicateInstance(string sourceId)
        {
            var source = FindInstance(sourceId) ?? DefaultInstance;
            var existingIds = new HashSet<string>(Config.Instances.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);

            var clone = source.Clone();
            clone.Id = GenerateUniqueId($"{source.Id}-copy", existingIds);
            clone.Name = GenerateUniqueCopyName(source.Name);
            clone.IsOpen = true;

            if (clone.Placement.Left.HasValue) clone.Placement.Left += 32;
            if (clone.Placement.Top.HasValue) clone.Placement.Top += 32;

            Config.Instances.Add(clone);
            Save();
            ConfigChanged?.Invoke();
            return clone;
        }

        private string GenerateUniqueCopyName(string sourceName)
        {
            string baseName = $"{sourceName} (Copy)";
            if (!Config.Instances.Any(i => string.Equals(i.Name, baseName, StringComparison.OrdinalIgnoreCase)))
            {
                return baseName;
            }

            int n = 2;
            while (Config.Instances.Any(i => string.Equals(i.Name, $"{sourceName} (Copy {n})", StringComparison.OrdinalIgnoreCase)))
            {
                n++;
            }
            return $"{sourceName} (Copy {n})";
        }

        public bool DeleteInstance(string id)
        {
            if (Config.Instances.Count <= 1)
            {
                return false;
            }

            var target = FindInstance(id);
            if (target == null) return false;

            Config.Instances.Remove(target);
            Save();
            ConfigChanged?.Invoke();
            return true;
        }

        public void Save()
        {
            try
            {
                string? dir = Path.GetDirectoryName(ConfigFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(Config, options);
                File.WriteAllText(ConfigFilePath, json);

                // Synchronize shared Windows Startup Run key based on whether any instance starts with Windows
                bool anyStartup = Config.Instances.Any(i => i.Behavior.StartWithWindows);
                SyncWindowsStartup(anyStartup);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving settings: {ex.Message}");
            }
        }

        public void UpdateInstanceSettings(
            string id,
            AppSettings newSettings,
            bool? showTrayIcon = null,
            HotkeyBinding? openSettingsHotkey = null,
            HotkeyBinding? toggleClickThroughHotkey = null)
        {
            var target = FindInstance(id);
            if (target == null) return;

            string preservedName = string.IsNullOrWhiteSpace(newSettings.Name) ? target.Name : newSettings.Name.Trim();
            target.CopyFrom(newSettings);
            target.Name = preservedName;

            if (showTrayIcon.HasValue)
            {
                Config.ShowTrayIcon = showTrayIcon.Value;
            }

            if (openSettingsHotkey != null)
            {
                Config.OpenSettingsHotkey = openSettingsHotkey.Clone();
            }

            if (toggleClickThroughHotkey != null)
            {
                Config.ToggleClickThroughHotkey = toggleClickThroughHotkey.Clone();
            }

            Save();
            SettingsChanged?.Invoke(target);
            ConfigChanged?.Invoke();
        }

        public void NotifySettingsChanged(AppSettings settings)
        {
            SettingsChanged?.Invoke(settings);
        }

        public AppSettings ResetInstanceToDefaults(string id)
        {
            var existing = FindInstance(id) ?? DefaultInstance;
            var reset = new AppSettings
            {
                Id = existing.Id,
                Name = existing.Name,
                IsOpen = existing.IsOpen
            };

            UpdateInstanceSettings(existing.Id, reset);
            return existing;
        }

        public static void SyncWindowsStartup(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunRegistryKey, true);
                if (key == null) return;

                if (enable)
                {
                    string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DigitalClock.exe");
                    key.SetValue(AppName, $"\"{exePath}\" --startup");
                }
                else
                {
                    key.DeleteValue(AppName, false);
                    key.DeleteValue("DigitalClock\\Release", false);
                    key.DeleteValue("DigitalClock\\Debug", false);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Unable to update Windows startup: {ex.Message}");
            }
        }
    }
}
