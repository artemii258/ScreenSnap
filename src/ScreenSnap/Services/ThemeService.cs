using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ScreenSnap.Models;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

public static class ThemeService
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private static readonly Uri DarkUri = new("pack://application:,,,/ScreenSnap;component/Themes/Colors.Dark.xaml", UriKind.Absolute);
    private static readonly Uri LightUri = new("pack://application:,,,/ScreenSnap;component/Themes/Colors.Light.xaml", UriKind.Absolute);

    public static event EventHandler<bool>? ThemeChanged;

    private static bool _monitoringSystemTheme;

    public static AppTheme CurrentSetting { get; private set; } = AppTheme.System;
    public static bool IsDark { get; private set; } = true;

    public static void StartSystemThemeMonitoring()
    {
        if (_monitoringSystemTheme) return;
        _monitoringSystemTheme = true;
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
    }

    public static void StopSystemThemeMonitoring()
    {
        if (!_monitoringSystemTheme) return;
        _monitoringSystemTheme = false;
        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
    }

    private static void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || CurrentSetting != AppTheme.System)
            return;

        bool newIsDark = ResolveIsDark(AppTheme.System);
        if (newIsDark == IsDark)
            return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null)
        {
            dispatcher.BeginInvoke(() => ApplyTheme(AppTheme.System));
        }
    }

    public static bool ResolveIsDark(AppTheme theme) => theme switch
    {
        AppTheme.Light => false,
        AppTheme.Dark => true,
        _ => !IsWindowsLightThemeEnabled()
    };

    public static bool IsWindowsLightThemeEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            if (key?.GetValue(AppsUseLightThemeValue) is int val)
            {
                return val != 0;
            }
        }
        catch
        {
            // Fall back to dark theme if registry cannot be read
        }
        return false;
    }

    public static void ApplyTheme(AppTheme theme)
    {
        CurrentSetting = theme;
        bool isDark = ResolveIsDark(theme);
        IsDark = isDark;

        if (Application.Current is not null)
        {
            var merged = Application.Current.Resources.MergedDictionaries;
            var targetUri = isDark ? DarkUri : LightUri;

            int existingIndex = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null && (src.Contains("Colors.Dark.xaml", StringComparison.OrdinalIgnoreCase)
                                        || src.Contains("Colors.Light.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    existingIndex = i;
                    break;
                }
            }

            var newDict = new ResourceDictionary { Source = targetUri };
            if (existingIndex >= 0)
            {
                merged[existingIndex] = newDict;
            }
            else
            {
                merged.Insert(0, newDict);
            }

            foreach (Window win in Application.Current.Windows)
            {
                NativeMethods.ApplyWindowChromeTheme(win, isDark);
            }
        }

        ThemeChanged?.Invoke(null, isDark);
    }

    public static Color GetAccentColor() => IsDark
        ? Color.FromRgb(137, 180, 250)  // Catppuccin Mocha Blue (#89B4FA)
        : Color.FromRgb(30, 102, 245);  // Catppuccin Latte Blue (#1E66F5)
}
