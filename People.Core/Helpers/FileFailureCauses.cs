using System;
using System.IO;
using People.Core.Models;

namespace People.Core.Helpers;

/// <summary>What the user asked to do with a received file.</summary>
public enum FileAction
{
    Save,
    Open,
}

/// <summary>Why a save or open failed, in terms the user can act on (UX-LOC-13).</summary>
public enum FileFailureCause
{
    Other,
    DiskFull,
    AccessDenied,
    FileInUse,
}

/// <summary>A save or open the user asked for failed (UI/UX audit A3, A4).</summary>
public sealed class FileActionFailedEventArgs(Message? message, FileAction action, FileFailureCause cause) : EventArgs
{
    /// <summary>The message the file belongs to, if it is still in the open chat.</summary>
    public Message? Message { get; } = message;
    public FileAction Action { get; } = action;
    public FileFailureCause Cause { get; } = cause;
}

public static class FileFailureCauses
{
    // HRESULT_FROM_WIN32 values that IOException carries in HResult.
    private const int DiskFull = unchecked((int)0x80070070);        // ERROR_DISK_FULL
    private const int HandleDiskFull = unchecked((int)0x80070027);  // ERROR_HANDLE_DISK_FULL
    private const int SharingViolation = unchecked((int)0x80070020); // ERROR_SHARING_VIOLATION
    private const int LockViolation = unchecked((int)0x80070021);    // ERROR_LOCK_VIOLATION
    private const int AccessDenied = unchecked((int)0x80070005);     // E_ACCESSDENIED

    public static FileFailureCause From(Exception ex) => ex switch
    {
        UnauthorizedAccessException => FileFailureCause.AccessDenied,
        _ when ex.HResult is DiskFull or HandleDiskFull => FileFailureCause.DiskFull,
        _ when ex.HResult is SharingViolation or LockViolation => FileFailureCause.FileInUse,
        _ when ex.HResult == AccessDenied => FileFailureCause.AccessDenied,
        _ => FileFailureCause.Other,
    };

    /// <summary>Resource key for the dialog title, formatted with the media kind ("photo").</summary>
    public static string TitleKey(FileAction action) =>
        action == FileAction.Save ? "FileSaveFailedTitle" : "FileOpenFailedTitle";

    /// <summary>Resource key for the dialog text: what happened and what to do.</summary>
    public static string TextKey(FileAction action, FileFailureCause cause) => cause switch
    {
        FileFailureCause.DiskFull => "FileFailedDiskFull",
        FileFailureCause.AccessDenied => action == FileAction.Save ? "FileSaveFailedAccessDenied" : "FileFailedOther",
        FileFailureCause.FileInUse => "FileFailedInUse",
        _ => action == FileAction.Save ? "FileSaveFailedOther" : "FileFailedOther",
    };
}
