using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using LegendaryExplorer.Tools.CoalescedEditor;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.CoalescedEditor;

[TestClass]
[DoNotParallelize]
public class CoalescedEditorTests
{
    private static void EnsureApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(CoalescedEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    [TestMethod]
    public void FindMatchingXmlTagPair_HandlesNestedCommentsCDataAttributesAndStrayGt()
    {
        const string xml =
            "<CoalesceAsset id=\"BioGame\">" +
            "<!-- <Section name=\"Fake\"> -->" +
            "<Section name=\"a>b/c\">" +
            "<![CDATA[<Section>ignored</Section>]]>" +
            "<Property name=\"Self\" />" +
            "<Property name=\"Nested\">1 > 2<Property name=\"Inner\">x</Property></Property>" +
            "</Section>" +
            "</CoalesceAsset>";

        int realSectionOpen = xml.IndexOf("<Section name=\"a>b/c\">", StringComparison.Ordinal);
        int realSectionClose = xml.LastIndexOf("</Section>", StringComparison.Ordinal);

        // From opening <Section name="a>b/c">
        var fromOpen = CoalescedEditorWindow.FindMatchingXmlTagPair(xml, realSectionOpen + 3);
        Assert.IsNotNull(fromOpen);
        Assert.AreEqual(realSectionOpen, fromOpen.Value.openIndex);
        Assert.AreEqual("<Section name=\"a>b/c\">".Length, fromOpen.Value.openLength);
        Assert.AreEqual(realSectionClose, fromOpen.Value.closeIndex);
        Assert.AreEqual("</Section>".Length, fromOpen.Value.closeLength);

        // From closing </Section>
        var fromClose = CoalescedEditorWindow.FindMatchingXmlTagPair(xml, realSectionClose + 2);
        Assert.IsNotNull(fromClose);
        Assert.AreEqual(realSectionOpen, fromClose.Value.openIndex);
        Assert.AreEqual(realSectionClose, fromClose.Value.closeIndex);

        // Caret inside comment tag must not match
        int fakeSectionInComment = xml.IndexOf("<Section name=\"Fake\">", StringComparison.Ordinal);
        Assert.IsNull(CoalescedEditorWindow.FindMatchingXmlTagPair(xml, fakeSectionInComment + 4));

        // Caret inside CDATA tag must not match
        int fakeSectionInCData = xml.IndexOf("<Section>ignored", StringComparison.Ordinal);
        Assert.IsNull(CoalescedEditorWindow.FindMatchingXmlTagPair(xml, fakeSectionInCData + 4));

        // Caret on self-closing tag returns null
        int selfClosing = xml.IndexOf("<Property name=\"Self\" />", StringComparison.Ordinal);
        Assert.IsNull(CoalescedEditorWindow.FindMatchingXmlTagPair(xml, selfClosing + 4));

        // Nested <Property> matches its own closing tag, ignoring "1 > 2"
        int outerPropOpen = xml.IndexOf("<Property name=\"Nested\">", StringComparison.Ordinal);
        int innerPropOpen = xml.IndexOf("<Property name=\"Inner\">", StringComparison.Ordinal);
        int innerPropClose = xml.IndexOf("</Property>", innerPropOpen, StringComparison.Ordinal);
        int outerPropClose = xml.IndexOf("</Property>", innerPropClose + 1, StringComparison.Ordinal);

        var outerMatch = CoalescedEditorWindow.FindMatchingXmlTagPair(xml, outerPropOpen + 2);
        Assert.IsNotNull(outerMatch);
        Assert.AreEqual(outerPropOpen, outerMatch.Value.openIndex);
        Assert.AreEqual(outerPropClose, outerMatch.Value.closeIndex);

        var outerFromClose = CoalescedEditorWindow.FindMatchingXmlTagPair(xml, outerPropClose + 3);
        Assert.IsNotNull(outerFromClose);
        Assert.AreEqual(outerPropOpen, outerFromClose.Value.openIndex);
        Assert.AreEqual(outerPropClose, outerFromClose.Value.closeIndex);

        // Caret in plain text content returns null
        int plainTextOffset = xml.IndexOf("1 > 2", StringComparison.Ordinal) + 2;
        Assert.IsNull(CoalescedEditorWindow.FindMatchingXmlTagPair(xml, plainTextOffset));
    }

    [TestMethod]
    public void FindMatchingXmlTagPair_LargeDocumentIsFast()
    {
        var sb = new StringBuilder(2_500_000);
        sb.AppendLine("<CoalesceAsset id=\"BioGame\"><Sections><Section name=\"Big\">");
        for (int i = 0; i < 30_000; i++)
        {
            sb.Append("<Property name=\"Prop").Append(i).Append("\" type=\"2\">Value").Append(i).AppendLine("</Property>");
        }
        sb.AppendLine("</Section></Sections></CoalesceAsset>");
        string largeXml = sb.ToString();

        int midPropOpen = largeXml.IndexOf("<Property name=\"Prop15000\"", StringComparison.Ordinal);
        int midPropText = largeXml.IndexOf("Value15000", StringComparison.Ordinal) + 3;
        int midPropClose = largeXml.IndexOf("</Property>", midPropOpen, StringComparison.Ordinal);

        // Warm up JIT
        Assert.IsNotNull(CoalescedEditorWindow.FindMatchingXmlTagPair(largeXml, midPropOpen + 3));

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 200; i++)
        {
            Assert.IsNull(CoalescedEditorWindow.FindMatchingXmlTagPair(largeXml, midPropText));
            var openMatch = CoalescedEditorWindow.FindMatchingXmlTagPair(largeXml, midPropOpen + 3);
            Assert.IsNotNull(openMatch);
            Assert.AreEqual(midPropClose, openMatch.Value.closeIndex);
            var closeMatch = CoalescedEditorWindow.FindMatchingXmlTagPair(largeXml, midPropClose + 3);
            Assert.IsNotNull(closeMatch);
            Assert.AreEqual(midPropOpen, closeMatch.Value.openIndex);
        }
        sw.Stop();

        Assert.IsLessThan(500, sw.ElapsedMilliseconds, $"Expected fast XML tag matching on ~2MB doc, took {sw.ElapsedMilliseconds}ms.");
    }

