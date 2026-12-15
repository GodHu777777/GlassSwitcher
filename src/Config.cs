using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GlassSwitcher
{
    public enum ThemeSetting
    {
        Auto,
        Light,
        Dark
    }

    public enum SizePreset
    {
        Compact,
        Standard,
        Large
    }

    public class AppConfig
    {
        public ThemeSetting Theme { get; set; }
        public SizePreset Size { get; set; }
        public bool RestoreMinimized { get; set; }
        public bool TaskbarOneClick { get; set; }

        public AppConfig()
        {
            Theme = ThemeSetting.Dark;
            Size = SizePreset.Standard;
            RestoreMinimized = true;
            TaskbarOneClick = true;
        }

        public static string ConfigPath
        {
            get
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(dir, "GlassSwitcherConfig.json");
            }
        }

        public bool ResolveIsLightTheme()
        {
            if (Theme == ThemeSetting.Light) return true;
            if (Theme == ThemeSetting.Dark) return false;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int)
                        {
                            return ((int)val) != 0;
                        }
                    }
                }
            }
            catch { }
            return true;
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            try
            {
                if (!File.Exists(ConfigPath))
                {
                    cfg.Save();
                    return cfg;
                }
                string text = File.ReadAllText(ConfigPath, Encoding.UTF8);

                Match mTheme = Regex.Match(text, "\"theme\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (mTheme.Success)
                {
                    string v = mTheme.Groups[1].Value.ToLowerInvariant();
                    if (v == "light") cfg.Theme = ThemeSetting.Light;
                    else if (v == "dark") cfg.Theme = ThemeSetting.Dark;
                    else cfg.Theme = ThemeSetting.Auto;
                }

                Match mSize = Regex.Match(text, "\"size\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (mSize.Success)
                {
                    string v = mSize.Groups[1].Value.ToLowerInvariant();
                    if (v == "compact") cfg.Size = SizePreset.Compact;
                    else if (v == "large") cfg.Size = SizePreset.Large;
                    else cfg.Size = SizePreset.Standard;
                }

                Match mRestore = Regex.Match(text, "\"restore_minimized\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
                if (mRestore.Success)
                {
                    cfg.RestoreMinimized = mRestore.Groups[1].Value.ToLowerInvariant() == "true";
                }

                Match mTaskbar = Regex.Match(text, "\"taskbar_one_click\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
                if (mTaskbar.Success)
                {
                    cfg.TaskbarOneClick = mTaskbar.Groups[1].Value.ToLowerInvariant() == "true";
                }
            }
            catch { }
            return cfg;
        }

        public void Save()
        {
            try
            {
                string themeStr = Theme == ThemeSetting.Light ? "light" : (Theme == ThemeSetting.Dark ? "dark" : "auto");
                string sizeStr = Size == SizePreset.Compact ? "compact" : (Size == SizePreset.Large ? "large" : "standard");
                string restoreStr = RestoreMinimized ? "true" : "false";
                string taskbarStr = TaskbarOneClick ? "true" : "false";
                string json = string.Format(
                    "{{\r\n  \"theme\": \"{0}\",\r\n  \"size\": \"{1}\",\r\n  \"restore_minimized\": {2},\r\n  \"taskbar_one_click\": {3}\r\n}}\r\n",
                    themeStr, sizeStr, restoreStr, taskbarStr);
                File.WriteAllText(ConfigPath, json, Encoding.UTF8);
            }
            catch { }
        }
    }
}
