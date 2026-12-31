using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using UIndex = System.Int32;

namespace LegendaryExplorerCore.Unreal.BinaryConverters
{
    [ManualUIndexRefVerification]
    public abstract class StaticCollectionActor : ObjectBinary
    {
        private const UnrealFlags.EObjectFlags CollectionActorFlags =
            UnrealFlags.EObjectFlags.Transactional |
            UnrealFlags.EObjectFlags.LoadForClient |
            UnrealFlags.EObjectFlags.LoadForServer |
            UnrealFlags.EObjectFlags.LoadForEdit;

        private const UnrealFlags.EObjectFlags CollectionComponentFlags =
            UnrealFlags.EObjectFlags.Transactional |
            UnrealFlags.EObjectFlags.LoadForClient |
            UnrealFlags.EObjectFlags.LoadForServer |
            UnrealFlags.EObjectFlags.LoadForEdit;

        private static readonly string[] LightComponentClassCandidates =
        [
            "PointLightComponent",
            "SpotLightComponent",
            "DirectionalLightComponent",
            "SkyLightComponent",
            "DominantPointLightComponent",
            "DominantSpotLightComponent",
            "DominantDirectionalLightComponent",
            "SphericalHarmonicLightComponent"
        ];

        private static readonly string[] DefaultLightComponentClasses =
        [
            "PointLightComponent",
            "SpotLightComponent",
            "DirectionalLightComponent",
            "SkyLightComponent"
        ];

        //no UIndexRef attribute here, because VerifyUIndexRefs is implemented manually in the subclasses
        public List<UIndex> Components = [];

        public List<Matrix4x4> LocalToWorldTransforms = [];

        public abstract string ComponentPropName { get; }

        protected override void Serialize(SerializingContainer sc)
        {
            var components = Export?.GetProperty<ArrayProperty<ObjectProperty>>(ComponentPropName);
            if (components == null || components.Count == 0)
            {
                return;
            }

            if (sc.IsLoading)
            {
                // Components are technically not part of the binary data. However they are required to be parsed for this class so we might as well just leverage their utility here.
                Components = components.Select(x => x.Value).ToList();
                LocalToWorldTransforms = new List<Matrix4x4>(components.Count);
            }

            for (int i = 0; i < components.Count; i++)
            {
                Matrix4x4 m = i < LocalToWorldTransforms.Count ? LocalToWorldTransforms[i] : Matrix4x4.Identity;
                sc.Serialize(ref m);
                if (sc.IsLoading)
                {
                    LocalToWorldTransforms.Add(m);
                }
            }
        }

        public static bool IsStaticCollectionActor(ExportEntry export) =>
            export is
            {
                IsDefaultObject: false,
                IsArchetype: false,
                IsClass: false,
                ClassName: nameof(StaticMeshCollectionActor) or nameof(StaticLightCollectionActor)
            };

        public static bool IsCompatibleComponent(ExportEntry collectionActor, ExportEntry component)
        {
            if (!IsStaticCollectionActor(collectionActor)
                || component is not { IsDefaultObject: false, IsArchetype: false, IsClass: false })
            {
                return false;
            }

            return collectionActor.ClassName switch
            {
                nameof(StaticMeshCollectionActor) => component.IsA("StaticMeshComponent"),
                nameof(StaticLightCollectionActor) => component.IsA("LightComponent"),
                _ => false
            };
        }

        public static IReadOnlyList<string> GetSupportedLightComponentClasses(MEGame game)
        {
            var supported = LightComponentClassCandidates
                .Where(className => GlobalUnrealObjectInfo.GetClassOrStructInfo(game, className) != null)
                .ToList();
            return supported.Count > 0 ? supported : DefaultLightComponentClasses;
        }

