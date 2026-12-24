using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class BinaryInterpreterAdversarialFixesTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    private static void RunOnSta(System.Action action) => WpfTestDispatcher.Run(action);

    [TestMethod]
    public void BinInterpNode_ProgrammaticSelectExpandsAllAncestorsAndResetsFlag() => RunOnSta(() =>
    {
        InitializeAppResources();
        var grandParent = new BinInterpNode("GrandParent") { IsExpanded = false };
        var parent = new BinInterpNode("Parent") { Parent = grandParent, IsExpanded = false };
        var child = new BinInterpNode("Child") { Parent = parent };
        grandParent.Items.Add(parent);
        parent.Items.Add(child);

        child.IsProgramaticallySelecting = true;
        child.IsSelected = true;
        FlushDispatcher();
        FlushDispatcher();
        FlushDispatcher();

        Assert.IsTrue(grandParent.IsExpanded, "Grandparent must be expanded, not only direct parent.");
        Assert.IsTrue(parent.IsExpanded);
        Assert.IsTrue(child.IsSelected);
        Assert.IsFalse(child.IsProgramaticallySelecting);

        // Selecting an already-selected node programmatically must still reset IsProgramaticallySelecting.
        child.IsProgramaticallySelecting = true;
        child.IsSelected = true;
        Assert.IsFalse(child.IsProgramaticallySelecting);
    });

    [TestMethod]
    public void BinInterpNode_GetObjectRefValue_BoundsChecked()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BoundsCheck.pcc", MEGame.LE3);
        ExportEntry exp = package.CreateExport("Obj", "Object", indexed: false);
        exp.Data = new byte[2]; // Too short for an int32

        var negativeOffset = new BinInterpNode(-1, "Neg", NodeType.StructLeafObject);
        var oobOffset = new BinInterpNode(0, "OOB", NodeType.StructLeafObject);
        Assert.AreEqual(0, negativeOffset.GetObjectRefValue(exp));
        Assert.AreEqual(0, oobOffset.GetObjectRefValue(exp));
    }

    [TestMethod]
    public void BinInterpNodeLazy_SetsParentsAndInitializesInlineEditorsOnExpand() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("LazyTest.pcc", MEGame.LE3);
        ExportEntry exp = package.CreateExport("Obj", "Object", indexed: false);
        exp.Data = BitConverter.GetBytes(12345);

        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            SetLoadedExport(interp, exp);
            var root = new BinInterpNode("Root") { IsExpanded = true };
            var lazy = new BinInterpNodeLazy(0, "LazyArray", _ =>
            [
                new BinInterpNode(0, "Item: 12345", NodeType.StructLeafInt) { Length = 4 }
            ]);
            root.Items.Add(lazy);

            InvokePrivate(interp, "InitializeInlineEditors", root);

            // Expand lazily after initial tree setup.
            lazy.IsExpanded = true;

            Assert.HasCount(1, lazy.Items);
            var child = (BinInterpNode)lazy.Items[0];
            Assert.AreSame(lazy, child.Parent, "Lazy child must have its Parent wired on expansion.");
            Assert.IsTrue(child.IsInlineEditing, "Lazy child inline editor must be initialized on expansion.");
            Assert.AreEqual("12345", child.InlineEditorValue);
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void BinaryNodeFactory_MakeSHANode_RecordsStartOffset()
    {
        byte[] sha = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        byte[] buffer = [0xAA, 0xBB, 0xCC, 0xDD, .. sha];
        var reader = new EndianReader(buffer);
        reader.Skip(4);

        var node = BinaryNodeFactory.MakeSHANode(reader, "SHA", out string hex);
        Assert.AreEqual(4, node.Offset, "MakeSHANode must capture start offset before reading 20 bytes.");
        Assert.AreEqual(20, node.Length);
        Assert.AreEqual(Convert.ToHexString(sha).ToLowerInvariant(), hex);
    }

    [TestMethod]
    public void BinaryNodeFactory_MakeStringNode_DispatchesByLengthSignRegardlessOfGame()
    {
        // Positive length (Latin-1) in LE3 must succeed (previously multiplied by -2 and crashed).
        using (var ms = new MemoryStream())
        {
            var writer = new EndianWriter(ms);
            writer.WriteInt32(6);
            writer.Write(Encoding.Latin1.GetBytes("Hello\0"));
            var reader = new EndianReader(ms.ToArray());
            var node = BinaryNodeFactory.MakeStringNode(reader, "Latin1InLE3", MEGame.LE3);
            Assert.IsTrue(node.Header.EndsWith("Latin1InLE3: Hello"));
            Assert.AreEqual(10, node.Length);
        }

        // Negative length (UTF-16LE) in LE1 must succeed (previously passed negative length to ReadStringLatin1Null).
        using (var ms = new MemoryStream())
        {
            var writer = new EndianWriter(ms);
            writer.WriteInt32(-3); // 3 UTF-16 chars including null = 6 bytes
            writer.Write(Encoding.Unicode.GetBytes("Hi\0"));
            var reader = new EndianReader(ms.ToArray());
            var node = BinaryNodeFactory.MakeStringNode(reader, "Utf16InLE1", MEGame.LE1);
            Assert.IsTrue(node.Header.EndsWith("Utf16InLE1: Hi"));
            Assert.AreEqual(10, node.Length);
        }
    }

    [TestMethod]
    public void BinaryNodeFactory_ReadListAndByteArray_RejectNegativeCounts()
    {
        Assert.ThrowsExactly<Exception>(() => BinaryNodeFactory.ReadList(-5, i => new BinInterpNode()));

        var reader = new EndianReader(BitConverter.GetBytes(-8));
        Assert.ThrowsExactly<EndOfStreamException>(() => BinaryNodeFactory.MakeByteArrayNode(reader, "BadBytes"));
    }

    [TestMethod]
    public void BinaryNodeFactory_MakeEnumNodes_FormatCombinedFlags()
    {
        byte combined = (byte)(MediaInformation.MediaInformationFlags.IsLanguageSpecific | MediaInformation.MediaInformationFlags.HasSource);
        var reader = new EndianReader([combined]);
        var node = BinaryNodeFactory.MakeByteEnumNode<MediaInformation.MediaInformationFlags>(reader, "Flags");
        Assert.IsFalse(node.Header.Contains("None"), $"Combined flags should not format as None: {node.Header}");
        Assert.IsTrue(node.Header.Contains(nameof(MediaInformation.MediaInformationFlags.IsLanguageSpecific)));
        Assert.IsTrue(node.Header.Contains(nameof(MediaInformation.MediaInformationFlags.HasSource)));
    }

    [TestMethod]
    public void BinaryInterpreter_AttemptSelectEntryWithOffset_SelectsLeafNode() => RunOnSta(() =>
    {
        InitializeAppResources();
        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            var leaf = new BinInterpNode(16, "Leaf") { Length = 8 };
            var root = new BinInterpNode(0, "Root") { IsExpanded = true };
            root.Items.Add(leaf);

            bool selected = (bool)InvokePrivate(interp, "AttemptSelectEntryWithOffset", new IEnumerable<ITreeItem>[] { [root] }[0], 20);
            FlushDispatcher();
            Assert.IsTrue(selected, "Offset inside a leaf node with empty Items list must select the leaf.");
            Assert.IsTrue(leaf.IsSelected);
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void BinaryInterpreter_TryWriteNodeValue_RejectsNegativeOffset() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("NegWrite.pcc", MEGame.LE3);
        ExportEntry exp = package.CreateExport("Obj", "Object", indexed: false);
        exp.Data = [0x11, 0x22, 0x33, 0x44];

        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            SetLoadedExport(interp, exp);
            var syntheticNode = new BinInterpNode(-1, "Synthetic", NodeType.StructLeafInt);
            bool written = (bool)InvokePrivate(interp, "TryWriteNodeValue", syntheticNode, "999", null, null, null);
            Assert.IsFalse(written, "Editing a node with Offset = -1 must not overwrite byte 0.");
            CollectionAssert.AreEqual(new byte[] { 0x11, 0x22, 0x33, 0x44 }, exp.Data);
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void ScriptObjectScans_PropertyWithCrossLevelFlag_DoesNotThrowKeyNotFound() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PropFlags.pcc", MEGame.LE3);
        ExportEntry propExport = package.CreateExport("TestProp", "IntProperty", indexed: false);
        using var ms = new MemoryStream();
        var w = new EndianWriter(ms);
        w.WriteInt32(0); // NetIndex
        w.WriteInt32(0); // None property terminator (index 0 = "None")
        w.WriteInt32(0);
        int binaryStart = (int)ms.Position;
        w.WriteInt32(0); // SuperClass
        w.WriteInt32(0); // Next
        w.WriteInt32(1); // ArraySize
        w.WriteUInt64((ulong)(UnrealFlags.EPropertyFlags.Editable | UnrealFlags.EPropertyFlags.CrossLevelActive));
        w.WriteInt32(0); // Category NameIdx
        w.WriteInt32(0); // Category NameNum
        w.WriteInt32(0); // ArraySizeEnum
        propExport.Data = ms.ToArray();

        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            SetLoadedExport(interp, propExport);
            object[] args = [propExport.Data, binaryStart];
            var nodes = (List<ITreeItem>)typeof(BinaryInterpreterWPF)
                .GetMethod("StartPropertyScan", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(interp, args);

            var allNodes = nodes.OfType<BinInterpNode>().SelectMany(DescendantsAndSelf).ToList();
            Assert.IsFalse(allNodes.Any(n => n.Header?.Contains("Error reading binary data") == true),
                "CrossLevelActive flag must not trigger KeyNotFoundException.");
            Assert.IsTrue(allNodes.Any(n => n.Header?.Contains("CrossLevelActive") == true));
            Assert.IsTrue(allNodes.Any(n => n.Header?.Contains("Category:") == true));
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void BioScans_CodexMapUnicodeStringAndTags_DoNotCorruptOrCrash() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CodexTest.pcc", MEGame.LE1);
        ExportEntry codex = package.CreateExport("BioCodexMap_0", "BioCodexMap", indexed: false);
        using var ms = new MemoryStream();
        var w = new EndianWriter(ms);
        w.WriteInt32(1); // 1 section
        w.WriteInt32(10); // Section ID
        w.WriteInt32(2); // Instance version
        w.WriteInt32(123456); // Title StrRef
        w.WriteInt32(123457); // Desc StrRef
        w.WriteInt32(7); // Texture ID
        w.WriteInt32(1); // Priority
        w.WriteInt32(1); // IsPrimary
        w.WriteInt32(1); // 1 page
        w.WriteInt32(20); // Page Bool
        w.WriteInt32(3); // Instance version (LE1)
        w.WriteInt32(223456); // Title StrRef
        w.WriteInt32(223457); // Desc StrRef
        w.WriteInt32(8); // Texture ID
        w.WriteInt32(2); // Priority
        w.WriteInt32(0); // Unknown int
        w.WriteInt32(10); // Section ref
        w.WriteInt32(-4); // Unicode FString "Snd\0" (4 UTF-16 chars)
        w.Write(Encoding.Unicode.GetBytes("Snd\0"));
        codex.Data = ms.ToArray();

        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            SetLoadedExport(interp, codex);
            object[] args = [codex.Data, 0];
            var nodes = (List<ITreeItem>)typeof(BinaryInterpreterWPF)
                .GetMethod("StartBioCodexMapScan", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(interp, args);

            var all = nodes.OfType<BinInterpNode>().SelectMany(DescendantsAndSelf).ToList();
            Assert.IsFalse(all.Any(n => n.Header?.Contains("Error reading binary data") == true));
            var soundRefNode = all.Single(n => n.Header.Contains("SoundRef String:"));
            Assert.AreEqual(NodeType.StructLeafStr, soundRefNode.Tag);
            Assert.IsTrue(soundRefNode.Header.Contains("Snd"));
            var titleNode = all.Single(n => n.Header.Contains("Section Title StrRef:"));
            Assert.AreEqual(NodeType.StructLeafInt, titleNode.Tag);
            var primaryNode = all.Single(n => n.Header.Contains("Is Primary Codex:"));
            Assert.AreEqual(NodeType.StructLeafBool, primaryNode.Tag);
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void BioScans_StateEventMap_Type3AndType7OffsetsAndTypesAreExact() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StateEventTest.pcc", MEGame.LE3);
        int pkgNameIdx = package.FindNameOrAdd("PkgName");
        int clsNameIdx = package.FindNameOrAdd("ClsName");
        int fnNameIdx = package.FindNameOrAdd("FnName");
        int tagNameIdx = package.FindNameOrAdd("ObjTagName");
        ExportEntry sem = package.CreateExport("StateEventMap", "BioStateEventMap", indexed: false);

        using var ms = new MemoryStream();
        var w = new EndianWriter(ms);
        w.WriteInt32(1); // 1 event
        w.WriteInt32(42); // Event ID
        w.WriteInt32(1); // InstVer
        w.WriteInt32(2); // 2 transitions

        // Transition 0: Type 3 (Function)
        w.WriteInt32(3); // Type
        w.WriteInt32(1); // InstVer
        int pkgNameOffset = (int)ms.Position;
        w.WriteInt32(pkgNameIdx); w.WriteInt32(0);
        w.WriteInt32(clsNameIdx); w.WriteInt32(0);
        w.WriteInt32(fnNameIdx); w.WriteInt32(0);
        w.WriteInt32(99); // Parameter

        // Transition 1: Type 7 (LocalInt)
        w.WriteInt32(7); // Type
        w.WriteInt32(1); // InstVer
        int objTagOffset = (int)ms.Position;
        w.WriteInt32(tagNameIdx); w.WriteInt32(0); // ObjectTag (8B)
        w.WriteInt32(fnNameIdx); w.WriteInt32(0);  // FunctionName (8B)
        w.WriteInt32(5); // ObjectType
        w.WriteInt32(1); // UseParam
        w.WriteInt32(777); // NewValue (int)
        sem.Data = ms.ToArray();

        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            SetLoadedExport(interp, sem);
            object[] args = [sem.Data, 0];
            var nodes = (List<ITreeItem>)typeof(BinaryInterpreterWPF)
                .GetMethod("StartBioStateEventMapScan", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(interp, args);

            var all = nodes.OfType<BinInterpNode>().SelectMany(DescendantsAndSelf).ToList();
            Assert.IsFalse(all.Any(n => n.Header?.Contains("Error reading binary data") == true));

            var pkgNode = all.Single(n => n.Header.Contains("Package Name: PkgName"));
            Assert.AreEqual(pkgNameOffset, pkgNode.Offset, "Package Name offset must point to NameIndex, not NameNumber.");
            Assert.AreEqual(NodeType.StructLeafName, pkgNode.Tag);

            var objTagNode = all.Single(n => n.Header.Contains("Object Tag: ObjTagName"));
            Assert.AreEqual(objTagOffset, objTagNode.Offset);
            Assert.AreEqual(NodeType.StructLeafName, objTagNode.Tag);

            var newValNode = all.Single(n => n.Header.Contains("New Value: 777"));
            Assert.AreEqual(NodeType.StructLeafInt, newValNode.Tag, "LocalInt NewValue must be StructLeafInt, not StructLeafFloat.");
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void WwiseBankScans_NegativeChunkSize_DoesNotInfiniteLoop()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BadWwiseBank.pcc", MEGame.LE3);
        ExportEntry bank = package.CreateExport("BadBank", "WwiseBank", indexed: false);
        using var ms = new MemoryStream();
        var w = new EndianWriter(ms);
        w.WriteInt32(0); // NetIndex
        w.WriteInt32(package.FindNameOrAdd("None"));
        w.WriteInt32(0);
        // Bulk data header
        w.WriteUInt32(0); // flags
        w.WriteInt32(16); // ElementCount
        w.WriteInt32(16); // SizeOnDisk
        w.WriteUInt32(0); // Offset
        // Malformed chunk with size == -8 (previously caused infinite loop -> OOM)
        w.Write(Encoding.ASCII.GetBytes("BKHD"));
        w.WriteInt32(-8);
        w.WriteInt64(0);
        bank.Data = ms.ToArray();

        var scanner = new WwiseBankScans();
        var nodes = scanner.Scan_WwiseBank(bank.Data, bank);
        Assert.IsTrue(nodes.OfType<BinInterpNode>().Any(n => n.Header.Contains("Invalid chunk 'BKHD'")));
    }

    [TestMethod]
    public void WwiseBankScans_BKHD_ReadsFourByteUseFeedbackAndAlignsProjectId()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BkhdTest.pcc", MEGame.LE3);
        ExportEntry bank = package.CreateExport("GoodBank", "WwiseBank", indexed: false);
        using var ms = new MemoryStream();
        var w = new EndianWriter(ms);
        w.WriteInt32(0); // NetIndex
        w.WriteInt32(package.FindNameOrAdd("None"));
        w.WriteInt32(0);
        w.WriteUInt32(0); // flags
        w.WriteInt32(28); // ElementCount
        w.WriteInt32(28); // SizeOnDisk
        w.WriteUInt32(0); // Offset
        // BKHD chunk (20 bytes payload): Version=88, BankId=100, LangId=0, UseFeedback=1 (4B!), ProjectID=0x12345678
        w.Write(Encoding.ASCII.GetBytes("BKHD"));
        w.WriteUInt32(20);
        w.WriteUInt32(88);
        w.WriteUInt32(100);
        w.WriteUInt32(0);
        w.WriteUInt32(1); // 4-byte UseFeedback
        w.WriteUInt32(0x12345678); // ProjectID
        bank.Data = ms.ToArray();

        var scanner = new WwiseBankScans();
        var nodes = scanner.Scan_WwiseBank(bank.Data, bank);
        var all = nodes.OfType<BinInterpNode>().SelectMany(DescendantsAndSelf).ToList();
        Assert.IsTrue(all.Any(n => n.Header.Contains($"ProjectID: {0x12345678u}")),
            "ProjectID must align after 4-byte UseFeedback.");
    }

    [TestMethod]
    public void TextureScans_LMPTextureMovie_UsesGame3SixteenByteHeader() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("LmpMovie.pcc", MEGame.LMP);
        ExportEntry movie = package.CreateExport("Movie_0", "TextureMovie", indexed: false);
        using var ms = new MemoryStream();
        var w = new EndianWriter(ms);
        w.WriteInt32(1); // External flag
        w.WriteInt32(1024); // Uncompressed size
        w.WriteInt32(1024); // Compressed size
        w.WriteInt32(4096); // Data offset
        movie.Data = ms.ToArray();

        var interp = new BinaryInterpreterWPF { HideHexBox = true };
        try
        {
            SetLoadedExport(interp, movie);
            object[] args = [movie.Data, 0];
            var nodes = (List<ITreeItem>)typeof(BinaryInterpreterWPF)
                .GetMethod("StartTextureMovieScan", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(interp, args);

            var all = nodes.OfType<BinInterpNode>().ToList();
            Assert.IsFalse(all.Any(n => n.Header?.Contains("Error reading binary data") == true),
                "LMP external TextureMovie (16 bytes) must not over-read 32 bytes.");
            Assert.IsTrue(all.Any(n => n.Header.Contains("Uncompressed size: 1024")));
            Assert.IsTrue(all.Any(n => n.Header.Contains("bik offset in file: 4096")));
        }
        finally
        {
            interp.Dispose();
        }
    });

    [TestMethod]
    public void GenericScan_HandlesNullByteShiftAndBigEndianNames() => RunOnSta(() =>
    {
        InitializeAppResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GenericBE.pcc", MEGame.ME3);
        typeof(MEPackage).GetField("<Endian>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(package, Endian.Big);
        ExportEntry exp = package.CreateExport("TestObj", "Object", indexed: false);
        // Big-endian NameReference: nameIndex = 0 ("None"), nameNumber = 0
        exp.Data = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

        var interp = new BinaryInterpreterWPF { HideHexBox = true, ByteShiftUpDownValue = null };
        try
        {
            SetLoadedExport(interp, exp);
            object[] args = [exp.Data, 0, BinaryInterpreterWPF.InterpreterMode.Names, null];
            var nodes = (List<ITreeItem>)typeof(BinaryInterpreterWPF)
                .GetMethod("StartGenericScan", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(interp, args);

            var all = nodes.OfType<BinInterpNode>().ToList();
            Assert.HasCount(1, all);
            string expectedName0 = package.GetNameEntry(0);
            Assert.IsTrue(all[0].Header.Contains(expectedName0), $"Name index 0 must resolve via IsName: {all[0].Header}");
        }
        finally
        {
            interp.Dispose();
        }
    });

    private static IEnumerable<BinInterpNode> DescendantsAndSelf(BinInterpNode node)
    {
        yield return node;
        foreach (var child in node.Items.OfType<BinInterpNode>())
        foreach (var descendant in DescendantsAndSelf(child))
            yield return descendant;
    }

    private static object InvokePrivate(object target, string methodName, params object[] args) =>
        target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static void SetLoadedExport(BinaryInterpreterWPF interpreter, ExportEntry export) =>
        typeof(ExportLoaderControl).GetProperty(nameof(ExportLoaderControl.CurrentLoadedExport))!
            .SetValue(interpreter, export);

    private static void InitializeAppResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(BinaryInterpreterWPF).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        DispatcherHelper.Initialize();
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
