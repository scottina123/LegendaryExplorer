using System.Windows;
using LegendaryExplorer.Dialogs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Dialogs;

[TestClass]
public class OpenPccToolSelectorTests
{
    [TestMethod]
    public void PointerTargetsPackageEditorEvenWhenTheCaptionShiftsTheButton()
    {
        var pointer = new Point(870, 520);
        var buttonCenter = new Point(204, 163);
        var position = OpenPccToolSelector.GetDialogPosition(pointer, new Rect(0, 0, 1920, 1040),
            new Size(408, 314), buttonCenter);

        Assert.AreEqual(new Point(666, 357), position);
    }

    [TestMethod]
    [DataRow(-1900, -100, -1880, -100)]
    [DataRow(-1, -100, -408, -100)]
    [DataRow(-1900, 939, -1880, 626)]
    [DataRow(-1, 939, -408, 626)]
    [DataRow(-1, 503, -408, 340)]
    public void ClampsOnlyTheNecessaryAxesOnAnOffsetMonitor(int x, int y, int left, int top)
    {
        // A secondary monitor to the left of the primary, with its taskbar on the left.
        var workArea = new Rect(-1880, -100, 1880, 1040);
        var position = OpenPccToolSelector.GetDialogPosition(new Point(x, y), workArea,
            new Size(408, 314), new Point(204, 163));

        Assert.AreEqual(new Point(left, top), position);
    }

    [TestMethod]
    public void KeepsTheTitleBarReachableWhenWorkAreaIsSmallerThanTheDialog()
    {
        var position = OpenPccToolSelector.GetDialogPosition(new Point(110, 160), new Rect(10, 60, 200, 200),
            new Size(408, 314), new Point(204, 163));

        Assert.AreEqual(new Point(10, 60), position);
    }
}
