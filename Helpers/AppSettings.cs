using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DigitalClock
{
    public enum ColorSelectionMode
    {
        WindowsAccent,
        Preset,
        Custom
    }

    public class GeneralSettings
    {
        public bool Is24HourFormat { get; set; } = true;
        public bool ShowSeconds { get; set; } = false;
        public bool BlinkColon { get; set; } = false;
        public bool ShowDate { get; set; } = true;
        public string DateFormat { get; set; } = "dddd, dd MMMM yyyy";
        public string TimezoneId { get; set; } = "Local";
    }

    public class AppearanceSettings
    {
        public ColorSelectionMode ColorMode { get; set; } = ColorSelectionMode.WindowsAccent;
        public string CustomHexColor { get; set; } = "#00D4FF";
        public double Opacity { get; set; } = 0.95;
        public double Scale { get; set; } = 1.0;
        public string FontFamily { get; set; } = "DSEG7 Classic";
        public bool EnableDropShadow { get; set; } = true;
        public ClockBackgroundStyle BackgroundStyle { get; set; } = ClockBackgroundStyle.Transparent;
    }

    public class BehaviorSettings
    {
        public bool AlwaysOnTop { get; set; } = false;
        public bool StartWithWindows { get; set; } = false;
        public bool LockPosition { get; set; } = false;
        public bool ClickThrough { get; set; } = false;
        public bool ShowTrayIcon { get; set; } = true;
    }

    public class WindowPlacementSettings
    {
        public double? Left { get; set; }
        public double? Top { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }
        public int TargetScreenIndex { get; set; } = -1; // -1 means auto / primary
    }

    public class AppSettings
    {
        public string Id { get; set; } = "default";
        public string Name { get; set; } = "Clock 1";
        public bool IsOpen { get; set; } = true;
        public GeneralSettings General { get; set; } = new();
        public AppearanceSettings Appearance { get; set; } = new();
        public BehaviorSettings Behavior { get; set; } = new();
        public WindowPlacementSettings Placement { get; set; } = new();

        public AppSettings Clone()
        {
            var json = JsonSerializer.Serialize(this);
            return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
        }

        public void CopyFrom(AppSettings source)
        {
            var cloned = source.Clone();
            Name = cloned.Name;
            General = cloned.General;
            Appearance = cloned.Appearance;
            Behavior = cloned.Behavior;
            Placement = cloned.Placement;
        }
    }

    public class HotkeyBinding
    {
        public bool Win { get; set; }
        public bool Ctrl { get; set; }
        public bool Alt { get; set; }
        public bool Shift { get; set; }
        public string Key { get; set; } = string.Empty;

        public bool IsConfigured => !string.IsNullOrWhiteSpace(Key);

        public HotkeyBinding Clone() => new()
        {
            Win = Win,
            Ctrl = Ctrl,
            Alt = Alt,
            Shift = Shift,
            Key = Key
        };

        public string FormatDisplay()
        {
            if (!IsConfigured) return "Disabled";

            var parts = new List<string>();
            if (Win) parts.Add("Win");
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            parts.Add(FormatKeyName(Key));
            return string.Join(" + ", parts);
        }

        private static string FormatKeyName(string key) => key switch
        {
            "OemOpenBrackets" or "Oem4" => "[",
            "OemCloseBrackets" or "Oem6" => "]",
            "OemComma" => ",",
            "OemPeriod" => ".",
            "OemMinus" => "-",
            "OemPlus" => "=",
            "OemSemicolon" or "Oem1" => ";",
            "OemQuestion" or "Oem2" => "/",
            "OemTilde" or "Oem3" => "`",
            "OemPipe" or "Oem5" => "\\",
            "OemQuotes" or "Oem7" => "'",
            _ when key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1]) => key[1].ToString(),
            _ => key
        };

        public static HotkeyBinding CreateDefaultOpenSettings() => new()
        {
            Win = true,
            Ctrl = true,
            Alt = true,
            Shift = false,
            Key = "OemOpenBrackets"
        };

        public static HotkeyBinding CreateDefaultToggleClickThrough() => new()
        {
            Win = true,
            Ctrl = true,
            Alt = true,
            Shift = false,
            Key = "OemCloseBrackets"
        };
    }

    public class AppConfig
    {
        public int Version { get; set; } = 2;
        public bool ShowTrayIcon { get; set; } = true;
        public HotkeyBinding OpenSettingsHotkey { get; set; } = HotkeyBinding.CreateDefaultOpenSettings();
        public HotkeyBinding ToggleClickThroughHotkey { get; set; } = HotkeyBinding.CreateDefaultToggleClickThrough();
        public List<AppSettings> Instances { get; set; } = new();
    }
}
