# Editing Mass Effect Legendary Edition outfits

For LE3 human fitting use **`HMF_ARM_NKDc_MDL` for female** and
**`HMM_ARM_NKDa_MDL` for male**. Keep two separate inputs in the work
folder. One supplies the fitting surface. The other is a clean export of the
**actual destination outfit** and supplies the armature, bind pose, attachment
points, LOD plan and material assignments. They can be the same asset for a
body edit. For other species use the closest native body for that character.

Start with the [measured references](Reference.md), [vanilla inventory](vanilla.tsv)
and [LE3 human joint comparison](le3-human-joints.tsv). The inventory supplies
examples and starting measurements. Reinspect the live target before editing.

## 1. Identify the exact mesh with LECCLI

From the LegendaryExplorer repository root, run the following in PowerShell.
The sibling LECCLI client has its own build of LegendaryExplorerCore. Use
this fork of LEX for actual mesh interchange. The example inspects the clean
LE3 female reference. Substitute the game, package and exact object path for
the target, including a group prefix when it is present in the package.

```powershell
$cli = (Resolve-Path '..\LECCLI\LECCLI\bin\x64\Debug\net10.0\LECCLI.exe').Path
$work = Join-Path $PWD 'artifacts\build\outfit-check'
[void][IO.Directory]::CreateDirectory($work)
$game = 'LE3'
$package = 'D:\MELE Backup\ME3\BioGame\CookedPCConsole\BIOG_HMF_ARM_NKD_R.pcc'
$object = 'NKDc.HMF_ARM_NKDc_MDL'
function Read-OutfitData {
    $result = & $cli --workspace $work @args | ConvertFrom-Json
    if (!$result.success) { throw $result.error }
    $result.data
}
try {
    $hits = Read-OutfitData search-objects --game $game --class SkeletalMesh --filter $object --include-files true --max-files-per-match 20000 --max-results 20000
    $hits.matches | Format-List instancedFullPath,files
    $id = (Read-OutfitData open-package --path $package).fileId
    $list = Read-OutfitData list-exports --file-id $id --class SkeletalMesh --max-results 20000
    $entry = @($list.exports | Where-Object { $_.instancedFullPath -eq $object })
    if ($entry.Count -ne 1) { throw 'Check the package and full object path' }
    $index = $entry[0].uIndex
    $mesh = Read-OutfitData get-binary --file-id $id --uindex $index --max-bytes 0
    $mesh.fields.RefSkeleton.Count
    $mesh.fields.LODModels | Select-Object NumVertices,Sections,Chunks
    (Read-OutfitData get-properties --file-id $id --uindex $index).properties
    foreach ($slot in $mesh.fields.Materials) {
        if ($slot -gt 0) { (Read-OutfitData get-properties --file-id $id --uindex $slot).properties }
    }
} finally {
    & $cli --workspace $work session-end
}
```

Use a separate workspace for concurrent inspections. Close the session and
reopen after saving to avoid reading a cached package. The shipped object
database identifies vanilla paths. For modded content, open the actual
package directly and use `list-exports`. For a broad inventory run
`search-objects --game LE3 --class SkeletalMesh --include-files true --max-results 20000 --max-files-per-match 20000`
for each game. Check `truncated` and the number of files returned. Search the
whole path for HMF, HMM, TUR, TUF, KRO, SAL, DRL and PRN with `_ARM`, plus
`HMF_MIR_`, `HMF_JCK_`, `DRL_THN_` and character-specific aliases.

- Identify the actor/component, overrides, active outfit, head/hair, matching
  neck/wrist/boot interfaces, sockets, physics, morph dependencies, package
  precedence and streaming copies. Use `find-usages` within a package and
  `resolve-import` for negative references. Zero can be an intentional empty
  slot. Record the reference and destination file, object path and UIndex.
- Record each LOD's vertex and triangle counts, sections, material remaps,
  chunk palettes, active and required bones. Check `RefSkeleton` order,
  names, parent links and local transforms. On this LECCLI build `get-binary`
  can truncate arrays or show influence structs as `{}`. Use
  `ObjectBinary.From<SkeletalMesh>(export)` in LegendaryExplorerCore for
  complete GPU rows. For each vertex find the chunk covering its index from
  `BaseVertexIndex` and its vertex range. For each positive weight resolve
  `RefSkeleton[chunk.BoneMap[v.InfluenceBones[j]]]`. Divide the weight byte
  by 255. A chunk-local index has no meaning in another chunk.
