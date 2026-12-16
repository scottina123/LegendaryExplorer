# Vanilla LE outfit measurements

Use this with the [editing workflow](README.md). Pick the actual game, package and
appearance first. An object name can occur in a resource package, a level, a
squadmate package and an official patch. UIndexes are local to one package.

## LE3 human fitting references

Use **`HMF_ARM_NKDc_MDL` for female** and **`HMM_ARM_NKDa_MDL` for male**.
Both come from `ME3/BioGame/CookedPCConsole` in the vanilla backup. Use a clean
export of the intended outfit for the final armature and material layout.

| LOD0 measurement | HMF | HMM |
| --- | --- | --- |
| Package | `BIOG_HMF_ARM_NKD_R.pcc` | `BIOG_HMM_ARM_NKD_R.pcc` |
| Mesh path and export | `NKDc.HMF_ARM_NKDc_MDL` #387 | `NKDa.HMM_ARM_NKDa_MDL` #1390 |
| Render vertices / distinct XYZ / triangles | 5,004 / 4,311 / 8,600 | 4,426 / 3,877 / 7,732 |
| LODs / sections / chunks / slots | 1 / 1 / 1 / 1 | 1 / 1 / 1 / 1 |
| Reference / required / weighted joints | 110 / 110 / 61 | 110 / 110 / 61 |
| Vertices with 1 / 2 / 3 / 4 weights | 852 / 1,922 / 1,204 / 1,026 | 927 / 1,893 / 1,034 / 572 |
| Order / bind identifiers | `FACD3BF0` / `D8F07461` | `12EE9CC7` / `A281141F` |
| Mesh X extent, cm | −14.92 to 23.83 | −15.92 to 23.37 |
| Mesh Y extent, cm | −58.10 to 58.10 | −63.68 to 63.69 |
| Mesh Z extent, cm | 2.96 to 154.09 | 2.48 to 157.56 |
| Material instance | #353 `NKDc.HMF_ARM_NKD_MAT_1b` | #1337 `NKDa.HMM_ARM_NKDa_MAT_1a` |
| Parent | `Mat.HMf_ARM_NKD_SHP_MAT` | `Mat.HMM_ARM_NKD_SHP_MAT` |
| `Diff` / `NORM` texture exports | #430 / #431, 2048² | #1407 / #1408, 4096² |

Both use `PF_DXT5` for `Diff` and `PF_DXT1` with `SRGB=false` and
`TC_NormalmapHQ` for `NORM`. These are the source resource settings. For a
garment, use the material and texture settings of the intended garment shader.

The two meshes weight the same 61 named joints. **98 of 110 array positions
differ**. For instance, index 21 is HMF `Head` and HMM `LeftShoulder`. Even
the rest distances differ. The local `LeftShoulder` offset from `LeftCollar`
is about 13.395 cm on HMF and 16.105 cm on HMM. Both have `God` at index 0
and position (0, 0, 88) cm, then `Root` at index 1. Neither receives skin
weight on these two meshes. Retain both.

The 61 weighted names include the pelvis, lower back, three chest joints
and the left/right leg, collar, arm and finger chains. Each hand uses
three segments per finger. Both bodies use hip twist 1, shoulder twists
1 and 2, and elbow twists 1 and 2 on each side. Transfer those gradients
by name. The remaining 49 reference joints have zero direct body weight.

### Fitting landmarks

Use the actual triangles for the fit. These are quick checks for scale, axis
swaps, wrong variants and unexpected offsets after interchange. Coordinates
are UE mesh-local centimetres in the rest pose. These are vertex extents,
independent of the padded culling bounds and the separate head. Keep the
original origin even when the lowest point is above zero.

