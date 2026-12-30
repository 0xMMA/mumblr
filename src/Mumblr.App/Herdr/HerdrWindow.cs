using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mumblr.App.Herdr;

/// <summary>
/// The terminal window herdr runs in, on Windows. herdr has no window of its own and nothing in its CLI
/// brings one to the front, so this goes from the process to the console it draws on, and from there to
/// the window that shows it.
/// </summary>
internal static partial class HerdrWindow
{
    /// <summary>
    /// Puts it in front, so that the next key goes to herdr. False when there is none to be found, or not before
    /// it was cancelled.
    /// </summary>
    public static bool Activate(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var processes = Process.GetProcessesByName("herdr");
            var window = Find(processes.Select(process => process.Id));
            foreach (var process in processes)
                process.Dispose();

            if (window == IntPtr.Zero || cancellationToken.IsCancellationRequested)
                return false;

            // Without waiting for it: a terminal that hangs would hang this too.
            if (IsIconic(window))
                ShowWindowAsync(window, SwRestore);

            // Windows allows this to the program in front, which mumblr is while its button is being pressed.
            return SetForegroundWindow(window);
        }
        catch (Exception)
        {
            // The text has arrived. Going there as well is a convenience, and no reason to report a failure.
            return false;
        }
    }

    /// <summary>
    /// The window that shows one of these processes, the one used last when there are several.
    /// </summary>
    internal static IntPtr Find(IEnumerable<int> processIds)
    {
        var ids = processIds.ToList();

        // Ancestors only when no console names its window. herdr's server is a child of the herdr that started it
        // and has no console: asked for its ancestors it leads to Windows Terminal, which is one process, and
        // from there to whichever of its windows was used last. That can be another prompt, and Enter comes next.
        return Topmost(ids.Select(ConsoleWindowOf)) is var window && window != IntPtr.Zero
            ? window
            : Topmost(ids.Select(WindowOfAnAncestor));
    }

    private static IntPtr Topmost(IEnumerable<IntPtr> candidates)
    {
        var windows = candidates.Where(window => window != IntPtr.Zero).ToHashSet();
        if (windows.Count <= 1)
            return windows.FirstOrDefault();

        // From the top of the stack down.
        var topmost = IntPtr.Zero;
        EnumWindows((window, _) =>
        {
            if (windows.Contains(window))
                topmost = window;
            return topmost == IntPtr.Zero;
        }, IntPtr.Zero);
        return topmost;
    }

    /// <summary>
    /// Windows Terminal makes itself the owner of the invisible window its consoles have, and moves that along
    /// with a tab. An old console window is the visible one itself.
    /// </summary>
    internal static IntPtr ConsoleWindowOf(int processId)
    {
        if (!AttachConsole((uint)processId))
            return IntPtr.Zero;

        IntPtr window;
        try
        {
            window = GetAncestor(GetConsoleWindow(), GaRootOwner);
        }
        finally
        {
            FreeConsole();
        }

        return IsShown(window) ? window : IntPtr.Zero;
    }

    /// <summary>For terminals that do not say so: the program that started the shell that started herdr.</summary>
    private static IntPtr WindowOfAnAncestor(int processId)
    {
        try
        {
            using var child = Process.GetProcessById(processId);
            var started = child.StartTime;

            for (var id = ParentOf(processId); id > 0; id = ParentOf(id))
            {
                using var parent = Process.GetProcessById(id);

                // A number that was given out again, or the desktop, which starts everything and is no terminal.
                if (parent.StartTime > started || parent.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    break;

                if (parent.MainWindowHandle is var window && IsShown(window))
                    return window;

                started = parent.StartTime;
            }
        }
        catch (Exception)
        {
            // Ended meanwhile, or one that belongs to the system.
        }

        return IntPtr.Zero;
    }

    internal static int ParentOf(int processId)
    {
        using var process = Process.GetProcessById(processId);
        return NtQueryInformationProcess(process.Handle, 0, out var information, Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0
            ? (int)information.ParentId
            : 0;
    }

    /// <summary>
    /// The window of a console without a terminal around it can count as visible and shows nothing, so its
    /// class is asked as well.
    /// </summary>
    private static bool IsShown(IntPtr window)
    {
        if (window == IntPtr.Zero || !IsWindowVisible(window))
            return false;

        var name = new char[64];
        var length = GetClassName(window, name, name.Length);
        return new string(name, 0, length) != "PseudoConsoleWindow";
    }

    private const uint GaRootOwner = 3;
    private const int SwRestore = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public IntPtr ProcessId;
        public IntPtr ParentId;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(IntPtr process, int informationClass, out ProcessBasicInformation information, int length, out int returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetConsoleWindow();

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr window, uint which);

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(IntPtr window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr window);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(IntPtr window, [Out] char[] name, int length);
}
