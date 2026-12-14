using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorerCore.Misc;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.SharedUI;

[TestClass]
[DoNotParallelize]
public class HexBoxWPFTests
{
    private static HexBoxWPF CreateLaidOutHexBox(byte[] data, int bytesPerLine = 16, double width = 800, double height = 220)
    {
        var hexBox = new HexBoxWPF
        {
            MinBytesPerLine = 4,
            MaxBytesPerLine = 16,
            BytesPerLine = bytesPerLine,
            UseFixedBytesPerLine = true,
            ColumnInfoVisible = true,
            LineInfoVisible = true,
            StringViewVisible = true,
            VScrollBarVisible = true,
            ByteProvider = new ReadOptimizedByteProvider(data)
        };
        hexBox.Measure(new Size(width, height));
        hexBox.Arrange(new Rect(0, 0, width, height));
        return hexBox;
    }

    private static void RenderToDrawingVisual(HexBoxWPF hexBox)
    {
        var visual = new DrawingVisual();
        using DrawingContext dc = visual.RenderOpen();
        // Force OnRender through WPF's DrawingContext by arranging and invoking OnRender via RenderTargetBitmap-free path.
        var method = typeof(HexBoxWPF).GetMethod("OnRender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        method.Invoke(hexBox, [dc]);
    }

    [STATestMethod]
    public void ByteProviderShrinkClampsSelectionAndPreventsOutOfBoundsCopy()
    {
        var provider = new ReadOptimizedByteProvider(Enumerable.Range(0, 64).Select(i => (byte)i).ToArray());
        var hexBox = CreateLaidOutHexBox(provider.Span.ToArray());
        hexBox.ByteProvider = provider;

        hexBox.Select(40, 20);
        Assert.AreEqual(40, hexBox.SelectionStart);
        Assert.AreEqual(20, hexBox.SelectionLength);

        // Shrink externally to 10 bytes
        provider.ReplaceBytes([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);

        Assert.AreEqual(10, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        // Shrink partially while selection straddles new length
        hexBox.Select(5, 5);
        provider.ReplaceBytes([1, 2, 3, 4, 5, 6, 7]);
        Assert.AreEqual(5, hexBox.SelectionStart);
        Assert.AreEqual(2, hexBox.SelectionLength);

        // Clearing completely must leave caret at 0 with 0 selection
        provider.Clear();
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void SelectionSettersClampToBoundsAndIgnoreWhenNoProvider()
    {
        var hexBox = new HexBoxWPF();
        hexBox.SelectionStart = 10;
        hexBox.SelectionLength = 5;
        Assert.AreEqual(-1, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        hexBox.ByteProvider = new ReadOptimizedByteProvider([0x10, 0x20, 0x30, 0x40]);
        hexBox.Select(-5, 100);
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(4, hexBox.SelectionLength);

        hexBox.SelectionStart = 999;
        Assert.AreEqual(4, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        hexBox.SelectionStart = 2;
        hexBox.SelectionLength = 100;
        Assert.AreEqual(2, hexBox.SelectionStart);
        Assert.AreEqual(2, hexBox.SelectionLength);

        hexBox.SelectionLength = -10;
        Assert.AreEqual(0, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void ShiftUpShrinksForwardSelectionOneRowWithoutDoubleSubtractingOrBlockingOnRowZero()
    {
        byte[] data = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16);

        // Start on row 0 (offset 2), select down 2 rows + 8 bytes -> [2..42), length 40
        hexBox.Select(2, 0);
        hexBox.ProcessKeyDown(Key.Down, ModifierKeys.Shift);
        Assert.AreEqual(2, hexBox.SelectionStart);
        Assert.AreEqual(16, hexBox.SelectionLength);

        hexBox.ProcessKeyDown(Key.Down, ModifierKeys.Shift);
        Assert.AreEqual(2, hexBox.SelectionStart);
        Assert.AreEqual(32, hexBox.SelectionLength);

        for (int i = 0; i < 8; i++)
            hexBox.ProcessKeyDown(Key.Right, ModifierKeys.Shift);
        Assert.AreEqual(2, hexBox.SelectionStart);
        Assert.AreEqual(40, hexBox.SelectionLength);

        // Shift+Up once must shrink by 16 (to 24), NOT double-subtract or block because start is on row 0
        hexBox.ProcessKeyDown(Key.Up, ModifierKeys.Shift);
        Assert.AreEqual(2, hexBox.SelectionStart);
        Assert.AreEqual(24, hexBox.SelectionLength);

        // Shift+Up again must shrink by 16 (to 8), NEVER go negative
        hexBox.ProcessKeyDown(Key.Up, ModifierKeys.Shift);
        Assert.AreEqual(2, hexBox.SelectionStart);
        Assert.AreEqual(8, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void ShiftDownAndShiftRightShrinkBackwardSelectionFromEndOfBuffer()
    {
        byte[] data = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16);

        // Move to EOF (64) and select backward 2 rows -> [32..64)
        hexBox.Select(64, 0);
        hexBox.ProcessKeyDown(Key.Up, ModifierKeys.Shift);
        hexBox.ProcessKeyDown(Key.Up, ModifierKeys.Shift);
        Assert.AreEqual(32, hexBox.SelectionStart);
        Assert.AreEqual(32, hexBox.SelectionLength);

        // Shift+Down must shrink the backward selection to [48..64)
        hexBox.ProcessKeyDown(Key.Down, ModifierKeys.Shift);
        Assert.AreEqual(48, hexBox.SelectionStart);
        Assert.AreEqual(16, hexBox.SelectionLength);

        // Shift+Right must shrink the backward selection to [49..64)
        hexBox.ProcessKeyDown(Key.Right, ModifierKeys.Shift);
        Assert.AreEqual(49, hexBox.SelectionStart);
        Assert.AreEqual(15, hexBox.SelectionLength);

        // Shift+Down to EOF collapses selection cleanly
        hexBox.ProcessKeyDown(Key.Down, ModifierKeys.Shift);
        Assert.AreEqual(64, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void PageUpReachesOffsetZeroAndHomeEndWorkAtBoundaries()
    {
        byte[] data = Enumerable.Range(0, 512).Select(i => (byte)(i & 0xFF)).ToArray();
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16, height: 150);

        // Move partway down (less than a page) and press PageUp -> must reach offset 0!
        hexBox.Select(32, 4);
        hexBox.ProcessKeyDown(Key.PageUp, ModifierKeys.None);
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        // End from last byte (length - 1) must move to length (EOF)
        hexBox.Select(data.Length - 1, 1);
        hexBox.ProcessKeyDown(Key.End, ModifierKeys.None);
        Assert.AreEqual(data.Length, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        // Home from offset 0 with selection must clear selection
        hexBox.Select(0, 10);
        hexBox.ProcessKeyDown(Key.Home, ModifierKeys.None);
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        // Up on row 0 with selection must clear selection
        hexBox.Select(3, 8);
        hexBox.ProcessKeyDown(Key.Up, ModifierKeys.None);
        Assert.AreEqual(3, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void StringViewLeftRightCollapseSelectionInsteadOfSliding()
    {
        byte[] data = "Hello, Mass Effect!"u8.ToArray();
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16);

        // Tab switches to String view
        hexBox.ProcessKeyDown(Key.Tab, ModifierKeys.None);

        hexBox.Select(5, 4);
        hexBox.ProcessKeyDown(Key.Left, ModifierKeys.None);
        Assert.AreEqual(5, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        hexBox.Select(5, 4);
        hexBox.ProcessKeyDown(Key.Right, ModifierKeys.None);
        Assert.AreEqual(9, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        // Left at 0 with selection must release selection
        hexBox.Select(0, 4);
        hexBox.ProcessKeyDown(Key.Left, ModifierKeys.None);
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void BackspaceAndDeleteAtNibbleAndEofKeepStateConsistent()
    {
        var provider = new ReadOptimizedByteProvider([0xAB]);
        var hexBox = CreateLaidOutHexBox(provider.Span.ToArray());
        hexBox.ByteProvider = provider;

        // Type high nibble 'C' -> byte becomes 0xCB, caret at (0, 1)
        Assert.IsTrue(hexBox.ProcessHexChar('C'));
        Assert.AreEqual(0xCB, provider.ReadByte(0));
        Assert.AreEqual(0, hexBox.SelectionStart);

        // Press Backspace on byte 0 low nibble -> deletes byte 0, buffer is now empty, nibble must be 0
        hexBox.ProcessKeyDown(Key.Back, ModifierKeys.None);
        Assert.AreEqual(0, provider.Length);
        Assert.AreEqual(0, hexBox.SelectionStart);

        // Typing 'A' into empty buffer must insert 0xA0 (high nibble), not 0x0A
        Assert.IsTrue(hexBox.ProcessHexChar('A'));
        Assert.AreEqual(1, provider.Length);
        Assert.AreEqual(0xA0, provider.ReadByte(0));

        // Typing '5' finishes byte 0 -> 0xA5, caret moves to EOF (1, 0)
        Assert.IsTrue(hexBox.ProcessHexChar('5'));
        Assert.AreEqual(0xA5, provider.ReadByte(0));
        Assert.AreEqual(1, hexBox.SelectionStart);

        // Backspace at EOF deletes byte 0 and puts caret at 0 (not double-moved)
        hexBox.ProcessKeyDown(Key.Back, ModifierKeys.None);
        Assert.AreEqual(0, provider.Length);
        Assert.AreEqual(0, hexBox.SelectionStart);

        // Insert 2 bytes, move to byte 0 low nibble, Delete removes byte 0 and resets nibble
        provider.InsertBytes(0, [0x11, 0x22]);
        hexBox.Select(0, 0);
        hexBox.ProcessKeyDown(Key.Right, ModifierKeys.None); // now at (0, 1)
        hexBox.ProcessKeyDown(Key.Delete, ModifierKeys.None);
        Assert.AreEqual(1, provider.Length);
        Assert.AreEqual(0x22, provider.ReadByte(0));
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.IsTrue(hexBox.ProcessHexChar('F'));
        Assert.AreEqual(0xF2, provider.ReadByte(0));
    }

    [STATestMethod]
    public void MouseDragBackToAnchorReturnsCaretToAnchorAndCanSelectLastColumn()
    {
        byte[] data = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16);

        // Compute hex rect via CharSize and known layout: click byte 10, drag left to byte 4, drag back to byte 10
        double cw = hexBox.CharSize.Width;
        double ch = hexBox.CharSize.Height;
        // LineInfo has 2 digits + 2 spaces = 4*cw, plus MarginLeft=4 and Border=1 -> hexX = 5 + 4*cw
        // Header height = ch + 4, plus Border=1 -> row0Y = 1 + ch + 4 + ch/2
        double hexX = 1 + 4 + 4 * cw;
        double row0Y = 1 + (ch + 4) + ch / 2;

        Point byte10 = new(hexX + 10 * 3 * cw + 1, row0Y);
        Point byte4 = new(hexX + 4 * 3 * cw + 1, row0Y);

        hexBox.SetCaretPosition(byte10);
        hexBox.BeginMouseSelection(byte10, shiftHeld: false);
        Assert.AreEqual(10, hexBox.SelectionStart);

        hexBox.UpdateMouseSelection(byte4);
        Assert.AreEqual(4, hexBox.SelectionStart);
        Assert.AreEqual(6, hexBox.SelectionLength);

        // Dragging back to byte 10 must return caret to anchor (10), NOT leave it at 4
        hexBox.UpdateMouseSelection(byte10);
        Assert.AreEqual(10, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);

        // Dragging past the 16th byte (index 15) on row 0 must select through index 16 (bytes 10..15 inclusive = 6 bytes)
        Point pastLastByte = new(hexX + (16 * 3 - 1) * cw + 2, row0Y);
        hexBox.UpdateMouseSelection(pastLastByte);
        Assert.AreEqual(10, hexBox.SelectionStart);
        Assert.AreEqual(6, hexBox.SelectionLength);

        hexBox.EndMouseSelection();
    }

    [STATestMethod]
    public void PasteInStringViewPreservesSpacesInHexLikeText()
    {
        var provider = new ReadOptimizedByteProvider([0x00, 0x00]);
        var hexBox = CreateLaidOutHexBox(provider.Span.ToArray());
        hexBox.ByteProvider = provider;

        // Switch to String view
        hexBox.ProcessKeyDown(Key.Tab, ModifierKeys.None);
        hexBox.Select(0, 2);

        Clipboard.SetText("dead beef");
        hexBox.Paste();

        Assert.AreEqual("dead beef", System.Text.Encoding.ASCII.GetString(provider.Span));

        // Switch back to Hex view: pasting "DE AD\r\nBE EF" must parse as 4 hex bytes
        hexBox.ProcessKeyDown(Key.Tab, ModifierKeys.Shift);
        hexBox.Select(0, provider.Length);
        Clipboard.SetText("DE AD\r\nBE EF");
        hexBox.Paste();

        CollectionAssert.AreEqual(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, provider.Span.ToArray());

        // Whitespace-only text in Hex view must paste as ASCII spaces, not delete selection with 0 bytes
        hexBox.Select(0, 0);
        Clipboard.SetText("   ");
        hexBox.Paste();
        CollectionAssert.AreEqual(new byte[] { 0x20, 0x20, 0x20, 0xDE, 0xAD, 0xBE, 0xEF }, provider.Span.ToArray());
    }

    [STATestMethod]
    public void ConvertHexToBytesAcceptsMultiWhitespaceAndRejectsEmpty()
    {
        CollectionAssert.AreEqual(new byte[] { 0x0A, 0x0B, 0xFF }, HexBoxWPF.ConvertHexToBytes("  0A  0B\r\n\tFF  "));
        Assert.IsNull(HexBoxWPF.ConvertHexToBytes("   "));
        Assert.IsNull(HexBoxWPF.ConvertHexToBytes(""));
        Assert.IsNull(HexBoxWPF.ConvertHexToBytes("0A ZZ"));
    }

    [STATestMethod]
    public void FindHandlesNullProviderAndFindsCaseInsensitiveTextAndHex()
    {
        var emptyBox = new HexBoxWPF();
        Assert.AreEqual(-1, emptyBox.Find(new HexBoxFindOptions { Type = HexBoxFindType.Hex, Hex = [0x01] }));
        Assert.ThrowsExactly<ArgumentNullException>(() => emptyBox.Find(null));

        byte[] data = "Alpha Beta ALPHA"u8.ToArray();
        var hexBox = CreateLaidOutHexBox(data);
        var opts = new HexBoxFindOptions { Type = HexBoxFindType.Text, Text = "alpha", MatchCase = false };

        Assert.AreEqual(0, hexBox.Find(opts));
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(5, hexBox.SelectionLength);

        Assert.AreEqual(11, hexBox.Find(opts));
        Assert.AreEqual(11, hexBox.SelectionStart);
        Assert.AreEqual(5, hexBox.SelectionLength);

        Assert.AreEqual(-1, hexBox.Find(opts));
    }

    [STATestMethod]
    public void HighlightsHandleInvalidSizeColorUpdatesAndRemoval()
    {
        byte[] data = new byte[32];
        var hexBox = CreateLaidOutHexBox(data);

        // Zero or negative sizes are ignored
        hexBox.Highlight(5, 0);
        hexBox.Highlight(5, -3);
        hexBox.Select(5, 0);
        Assert.IsNull(hexBox.SelectedRegion);

        // Updating color on the same range replaces the color
        hexBox.Highlight(4, 4, Colors.White, Colors.Red, "first");
        hexBox.Highlight(4, 4, Colors.Yellow, Colors.Green, "updated");
        hexBox.Select(5, 0);
        Assert.IsNotNull(hexBox.SelectedRegion);
        Assert.AreEqual(Colors.Green, hexBox.SelectedRegion.BackColor);
        Assert.AreEqual("updated", hexBox.SelectedRegion.Label);

        // Removing the highlight clears SelectedRegion
        hexBox.Unhighlight(5);
        Assert.IsNull(hexBox.SelectedRegion);

        // Overlapping regions merge and stay sorted
        hexBox.Highlight(20, 4);
        hexBox.Highlight(2, 4);
        hexBox.Highlight(4, 6);
        hexBox.Select(8, 0);
        Assert.IsNotNull(hexBox.SelectedRegion);
        Assert.AreEqual(2, hexBox.SelectedRegion.Start);
        Assert.AreEqual(9, hexBox.SelectedRegion.End);

        hexBox.UnhighlightAll();
        Assert.IsNull(hexBox.SelectedRegion);
    }

    [STATestMethod]
    public void DeferredScrollByteIntoViewAppliesOnceLaidOut()
    {
        byte[] data = new byte[1024];
        var hexBox = new HexBoxWPF
        {
            BytesPerLine = 16,
            UseFixedBytesPerLine = true,
            VScrollBarVisible = true,
            ByteProvider = new ReadOptimizedByteProvider(data)
        };

        // Select before layout (VerticalByteCount == 0)
        hexBox.Select(512, 4);
        Assert.AreEqual(0, hexBox.VerticalByteCount);

        // Lay out control -> deferred scroll must bring byte 512 into view
        hexBox.Measure(new Size(600, 120));
        hexBox.Arrange(new Rect(0, 0, 600, 120));

        Assert.IsGreaterThan(0, hexBox.VerticalByteCount);
        Assert.IsGreaterThan(0, hexBox.VScrollBar.Value, "Expected deferred ScrollByteIntoView to scroll to byte 512 after layout.");
    }

    [STATestMethod]
    public void LineInfoOffsetExpandsDigitsAndRendersWithoutError()
    {
        byte[] data = new byte[32];
        var hexBox = CreateLaidOutHexBox(data);
        int widthBefore = hexBox.RequiredWidth;

        hexBox.LineInfoOffset = 0x100000;
        hexBox.Measure(new Size(800, 220));
        hexBox.Arrange(new Rect(0, 0, 800, 220));

        Assert.IsGreaterThan(widthBefore, hexBox.RequiredWidth, "LineInfoOffset requiring more hex digits must widen RequiredWidth.");
        RenderToDrawingVisual(hexBox);
    }

    [STATestMethod]
    public void UnhandledKeysDoNotSnapScrollPositionBackToCaret()
    {
        byte[] data = new byte[2048];
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16, height: 120);

        hexBox.Select(0, 0);
        hexBox.ScrollByteIntoView(1024);
        double scrolledPos = hexBox.VScrollBar.Value;
        Assert.IsGreaterThan(0, scrolledPos);

        // Pressing Ctrl or F5 must NOT snap the scrollbar back to byte 0
        Assert.IsFalse(hexBox.ProcessKeyDown(Key.LeftCtrl, ModifierKeys.Control));
        Assert.IsFalse(hexBox.ProcessKeyDown(Key.F5, ModifierKeys.None));
        Assert.AreEqual(scrolledPos, hexBox.VScrollBar.Value);
    }

    [STATestMethod]
    public void ByteProviderChangedFiresAfterStateResetAndAllowsSelectingInHandler()
    {
        var hexBox = CreateLaidOutHexBox(new byte[32]);
        hexBox.Highlight(0, 4);
        hexBox.Select(10, 5);

        bool handlerRan = false;
        hexBox.ByteProviderChanged += (_, _) =>
        {
            handlerRan = true;
            Assert.AreEqual(0, hexBox.SelectionStart);
            Assert.AreEqual(0, hexBox.SelectionLength);
            Assert.IsNull(hexBox.SelectedRegion);
            hexBox.Select(3, 2);
        };

        hexBox.ByteProvider = new ReadOptimizedByteProvider(new byte[16]);
        Assert.IsTrue(handlerRan);
        Assert.AreEqual(3, hexBox.SelectionStart);
        Assert.AreEqual(2, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void ShiftHomeEndPageUpPageDownExtendSelectionCleanly()
    {
        byte[] data = new byte[256];
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16, height: 120);

        hexBox.Select(40, 0);
        hexBox.ProcessKeyDown(Key.End, ModifierKeys.Shift);
        Assert.AreEqual(40, hexBox.SelectionStart);
        Assert.AreEqual(216, hexBox.SelectionLength);

        hexBox.ProcessKeyDown(Key.Home, ModifierKeys.Shift);
        Assert.AreEqual(0, hexBox.SelectionStart);
        Assert.AreEqual(40, hexBox.SelectionLength);

        hexBox.Select(100, 0);
        hexBox.ProcessKeyDown(Key.PageDown, ModifierKeys.Shift);
        Assert.AreEqual(100, hexBox.SelectionStart);
        Assert.IsGreaterThan(0, hexBox.SelectionLength);

        hexBox.ProcessKeyDown(Key.PageUp, ModifierKeys.Shift);
        Assert.AreEqual(100, hexBox.SelectionStart);
        Assert.AreEqual(0, hexBox.SelectionLength);
    }

    [STATestMethod]
    public void CopyRespectsHexCasingAndRenderingHandlesWideGlyphsAndHighlights()
    {
        byte[] data = [.."iWiWiW@M.0123456"u8, 0xAB, 0xCD, 0xEF];
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16);
        hexBox.GroupSeparatorVisible = true;
        hexBox.HexCasing = HexCasing.Lower;
        hexBox.Highlight(0, 4);
        hexBox.Select(16, 3);

        hexBox.Copy();
        Assert.AreEqual("abcdef", Clipboard.GetText());

        RenderToDrawingVisual(hexBox);
    }

    [STATestMethod]
    public void HorizontalResizeUpdatesCurrentLineAndPositionInLine()
    {
        byte[] data = new byte[64];
        var hexBox = CreateLaidOutHexBox(data, bytesPerLine: 16);
        hexBox.Select(20, 0);
        Assert.AreEqual(2, hexBox.CurrentLine);
        Assert.AreEqual(5, hexBox.CurrentPositionInLine);

        hexBox.BytesPerLine = 8;
        hexBox.Measure(new Size(800, 220));
        hexBox.Arrange(new Rect(0, 0, 800, 220));

        Assert.AreEqual(3, hexBox.CurrentLine);
        Assert.AreEqual(5, hexBox.CurrentPositionInLine);
    }
}