- Export the clean destination with LEX Meshplorer's glTF export without
  textures (`GLTF.MaterialExportLevel.NameOnly`). Save it as `target.glb`.
  Export the fitting mesh separately if needed. Export textures separately
  for shading. Keep a clean copy for comparison and work on duplicates.

## 2. Build the outfit around the recipient

Use Blender 5.2 LTS here. Its executable is
`C:\Program Files\Blender Foundation\Blender 5.2\blender.exe`.
For automation use `--background --factory-startup --python-exit-code 1 --python`
with a project script. Use a clean scene for each character.

1. Import GLB with **Merge Vertices off** and **Bone Dir = Blender**
   (`merge_vertices=False`, `bone_heuristic='BLENDER'`). Check rest pose,
   bone names and object transforms. Import the fitting body in a separate
   collection. Keep its original armature isolated from the export.
   LEX converts mesh-local (X,Y,Z) cm to glTF (X,Z,Y)/100 m. Blender handles
   glTF's up axis. Avoid another axis swap, 100× conversion, recentering or
   applying transforms to a bound armature. Bone rotations use their own
   conversion in LEX. Check the reference dimensions and neck seam.
2. Fit the garment pattern on the rest surface. Align shoulders, pelvis,
   knees, wrists, ankle pivots and sole contact first. When donor and target
   differ, fit the garment to the recipient in rest space before transfer.
   For separate body parts compare their seam positions, normals, UVs and
   skinning in the assembled actor. Preserve point indices for any
   morph-dependent part or rebuild its dependent data explicitly.
3. Decide what geometry belongs in the shipped outfit from visibility,
   movement, interchangeable parts and the brief. A fitting body can remain
   a work surface. For a fixed outfit, build the exposed skin and garment
   as the intended visible surfaces. For swappable layers, test every
   allowed combination, including gaps under collars, cuffs, hems and open
   panels. Keep editable sources so cut lines can be revised. Exclude
   duplicate fitting geometry from the delivered mesh.
4. Block out silhouette and folds before adding small details. Use continuous
   edge rings at shoulders, armpits, elbows, hips, knees and ankles. Give
   compressing folds and spreading fabric room to bend. Separate rigid
   plates from cloth, offset layers for thickness and finish visible
   openings. Check face orientation, doubled surfaces, zero-area triangles,
   shading breaks, UV islands, mirrored tangents and deliberate open edges.
   Triangulate consistently before the final tangent bake and export.
5. Compare counts with several similar complete outfits or the corresponding
   modular part. In the scanned LE3 HMF and HMM examples ending in
   `CTH?`, `LGT?`, `MED?`, `HVY?` or `FBD?` plus `_MDL`, median LOD0 counts
   were about 7,193 and 6,664 render vertices respectively (30 and 31
   distinct bind/geometry examples with over 90 bones). Use these as context.
   Count seam, tangent and material splits in the final render data. Stay
   within **65,535 render vertices per LOD** for ordinary vanilla-compatible
   work. This fork's larger LE3 index format requires a separate runtime ASI.
   Each skeletal section stores at most 65,535 triangles.

## 3. Skinning and rigging in Blender

- Bind all delivered pieces to one clean **destination** armature. Keep
  `God`, `Root`, unweighted joints, IK, facial and hair branches, original
  parenting and rest axes. Never choose a skeleton by count alone. On LE3
  Miranda, Jack and Ashley use the actual 123, 118 and 120 bone outfit
  exports. No padding with dummy joints or pruning of empty groups' bones.
- Transfer vertex groups by bone name. For identical point correspondence
  use the explicit index map. For new topology use Blender Data Transfer,
  Vertex Groups, **Nearest Face Interpolated**, matching layers by name.
  Restrict source and destination by region, side and distance. Transfer
  front/back panels, fingers, inner thighs, sleeves and boots separately
  where proximity could cross to another surface. Compare the incoming
  weighted bone names with the target and resolve unmatched groups.
- Paint transitions across pelvis, `LowerBack`, `Chest` through `Chest2`,
  collars and shoulders. Keep hip, elbow and shoulder twist gradients.
  Check cuffs against wrist rotation and footwear against ankle and toe
  bends. For hanging panels use a comparable native garment's weight flow
  and paint the centre independently of both legs. Keep rigid items
  coherent. Use the character's real hood/flap joints when present.
