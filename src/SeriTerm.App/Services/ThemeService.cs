using Microsoft.UI.Xaml;

namespace SeriTerm.App.Services;

public enum ThemeMode
{
    Dark,
    Light,
    System,
}

public interface IThemeService
{
    ThemeMode Current { get; }
    ElementTheme RequestedTheme { get; }
    bool IsDarkEffective { get; }
    event EventHandler<ThemeMode>? ThemeChanged;
    void Apply(ThemeMode mode);
}

public sealed class ThemeService : IThemeService
{
    public ThemeMode Current { get; private set; } = ThemeMode.Dark;

    public ElementTheme RequestedTheme => Current switch
    {
        ThemeMode.Dark => ElementTheme.Dark,
        ThemeMode.Light => ElementTheme.Light,
        _ => ElementTheme.Default,
    };

    public bool IsDarkEffective => Current switch
    {
        ThemeMode.Dark => true,
        ThemeMode.Light => false,
        _ => Application.Current?.RequestedTheme == ApplicationTheme.Dark,
    };

    public event EventHandler<ThemeMode>? ThemeChanged;

    public void Apply(ThemeMode mode)
    {
        Current = mode;
        ThemeChanged?.Invoke(this, mode);
    }
}
