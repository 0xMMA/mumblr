using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace Mumblr.App.Herdr;

/// <summary>
/// The terminal window herdr runs in, on Windows. herdr has no window of its own and nothing in its CLI
/// brings one to the front, so this goes from the process to the console it draws on, and from there to
/// the window that shows it.
/// </summary>
internal static partial class HerdrWindow
{
    /// <summary>Puts it in front, so that the next key goes to herdr. False when there is none to be found.</summary>
    public static bool Activate()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var processes = Process.GetProcessesByName("herdr");
            var window = Find(processes.Select(process => process.Id));
            foreach (var process in processes)
                process.Dispose();

            if (window == IntPtr.Zero)
                return false;

            if (IsIconic(window))
                ShowWindow(window, SwRestore);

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
    /// The window that shows one of these processes, the one used last when there are several. herdr's server
    /// is a process of the same name without a window, and so is every call of its CLI.
    /// </summary>
    internal static IntPtr Find(IEnumerable<int> processIds)
    {
        var windows = processIds.Select(WindowOf).Where(window => window != IntPtr.Zero).ToHashSet();
        if (windows.Count <= 1)
            return windows.FirstOrDefault();

        // From the top of the stack down.
        for (var window = GetTopWindow(IntPtr.Zero); window != IntPtr.Zero; window = GetWindow(window, GwHwndNext))
            if (windows.Contains(window))
                return window;

        return windows.First();
    }

    private static IntPtr WindowOf(int processId)
    {
        // Windows Terminal makes itself the owner of the invisible window its consoles have, and moves that
        // along with a tab. An old console window is the visible one itself.
        if (AttachConsole((uint)processId))
        {
            IntPtr window;
            try
            {
                window = GetAncestor(GetConsoleWindow(), GaRootOwner);
            }
            finally
            {
                FreeConsole();
            }

            if (IsShown(window))
                return window;
        }

        // Other terminals do not say so. There it is the program that started the shell that started herdr.
        return WindowOfAnAncestor(processId);
    }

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
    private const uint GwHwndNext = 2;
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

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetTopWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetWindow(IntPtr window, uint which);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr window);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(IntPtr window, [Out] char[] name, int length);
}
