using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ScreenSnap.Models;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

public sealed record ThemeDescriptor(AppTheme Theme, string DisplayName, bool IsDark, Uri ResourceUri);

public static class ThemeService
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    public static readonly IReadOnlyList<ThemeDescriptor> ConcreteThemes = new ThemeDescriptor[]
    {
        new(AppTheme.Light, "Светлая (Catppuccin Latte)", false, new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Light.xaml", UriKind.Absolute)),
        new(AppTheme.RosePineDawn, "Тёплая светлая (Rosé Pine Dawn)", false, new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.RosePineDawn.xaml", UriKind.Absolute)),
        new(AppTheme.Frappe, "Мягкая тёмная (Catppuccin Frappé)", true, new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Frappe.xaml", UriKind.Absolute)),
        new(AppTheme.Nord, "Скандинавская (Nord Frost)", true, new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Nord.xaml", UriKind.Absolute)),
        new(AppTheme.Everforest, "Хвойная (Everforest Soft)", true, new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Everforest.xaml", UriKind.Absolute)),
        new(AppTheme.Dark, "Тёмная (Catppuccin Mocha)", true, new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Dark.xaml", UriKind.Absolute))
    };

    public static event EventHandler<bool>? ThemeChanged;

    private static bool _monitoringSystemTheme;

    public static AppTheme CurrentSetting { get; private set; } = AppTheme.System;
    public static AppTheme ActiveConcreteTheme { get; private set; } = AppTheme.Dark;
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

    public static AppTheme ResolveConcreteTheme(AppTheme theme)
    {
        if (theme == AppTheme.System)
            return IsWindowsLightThemeEnabled() ? AppTheme.Light : AppTheme.Dark;

        return ConcreteThemes.Any(t => t.Theme == theme) ? theme : AppTheme.Dark;
    }

    public static Uri GetThemeUri(AppTheme theme)
    {
        AppTheme concrete = ResolveConcreteTheme(theme);
        return ConcreteThemes.First(t => t.Theme == concrete).ResourceUri;
    }

    public static bool ResolveIsDark(AppTheme theme)
    {
        AppTheme concrete = ResolveConcreteTheme(theme);
        return ConcreteThemes.First(t => t.Theme == concrete).IsDark;
    }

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
        AppTheme concrete = ResolveConcreteTheme(theme);
        ActiveConcreteTheme = concrete;
        ThemeDescriptor desc = ConcreteThemes.First(t => t.Theme == concrete);
        IsDark = desc.IsDark;

        if (Application.Current is not null)
        {
            var merged = Application.Current.Resources.MergedDictionaries;
            int existingIndex = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null && src.Contains("Themes/Colors.", StringComparison.OrdinalIgnoreCase))
                {
                    existingIndex = i;
                    break;
                }
            }

            var newDict = new ResourceDictionary { Source = desc.ResourceUri };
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
                NativeMethods.ApplyWindowChromeTheme(win, desc.IsDark);
            }
        }

        ThemeChanged?.Invoke(null, desc.IsDark);
    }

    public static Color GetColor(string key, Color fallback)
    {
        if (Application.Current?.Resources[key] is Color c)
            return c;

        return fallback;
    }

    public static Color GetAccentColor() => GetColor(
        "AccentColor",
        IsDark ? Color.FromRgb(137, 180, 250) : Color.FromRgb(30, 102, 245));
}
