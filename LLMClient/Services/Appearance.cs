namespace LLMClient.Services;

internal static class Appearance
{
    private const string Key = "IsLightTheme";

    public static bool IsLight => Application.Current?.RequestedTheme != AppTheme.Dark;

    public static void Restore(Application app)
    {
        if (Preferences.ContainsKey(Key))
            app.UserAppTheme = Preferences.Get(Key, true) ? AppTheme.Light : AppTheme.Dark;
    }

    public static void SetLight(bool value)
    {
        Preferences.Set(Key, value);
        Application.Current?.UserAppTheme = value ? AppTheme.Light : AppTheme.Dark;
    }
}
