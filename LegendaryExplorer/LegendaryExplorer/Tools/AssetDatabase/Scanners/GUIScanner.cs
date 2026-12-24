using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    internal class GUIScanner : AssetScanner
    {
        public GUIScanner() : base()
        {
        }

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.IsDefault) return;
            if (e.ClassName is "GFxMovieInfo" or "BioSWF")
            {
                var guiUsage = new GUIUsage(e.FileKey, e.Export.UIndex, e.IsMod);
                if (db.GeneratedGUI.TryGetValue(e.AssetKey, out var existingGui))
                {
                    lock (existingGui)
                    {
                        existingGui.Usages.Add(guiUsage);
                    }
                }
                else
                {
                    string dataPropName = e.ClassName == "GFxMovieInfo" ? "RawData" : "Data";
                    var rawData = e.Properties.GetProp<ImmutableByteArrayProperty>(dataPropName);
                    int datasize = rawData?.Count ?? 0;
                    var NewGUI = new GUIElement(e.ObjectNameInstanced, datasize, e.IsMod);
                    NewGUI.Usages.Add(guiUsage);
                    if (!db.GeneratedGUI.TryAdd(e.AssetKey, NewGUI))
                    {
                        // Another thread added this element after the TryGetValue check: add the usage to its record
                        // rather than losing it.
                        var eGUI = db.GeneratedGUI[e.AssetKey];
                        lock (eGUI)
                        {
                            eGUI.Usages.Add(guiUsage);
                        }
                    }
                }
            }
        }
    }
}
