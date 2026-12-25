using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Secretary.Core;

// The person signed in at the desktop. Secretary runs elevated, and after a password prompt it even runs as a
// different account, so their folders are found and changed with their own token and their own rights.
sealed class DesktopUser : IDisposable
{
  const uint NeededAccess = Native.TokenQuery | Native.TokenImpersonate | Native.TokenDuplicate;
  const uint LaunchAccess = Native.TokenQuery | Native.TokenDuplicate | Native.TokenAssignPrimary
    | Native.TokenAdjustDefault | Native.TokenAdjustSessionId;

  readonly SafeAccessTokenHandle token;

  DesktopUser(SafeAccessTokenHandle token) => this.token = token;

  public SafeAccessTokenHandle Token => token;

  // Null when Explorer is not running or its token cannot be read. Callers must then leave files alone.
  public static DesktopUser? Find()
  {
    IntPtr shell = Native.GetShellWindow();
    if (shell == IntPtr.Zero) return null;
    Native.GetWindowThreadProcessId(shell, out uint processId);
    return FromProcess(processId);
  }

  public static DesktopUser? FromProcess(uint processId)
  {
    IntPtr process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, processId);
    if (process == IntPtr.Zero) return null;
    try
    {
      if (!Native.OpenProcessToken(process, Native.TokenQuery | Native.TokenDuplicate, out var primary)) return null;
      using (primary)
        return Native.DuplicateTokenEx(primary, NeededAccess, IntPtr.Zero, Native.SecurityImpersonation,
          Native.TokenImpersonation, out var impersonation) ? new DesktopUser(impersonation) : null;
    }
    finally { Native.CloseHandle(process); }
  }

  public T Run<T>(Func<T> work) => WindowsIdentity.RunImpersonated(token, work);

  // Starts a program as the desktop user, not elevated.
  public void Start(string application, string arguments)
  {
    if (!Native.DuplicateTokenEx(token, LaunchAccess, IntPtr.Zero, Native.SecurityImpersonation,
      Native.TokenPrimary, out var primary)) throw Native.LastError();
    using (primary)
    {
      var startup = new Native.StartupInfo { Size = Marshal.SizeOf<Native.StartupInfo>() };
      char[] commandLine = $"\"{application}\" {arguments}\0".ToCharArray();
      if (!Native.CreateProcessWithToken(primary, 0, application, commandLine, 0, IntPtr.Zero, null, ref startup, out var started))
        throw Native.LastError();
      Native.CloseHandle(started.Thread);
      Native.CloseHandle(started.Process);
    }
  }

  public void Dispose() => token.Dispose();
}