| Slice Z, cm | HMF X interval | HMF Y interval | HMM X interval | HMM Y interval |
| ---: | ---: | ---: | ---: | ---: |
| 90 | −12.42 to 8.33 | −18.12 to 18.12 | −12.30 to 10.50 | −19.83 to 19.83 |
| 105 | −12.10 to 8.59 | −16.29 to 16.29 | −12.38 to 11.50 | −16.46 to 16.46 |
| 120 | −5.39 to 10.78 | −10.60 to 10.60 | −10.53 to 12.47 | −14.43 to 14.43 |
| 125 | −6.57 to 11.32 | −10.82 to 10.82 | −11.67 to 13.11 | −15.33 to 15.34 |

These are extrema of edge intersections with each horizontal plane, restricted
to the central torso (absolute Y below 22 cm). They exclude the arms at these
levels. Trace each contour for a pattern. Allow fabric thickness and motion
separately.

Both meshes have a **20-position neck boundary**, with 23 split render
vertices there, all weighted 100% to `Chest2`. This was measured by grouping
coincident positions to 0.0001 cm for edge counting only. The rim spans Z
150.00–154.09 cm on HMF and 149.50–157.56 cm on HMM. Preserve the mating
positions, weights and shading when exposing the original neck. Check the
actual head in motion. A collar can have its own topology.

LE3 `HMF_ARM_NKDa_MDL` #385 is a separate variant with 3,450 vertices,
5,644 triangles, three LODs and 52/52/20 weighted bones. Its material uses
`NKD_Norm` and `NKD_Diff`. Seeing those numbers while fitting LE3 female
clothes means the wrong reference is loaded.

## Human rigs and outfit choices

[le3-human-joints.tsv](le3-human-joints.tsv) lists each bone, its named parent
and each mesh's **zero-based index : number of LOD0 vertices with positive
weight on it**. A dash means absent. A zero count means present and unused by
this surface. Counting the same vertex under multiple joints is intentional.
The first 110 rows follow HMF NKDc order. The 31 extra names form the union
of Miranda, Jack and Ashley's different extensions.

| LE3 body | Ref | Weighted per LOD | Vertices per LOD | LOD0 triangles | Distinguishing feature |
| --- | ---: | --- | --- | ---: | --- |
| `HMF_ARM_MIRa_MDL` | 123 | 64/54/64/64 | 6370/5373/5373/2252 | 10082 | 13 hair joints across Chest2, both collars, Neck and Neck1 |
| `HMF_ARM_JCKa_MDL` | 118 | 62/52/22 | 9057/7555/4437 | 15111 | 8 hair joints parented to Head |
| `HMF_ARM_ASHa_MDL` | 120 | 63/53/19 | 7555/5197/1704 | 12821 | Two slots including a null, LOD2 remaps both to slot 0 |
| `HMF_ARM_ASHb_MDL` | 120 | 64/54/22 | 7263/6072/2185 | 11666 | One slot, material name uses HMM |
| `HMF_ARM_ASHc_MDL` | 120 | 95 | 7709 | 13270 | Five sections include lashes, scalp, face and eyes |
| `HMF_ARM_ASHf_MDL` | 120 | 63/51/19 | 7497/6231/4354 | 12330 | One slot, different bind from ASHb |

Ashley has ten additional hair joints under Chest2, the collars and Head.
Across all six meshes above, none of the extra hair joints has outfit
weight in any LOD. They are interleaved with body joints. Keep them for
the character rig and attachments. Use the actual hair mesh for hair weights.
Miranda's `RequiredBones` counts are 123/90/110/110. A smaller bone list
on a lower LOD does not redefine the reference skeleton.

For quick lookups, LE3 `DLC_EXP_Pack003_Base` has `BioH_Exp3_Miranda_0.pcc`
#2275 and `BioH_Exp3_Jack_0.pcc` #2540. Base `BioH_Ashley_00.pcc` #9188 is
ASHa. Check the selected actor, equipped appearance, level and streaming
package before deciding which copy to replace.

### Earlier games