        public static string GetStandaloneActorClassForComponent(string componentClassName) => componentClassName switch
        {
            "StaticMeshComponent" => "StaticMeshActor",
            "PointLightComponent" => "PointLight",
            "SpotLightComponent" => "SpotLight",
            "DirectionalLightComponent" => "DirectionalLight",
            "SkyLightComponent" => "SkyLight",
            "DominantPointLightComponent" => "DominantPointLight",
            "DominantSpotLightComponent" => "DominantSpotLight",
            "DominantDirectionalLightComponent" => "DominantDirectionalLight",
            "SphericalHarmonicLightComponent" => "SphericalHarmonicLight",
            _ => null
        };

        public static bool RemoveComponent(ExportEntry collectionActor, int componentUIndex, out Matrix4x4? removedTransform)
        {
            removedTransform = null;
            if (!IsStaticCollectionActor(collectionActor) || From(collectionActor) is not StaticCollectionActor scaBin)
            {
                return false;
            }

            PropertyCollection props = collectionActor.GetProperties();
            ArrayProperty<ObjectProperty> list = props.GetProp<ArrayProperty<ObjectProperty>>(scaBin.ComponentPropName);
            if (list is null || list.Count == 0)
            {
                return false;
            }

            List<int> indicesToRemove = [];
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Value == componentUIndex)
                {
                    indicesToRemove.Add(i);
                }
            }

            if (indicesToRemove.Count == 0)
            {
                return false;
            }

            int firstIndex = indicesToRemove[0];
            if (scaBin.LocalToWorldTransforms != null && firstIndex < scaBin.LocalToWorldTransforms.Count)
            {
                removedTransform = scaBin.LocalToWorldTransforms[firstIndex];
            }

            for (int i = indicesToRemove.Count - 1; i >= 0; i--)
            {
                int index = indicesToRemove[i];
                list.RemoveAt(index);
                if (scaBin.Components != null && index < scaBin.Components.Count)
                {
                    scaBin.Components.RemoveAt(index);
                }
                if (scaBin.LocalToWorldTransforms != null && index < scaBin.LocalToWorldTransforms.Count)
                {
                    scaBin.LocalToWorldTransforms.RemoveAt(index);
                }
            }