- Clean tiny stray influences, limit to the strongest four, then normalize.
  Check **every** exported vertex for 1–4 positive, finite weights summing
  to 1. Repeat after modifiers, LOD reduction and seam splits. In the PCC
  verify sums of 255 and correct local palettes. Keep split vertices on
  continuous surfaces deforming together. Inspect the distinct weighted
  names per section and chunk against the donor. The entire reference
  skeleton need not be in each chunk.
- Test the actual skinning in linear deformation. Check against a compatible
  walk, seated hip bend, deep knee bend, long stride, raised and crossed
  arms, elbow flexion, wrist twist and head turn. Scrub transitions. Inspect
  hidden sides, inside legs, underarms, neck and hair contacts. Move points
  for rest-fit issues and adjust weights for motion-dependent penetration.

## 4. Houdini when available

Houdini 22.0.508 is installed under `C:\Program Files\Side Effects Software`.
Check availability on the current machine. A successful `hython` launch is
needed for a procedural run. The preparation machine reported no available
license. The following route uses the installed SOP help and remains untested
in a licensed session. Continue in Blender when unavailable.

```powershell
& 'C:\Program Files\Side Effects Software\Houdini 22.0.508\bin\hython.exe' -c "import hou; print(hou.applicationVersionString())"
```

1. Use KineFX **GLTF Character Import** on the clean GLB. Select the intended
   skinned node/LOD. Inspect rest geometry, capture pose and animated pose.
   Preserve joint `name`, hierarchy, `P` and `transform`, skin `boneCapture`,
   UV seams, material groups and stable point IDs before SOP operations.
2. For procedural fitting use **Point Deform** with the garment, rest cage
   and fitted cage in that order. The two cages need corresponding points.
   Limit the capture region to prevent cross-body pulls. Use garment
   panels, collision thickness and a relaxed drape for cloth shaping. Bring
   a rest-space result back into the skinning branch.
3. For new points, interpolate weights by joint identity on the nearest
   suitable source triangle. **Capture Attribute Unpack** exposes the
   index/weight pairs and capture metadata. Accumulate each corner's
   barycentric contribution by joint name, rebuild the pairs in the
   target dictionary and use **Capture Attribute Pack**. Interpolating the
   numeric joint IDs would select unrelated bones. Use **Joint Capture
   Paint** for corrections and **Capture Correct** with Maximum Regions 4
   and re-normalization. Repair zero-weight points.
4. Preview with **Bone Deform** using skin, capture skeleton and posed
   skeleton. Keep the undeformed rest branch for export. Use **ROP GLTF
   Character Output** for skinned interchange, then inspect joints, UVs,
   scale and materials in Blender. A geometry-only return is also suitable
   when binding in Blender. Keep a deformation test separate from the
   delivered rest mesh.

## 5. Materials, LODs and glTF export

- In LECCLI follow `Materials` through the local material instances,
  parents, texture, scalar and vector overrides and static switches. Check
  the actual component's materials too. Keep the intended full material
  paths in Blender where possible. Make an explicit slot-to-PCC map.
  Use skin UVs for skin and a garment unwrap for garment textures. Inspect
  alpha, masks, tint, specular, cubemap use, normal packing, compression,
  sRGB and mip chain from the destination shader and textures. A viewport
  PBR material is only a preview.
- LE3 MIRa uses `Diff_Stack`, `Norm_Stack`, `Spec_Stack`. JCKa uses
  `Diffuse_Map`, `Normal_Map`, `Specular_Map` under
  `KRO_Grunt_MASTER_MAT_USER`. ASHb, ASHf and Javik use `NORM`, `Specular`,
  `Diffuse` and `CubeMap` in the examples. Parameter spelling and packed
  channel meanings depend on the shader. Inspect the donor before baking.
  Use the destination DLC's existing TFC for any new texture data and
  follow the global cache and backup instructions.
- Match the destination LOD plan. Make consistent part names such as
  `Coat`, `Coat_LOD1`, `Coat_LOD2`. Reduce hidden complexity and small
  details first, keep seams and silhouette, and recheck skinning at each
  level. LEX can reuse a preceding LOD for a missing part and combine
  compatible skinned nodes. Export only intended parts. Check whether the
  head is separate or integrated before using LEX's head exclusion option.