| Game and example | Package and export | Ref / weighted LOD0 | LOD0 vertices / triangles |
| --- | --- | --- | --- |
| LE1 `HMF_ARM_NKDa_MDL` | `BIOG_HMF_ARM_NKD_R.pcc` #51 | 110 / 51 | 5314 / 9174 |
| LE1 `HMM_ARM_NKDa_MDL` | `BIOG_HMM_ARM_NKD_R.pcc` #38 | 110 / 61 | 3073 / 5002 |
| LE2 `HMF_ARM_NKDa_MDL` | `BioD_EndGm1_110ROMGarrus.pcc` #3982 | 110 / 51 | 5317 / 9174 |
| LE2 `HMM_ARM_NKDb_MDL` | `BioD_Nor_007CabinJacob.pcc` #3388 | 110 / 63 | 4338 / 6364 |
| LE2 `HMF_MIR_LGTa_MDL` | `BioD_ProNor.pcc` #20365 | 110 / 64 | 6370 / 10082 |
| LE2 `HMF_MIR_NKDa_MDL` | `BioD_EndGm1_110ROMMirranda.pcc` #7322 | 115 / 64 | 6743 / 10647 |
| LE2 Jack, LGT | `BioH_Convict_00.pcc` #4252 | 110 / 64 | 8007 / 13444 |
| LE2 Jack, ALT | `BioH_Convict_02.pcc` #4115 | 110 / 64 | 7054 / 12118 |

LE2 had no `HMM_ARM_NKDa_MDL` in the index or backup. Inspect NKDb and the
recipient before deciding which one to fit against. LE2 Miranda's NKDa adds
five eye-related joints. Her LGTa and LE3 MIRa share vertex and triangle
counts but differ in rig, skinning and LODs. Jack's LE2 LGT and ALT share
the leaf name `HMF_JCK_LGTa_MDL` and have different bone order and geometry.

## Other species

Choose the species and appearance's own bind mesh, attachment points and
joint chains. These LE3 examples show why a generic human rig is insufficient.

| Family and example | Ref / weighted LOD0 | LOD0 vertices / triangles | What to inspect |
| --- | --- | --- | --- |
| TUR `TUR_ARM_GARa_MDL` | 110 / 52 | 6997 / 10988 | Four LODs. The paired HGRa has only nine bones. Check shoulder plates, legs and foot contacts. |
| TUF `TUF_ARM_NYR_MDL` | 110 / 52 | 7265 / 11676 | NYRa. Confirm the folder as well as the leaf name. |
| TUF `TUF_ARM_NYRb_MDL` | 109 / 58 | 8702 / 14091 | Hood1 through Hood5 carry weights. CTHa instead has 103 bones. |
| KRO `KRO_ARM_HVYa_MDL` | 110 / 50 | 7066 / 11654 | Fit the crest, back and shoulders to the krogan body. |
| KRO `KRO_ARM_CTHb_MDL` | 123 / 94 | 7932 / 12928 | KimonoFold, flap, knee, hood and `Viel` joints. Distinct from Miranda's 123. Three sections include head and eyes. |
| SAL `SAL_ARM_CTHa_MDL` | 110 / 52 | 2616 / 4398 | CTHd and CTHe have 115 with eye controls. Match the actual variant. |
| DRL `DRL_ARM_THNa_MDL` | 115 / 67 | 8777 / 14248 | Two palettes of 63 and 4. Section 0 uses material 1, section 1 uses material 0. Preserve the blink weights. |
| PRN `PRN_ARM_LGTa_MDL` | 114 / 52 | 8910 / 14284 | Javik, `BioH_Prothean_00.pcc` #7831. Three LODs. Wrist and ankle IK parents differ from HMF. The separate head has 50 bones. |

For Protheans search `PRN_` as well as the package names `Prothean` and
`Javik`. The low-cost Citadel `LC_PRN_Javik_Body_MDL` has one LOD. The VI
effect and head exports serve different roles. For TUF, `BIOG_TUF_ARM_VI_R`
contains a mesh named `TUR_ARM_VI_MDL`.

## How to read the inventory