            props.AddOrReplaceProp(list);
            collectionActor.WriteProperties(props);
            collectionActor.WriteBinary(scaBin);
            return true;
        }

        public static bool AddComponent(ExportEntry collectionActor, ExportEntry component, Matrix4x4? transform = null)
        {
            if (!IsCompatibleComponent(collectionActor, component)
                || !ReferenceEquals(collectionActor.FileRef, component.FileRef)
                || From(collectionActor) is not StaticCollectionActor scaBin)
            {
                return false;
            }

            PropertyCollection props = collectionActor.GetProperties();
            ArrayProperty<ObjectProperty> list = props.GetProp<ArrayProperty<ObjectProperty>>(scaBin.ComponentPropName)
                                                 ?? new ArrayProperty<ObjectProperty>(scaBin.ComponentPropName);

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Value == component.UIndex)
                {
                    return false;
                }
            }

            scaBin.Components ??= [];
            scaBin.LocalToWorldTransforms ??= [];
            while (scaBin.LocalToWorldTransforms.Count < list.Count)
            {
                scaBin.LocalToWorldTransforms.Add(Matrix4x4.Identity);
            }

            list.Add(new ObjectProperty(component));
            scaBin.Components.Add(component.UIndex);
            scaBin.LocalToWorldTransforms.Add(transform ?? Matrix4x4.Identity);

            props.AddOrReplaceProp(list);
            collectionActor.WriteProperties(props);
            collectionActor.WriteBinary(scaBin);
            return true;
        }

        /// <summary>
        /// Updates StaticMeshCollectionActor / StaticLightCollectionActor component arrays and transform matrices when
        /// <paramref name="component"/> is reparented from <paramref name="oldParent"/> to <paramref name="newParent"/>.
        /// Preserves the component's world transform when moving between collections or from an actor.
        /// </summary>
        public static bool SynchronizeCollectionMembership(ExportEntry component, ExportEntry oldParent, ExportEntry newParent, Matrix4x4? transformOverride = null)
        {
            if (component is null || ReferenceEquals(oldParent, newParent))
            {
                return false;
            }

            bool changed = false;
            Matrix4x4? transform = transformOverride;

            if (IsStaticCollectionActor(oldParent))
            {
                if (RemoveComponent(oldParent, component.UIndex, out Matrix4x4? removedTransform))
                {
                    changed = true;
                    transform ??= removedTransform;
                }
            }
            else if (transform is null && oldParent is { IsDefaultObject: false, IsClass: false } && oldParent.IsA("Actor"))
            {
                transform = ActorUtils.GetLocalToWorld(oldParent);
            }

            if (IsCompatibleComponent(newParent, component) && AddComponent(newParent, component, transform))
            {
                changed = true;
            }

            return changed;
        }

        public static ExportEntry CreateBlankCollectionActor(IMEPackage pcc, string className, ExportEntry parent = null, bool addToLevelActors = true, PackageCache cache = null)
        {
            if (pcc is null)
            {
                throw new ArgumentNullException(nameof(pcc));
            }
            if (className is not (nameof(StaticMeshCollectionActor) or nameof(StaticLightCollectionActor)))
            {
                throw new ArgumentException($"Unsupported collection actor class '{className}'.", nameof(className));
            }

            ExportEntry collection = ExportCreator.CreateExport(
                pcc,
                className,
                className,
                parent,
                indexed: true,
                createWithStack: false,
                prePropBinary: BitConverter.GetBytes(-1),
                cache: cache);
            collection.ObjectFlags |= CollectionActorFlags;

            bool isMeshCollection = className == nameof(StaticMeshCollectionActor);
            string componentPropName = isMeshCollection ? "StaticMeshComponents" : "LightComponents";
            StaticCollectionActor binary = isMeshCollection
                ? new StaticMeshCollectionActor { Export = collection, Components = [], LocalToWorldTransforms = [] }
                : new StaticLightCollectionActor { Export = collection, Components = [], LocalToWorldTransforms = [] };
            PropertyCollection props =
            [
                new ArrayProperty<ObjectProperty>(componentPropName),
                new NameProperty(className, "Tag")
            ];
            collection.WriteProperties(props);
            collection.WriteBinary(binary);

            if (addToLevelActors && parent is { ClassName: "Level" } levelExport)
            {
                Level level = ObjectBinary.From<Level>(levelExport);
                if (!level.Actors.Contains(collection.UIndex))
                {
                    level.Actors.Add(collection.UIndex);
                    levelExport.WriteBinary(level);
                }
            }

            return collection;
        }

        public static byte[] CreateDefaultComponentPrePropBinary(MEGame game, string componentClassName)
        {
            byte[] netIndex = BitConverter.GetBytes(-1);
            if ((game >= MEGame.ME3 && componentClassName == "DominantDirectionalLightComponent")
                || componentClassName == "DominantSpotLightComponent")
            {
                // DominantLightShadowMap count (0), TemplateOwnerClass (0), NetIndex (-1)
                return [0, 0, 0, 0, 0, 0, 0, 0, netIndex[0], netIndex[1], netIndex[2], netIndex[3]];
            }

            // TemplateOwnerClass (0), NetIndex (-1)
            return [0, 0, 0, 0, netIndex[0], netIndex[1], netIndex[2], netIndex[3]];
        }

        public static ExportEntry CreateStaticMeshComponentInCollection(ExportEntry collectionActor, IEntry staticMesh = null, Matrix4x4? transform = null, IEntry archetype = null, PackageCache cache = null)
        {
            if (collectionActor is not { ClassName: nameof(StaticMeshCollectionActor), IsDefaultObject: false, IsArchetype: false, IsClass: false })
            {
                throw new ArgumentException("Target export must be a StaticMeshCollectionActor.", nameof(collectionActor));
            }

            IMEPackage pcc = collectionActor.FileRef;
            byte[] preProp = CreateDefaultComponentPrePropBinary(pcc.Game, "StaticMeshComponent");
            ExportEntry component = ExportCreator.CreateExport(
                pcc,
                "StaticMeshComponent",
                "StaticMeshComponent",
                collectionActor,
                indexed: true,
                createWithStack: false,
                prePropBinary: preProp,
                cache: cache);
            component.ObjectFlags |= CollectionComponentFlags;
            if (archetype != null)
            {
                component.Archetype = archetype;
            }

            PropertyCollection props = [new ObjectProperty(staticMesh?.UIndex ?? 0, "StaticMesh")];
            component.WritePropertiesAndBinary(props, StaticMeshComponent.Create());

            AddComponent(collectionActor, component, transform);
            return component;
        }

        public static ExportEntry CreateLightComponentInCollection(ExportEntry collectionActor, string lightComponentClassName, Matrix4x4? transform = null, IEntry archetype = null, PackageCache cache = null)
        {
            if (collectionActor is not { ClassName: nameof(StaticLightCollectionActor), IsDefaultObject: false, IsArchetype: false, IsClass: false })
            {
                throw new ArgumentException("Target export must be a StaticLightCollectionActor.", nameof(collectionActor));
            }
            if (string.IsNullOrWhiteSpace(lightComponentClassName))
            {
                throw new ArgumentException("Light component class name is required.", nameof(lightComponentClassName));
            }

            IMEPackage pcc = collectionActor.FileRef;
            if (!GlobalUnrealObjectInfo.IsA(lightComponentClassName, "LightComponent", pcc.Game)
                && !LightComponentClassCandidates.Contains(lightComponentClassName, StringComparer.Ordinal))
            {
                throw new ArgumentException($"'{lightComponentClassName}' is not a supported LightComponent class for {pcc.Game}.", nameof(lightComponentClassName));
            }

            byte[] preProp = CreateDefaultComponentPrePropBinary(pcc.Game, lightComponentClassName);
            ExportEntry component = ExportCreator.CreateExport(
                pcc,
                lightComponentClassName,
                lightComponentClassName,
                collectionActor,
                indexed: true,
                createWithStack: false,
                prePropBinary: preProp,
                cache: cache);
            component.ObjectFlags |= CollectionComponentFlags;
            if (archetype != null)
            {
                component.Archetype = archetype;
            }

            PropertyCollection props = CreateDefaultLightComponentProperties(lightComponentClassName);
            component.WritePropertiesAndBinary(props, LightComponent.Create());

            AddComponent(collectionActor, component, transform);
            return component;
        }

        private static PropertyCollection CreateDefaultLightComponentProperties(string lightComponentClassName)
        {
            PropertyCollection props =
            [
                new FloatProperty(1.0f, "Brightness"),
                CommonStructs.ColorProp(Color.White, "LightColor")
            ];

            if (lightComponentClassName is "PointLightComponent" or "SpotLightComponent" or "DominantPointLightComponent" or "DominantSpotLightComponent")
            {
                props.Add(new FloatProperty(1024f, "Radius"));
            }

            if (lightComponentClassName is "SpotLightComponent" or "DominantSpotLightComponent")
            {
                props.Add(new FloatProperty(0f, "InnerConeAngle"));
                props.Add(new FloatProperty(44f, "OuterConeAngle"));
            }

            if (lightComponentClassName == "SkyLightComponent")
            {
                props.Add(new FloatProperty(1.0f, "LowerBrightness"));
                props.Add(CommonStructs.ColorProp(Color.White, "LowerColor"));
            }

            props.Add(new StructProperty("LightingChannelContainer",
            [
                new BoolProperty(true, "bInitialized"),
                new BoolProperty(true, "BSP"),
                new BoolProperty(true, "Static"),
                new BoolProperty(true, "Dynamic"),
                new BoolProperty(true, "CompositeDynamic")
            ], "LightingChannels"));
            props.Add(CommonStructs.GuidProp(Guid.NewGuid(), "LightGuid"));
            props.Add(CommonStructs.GuidProp(Guid.NewGuid(), "LightmapGuid"));
            return props;
        }

        public static bool TryGetStaticCollectionActorAndIndex(ExportEntry component, out StaticCollectionActor staticCollectionActor, out int i)
        {
            if (component.Parent is ExportEntry staticCollectionActorExport && From(staticCollectionActorExport) is StaticCollectionActor sca)
            {
                staticCollectionActor = sca;
                if (staticCollectionActorExport.GetProperty<ArrayProperty<ObjectProperty>>(staticCollectionActor.ComponentPropName) is { } components)
                {
                    i = components.FindIndex(prop => prop.Value == component.UIndex);
                    return i >= 0 && staticCollectionActor.LocalToWorldTransforms.Count > i;
                }
            }
            i = 0;
            staticCollectionActor = null;
            return false;
        }

        public (Vector3 translation, Vector3 scale, Rotator rotation) GetDecomposedTransformationForIndex(int index) => LocalToWorldTransforms[index].UnrealDecompose();

        public void UpdateTransformationForIndex(int index, Vector3 location, Vector3 scale, Rotator rotation)
        {
            Matrix4x4 m = ActorUtils.ComposeLocalToWorld(location, rotation, scale);
            LocalToWorldTransforms[index] = m;
        }
    }

    public class StaticMeshCollectionActor : StaticCollectionActor
    {
        public override string ComponentPropName => "StaticMeshComponents";

        public static StaticMeshCollectionActor Create()
        {
            return new()
            {
                Components = [],
                LocalToWorldTransforms = [],
            };
        }

        public override void VerifyUIndexRefs(MEGame game, IUIndexRefVerifier verifier)
        {
            base.VerifyUIndexRefs(game, verifier);
            for (int i = 0; i < Components.Count; i++)
            {
                verifier.Verify(Components[i], "StaticMeshComponent", $"{ComponentPropName}[{i}]");
            }
        }
    }
    public class StaticLightCollectionActor : StaticCollectionActor
    {
        public override string ComponentPropName => "LightComponents";

        public static StaticLightCollectionActor Create()
        {
            return new()
            {
                Components = [],
                LocalToWorldTransforms = [],
            };
        }

        public override void VerifyUIndexRefs(MEGame game, IUIndexRefVerifier verifier)
        {
            base.VerifyUIndexRefs(game, verifier);
            for (int i = 0; i < Components.Count; i++)
            {
                verifier.Verify(Components[i], "LightComponent", $"{ComponentPropName}[{i}]");
            }
        }
    }

    public partial class SerializingContainer
    {
        public void Serialize(ref Matrix4x4 matrix)
        {
            if (IsLoading)
            {
                matrix = new Matrix4x4(ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(),
                    ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(),
                    ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(),
                    ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat(), ms.ReadFloat());
            }
            else
            {
                ms.Writer.WriteFloat(matrix.M11); ms.Writer.WriteFloat(matrix.M12); ms.Writer.WriteFloat(matrix.M13); ms.Writer.WriteFloat(matrix.M14);
                ms.Writer.WriteFloat(matrix.M21); ms.Writer.WriteFloat(matrix.M22); ms.Writer.WriteFloat(matrix.M23); ms.Writer.WriteFloat(matrix.M24);
                ms.Writer.WriteFloat(matrix.M31); ms.Writer.WriteFloat(matrix.M32); ms.Writer.WriteFloat(matrix.M33); ms.Writer.WriteFloat(matrix.M34);
                ms.Writer.WriteFloat(matrix.M41); ms.Writer.WriteFloat(matrix.M42); ms.Writer.WriteFloat(matrix.M43); ms.Writer.WriteFloat(matrix.M44);
            }
        }
    }
}