- Export a rest-pose GLB, one armature, intended skinned meshes and required
  sockets. Exclude fitting copies, guides, hidden control shapes and test
  animations. Export UV0, normals, tangents, materials and skinning with four
  influences. Enable Y Up. Disable Deformation Bones Only and Leaf Bones. Use
  uncompressed data. Preserve `_ORIGINAL_INDEX` via custom attributes only
  where point identity is still valid. Verify it independently on a
  topology-sensitive edit.

For Blender automation, select the armature and intended pieces first. These
are the relevant Blender 5.2 export options.

```python
bpy.ops.export_scene.gltf(
    filepath=output_path, export_format="GLB", use_selection=True,
    export_yup=True, export_animations=False, export_rest_position_armature=True,
    export_skins=True, export_def_bones=False, export_leaf_bone=False,
    export_influence_nb=4, export_all_influences=False, export_materials="EXPORT",
    export_texcoords=True, export_normals=True, export_tangents=True,
)
```

## 6. Restore joint order and verify the result

Blender reordered joints on every test mesh. Reordering only `skin.joints`
would give vertices the wrong joints. Run [align_skin.py](align_skin.py)
from the repository root with Python 3, a pristine LEX GLB of the recipient,
the edited GLB and a new output path.

```powershell
python .\Documentation\LEOutfits\align_skin.py target.glb edited.glb aligned.glb
```

The helper supports a single uncompressed, embedded GLB skin with direct
joint parents, float weights and no animations. It checks names, parents,
local rest transforms and inverse bind matrices (tolerance 0.0001 in glTF
units), checks weight sums, restores reference joint transforms and inverse
binds, and remaps `JOINTS_0` in all primitives. It refuses to overwrite a
file. If a check fails, resolve the mismatch in the authoring scene. This
tool handles reordering and floating-point drift. Retargeting, material
mapping, socket verification and topology checks are separate work.

1. Try an unedited round trip first. In a working copy use **Replace from
   glTF** on the intended SkeletalMesh. Reopen the saved package. Compare
   against both the unedited round trip and the actual original. Check
   names in order, parent links, local rest transforms, single root,
   `NameIndexMap`, socket names and transforms, per-LOD materials, palettes,
   skin sums, bounds, LODInfo, physics and any cloth or morph references.
2. This fork rebuilds the skeletal binary, sockets and LODInfo. It can emit
   root parent −1 where vanilla `God` self-parents at 0, set every bone active
   and required, and regenerate identity material maps. Check those fields
   explicitly. When exact native rig fidelity is required, restore the
   destination `RefSkeleton`, `NameIndexMap` and `SkeletalDepth` together
   after verifying index equality. Remap any dependent indices if the order
   differs. Preserve reduced bone sets only if they cover the new weights
   and required ancestors. Check the actual `ClothBones` and clothing data.
   In this importer joint names beginning with `cloth` trigger cloth processing.
3. Verify the effective material of every section after remapping. LEX
   resolves names and can fall back to the prior slot. In tests DRL THNa's
   two slots reversed and ASHa's unused null slot disappeared. Compare
   rendered assignments and component overrides. Rebuild the original slot
   layout where external overrides rely on it. Count triangles as well as
   vertices. TUF NYRb lost two LOD0 triangles in the unedited test and
   Miranda gained 30 split vertices. Investigate changes against the
   original for any index-sensitive mesh.
4. Use Meshplorer **Open animation preview...** with compatible game clips.
   Check seams, pose extremes, silhouette, normals, both UV sides, tint,
   lighting and each LOD transition. Use LECCLI's `render-mesh` for a
   bind-pose material check and animation preview for motion. For a
   requested game change, back up the affected live files,
   install only to the correct live game destination, verify the installed
   package and TOC, and report the tests actually run and any limitations.
   Keep vanilla backups and Mod Manager copies untouched.

For implementation details see [glTF conversion](../../LegendaryExplorer/LegendaryExplorerCore/Unreal/GLTF.cs),
[LOD defaults](../../LegendaryExplorer/LegendaryExplorerCore/Helpers/MeshHelper.cs)
and the [skeletal binary layout](../../LegendaryExplorer/LegendaryExplorerCore/Unreal/BinaryConverters/SkeletalMesh.cs).
