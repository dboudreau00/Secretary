using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using Secretary.Core;
using Secretary.Interface;

namespace Secretary;

static class Program
{
  [STAThread]
  static int Main(string[] arguments)
  {
    // An elevated program must not pick up libraries lying next to it, for instance in Downloads.
    Native.SetDefaultDllDirectories(Native.SearchSystem32);
    using var single = new Mutex(true, @"Local\Secretary", out bool isFirst);
    if (isFirst) return Run(arguments);
    ShowRunning();
    return 0;
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  static int Run(string[] arguments)
  {
    var app = new App();
    app.InitializeComponent();
    app.DispatcherUnhandledException += (_, problem) =>
    {
      MessageBox.Show(problem.Exception.ToString(), "Secretary stopped", MessageBoxButton.OK, MessageBoxImage.Error);
      problem.Handled = true;
      app.Shutdown(1);
    };
    Theme.Follow();
    var window = new MainWindow(Organizer.ForDesktopUser, arguments.Contains("--preview", StringComparer.OrdinalIgnoreCase));
    window.Loaded += async (_, _) => await window.StartAsync();
    return app.Run(window);
  }

  static void ShowRunning()
  {
    using var current = Process.GetCurrentProcess();
    foreach (var other in Process.GetProcessesByName(current.ProcessName))
      using (other)
        if (other.Id != current.Id && other.SessionId == current.SessionId && other.MainWindowHandle != IntPtr.Zero)
        {
          Native.ShowWindow(other.MainWindowHandle, Native.ShowRestored);
          Native.SetForegroundWindow(other.MainWindowHandle);
        }
  }
}