    [TestMethod]
    public void IniRoundTrip_PreservesBracketedSectionNamesAndSeparatesSingleFromMultiline()
    {
        var ini = new DuplicatingIni();
        var section = new DuplicatingIni.Section { Header = "Engine.ArraySection[0]" };
        section.Entries.Add(new DuplicatingIni.IniEntry("Foo", "SingleLine"));
        section.Entries.Add(new DuplicatingIni.IniEntry("Foo", "Line1\r\nLine2"));
        section.Entries.Add(new DuplicatingIni.IniEntry("Bar", "Plain"));
        ini.Sections.Add(section);

        string display = CoalescedEditorWindow.IniToDisplayString(ini);
        var parsed = CoalescedEditorWindow.DisplayStringToIni(display, "Engine.ini");

        Assert.HasCount(1, parsed.Sections);
        Assert.AreEqual("Engine.ArraySection[0]", parsed.Sections[0].Header);
        Assert.HasCount(3, parsed.Sections[0].Entries);
        Assert.AreEqual("Foo", parsed.Sections[0].Entries[0].Key);
        Assert.AreEqual("SingleLine", parsed.Sections[0].Entries[0].Value);
        Assert.AreEqual("Foo", parsed.Sections[0].Entries[1].Key);
        Assert.AreEqual("Line1\r\nLine2", parsed.Sections[0].Entries[1].Value);
        Assert.AreEqual("Bar", parsed.Sections[0].Entries[2].Key);
        Assert.AreEqual("Plain", parsed.Sections[0].Entries[2].Value);
    }