[vanilla.tsv](vanilla.tsv) is tab separated. Use PowerShell to narrow it
before reading. The package path is relative to the folder containing
`ME1`, `ME2` and `ME3`.

```powershell
$catalog = Import-Csv .\Documentation\LEOutfits\vanilla.tsv -Delimiter ([char]9)
$catalog | Where-Object { $_.Game -eq 'LE3' -and $_.Object -match 'HMF_ARM_NKDc_MDL$|HMM_ARM_NKDa_MDL$' } |
    Format-Table Package,UIndex,Verts,Triangles,Bones,Weighted,Order,Bind
```

- `Copies` counts exports grouped by game, family, case-insensitive object path,
  ordered bind, GPU vertices, indices, bone maps, sections, required counts,
  remaps and material/texture references. The package and UIndex identify
  one representative. Look up other copies in LECCLI. Scalar overrides,
  sockets, physics and actor-level changes still need inspection.
- `Order` identifies the ordered lowercased bone names and parent indices.
  `Bind` also accounts for original spelling, position and quaternion. These
  short hash prefixes are lookup aids. Compare actual joint arrays for edits.
- A slash separates LODs starting at 0. `Verts` counts GPU vertex rows,
  `Positions` counts distinct XYZ triples and `Triangles` counts index triples.
  `Weighted` counts distinct joints with positive weights and `Required` is
  the serialized required-bone count. `Palettes` gives chunk BoneMap lengths.
- `Sections` lists comma-separated `materialIndex:chunkIndex:triangleCount`
  triples within each LOD. Apply `Remap` (LODMaterialMap) to the material
  index where present. `Weights0` lists LOD0 counts with one, two, three and
  four positive weights respectively.
- A vertical bar separates slots in `Materials`, `Parents` and `TextureParameters`.
  Parameters are direct overrides on local material instances. A dash
  denotes no recorded value, including null slots, imports and inherited
  parameters. Follow references and parent chains to resolve them.

## Coverage and evidence

LECCLI `55d55f2` returned 1,214, 1,476 and 1,690 SkeletalMesh object paths
in LE1, LE2 and LE3. The full eight-family `_ARM` search matched 255, 421
and 402 game-specific paths respectively. A second pass read every export
table in `D:\MELE Backup` using LECCLI's bundled LegendaryExplorerCore and
decoded the matching SkeletalMesh binaries, including official DLC and
superseded package copies. All 1,078 paths were represented. Six indexed
German, French and Italian copies of `SAL_ARM_MRD_Wound` were absent from the
backup. Their installed geometry and bind matched the backup's English mesh
in a separate read-only check. They are excluded from the counts.

| Game | Backup PCCs | Family export occurrences | Including related meshes |
| --- | ---: | ---: | ---: |
| LE1 | 2803 | 748 | 749 |
| LE2 | 3393 | 1281 | 1343 |
| LE3 | 4454 | 2337 | 2374 |

The 1,151 inventory rows cover 4,466 exports, including related character
aliases, PRN assets and other skeletal meshes in matching resource packages.
This includes one-bone review meshes, modular parts and effects. Select
comparable examples before estimating an outfit budget. In 3,793 exports
with 110 bones there were seven orders and one case-insensitive named parent
graph. In 11,843 LODs, all 49,084,938 vertex rows had 1–4 positive influences
summing to 255 with valid palette references. Copies count repeatedly here.
The largest observed chunk palette was 74. Treat that as an observation.

The [workflow](README.md) was checked against local LEX `d8388f1ae` and
Blender 5.2.2 LTS. Eighteen meshes were exported, run through Blender,
aligned and reimported into LEX in memory. Each recovered its ordered joint
names and named parent links. Reordering preserved the named influences and
weights of all 237,001 Blender vertex rows. The two LE3 fitting references
also recovered their original vertex counts, triangle counts and material
UIndexes. The root convention, LOD metadata, vertex
splits, triangles and slot ordering still require separate checks. These
tests covered file conversion only. No game package was saved.
