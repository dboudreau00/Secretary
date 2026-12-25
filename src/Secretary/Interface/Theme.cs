using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Secretary.Core;
using Microsoft.Win32;

namespace Secretary.Interface;

// Follows the Windows setting for light or dark apps, and high contrast.
static class Theme
{
  const string SettingsKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
  const int DarkTitleBar = 20;

  static ResourceDictionary? current;

  public static bool IsDark { get; private set; }

  public static event Action? Changed;

  public static void Follow()
  {
    Apply(IsDarkSetting());
    SystemEvents.UserPreferenceChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(new Action(() => Apply(IsDarkSetting())));
  }

  static bool IsDarkSetting() => Registry.GetValue(SettingsKey, "AppsUseLightTheme", 1) is 0;

  public static void Apply(bool isDark)
  {
    if (SystemParameters.HighContrast) isDark = SystemColors.WindowColor.R < 128;
    var colors = new ResourceDictionary { Source = new Uri($"/Secretary;component/Interface/{(isDark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
    if (SystemParameters.HighContrast) UseSystemColors(colors);

    var merged = Application.Current.Resources.MergedDictionaries;
    if (current is not null) merged.Remove(current);
    merged.Insert(0, current = colors);
    IsDark = isDark;
    foreach (Window window in Application.Current.Windows) PaintTitleBar(window);
    Changed?.Invoke();
  }

  static void UseSystemColors(ResourceDictionary colors)
  {
    foreach (string key in new[] { "Window", "Sheet" }) colors[key] = SystemColors.WindowBrush;
    foreach (string key in new[] { "SheetRaised", "Control" }) colors[key] = SystemColors.ControlBrush;
    foreach (string key in new[] { "Ink", "InkSoft", "Line", "Track" }) colors[key] = SystemColors.WindowTextBrush;
  }

  public static void PaintTitleBar(Window window)
  {
    IntPtr handle = new WindowInteropHelper(window).Handle;
    if (handle == IntPtr.Zero) return;
    int isDark = IsDark ? 1 : 0;
    Native.DwmSetWindowAttribute(handle, DarkTitleBar, ref isDark, sizeof(int));
  }

  public static Brush KindBrush(FileKind kind) => (Brush)Application.Current.FindResource("Kind" + kind);
}