    [TestMethod]
    public void DisplayStringToIni_RejectsMalformedLinesWithClearErrors()
    {
        Assert.ThrowsExactly<FormatException>(() => CoalescedEditorWindow.DisplayStringToIni("Key=BeforeSection", "BioEngine.ini"));
        Assert.ThrowsExactly<FormatException>(() => CoalescedEditorWindow.DisplayStringToIni("[]\r\nKey=Val", "BioEngine.ini"));
        Assert.ThrowsExactly<FormatException>(() => CoalescedEditorWindow.DisplayStringToIni("[Section]\r\nMissingEqualsLine", "BioEngine.ini"));
        Assert.ThrowsExactly<FormatException>(() => CoalescedEditorWindow.DisplayStringToIni("[Section]\r\n=NoKey", "BioEngine.ini"));
    }

    [TestMethod]
    public void ResolveSafeSubPath_BlocksDirectoryEscape()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "CoalescedSafePathTest");
        string safe = CoalescedEditorWindow.ResolveSafeSubPath(baseDir, Path.Combine("Sub", "BioGame.xml"));
        Assert.IsTrue(safe.EndsWith(Path.Combine("Sub", "BioGame.xml"), StringComparison.OrdinalIgnoreCase));

        Assert.ThrowsExactly<InvalidOperationException>(() => CoalescedEditorWindow.ResolveSafeSubPath(baseDir, "..\\escape.xml"));
        Assert.ThrowsExactly<InvalidOperationException>(() => CoalescedEditorWindow.ResolveSafeSubPath(baseDir, "C:\\Windows\\evil.xml"));
        Assert.ThrowsExactly<InvalidOperationException>(() => CoalescedEditorWindow.ResolveSafeSubPath(baseDir, ""));
    }

    [TestMethod]
    public void IsCoalescedBinFileName_RecognizesAllGameFormats()
    {
        Assert.IsTrue(CoalescedEditorWindow.IsCoalescedBinFileName(@"C:\Game\Coalesced.bin"));
        Assert.IsTrue(CoalescedEditorWindow.IsCoalescedBinFileName(@"C:\Game\Coalesced_INT.bin"));
        Assert.IsTrue(CoalescedEditorWindow.IsCoalescedBinFileName(@"C:\Game\Coalesced_DEU.bin"));
        Assert.IsTrue(CoalescedEditorWindow.IsCoalescedBinFileName(@"C:\Game\Default_DLC_MOD_Example.bin"));
        Assert.IsFalse(CoalescedEditorWindow.IsCoalescedBinFileName(@"C:\Game\Coalesced.xml"));
        Assert.IsFalse(CoalescedEditorWindow.IsCoalescedBinFileName(@"C:\Game\Random.bin"));
    }

    [TestMethod]
    public void TlkInlineAnnotationGenerator_ShiftsAndRemovesAnnotationsOnDocumentChange()
    {
        var generator = new TlkInlineAnnotationGenerator((_, _) => { });
        generator.SetAnnotations([
            new TlkInlineAnnotation(15, 10, 5, "First", true),
            new TlkInlineAnnotation(35, 30, 5, "Second", true),
            new TlkInlineAnnotation(35, 30, 5, "SecondUpdated", true) // Duplicate offset should not duplicate entries
        ]);

        // Insert 4 chars before first annotation -> both shift +4
        generator.ApplyDocumentChange(new DocumentChangeEventArgs(0, "", "ABCD"));
        Assert.IsTrue(generator.HasAnnotations);

        // Edit overlapping first annotation (now at anchor [14, 19]) -> drops first, keeps second shifted
        generator.ApplyDocumentChange(new DocumentChangeEventArgs(15, "12", "999"));
        Assert.IsTrue(generator.HasAnnotations);

        // Edit overlapping second annotation (now at anchor [35, 40]) -> drops second
        generator.ApplyDocumentChange(new DocumentChangeEventArgs(35, "12345", ""));
        Assert.IsFalse(generator.HasAnnotations);
    }

    [STATestMethod]
    public void SessionRestore_RestoresSelectedInnerFileCaretAndShowTlkBoxesFalseWithoutWipingState()
    {
        EnsureApplicationResources();
        string root = Path.Combine(Path.GetTempPath(), $"LEX_CoalRestore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        CoalescedEditorWindow seed = null;
        CoalescedEditorWindow restored = null;
        try
        {
            string coalPath = WriteGame3Coalesced(root, "Coalesced.bin",
                ("BioAI.xml", "<CoalesceAsset id=\"BioAI\" name=\"BioAI.ini\" source=\"..\\..\\BioGame\\Config\\BioAI.ini\"><Sections><Section name=\"AI\"><Property name=\"A\" type=\"2\">1</Property></Section></Sections></CoalesceAsset>"),
                ("BioWeapon.xml", "<CoalesceAsset id=\"BioWeapon\" name=\"BioWeapon.ini\" source=\"..\\..\\BioGame\\Config\\BioWeapon.ini\"><Sections><Section name=\"Wpn\"><Property name=\"Damage\" type=\"2\">999</Property></Section></Sections></CoalesceAsset>"));

            string statePath = Path.Combine(root, "state.json");
            string profile = Path.Combine(root, "recents");

            seed = CreateHiddenWindow(profile, statePath, restoreSession: false);
            seed.LoadCoalescedFile(coalPath);
            seed.ShowTlkBoxes = false;

            // Select second inner file (BioWeapon.xml) and move caret
            var listBox = (ListBox)seed.FindName("FileListBox");
            var editor = (TextEditor)seed.FindName("TextEditor");
            listBox.SelectedItem = "BioWeapon.xml";
            FlushDispatcher();
            Assert.AreEqual("BioWeapon.xml", seed.SelectedFile.SelectedFileName);
            editor.CaretOffset = 42;

            seed.Close();
            seed = null;

            // Restore in a fresh window (single tab, ShowTlkBoxes = false)
            restored = CreateHiddenWindow(profile, statePath, restoreSession: true);
            FlushDispatcher();

            Assert.IsFalse(restored.ShowTlkBoxes);
            Assert.HasCount(1, restored.OpenFiles);
            Assert.AreEqual("BioWeapon.xml", restored.SelectedFile.SelectedFileName);
            var restoredListBox = (ListBox)restored.FindName("FileListBox");
            var restoredEditor = (TextEditor)restored.FindName("TextEditor");
            Assert.AreEqual("BioWeapon.xml", restoredListBox.SelectedItem);
            StringAssert.Contains(restoredEditor.Text, "damage");
            Assert.AreEqual(42, restoredEditor.CaretOffset);

            // Verify state file still contains the open tab and was not wiped during ShowTlkBoxes restore
            string savedJson = File.ReadAllText(statePath);
            StringAssert.Contains(savedJson, "BioWeapon.xml");
        }
        finally
        {
            seed?.Close();
            restored?.Close();
            TryDeleteDirectory(root);
        }
    }

    [STATestMethod]
    public void InnerFileSwitch_KeepsIndependentUndoStacksAndTabCloseDoesNotStealSelection()
    {
        EnsureApplicationResources();
        string root = Path.Combine(Path.GetTempPath(), $"LEX_CoalUndo_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        CoalescedEditorWindow window = null;
        try
        {
            string coalA = WriteGame3Coalesced(root, "First.bin",
                ("BioAI.xml", "<CoalesceAsset id=\"BioAI\" name=\"BioAI.ini\" source=\"..\\..\\BioGame\\Config\\BioAI.ini\"><Sections/></CoalesceAsset>"),
                ("BioWeapon.xml", "<CoalesceAsset id=\"BioWeapon\" name=\"BioWeapon.ini\" source=\"..\\..\\BioGame\\Config\\BioWeapon.ini\"><Sections/></CoalesceAsset>"));
            string coalB = WriteGame3Coalesced(root, "Second.bin",
                ("BioEngine.xml", "<CoalesceAsset id=\"BioEngine\" name=\"BioEngine.ini\" source=\"..\\..\\BioGame\\Config\\BioEngine.ini\"><Sections/></CoalesceAsset>"));

            window = CreateHiddenWindow(Path.Combine(root, "recents"), Path.Combine(root, "state.json"), restoreSession: false);
            window.LoadCoalescedFile(coalA);
            window.LoadCoalescedFile(coalB);

            // Switch back to coalA
            var tabA = window.OpenFiles[0];
            var tabB = window.OpenFiles[1];
            window.SelectedFile = tabA;
            FlushDispatcher();

            var listBox = (ListBox)window.FindName("FileListBox");
            var editor = (TextEditor)window.FindName("TextEditor");

            listBox.SelectedItem = "BioAI.xml";
            FlushDispatcher();
            string originalAi = editor.Text;
            editor.Document.Insert(0, "<!-- edit -->");
            Assert.IsTrue(tabA.HasUnsavedChanges);

            // Switch to BioWeapon.xml and attempt Undo — must NOT undo into BioAI.xml!
            listBox.SelectedItem = "BioWeapon.xml";
            FlushDispatcher();
            string weaponText = editor.Text;
            Assert.IsFalse(editor.CanUndo, "Newly switched inner file must not inherit the previous file's undo stack.");
            editor.Undo();
            Assert.AreEqual(weaponText, editor.Text);

            // Switch back to BioAI.xml — its own undo stack should still be intact!
            listBox.SelectedItem = "BioAI.xml";
            FlushDispatcher();
            Assert.IsTrue(editor.CanUndo);
            editor.Undo();
            Assert.AreEqual(originalAi, editor.Text);
            tabA.HasUnsavedChanges = false;

            // Closing unselected tabB must NOT switch SelectedFile away from tabA
            typeof(CoalescedEditorWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [tabB]);
            Assert.AreSame(tabA, window.SelectedFile);
            Assert.HasCount(1, window.OpenFiles);

            // Closing the last remaining tab must set SelectedFile to null and clear the editor
            typeof(CoalescedEditorWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [tabA]);
            Assert.IsNull(window.SelectedFile);
            Assert.IsEmpty(window.OpenFiles);
            Assert.AreEqual(string.Empty, editor.Text);
        }
        finally
        {
            window?.Close();
            TryDeleteDirectory(root);
        }
    }

    [STATestMethod]
    public void Game3ManifestCollision_DisambiguatesManifestAndCompilesCleanly()
    {
        EnsureApplicationResources();
        string root = Path.Combine(Path.GetTempPath(), $"LEX_CoalManifest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        CoalescedEditorWindow window = null;
        try
        {
            // Bin filename matches one of its inner XML assets ("BioGame.bin" -> "BioGame.xml")
            string coalPath = WriteGame3Coalesced(root, "BioGame.bin",
                ("BioGame.xml", "<CoalesceAsset id=\"BioGame\" name=\"BioGame.ini\" source=\"..\\..\\BioGame\\Config\\BioGame.ini\"><Sections><Section name=\"S\"><Property name=\"K\" type=\"2\">V</Property></Section></Sections></CoalesceAsset>"));

            window = CreateHiddenWindow(Path.Combine(root, "recents"), Path.Combine(root, "state.json"), restoreSession: false);
            window.LoadCoalescedFile(coalPath);

            Assert.HasCount(2, window.SelectedFile.FileNames);
            Assert.AreEqual(2, window.SelectedFile.FileNames.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                "Manifest filename must not collide with an asset XML of the same name.");

            string outPath = Path.Combine(root, "BioGame_Saved.bin");
            bool saved = (bool)typeof(CoalescedEditorWindow).GetMethod("SaveCoalescedFile", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [window.SelectedFile, outPath])!;
            Assert.IsTrue(saved);
            Assert.IsTrue(File.Exists(outPath));

            using var verifyFs = File.OpenRead(outPath);
            var roundTripped = CoalescedConverter.DecompileGame3ToMemory(verifyFs);
            Assert.IsTrue(roundTripped.ContainsKey("BioGame.xml"));
            StringAssert.Contains(roundTripped["BioGame.xml"], ">V</Property>");
        }
        finally
        {
            window?.Close();
            TryDeleteDirectory(root);
        }
    }

    [STATestMethod]
    public void FindAndReplace_ResetsOnManualCaretMoveAndHandlesReDoSAndReplaceAll()
    {
        EnsureApplicationResources();
        string root = Path.Combine(Path.GetTempPath(), $"LEX_CoalFind_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        CoalescedEditorWindow window = null;
        try
        {
            string coalPath = WriteLECoalesced(root, "Coalesced_INT.bin",
                "[Section]\r\nA=alpha\r\nB=beta\r\nC=alpha\r\nD=gamma\r\nE=alpha\r\n");

            window = CreateHiddenWindow(Path.Combine(root, "recents"), Path.Combine(root, "state.json"), restoreSession: false);
            window.LoadCoalescedFile(coalPath);
            var editor = (TextEditor)window.FindName("TextEditor");

            window.IsFindReplaceVisible = true;
            window.FindText = "alpha";
            window.FindNextCommand.Execute(null);
            int firstAlpha = editor.SelectionStart;

            // Manually move caret past the second "alpha" -> FindNext should find the third, NOT jump back to second!
            int secondAlpha = editor.Text.IndexOf("alpha", firstAlpha + 1, StringComparison.Ordinal);
            int thirdAlpha = editor.Text.IndexOf("alpha", secondAlpha + 1, StringComparison.Ordinal);
            editor.Select(secondAlpha + 6, 0);
            editor.CaretOffset = secondAlpha + 6;
            window.FindNextCommand.Execute(null);
            Assert.AreEqual(thirdAlpha, editor.SelectionStart, "FindNext should search from the new caret offset after manual caret movement.");

            // ReplaceAll replaces all 3 occurrences and preserves feedback
            window.ReplaceText = "omega";
            window.ReplaceAllCommand.Execute(null);
            Assert.DoesNotContain("alpha", editor.Text);
            StringAssert.Contains(window.SearchStatusText, "Replaced 3 matches.");

            // ReDoS / catastrophic regex must time out safely rather than freeze
            editor.Document.Text = "[Section]\r\nLong=" + new string('a', 40) + "!\r\n";
            window.FindUseRegex = true;
            window.FindText = "(a+)+$";
            var sw = Stopwatch.StartNew();
            window.FindNextCommand.Execute(null);
            sw.Stop();
            Assert.IsLessThan(3000, sw.ElapsedMilliseconds, "Pathological regex must time out instead of hanging.");
            StringAssert.Contains(window.SearchStatusText, "timed out");
            window.SelectedFile.HasUnsavedChanges = false;
        }
        finally
        {
            window?.Close();
            TryDeleteDirectory(root);
        }
    }

    private static CoalescedEditorWindow CreateHiddenWindow(string profile, string statePath, bool restoreSession)
    {
        var window = new CoalescedEditorWindow(profile, statePath, restoreSession)
        {
            Left = -10000,
            Top = -10000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        FlushDispatcher();
        return window;
    }

    private static string WriteGame3Coalesced(string directory, string name, params (string FileName, string Xml)[] assets)
    {
        string path = Path.Combine(directory, name);
        var map = assets.ToDictionary(a => a.FileName, a => a.Xml);
        using var ms = CoalescedConverter.CompileFromMemory(map);
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private static string WriteLECoalesced(string directory, string name, string engineIni)
    {
        string path = Path.Combine(directory, name);
        using var ms = CoalescedConverter.CompileLE1LE2FromMemory(new Dictionary<string, DuplicatingIni>
        {
            ["Engine.ini"] = DuplicatingIni.ParseIni(engineIni)
        }, MELocalization.INT);
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch
        {
        }
    }
}
