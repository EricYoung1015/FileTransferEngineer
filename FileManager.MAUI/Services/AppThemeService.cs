using Microsoft.Maui.Storage;

namespace FileManager.Maui.Services;

public static class AppThemeService
{
    private const string PreferenceKey = "FileManager.ThemeMode";

    public static string GetSavedMode()
    {
        return Preferences.Default.Get(PreferenceKey, "System");
    }

    public static AppTheme GetEffectiveTheme()
    {
        var application = Application.Current;
        if (application?.UserAppTheme is AppTheme.Light or AppTheme.Dark)
        {
            return application.UserAppTheme;
        }

        return application?.RequestedTheme ?? AppTheme.Light;
    }

    public static string GetToggleText()
    {
        return GetEffectiveTheme() == AppTheme.Dark
            ? "切换到浅色"
            : "切换到深色";
    }

    public static void Initialize()
    {
        Apply(GetSavedMode(), persist: false);
    }

    public static void Toggle()
    {
        Apply(GetEffectiveTheme() == AppTheme.Dark ? "Light" : "Dark");
    }

    public static void Apply(string mode, bool persist = true)
    {
        if (persist)
        {
            Preferences.Default.Set(PreferenceKey, mode);
        }

        if (Application.Current is not { } application)
        {
            return;
        }

        application.UserAppTheme = mode switch
        {
            "Light" => AppTheme.Light,
            "Dark" => AppTheme.Dark,
            _ => AppTheme.Unspecified
        };
    }
}
