using System;
using System.Linq;
using System.Windows;
using Zapret.Core;

namespace Zapret.App;

/// <summary>
/// Swaps the palette dictionary at runtime. Control styles use DynamicResource,
/// so every open window and view follows the selected theme immediately.
/// </summary>
public static class ThemeManager
{
    private const string DarkSource = "ThemeDark.xaml";
    private const string LightSource = "ThemeLight.xaml";

    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    public static void Apply(AppTheme theme)
    {
        var app = Application.Current;
        if (app is null) return;

        var dictionaries = app.Resources.MergedDictionaries;
        var old = dictionaries.FirstOrDefault(IsPalette);
        var palette = new ResourceDictionary
        {
            Source = new Uri(theme == AppTheme.Dark ? DarkSource : LightSource, UriKind.Relative)
        };

        if (old is not null)
        {
            var index = dictionaries.IndexOf(old);
            dictionaries[index] = palette;
        }
        else
        {
            dictionaries.Insert(0, palette);
        }

        Current = theme;

        foreach (Window window in app.Windows)
            WindowChrome.UseThemeTitleBar(window, theme == AppTheme.Dark);
    }

    private static bool IsPalette(ResourceDictionary dictionary)
    {
        var source = dictionary.Source?.OriginalString ?? "";
        return source.EndsWith(DarkSource, StringComparison.OrdinalIgnoreCase) ||
               source.EndsWith(LightSource, StringComparison.OrdinalIgnoreCase);
    }
}
