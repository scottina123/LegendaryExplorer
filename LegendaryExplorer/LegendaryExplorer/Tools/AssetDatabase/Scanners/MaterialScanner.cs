using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    class MaterialScanner : AssetScanner
    {
        public MaterialScanner() : base()
        {
        }

        //inside an LE3 RvrEffectsMaterialUser (MaterialRecord.IsEffectsVariant)
        private static bool IsInEffectsUser(ExportEntry export)
        {
            for (var outer = export.Parent; outer is not null; outer = outer.Parent)
                if (LegendaryExplorer.Tools.MaterialEditor.EffectsMaterialUser.Is(outer)) return true;
            return false;
        }

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.IsDefault) return;
            
            if (e.ClassName is "Material" or "DecalMaterial")
            {
                var matUsage = new MatUsage(e.FileKey, e.Export.UIndex, e.IsDlc);
                if (db.GeneratedMats.TryGetValue(e.AssetKey, out MaterialRecord eMat))
                {
                    lock (eMat)
                    {
                        eMat.Usages.Add(matUsage);
                    }
                }
                else
                {
                    var (mSets, usedOn, parentMaterialKey) = GetMaterialSettings(e, db);

                    // 05/05/2025 - Use GetLinker() instead since it is more useful to know which original package this was part of. It also works better in BIOGs.
                    string parent = e.Export.GetLinker();
                    if (e.Export.Parent != null && parent != e.Export.Parent.ObjectName.Instanced)
                    {
                        // It's nested.
                        // For visualization purposes we will include the direct parent as well in the name.
                        // since there will likely be dupes.
                        parent += $"/{e.Export.Parent.ObjectName.Instanced}";
                    }

                    var objectNameInstanced = e.ObjectNameInstanced;
                    if (e.ClassName == "DecalMaterial" && !objectNameInstanced.Contains("Decal", StringComparison.OrdinalIgnoreCase))
                    {
                        objectNameInstanced += "_Decal";
                    }

                    var NewMat = new MaterialRecord(objectNameInstanced, parent, e.IsDlc, mSets, usedOn, parentMaterialKey)
                    {
                        InstancedFullPath = e.Export.InstancedFullPath,
                        ClassName = e.ClassName,
                        IsEffectsVariant = IsInEffectsUser(e.Export)
                    };
                    NewMat.Usages.Add(matUsage);
                    if (!db.GeneratedMats.TryAdd(e.AssetKey, NewMat))
                    {
                        var mat = db.GeneratedMats[e.AssetKey];
                        lock (mat)
                        {
                            mat.Usages.Add(matUsage);
                        }
                    }
                }
            }
       
            // Don't inventory BMICs or actor-specific MICs.
            if (e.IsMaterialInstance && e.ClassName != "BioMaterialInstanceConstant" && e.Export.GetRootName() != "TheWorld")
            {
                if (e.Export.ObjectName == e.Export.ClassName)
                    return; // Not unique. We do not use instancing here.

                var matUsage = new MatUsage(e.FileKey, e.Export.UIndex, e.IsDlc);
                if (db.GeneratedMats.TryGetValue(e.AssetKey, out MaterialRecord eMat))
                {
                    lock (eMat)
                    {
                        eMat.Usages.Add(matUsage);
                    }
                }
                else
                {
                    var (mSets, usedOn, parentMaterialKey) = GetMaterialSettings(e, db);
                    string parent;
                    if (e.Export.Game == MEGame.ME1 && e.FileName.EndsWith(".upk", StringComparison.OrdinalIgnoreCase))
                    {
                        parent = Path.GetFileNameWithoutExtension(e.FileName);
                    }
                    else
                    {
                        parent = GetTopParentPackage(e.Export);
                    }

                    var objectNameInstanced = e.ObjectNameInstanced;

                    var NewMat = new MaterialRecord(objectNameInstanced, parent, e.IsDlc, mSets, usedOn, parentMaterialKey)
                    {
                        InstancedFullPath = e.Export.InstancedFullPath,
                        ClassName = e.ClassName,
                        ParentPath = e.Properties.GetProp<ObjectProperty>("Parent")?.ResolveToEntry(e.Export.FileRef)?.InstancedFullPath,
                        IsEffectsVariant = IsInEffectsUser(e.Export)
                    };
                    NewMat.Usages.Add(matUsage);
                    if (!db.GeneratedMats.TryAdd(e.AssetKey, NewMat))
                    {
                        var mat = db.GeneratedMats[e.AssetKey];
                        lock (mat)
                        {
                            mat.Usages.Add(matUsage);
                        }
                    }
                }

            }
        }

        private (List<MatSetting> Settings, string[] UsedOn, string ParentMaterialKey) GetMaterialSettings(ExportScanInfo e, ConcurrentAssetDB db)
        {
            var mSets = new List<MatSetting>();
            var props = e.Properties;
            var usedOn = GetMaterialUsageTargets(props.OfType<BoolProperty>());
            var parentMaterialKey = GetParentMaterialKey(e.Export, props);

            if (e.ClassName is "Material" or "DecalMaterial" && !e.IsDefault) //Run material settings
            {
                foreach (var p in props)
                {
                    TryCreateMatFilter(p, e, db);
                    MatSetting pSet;
                    var matSet_name = p.Name;
                    if (matSet_name == "Expressions" && p is ArrayProperty<ObjectProperty> expressionArray)
                    {
                        foreach (var param in expressionArray)
                        {
                            if (param.Value > 0 && e.Export.FileRef.TryGetUExport(param.Value, out var exprsn))
                            {
                                var exprsnProps = e.GetOtherExportProperties(exprsn);
                                var paramName = "n/a";
                                var paramNameProp = exprsnProps?.GetProp<NameProperty>("ParameterName");
                                if (paramNameProp != null)
                                {
                                    paramName = paramNameProp.Value;
                                }

                                string exprsnName =
                                    exprsn.ClassName.Replace("MaterialExpression", string.Empty);
                                switch (exprsn.ClassName)
                                {
                                    case "MaterialExpressionScalarParameter":
                                        var sValue = exprsnProps?.GetProp<FloatProperty>("DefaultValue");
                                        string defscalar = "n/a";
                                        if (sValue != null)
                                        {
                                            defscalar = sValue.Value.ToString();
                                        }

                                        pSet = new MatSetting(exprsnName, paramName, defscalar);
                                        break;
                                    case "MaterialExpressionVectorParameter":
                                        string linearColor = "n/a";
                                        var vValue = exprsnProps?.GetProp<StructProperty>("DefaultValue");
                                        if (vValue != null)
                                        {
                                            var r = vValue.GetProp<FloatProperty>("R");
                                            var g = vValue.GetProp<FloatProperty>("G");
                                            var b = vValue.GetProp<FloatProperty>("B");
                                            var a = vValue.GetProp<FloatProperty>("A");
                                            if (r != null && g != null && b != null && a != null)
                                            {
                                                linearColor =
                                                    $"R:{r.Value} G:{g.Value} B:{b.Value} A:{a.Value}";
                                            }
                                        }

                                        pSet = new MatSetting(exprsnName, paramName, linearColor);
                                        break;
                                    case "MaterialExpressionTextureSample":
                                    case "MaterialExpressionTextureSampleParameter2D":
                                    case "MaterialExpressionTextureSampleParameterCube":
                                        pSet = new MatSetting(exprsnName, paramName, GetReferencedTextureName(exprsnProps, exprsn.FileRef));
                                        break;
                                    default:
                                        pSet = new MatSetting(exprsnName, paramName, null);
                                        break;
                                }

                                mSets.Add(pSet);
                            }
                        }
                    }
                    else
                    {
                        pSet = new MatSetting(matSet_name, p.PropType.ToString(), GetPropertyValue(p, e.IsDefault, e.Export.FileRef));
                        mSets.Add(pSet);
                    }
                }
            }

            if (e.IsMaterialInstance)
            {
                // Get the parent mat.
                var parent = props.GetProp<ObjectProperty>("Parent");
                if (parent != null && e.Export.FileRef.TryGetEntry(parent.Value, out var entry))
                {
                    mSets.Add(new MatSetting("Parent", entry.ObjectName.Instanced, null));
                }

                if (props.GetProp<ArrayProperty<StructProperty>>("ScalarParameterValues") is { } scalarProps)
                {
                    foreach (var sp in scalarProps)
                    {
                        if (sp is null) continue;
                        string paramName = sp.GetProp<NameProperty>("ParameterName")?.Value.Instanced;
                        FloatProperty valProp = sp.GetProp<FloatProperty>("ParameterValue");
                        if (valProp is not null)
                        {
                            mSets.Add(new MatSetting("ScalarParameter", paramName, valProp.Value.ToString()));
                        }
                    }
                }

                if (props.GetProp<ArrayProperty<StructProperty>>("VectorParameterValues") is { } vectorProps)
                {
                    foreach (var vp in vectorProps)
                    {
                        if (vp is null) continue;
                        string paramName = vp.GetProp<NameProperty>("ParameterName")?.Value.Instanced;
                        StructProperty color = vp.GetProp<StructProperty>("ParameterValue");
                        if (color is not null)
                        {
                            float r = color.GetProp<FloatProperty>("R")?.Value ?? 0f;
                            float g = color.GetProp<FloatProperty>("G")?.Value ?? 0f;
                            float b = color.GetProp<FloatProperty>("B")?.Value ?? 0f;
                            float a = color.GetProp<FloatProperty>("A")?.Value ?? 0f;
                            var linearColor = $"R:{r} G:{g} B:{b} A:{a}";
                            mSets.Add(new MatSetting("VectorParameter", paramName, linearColor));
                        }
                    }
                }

                if (props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues") is { } textureProps)
                {
                    foreach (var tp in textureProps)
                    {
                        if (tp is null) continue;
                        string paramName = tp.GetProp<NameProperty>("ParameterName")?.Value.Instanced;
                        int texUIndex = tp.GetProp<ObjectProperty>("ParameterValue")?.Value ?? 0;
                        mSets.Add(new MatSetting("TextureParameterValue", paramName, GetReferencedTextureName(texUIndex, e.Export.FileRef)));
                    }
                }

                mSets.Add(new MatSetting("IsInstance", "true", null));
            }

            return (mSets, usedOn, parentMaterialKey);
        }

        private static string GetParentMaterialKey(ExportEntry export, PropertyCollection props)
        {
            var parentProperty = props.GetProp<ObjectProperty>("Parent")
                                 ?? props.GetProp<ObjectProperty>("m_pBaseMaterial");
            if (parentProperty == null || parentProperty.Value == 0)
            {
                return null;
            }

            return export.FileRef.TryGetEntry(parentProperty.Value, out var parentEntry)
                ? parentEntry.InstancedFullPath.ToLowerInvariant()
                : null;
        }

        private static string[] GetMaterialUsageTargets(IEnumerable<BoolProperty> boolProperties)
        {
            return boolProperties
                .Where(prop => prop.Value && prop.Name.Name.StartsWith("bUsedWith", StringComparison.OrdinalIgnoreCase))
                .Select(prop => prop.Name.Name.Substring(9))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string GetReferencedTextureName(PropertyCollection properties, IMEPackage package)
        {
            return GetReferencedTextureName(properties?.GetProp<ObjectProperty>("Texture")?.Value ?? 0, package);
        }

        private static string GetReferencedTextureName(int textureUIndex, IMEPackage package)
        {
            return textureUIndex != 0 && package?.TryGetEntry(textureUIndex, out var textureEntry) == true
                ? textureEntry.ObjectName.Instanced
                : null;
        }

        private void TryCreateMatFilter(Property p, ExportScanInfo e, ConcurrentAssetDB db)
        {
            if (p is BoolProperty bp)
            {
                if (!db.GeneratedMaterialSpecifications.ContainsKey(bp.Name))
                {
                    var filter = new MaterialBoolSpec(bp);
                    db.GeneratedMaterialSpecifications.TryAdd(bp.Name, filter);
                }
            }
        }
        private static string GetPropertyValue(Property p, bool isDefault, IMEPackage pcc)
        {
            string pValue = null;
            switch (p)
            {
                case ArrayPropertyBase parray:
                    pValue = "Array";
                    break;
                case StructProperty pstruct:
                    pValue = "Struct";
                    break;
                case NoneProperty pnone:
                    pValue = "None";
                    break;
                case ObjectProperty pobj:
                    if (pcc.IsEntry(pobj.Value))
                    {
                        pValue = pcc.GetEntry(pobj.Value).ClassName;
                    }

                    break;
                case BoolProperty pbool:
                    pValue = pbool.Value.ToString();
                    break;
                case IntProperty pint:
                    if (isDefault)
                    {
                        pValue = pint.Value.ToString();
                    }
                    else
                    {
                        pValue = "int"; //Keep DB size down
                    }

                    break;
                case FloatProperty pflt:
                    if (isDefault)
                    {
                        pValue = pflt.Value.ToString();
                    }
                    else
                    {
                        pValue = "float"; //Keep DB size down
                    }

                    break;
                case NameProperty pnme:
                    pValue = pnme.Value.ToString();
                    break;
                case ByteProperty pbte:
                    pValue = pbte.Value.ToString();
                    break;
                case EnumProperty penum:
                    pValue = penum.Value.ToString();
                    break;
                case StrProperty pstr:
                    if (isDefault)
                    {
                        pValue = pstr;
                    }
                    else
                    {
                        pValue = "string";
                    }

                    break;
                case StringRefProperty pstrref:
                    if (isDefault)
                    {
                        pValue = pstrref.Value.ToString();
                    }
                    else
                    {
                        pValue = "TLK StringRef";
                    }

                    break;
                case DelegateProperty pdelg:
                    var pscrdel = pdelg.Value.ContainingObjectUIndex;
                    if (pscrdel != 0 && pcc.TryGetEntry(pscrdel, out var delEntry))
                    {
                        pValue = delEntry.ClassName;
                    }
                    break;
                default:
                    pValue = p.ToString();
                    break;
            }
            return pValue;
        }
    }
}
