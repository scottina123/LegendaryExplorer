using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
[DoNotParallelize]
public class AssetDatabaseCopyNameTests
{
    [STATestMethod]
    public void CopyNameTargetsTheClickedRecordAcrossAssetLists()
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
        var deferSaving = typeof(Settings).GetField("_deferSaving", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = deferSaving.GetValue(null);
        var settings = typeof(Settings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.CanRead && p.CanWrite).ToDictionary(p => p, p => p.GetValue(null));
        deferSaving.SetValue(null, true);
        AssetDatabaseWindow window = null;
        try
        {
            window = new AssetDatabaseWindow();
            var file = new AssetDatabaseWindow.FileDirPair("BioD_Test.pcc", "BioGame", 0);
            window.FileListExtended.Add(file);
            var firstFile = new AssetDatabaseWindow.FileDirPair("BioD_First.pcc", "BioGame", 0);
            Check("Files", file, file.FileName, firstFile);
            Check("CustomFiles", new KeyValuePair<int, string>(0, "BioD_Test.pcc BioGame"), file.FileName);
            Check("Classes", new ClassRecord { Class = "Pawn" }, "Pawn");
            Check("Materials", new MaterialRecord { MaterialName = "Test_Mat", ParentPackage = "Pkg" }, "Test_Mat");
            Check("Meshes", new MeshRecord("HMF_ARM_NKDa_MDL", true, false, 110), "HMF_ARM_NKDa_MDL");
            Check("Textures", new TextureRecord { TextureName = "Test_Tex", SizeX = 512 }, "Test_Tex");
            Check("Anims", new AnimationRecord { AnimSequence = "Test_Anim", IsAmbPerf = true }, "Test_Anim");
            Check("Particles", new ParticleSysRecord { PSName = "Test_FX" }, "Test_FX");
            Check("Scaleform", new GUIElement { GUIName = "Test_GUI", DataSize = 100 }, "Test_GUI");
            Check("Lines", new ConvoLine(123, "Speaker", "Conversation"), "Speaker");
            Check("SequenceEvents", new SequenceEventRecord { SequenceEventValue = "Event" }, "Event");
            Check("TlkStrings", new AssetDatabaseWindow.TlkDisplayRecord { StringID = 456, ParsedValue = "Line" }, "456");
            Check("Actors", new ActorRecord { ActorName = "Actor", Tag = "Tag" }, "Actor");
            Check("Actors", new TagRecord("Tag"), "Tag");
            Check("GestureTracks", new GestureTrackRecord { TrackName = "Track" }, "Track");
            Check("TrackProps", new PropActionRecord { PropName = "Prop", ActionName = "Action" }, "Prop");
            Check("MorphFaces", MorphFaceAsset.GroupRecords([new BioMorphFaceRecord { MorphName = "Face" }]).Single(), "Face");
            foreach (var suffix in new[] { "Bool", "Int", "Float", "Trans", "Cond" })
            {
                Check("Plot" + suffix, new PlotRecord { ElementID = 42, Path = "Plot.Label" }, "Plot.Label");
                Check("FavPlot" + suffix, new PlotRecord { ElementID = 42 }, "42");
            }

            void Check(string name, object record, string expected, object first = null)
            {
                var list = (ListBox)window.FindName("lstbx_" + name);
                list.ItemsSource = first == null ? [record] : new[] { first, record };
                if (first != null)
                {
                    list.SelectAll();
                    Assert.AreSame(first, list.SelectedItem);
                }
                list.Measure(new Size(800, 300));
                list.Arrange(new Rect(0, 0, 800, 300));
                list.UpdateLayout();
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(record);
                Assert.IsNotNull(row, name);
                var copy = list.ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Copy Name"));
                // Inspect the value passed to the command without changing the user's clipboard.
                RaiseContextMenuOpening(row);
                Assert.AreEqual(expected, copy.CommandParameter, name);
                Assert.IsTrue(copy.IsEnabled, name);
                RaiseContextMenuOpening(list);
                Assert.IsFalse(copy.IsEnabled, name);
            }
        }
        finally
        {
            window?.Close();
            foreach (var (property, value) in settings)
                property.SetValue(null, value);
            deferSaving.SetValue(null, previous);
        }
    }

    private static void RaiseContextMenuOpening(FrameworkElement target)
    {
        var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [target, true, 5d, 5d], null)!;
        target.RaiseEvent(args);
    }
}
