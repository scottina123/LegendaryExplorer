using System;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    internal sealed class PropActionScanner : AssetScanner
    {
        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.IsDefault)
            {
                return;
            }

            if (e.ClassName == "Class" && e.Export.ObjectName.Name.StartsWith("SFXWeapon_", StringComparison.OrdinalIgnoreCase))
            {
                string propName = e.Export.ObjectName.Name["SFXWeapon_".Length..];
                AddRecord(db, new PropActionRecord(propName, NameReference.None.Name, e.FileKey, 0, -1, e.Export.UIndex, 0, null, false, e.IsMod), "weapon");
                return;
            }

            if (e.ClassName == "BioGestureRuntimeData")
            {
                ScanRuntimeData(e, db);
                return;
            }

            if (e.ClassName == "BioEvtSysTrackProp")
            {
                ScanPropTrack(e, db);
            }
        }

        private static void ScanRuntimeData(ExportScanInfo e, ConcurrentAssetDB db)
        {
            if (e.Export.Game.IsGame1())
            {
                return;
            }

            e.EnsureFullExportLoaded();
            BioGestureRuntimeData runtimeData = e.Export.GetBinaryData<BioGestureRuntimeData>();
            if (runtimeData?.m_mapMeshProps is null)
            {
                return;
            }

            System.Collections.Generic.Dictionary<string, IEntry> clientEffectCache = null;

            foreach ((NameReference propKey, BioGestureRuntimeData.BioMeshPropData propData) in runtimeData.m_mapMeshProps)
            {
                if (propData?.mapActions is null)
                {
                    continue;
                }

                string[] propNames = [propKey.Name, propData.nmPropName.Name];
                foreach (string propName in propNames
                             .Where(IsUsableName)
                             .Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    foreach ((NameReference actionKey, BioGestureRuntimeData.BioMeshPropActionData actionData) in propData.mapActions)
                    {
                        if (actionData is null)
                        {
                            continue;
                        }

                        IEntry clientEffect = null;
                        if (!string.IsNullOrWhiteSpace(actionData.sClientEffect))
                        {
                            clientEffectCache ??= new System.Collections.Generic.Dictionary<string, IEntry>(StringComparer.OrdinalIgnoreCase);
                            if (!clientEffectCache.TryGetValue(actionData.sClientEffect, out clientEffect))
                            {
                                clientEffect = e.Export.FileRef.FindEntry(actionData.sClientEffect);
                                clientEffectCache[actionData.sClientEffect] = clientEffect;
                            }
                        }

                        int clientEffectUIndex = clientEffect?.UIndex ?? 0;
                        bool hasEffect = !string.IsNullOrWhiteSpace(actionData.sClientEffect) || !string.IsNullOrWhiteSpace(actionData.sParticleSys);

                        string[] actionNames = [actionKey.Name, actionData.nmActionName.Name];
                        foreach (string actionName in actionNames
                                     .Where(IsUsableName)
                                     .Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            var record = new PropActionRecord(
                                propName,
                                actionName,
                                e.FileKey,
                                0,
                                -1,
                                0,
                                clientEffectUIndex,
                                actionData.sClientEffect,
                                hasEffect,
                                e.IsMod);
                            AddRecord(db, record, $"runtime:{e.Export.UIndex}");
                        }
                    }
                }
            }
        }

        private static void ScanPropTrack(ExportScanInfo e, ConcurrentAssetDB db)
        {
            if (e.Properties.GetProp<ArrayProperty<StructProperty>>("m_aPropKeys") is not { } propKeys)
            {
                return;
            }

            for (int keyIndex = 0; keyIndex < propKeys.Count; keyIndex++)
            {
                StructProperty propKey = propKeys[keyIndex];
                NameProperty prop = propKey.Properties.GetProp<NameProperty>("nmProp");
                NameProperty action = propKey.Properties.GetProp<NameProperty>("nmAction");
                if (prop is null || action is null || !IsUsableName(prop.Value.Name) || !IsUsableName(action.Value.Name))
                {
                    continue;
                }

                int weaponUIndex = propKey.Properties.GetProp<ObjectProperty>("pWeaponClass")?.Value ?? 0;
                int clientEffectUIndex = propKey.Properties.GetProp<ObjectProperty>("pActionClientEffect")?.Value ?? 0;
                string clientEffectPath = e.Export.FileRef.GetEntry(clientEffectUIndex)?.InstancedFullPath;
                bool hasEffects = propKey.Properties.Any(property =>
                    property.Name.Name.Contains("Effect", StringComparison.OrdinalIgnoreCase)
                    && property is not NoneProperty);
                var record = new PropActionRecord(
                    prop.Value.Name,
                    action.Value.Name,
                    e.FileKey,
                    e.Export.UIndex,
                    keyIndex,
                    weaponUIndex,
                    clientEffectUIndex,
                    clientEffectPath,
                    hasEffects,
                    e.IsMod);
                AddRecord(db, record, $"track:{e.Export.UIndex}:{keyIndex}");
            }
        }

        private static bool IsUsableName(string name) =>
            !string.IsNullOrWhiteSpace(name) && !name.Equals(NameReference.None.Name, StringComparison.OrdinalIgnoreCase);

        private static void AddRecord(ConcurrentAssetDB db, PropActionRecord record, string sourceKey)
        {
            string key = $"{record.PropName}\0{record.ActionName}\0{record.SourceFileKey}\0{sourceKey}";
            db.GeneratedPropActions.TryAdd(key, record);
        }
    }
}
