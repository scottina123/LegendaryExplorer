using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    class MeshScanner : AssetScanner
    {
        public MeshScanner() : base()
        {
        }

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.IsDefault) return;
            if (e.ClassName is "SkeletalMesh" or "StaticMesh")
            {
                var meshUsage = new MeshUsage(e.FileKey, e.Export.UIndex, e.IsMod);
                if (db.GeneratedMeshes.ContainsKey(e.AssetKey))
                {
                    var mr = db.GeneratedMeshes[e.AssetKey];
                    lock (mr)
                    {
                        mr.Usages.Add(meshUsage);
                    }
                }
                else
                {
                    bool IsSkel = e.ClassName == "SkeletalMesh";
                    int bones = 0;
                    if (IsSkel)
                    {
                        if (!TryReadSkeletalMeshBoneCount(e, out bones))
                        {
                            e.EnsureFullExportLoaded();
                            var bin = ObjectBinary.From<SkeletalMesh>(e.Export);
                            bones = bin?.RefSkeleton.Length ?? 0;
                        }
                    }

                    var NewMeshRec = new MeshRecord(e.ObjectNameInstanced, IsSkel, e.IsMod, bones) { InstancedFullPath = e.Export.InstancedFullPath };
                    NewMeshRec.Usages.Add(meshUsage);
                    if (!db.GeneratedMeshes.TryAdd(e.AssetKey, NewMeshRec))
                    {
                        var mr = db.GeneratedMeshes[e.AssetKey];
                        lock (mr)
                        {
                            mr.Usages.Add(meshUsage);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Reads SkeletalMesh.RefSkeleton.Length directly from the start of the binary section:
        /// BoxSphereBounds (28 bytes) -> Materials (int count + count * 4) -> Origin (12) -> RotOrigin (12) -> RefSkeleton.Length (4).
        /// Avoids decompressing and deserializing megabytes of LOD vertex/index buffers.
        /// </summary>
        private static bool TryReadSkeletalMeshBoneCount(ExportScanInfo e, out int boneCount)
        {
            boneCount = 0;
            if (!e.Export.FileRef.Endian.IsNative || e.PropsEnd < 4)
            {
                return false;
            }

            int matCountOffset = e.PropsEnd + 28; // skip BoxSphereBounds (Origin:12, BoxExtent:12, SphereRadius:4)
            Span<byte> intBuf = stackalloc byte[4];
            if (e.ReadCurrentExportBytes(matCountOffset, intBuf) != 4)
            {
                return false;
            }

            int matCount = MemoryMarshal.Read<int>(intBuf);
            if (matCount < 0 || matCount > 10000)
            {
                return false;
            }

            long boneCountOffset = matCountOffset + 4L + matCount * 4L + 24L; // skip Materials, Origin (12), RotOrigin (12)
            if (boneCountOffset > int.MaxValue - 4 || e.ReadCurrentExportBytes((int)boneCountOffset, intBuf) != 4)
            {
                return false;
            }

            int count = MemoryMarshal.Read<int>(intBuf);
            if (count < 0 || count > 100000)
            {
                return false;
            }

            boneCount = count;
            return true;
        }
    }
}
