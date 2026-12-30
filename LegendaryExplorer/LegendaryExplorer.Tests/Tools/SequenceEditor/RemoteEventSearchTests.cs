using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.SequenceEditor;

[TestClass]
public class RemoteEventSearchTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SearchFromRemoteEventFindsOnlyMatchingActivateRemoteEvents()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TestRemoteEvent.pcc", MEGame.LE3);
        ExportEntry mainSeq = CreateSequence(package, "Main_Sequence");
        ExportEntry subSeq = CreateSequence(package, "Sub_Sequence", mainSeq);

        ExportEntry sourceEvent = CreateRemoteEvent(package, mainSeq, "RemoteEvent_1", "re_test");
        ExportEntry matchingActivate = CreateActivateRemoteEvent(package, mainSeq, "ActivateRemoteEvent_0", "RE_TEST", "Trigger test");
        ExportEntry matchingSubActivate = CreateActivateRemoteEvent(package, subSeq, "ActivateRemoteEvent_1", "re_test");
        CreateActivateRemoteEvent(package, mainSeq, "ActivateRemoteEvent_2", "re_other");
        CreateRemoteEvent(package, subSeq, "RemoteEvent_2", "re_test");

        // Trashed node should be ignored even if EventName matches.
        ExportEntry trashPkg = package.CreateExport(UnrealPackageFile.TrashPackageName, "Package", indexed: false);
        ExportEntry trashedSeq = CreateSequence(package, "TrashedSeq", trashPkg);
        CreateActivateRemoteEvent(package, trashedSeq, "ActivateRemoteEvent_Trash", "re_test");

        Assert.IsTrue(RemoteEventSearch.TryCreateQuery(sourceEvent, out RemoteEventSearchQuery query));
        Assert.IsTrue(query.SourceIsRemoteEvent);
        Assert.AreEqual("re_test", query.EventName);
        Assert.AreEqual(RemoteEventSearch.ActivateRemoteEventClassName, query.TargetClassName);

        List<RemoteEventSearchResult> results = RemoteEventSearch.SearchOpenPackage(package, query, isCurrentFile: true);

        Assert.AreEqual(2, results.Count);
        CollectionAssert.AreEqual(new[] { matchingActivate.UIndex, matchingSubActivate.UIndex }, results.Select(r => r.UIndex).ToArray());
        Assert.IsTrue(results.All(r => r.IsCurrentFile));
        Assert.AreEqual("Current File", results[0].LocationLabel);
        Assert.AreEqual("Trigger test", results[0].Comment);
        Assert.AreEqual("Main_Sequence.Sub_Sequence", results[1].SequencePath);
    }

    [TestMethod]
    public void SearchFromActivateRemoteEventFindsMatchingRemoteEventsIncludingNumberedFNames()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TestActivateRemoteEvent.pcc", MEGame.LE3);
        ExportEntry mainSeq = CreateSequence(package, "Main_Sequence");

        ExportEntry sourceActivate = CreateActivateRemoteEvent(package, mainSeq, "ActivateRemoteEvent_0", "re_test_1");
        ExportEntry matchingRemote = CreateRemoteEvent(package, mainSeq, "RemoteEvent_1", new NameReference("re_test", 2));
        CreateRemoteEvent(package, mainSeq, "RemoteEvent_2", "re_test_2");
        CreateActivateRemoteEvent(package, mainSeq, "ActivateRemoteEvent_1", "re_test_1");

        Assert.IsTrue(RemoteEventSearch.TryCreateQuery(sourceActivate, out RemoteEventSearchQuery query));
        Assert.IsFalse(query.SourceIsRemoteEvent);
        Assert.AreEqual(RemoteEventSearch.RemoteEventClassName, query.TargetClassName);

        List<RemoteEventSearchResult> results = RemoteEventSearch.SearchOpenPackage(package, query, isCurrentFile: true);

        Assert.AreEqual(1, results.Count);
        Assert.AreEqual(matchingRemote.UIndex, results[0].UIndex);
        Assert.AreEqual("re_test_1", results[0].EventName);
    }

    [TestMethod]
    public void TryCreateQueryRejectsMissingOrNoneEventNameAndUnrelatedNodes()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TestValidation.pcc", MEGame.LE3);
        ExportEntry mainSeq = CreateSequence(package, "Main_Sequence");

        ExportEntry noneEvent = CreateRemoteEvent(package, mainSeq, "RemoteEvent_None", "None");
        ExportEntry unsetEvent = package.CreateExport("RemoteEvent_Empty", RemoteEventSearch.RemoteEventClassName, mainSeq, indexed: false);
        KismetHelper.AddObjectToSequence(unsetEvent, mainSeq);
        ExportEntry delayAction = package.CreateExport("SeqAct_Delay_0", "SeqAct_Delay", mainSeq, indexed: false);
        KismetHelper.AddObjectToSequence(delayAction, mainSeq);

        Assert.IsTrue(RemoteEventSearch.TryGetRemoteEventNodeKind(noneEvent, out bool isRemoteNone));
        Assert.IsTrue(isRemoteNone);
        Assert.IsFalse(RemoteEventSearch.TryCreateQuery(noneEvent, out _));

        Assert.IsTrue(RemoteEventSearch.TryGetRemoteEventNodeKind(unsetEvent, out bool isRemoteUnset));
        Assert.IsTrue(isRemoteUnset);
        Assert.IsFalse(RemoteEventSearch.TryCreateQuery(unsetEvent, out _));

        Assert.IsFalse(RemoteEventSearch.TryGetRemoteEventNodeKind(delayAction, out _));
        Assert.IsFalse(RemoteEventSearch.TryCreateQuery(delayAction, out _));
    }

    [TestMethod]
    public async Task SearchLiveGameAsyncScansDiskPackagesAndExcludesCurrentFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"LexRemoteEventSearchTests_{Guid.NewGuid():N}");
        string dlcDir = Path.Combine(tempDir, "DLC_MOD_Test", "CookedPCConsole");
        Directory.CreateDirectory(dlcDir);

        try
        {
            string currentFilePath = Path.Combine(tempDir, "BioD_Current.pcc");
            string otherFilePath = Path.Combine(dlcDir, "BioD_Other.pcc");
            string unrelatedFilePath = Path.Combine(tempDir, "BioD_Unrelated.pcc");

            RemoteEventSearchQuery query;
            using (var currentPkg = MEPackageHandler.CreateMemoryEmptyPackage(currentFilePath, MEGame.LE3))
            {
                ExportEntry mainSeq = CreateSequence(currentPkg, "Main_Sequence");
                ExportEntry source = CreateRemoteEvent(currentPkg, mainSeq, "RemoteEvent_1", "re_cross_level");
                CreateActivateRemoteEvent(currentPkg, mainSeq, "ActivateRemoteEvent_Same", "re_cross_level");
                currentPkg.Save(currentFilePath);
                Assert.IsTrue(RemoteEventSearch.TryCreateQuery(source, out query));
            }

            int expectedOtherUIndex;
            using (var otherPkg = MEPackageHandler.CreateMemoryEmptyPackage(otherFilePath, MEGame.LE3))
            {
                ExportEntry mainSeq = CreateSequence(otherPkg, "Main_Sequence");
                ExportEntry match = CreateActivateRemoteEvent(otherPkg, mainSeq, "ActivateRemoteEvent_Other", "RE_CROSS_LEVEL", "From DLC");
                expectedOtherUIndex = match.UIndex;
                otherPkg.Save(otherFilePath);
            }

            using (var unrelatedPkg = MEPackageHandler.CreateMemoryEmptyPackage(unrelatedFilePath, MEGame.LE3))
            {
                ExportEntry mainSeq = CreateSequence(unrelatedPkg, "Main_Sequence");
                CreateActivateRemoteEvent(unrelatedPkg, mainSeq, "ActivateRemoteEvent_NoMatch", "re_something_else");
                unrelatedPkg.Save(unrelatedFilePath);
            }

            var found = new ConcurrentBag<RemoteEventSearchResult>();
            RemoteEventLiveScanSummary summary = await RemoteEventSearch.SearchLiveGameAsync(
                MEGame.LE3,
                excludeFilePath: currentFilePath,
                query,
                progress: null,
                onMatchesFound: batch =>
                {
                    foreach (RemoteEventSearchResult item in batch)
                    {
                        found.Add(item);
                    }
                },
                cancellationToken: CancellationToken.None,
                filePathsOverride: [currentFilePath, otherFilePath, unrelatedFilePath]);

            Assert.IsFalse(summary.NoGameInstallFound);
            Assert.IsFalse(summary.WasCanceled);
            Assert.AreEqual(2, summary.TotalFiles);
            Assert.AreEqual(2, summary.FilesScanned);
            Assert.AreEqual(1, summary.LiveGameMatchesFound);
            Assert.AreEqual(1, found.Count);

            RemoteEventSearchResult result = found.Single();
            Assert.IsFalse(result.IsCurrentFile);
            Assert.AreEqual("BioD_Other.pcc", result.FileName);
            Assert.AreEqual("DLC_MOD_Test", result.LocationLabel);
            Assert.AreEqual(expectedOtherUIndex, result.UIndex);
            Assert.AreEqual("From DLC", result.Comment);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [STATestMethod]
    public void RemoteEventSearchWindowLoadsXamlAndUpdatesSelectionActions()
    {
        if (Application.Current == null)
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TestWindow.pcc", MEGame.LE3);
        ExportEntry mainSeq = CreateSequence(package, "Main_Sequence");
        ExportEntry source = CreateRemoteEvent(package, mainSeq, "RemoteEvent_1", "re_test_underscore");
        Assert.IsTrue(RemoteEventSearch.TryCreateQuery(source, out RemoteEventSearchQuery query));

        var configureMethod = typeof(SequenceEditorWPF).GetMethod("ConfigureRemoteEventSearchMenuItem", BindingFlags.Static | BindingFlags.NonPublic)!;
        var menuItem = new MenuItem();
        configureMethod.Invoke(null, [menuItem, source]);
        Assert.AreEqual(Visibility.Visible, menuItem.Visibility);
        Assert.IsTrue(menuItem.IsEnabled);
        Assert.AreEqual("Find ActivateRemoteEvent \"re__test__underscore\"...", menuItem.Header);

        var window = new RemoteEventSearchWindow(ownerEditor: null, sourcePackage: package, query);
        Assert.AreEqual("Remote Event Search — \"re_test_underscore\"", window.WindowTitle);
        Assert.IsFalse(window.HasSelectedResult);

        window.SelectedResult = new RemoteEventSearchResult
        {
            IsCurrentFile = true,
            FileName = "TestWindow.pcc",
            LocationLabel = "Current File",
            UIndex = 10,
            ObjectName = "ActivateRemoteEvent_0"
        };
        Assert.IsTrue(window.HasSelectedResult);
        Assert.AreEqual("Open same file in new window", window.OpenInNewWindowButtonText);

        window.SelectedResult = new RemoteEventSearchResult
        {
            IsCurrentFile = false,
            FileName = "Other.pcc",
            LocationLabel = "Basegame",
            UIndex = 20,
            ObjectName = "ActivateRemoteEvent_1"
        };
        Assert.IsTrue(window.HasSelectedResult);
        Assert.IsFalse(window.CanGoToInCurrentWindow);
        Assert.AreEqual("Open in new window", window.OpenInNewWindowButtonText);
    }

    [STATestMethod]
    public void OpeningExportInNewSequenceEditorWindowSelectsAndFocusesObject()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(SequenceEditorWPF).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        LegendaryExplorer.Tools.CustomFilesManager.CustomAssets.CustomSequences.TryAdd(MEGame.LE3, []);

        string tempDir = Path.Combine(Path.GetTempPath(), $"LexRemoteEventOpenWin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string filePath = Path.Combine(tempDir, "TestOpenTarget.pcc");

        try
        {
            int targetUIndex;
            using (var pkg = MEPackageHandler.CreateMemoryEmptyPackage(filePath, MEGame.LE3))
            {
                ExportEntry mainSeq = CreateSequence(pkg, "Main_Sequence");
                ExportEntry subSeq = CreateSequence(pkg, "Sub_Sequence", mainSeq);
                CreateRemoteEvent(pkg, mainSeq, "RemoteEvent_0", "re_test");
                CreateRemoteEvent(pkg, subSeq, "RemoteEvent_Anchor", "re_other");
                ExportEntry target = CreateActivateRemoteEvent(pkg, subSeq, "ActivateRemoteEvent_0", "re_test");
                target.WriteProperty(new IntProperty(4000, "ObjPosX"));
                target.WriteProperty(new IntProperty(2000, "ObjPosY"));
                targetUIndex = target.UIndex;
                pkg.Save(filePath);
            }

            SequenceEditorWPF newWindow;
            bool? shownCallbackResult = null;
            using (IMEPackage openedPkg = MEPackageHandler.OpenMEPackage(filePath))
            {
                ExportEntry targetExport = openedPkg.GetUExport(targetUIndex);
                newWindow = new SequenceEditorWPF(targetExport, shown => shownCallbackResult = shown)
                {
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Left = -10000,
                    Top = -10000
                };
            }
            try
            {
                newWindow.Show();
                FlushDispatcher();
                FlushDispatcher();

                Assert.AreEqual(true, shownCallbackResult, "QueuedFocusResult should report true.");
                Assert.IsNotNull(newWindow.SelectedSequence, "SelectedSequence should be set.");
                Assert.AreEqual("Sub_Sequence", newWindow.SelectedSequence.ObjectName.Instanced);
                Assert.AreEqual(1, newWindow.SelectedObjects.Count, "Exactly one object should be selected.");
                Assert.AreEqual(targetUIndex, newWindow.SelectedObjects[0].UIndex, "Target export should be selected.");
                Assert.IsTrue(newWindow.SelectedObjects[0].IsSelected, "Target SObj.IsSelected should be true.");
                Assert.IsNotNull(newWindow.CurrentObjects_ListBox.SelectedItem, "CurrentObjects_ListBox.SelectedItem should be set.");
                Assert.AreEqual(targetUIndex, ((LegendaryExplorer.Tools.SequenceObjects.SObj)newWindow.CurrentObjects_ListBox.SelectedItem).UIndex);

                var graphEditor = (SequenceGraphEditor)typeof(SequenceEditorWPF)
                    .GetField("graphEditor", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(newWindow)!;
                Assert.IsTrue(graphEditor.Camera.ViewBounds.IntersectsWith(newWindow.SelectedObjects[0].GlobalFullBounds),
                    $"Camera ViewBounds {graphEditor.Camera.ViewBounds} should contain selected node bounds {newWindow.SelectedObjects[0].GlobalFullBounds}.");
            }
            finally
            {
                newWindow.Close();
                FlushDispatcher();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void FlushDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new System.Windows.Threading.DispatcherOperationCallback(f =>
            {
                ((System.Windows.Threading.DispatcherFrame)f).Continue = false;
                return null;
            }),
            frame);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static ExportEntry CreateSequence(IMEPackage package, string name, ExportEntry parent = null)
    {
        ExportEntry sequence = package.CreateExport(name, "Sequence", parent, indexed: false);
        if (parent != null && parent.IsA("Sequence"))
        {
            KismetHelper.AddObjectToSequence(sequence, parent);
        }

        return sequence;
    }

    private static ExportEntry CreateRemoteEvent(IMEPackage package, ExportEntry sequence, string name, NameReference eventName, string comment = null)
    {
        ExportEntry exp = package.CreateExport(name, RemoteEventSearch.RemoteEventClassName, sequence, indexed: false);
        exp.WriteProperty(new NameProperty(eventName, "EventName"));
        if (!string.IsNullOrEmpty(comment))
        {
            exp.WriteProperty(new ArrayProperty<StrProperty>([new StrProperty(comment)], "m_aObjComment"));
        }

        KismetHelper.AddObjectToSequence(exp, sequence);
        return exp;
    }

    private static ExportEntry CreateActivateRemoteEvent(IMEPackage package, ExportEntry sequence, string name, NameReference eventName, string comment = null)
    {
        ExportEntry exp = package.CreateExport(name, RemoteEventSearch.ActivateRemoteEventClassName, sequence, indexed: false);
        exp.WriteProperty(new NameProperty(eventName, "EventName"));
        if (!string.IsNullOrEmpty(comment))
        {
            exp.WriteProperty(new ArrayProperty<StrProperty>([new StrProperty(comment)], "m_aObjComment"));
        }

        KismetHelper.AddObjectToSequence(exp, sequence);
        return exp;
    }
}
