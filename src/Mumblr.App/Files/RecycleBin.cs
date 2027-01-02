using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Microsoft.Win32;

namespace Mumblr.App.Files;

/// <summary>
/// To the recycle bin or not at all. What cannot go there would be deleted for good by every simpler way Windows has, and
/// without a word when it is told not to ask. This one says for each file beforehand which it is going to be, and can be
/// stopped. Electron does it the same way, but it is only half of it: a file that is too large for the bin is announced
/// as going there, and then it is gone. So its room is looked up first.
/// </summary>
internal static class RecycleBin
{
    /// <summary>Throws when it has stopped, and then some may have gone. Whoever calls looks at what is still there.</summary>
    public static void Move(IReadOnlyList<string> paths)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("There is no recycle bin here.");

        // The shell wants a thread of its own kind. Not in the background, so that closing the window does not
        // end it between the audio and the text.
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                MoveHere(paths);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private const string NotTaken = "The recycle bin does not take it. Use Open folder to delete it yourself.";

    [SupportedOSPlatform("windows")]
    private static void MoveHere(IReadOnlyList<string> paths)
    {
        const uint withoutWindows = 0x0004 | 0x0010 | 0x0200 | 0x0400; // FOF_NO_UI
        const uint toTheBin = 0x00080000; // FOFX_RECYCLEONDELETE
        const uint canBeUndone = 0x20000000; // FOFX_ADDUNDORECORD

        if (IsForbidden())
            throw new IOException(NotTaken);

        // All of it together: to make room for the last ones, Windows would throw out the first ones again.
        var size = paths.Sum(path => new FileInfo(path).Length);
        if (paths.Count > 0 && RoomFor(paths[0]) is { } room && size > room)
            throw new IOException("The recycle bin has no room for that much. Use Open folder to delete it yourself.");

        var operation = (IFileOperation)new FileOperation();
        try
        {
            operation.SetOperationFlags(withoutWindows | toTheBin | canBeUndone);
            var guard = new OnlyToTheBin();
            foreach (var path in paths)
            {
                SHCreateItemFromParsingName(Path.GetFullPath(path), 0, typeof(IShellItem).GUID, out var item);
                operation.DeleteItem(item, guard);
            }

            var result = operation.PerformOperations();
            if (guard.HasLost)
                throw new IOException("Windows has deleted a file for good instead of moving it to the recycle bin. Nothing was touched after that.");
            if (guard.HasFailed)
                throw new IOException("A file could not be moved. Another program may have it open.");
            if (guard.HasStopped)
                throw new IOException(NotTaken);
            Marshal.ThrowExceptionForHR(result);
        }
        finally
        {
            Marshal.FinalReleaseComObject(operation);
        }
    }

    /// <summary>By a company, for all drives. Windows looks at it once per program, and not at all when it was set since.</summary>
    [SupportedOSPlatform("windows")]
    private static bool IsForbidden() => new[] { Registry.CurrentUser, Registry.LocalMachine }.Any(hive =>
    {
        using var policies = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
        return policies?.GetValue("NoRecycleFiles") is int and not 0;
    });

    /// <summary>
    /// In bytes, for everything in the folder of this file. Null when it is on no drive of this computer, and then there is
    /// no bin either. Nobody can be asked for it, so it is read where Explorer keeps what is set in the properties of the bin.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static long? RoomFor(string path)
    {
        var root = new char[1024];
        var volume = new char[60];
        if (!GetVolumePathName(Path.GetFullPath(path), root, root.Length) || !GetVolumeNameForVolumeMountPoint(Text(root), volume, volume.Length))
            return null;

        const string bins = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
        var id = Text(volume)[@"\\?\Volume".Length..].TrimEnd('\\');
        long? room = Megabytes($@"{bins}\Volume\{id}");

        // Documents that were moved to another drive have a bin of their own. Whose folder this is does not matter: the
        // smallest is right for all of them.
        using (var folders = Registry.CurrentUser.OpenSubKey($@"{bins}\KnownFolder"))
        {
            foreach (var folder in folders?.GetSubKeyNames() ?? [])
                if (Megabytes($@"{bins}\KnownFolder\{folder}") is { } its)
                    room = Math.Min(room ?? long.MaxValue, its);
        }

        // Never set, so it is what Windows takes by itself: a twentieth of the drive, and more of a small one.
        return room * 1_048_576 ?? (GetDiskFreeSpaceEx(Text(root), out _, out var size, out _) ? size / 20 : null);

        static long? Megabytes(string key)
        {
            using var bin = Registry.CurrentUser.OpenSubKey(key);
            return bin?.GetValue("MaxCapacity") is int and not 0 and var value ? (uint)value : null;
        }

        static string Text(char[] buffer) => new(buffer, 0, Array.IndexOf(buffer, '\0'));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string path, [Out] char[] root, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root, [Out] char[] name, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string root, out long freeForUs, out long size, out long free);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid kind, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperation;

    /// <summary>Only ever handed on.</summary>
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem;

    /// <summary>The order is the interface. What is not used has its place and nothing else.</summary>
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
        void DeleteItems();
        void NewItem();
        [PreserveSig] int PerformOperations();
    }

    /// <summary>All of it: these are called, whether anybody is interested or not.</summary>
    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint newName);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint newName, int result, nint created);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint newName);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint newName, int result, nint created);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint newName);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
        [PreserveSig] int PreNewItem(uint flags, nint folder, nint newName);
        [PreserveSig] int PostNewItem(uint flags, nint folder, nint newName, nint template, uint attributes, int result, nint created);
        [PreserveSig] int UpdateProgress(uint total, uint soFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true)]
    private sealed class OnlyToTheBin : IFileOperationProgressSink
    {
        private const int Go = 0;
        private const int Stop = unchecked((int)0x80004004); // E_ABORT

        public bool HasStopped { get; private set; }

        /// <summary>It is gone and not in the bin, for a reason nobody has thought of here. One is enough.</summary>
        public bool HasLost { get; private set; }

        /// <summary>Somebody has opened it just now. The shell would go on with the next, and take the text from its audio.</summary>
        public bool HasFailed { get; private set; }

        public int PreDeleteItem(uint flags, nint item)
        {
            const uint goesToTheBin = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
            if ((flags & goesToTheBin) != 0)
                return Go;

            HasStopped = true;
            return Stop;
        }

        public int StartOperations() => Go;
        public int FinishOperations(int result) => Go;
        public int PreRenameItem(uint flags, nint item, nint newName) => Go;
        public int PostRenameItem(uint flags, nint item, nint newName, int result, nint created) => Go;
        public int PreMoveItem(uint flags, nint item, nint folder, nint newName) => Go;
        public int PostMoveItem(uint flags, nint item, nint folder, nint newName, int result, nint created) => Go;
        public int PreCopyItem(uint flags, nint item, nint folder, nint newName) => Go;
        public int PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created) => Go;
        public int PostDeleteItem(uint flags, nint item, int result, nint created)
        {
            HasFailed |= result < 0 && !HasStopped;
            HasLost |= result >= 0 && created == 0;
            return HasFailed || HasLost ? Stop : Go;
        }

        public int PreNewItem(uint flags, nint folder, nint newName) => Go;
        public int PostNewItem(uint flags, nint folder, nint newName, nint template, uint attributes, int result, nint created) => Go;
        public int UpdateProgress(uint total, uint soFar) => Go;
        public int ResetTimer() => Go;
        public int PauseTimer() => Go;
        public int ResumeTimer() => Go;
    }
}
