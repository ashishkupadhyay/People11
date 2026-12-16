using System;
using System.IO;
using People.Core.Helpers;

namespace People.Core.Tests;

/// <summary>Save as and Open failures name a cause the user can act on (UI/UX audit A3, A4).</summary>
[TestClass]
public sealed class FileFailureCausesTests
{
    [TestMethod]
    [DataRow(unchecked((int)0x80070070), FileFailureCause.DiskFull)]
    [DataRow(unchecked((int)0x80070027), FileFailureCause.DiskFull)]
    [DataRow(unchecked((int)0x80070020), FileFailureCause.FileInUse)]
    [DataRow(unchecked((int)0x80070021), FileFailureCause.FileInUse)]
    [DataRow(unchecked((int)0x80070005), FileFailureCause.AccessDenied)]
    [DataRow(unchecked((int)0x80004005), FileFailureCause.Other)]
    public void An_IOException_is_named_by_its_HResult(int hresult, FileFailureCause expected)
    {
        var ex = new IOException("test", hresult);

        Assert.AreEqual(expected, FileFailureCauses.From(ex));
    }

    [TestMethod]
    public void UnauthorizedAccess_is_access_denied()
    {
        Assert.AreEqual(FileFailureCause.AccessDenied, FileFailureCauses.From(new UnauthorizedAccessException()));
    }

    [TestMethod]
    public void Any_other_exception_is_other()
    {
        Assert.AreEqual(FileFailureCause.Other, FileFailureCauses.From(new InvalidOperationException()));
    }

    [TestMethod]
    [DataRow(FileAction.Save, FileFailureCause.DiskFull, "FileFailedDiskFull")]
    [DataRow(FileAction.Save, FileFailureCause.AccessDenied, "FileSaveFailedAccessDenied")]
    [DataRow(FileAction.Open, FileFailureCause.AccessDenied, "FileFailedOther")]
    [DataRow(FileAction.Save, FileFailureCause.FileInUse, "FileFailedInUse")]
    [DataRow(FileAction.Save, FileFailureCause.Other, "FileSaveFailedOther")]
    [DataRow(FileAction.Open, FileFailureCause.Other, "FileFailedOther")]
    public void Each_cause_has_its_text(FileAction action, FileFailureCause cause, string expectedKey)
    {
        Assert.AreEqual(expectedKey, FileFailureCauses.TextKey(action, cause));
    }

    [TestMethod]
    public void Save_and_open_have_their_own_titles()
    {
        Assert.AreEqual("FileSaveFailedTitle", FileFailureCauses.TitleKey(FileAction.Save));
        Assert.AreEqual("FileOpenFailedTitle", FileFailureCauses.TitleKey(FileAction.Open));
    }
}
