using System;
using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorerCore.Packages
{
    /// <summary>
    /// Creates ready-to-use level actors (StaticMeshActor, InterpActor, Emitter, SFXPointOfInterest)
    /// directly inside an <see cref="IMEPackage"/> with their standard components/modules and Level.Actors registration.
    /// </summary>
    public static class ActorCreator
    {
        private const UnrealFlags.EObjectFlags NewActorFlags =
            UnrealFlags.EObjectFlags.Transactional |
            UnrealFlags.EObjectFlags.LoadForClient |
            UnrealFlags.EObjectFlags.LoadForServer |
            UnrealFlags.EObjectFlags.LoadForEdit |
            UnrealFlags.EObjectFlags.HasStack;

        private const UnrealFlags.EObjectFlags NewSubobjectFlags =
            UnrealFlags.EObjectFlags.Transactional |
            UnrealFlags.EObjectFlags.LoadForClient |
            UnrealFlags.EObjectFlags.LoadForServer |
            UnrealFlags.EObjectFlags.LoadForEdit;

        public static ExportEntry CreateStaticMeshActor(
            IMEPackage pcc,
            ExportEntry parent = null,
            IEntry staticMesh = null,
            Vector3? location = null,
            bool addToLevelActors = true,
            IEntry componentArchetype = null,
            PackageCache cache = null)
        {
            return CreateStaticMeshBasedActor(
                pcc,
                "StaticMeshActor",
                "Engine",
                "StaticMeshComponent0",
                parent,
                staticMesh,
                location,
                addToLevelActors,
                componentArchetype,
                cache);
        }

        public static ExportEntry CreateInterpActor(
            IMEPackage pcc,
            ExportEntry parent = null,
            IEntry staticMesh = null,
            Vector3? location = null,
            bool addToLevelActors = true,
            IEntry componentArchetype = null,
            PackageCache cache = null)
        {
            return CreateStaticMeshBasedActor(
                pcc,
                "InterpActor",
                "Engine",
                "StaticMeshComponent0",
                parent,
                staticMesh,
                location,
                addToLevelActors,
                componentArchetype,
                cache);
        }

        public static ExportEntry CreateEmitter(
            IMEPackage pcc,
            ExportEntry parent = null,
            IEntry particleSystem = null,
            Vector3? location = null,
            bool addToLevelActors = true,
            IEntry componentArchetype = null,
            PackageCache cache = null)
        {
            ValidatePackage(pcc);
            ExportEntry actor = CreateActorExport(pcc, "Emitter", parent, cache);

            byte[] preProp = StaticCollectionActor.CreateDefaultComponentPrePropBinary(pcc.Game, "ParticleSystemComponent");
            ExportEntry component = ExportCreator.CreateExport(
                pcc,
                "ParticleSystemComponent",
                "ParticleSystemComponent",
                actor,
                indexed: true,
                createWithStack: false,
                prePropBinary: preProp,
                cache: cache);
            component.ObjectFlags |= NewSubobjectFlags;
            component.Archetype = componentArchetype
                ?? TryGetOrAddDefaultSubobjectArchetype(pcc, "Engine", "Emitter", "ParticleSystemComponent0", "ParticleSystemComponent");
            component.WriteProperties([new ObjectProperty(particleSystem?.UIndex ?? 0, "Template")]);

            actor.WriteProperties([
                new ObjectProperty(component, "ParticleSystemComponent"),
                CommonStructs.Vector3Prop(location ?? Vector3.Zero, LocationPropertyName(pcc.Game)),
                new NameProperty("Emitter", "Tag")
            ]);

            RegisterInLevelActorsIfRequested(actor, parent, addToLevelActors);
            return actor;
        }

        public static ExportEntry CreatePointOfInterest(
            IMEPackage pcc,
            ExportEntry parent = null,
            Vector3? location = null,
            bool addToLevelActors = true,
            IEntry moduleArchetype = null,
            PackageCache cache = null)
        {
            ValidatePackage(pcc);
            if (!pcc.Game.IsGame3())
            {
                throw new InvalidOperationException($"SFXPointOfInterest is only supported in ME3 and LE3 (package is {pcc.Game}).");
            }

            ExportEntry actor = CreateActorExport(pcc, "SFXPointOfInterest", parent, cache);

            ExportEntry selectionModule = ExportCreator.CreateExport(
                pcc,
                "tempSelectionModule",
                "SFXSimpleUseModule",
                actor,
                indexed: false,
                createWithStack: false,
                prePropBinary: BitConverter.GetBytes(-1),
                cache: cache);
            selectionModule.ObjectFlags |= NewSubobjectFlags;
            selectionModule.Archetype = moduleArchetype
                ?? TryGetOrAddDefaultSubobjectArchetype(pcc, "SFXGame", "SFXPointOfInterest", "tempSelectionModule", "SFXSimpleUseModule");
            selectionModule.WriteProperties([
                new StringRefProperty(0, "m_srGameName"),
                new BoolProperty(false, "m_bTargetable"),
                new EnumProperty("TargetTipText_None", "ETargetTipText", pcc.Game, "m_TargetTipText")
            ]);

            var modules = new ArrayProperty<ObjectProperty>("Modules") { new ObjectProperty(selectionModule) };
            actor.WriteProperties([
                modules,
                CommonStructs.Vector3Prop(location ?? Vector3.Zero, LocationPropertyName(pcc.Game)),
                new NameProperty("SFXPointOfInterest", "Tag")
            ]);

            RegisterInLevelActorsIfRequested(actor, parent, addToLevelActors);
            return actor;
        }

        private static ExportEntry CreateStaticMeshBasedActor(
            IMEPackage pcc,
            string actorClassName,
            string definingPackageName,
            string defaultComponentName,
            ExportEntry parent,
            IEntry staticMesh,
            Vector3? location,
            bool addToLevelActors,
            IEntry componentArchetype,
            PackageCache cache)
        {
            ValidatePackage(pcc);
            ExportEntry actor = CreateActorExport(pcc, actorClassName, parent, cache);

            byte[] preProp = StaticCollectionActor.CreateDefaultComponentPrePropBinary(pcc.Game, "StaticMeshComponent");
            ExportEntry component = ExportCreator.CreateExport(
                pcc,
                "StaticMeshComponent",
                "StaticMeshComponent",
                actor,
                indexed: true,
                createWithStack: false,
                prePropBinary: preProp,
                cache: cache);
            component.ObjectFlags |= NewSubobjectFlags;
            component.Archetype = componentArchetype
                ?? TryGetOrAddDefaultSubobjectArchetype(pcc, definingPackageName, actorClassName, defaultComponentName, "StaticMeshComponent");
            component.WritePropertiesAndBinary([new ObjectProperty(staticMesh?.UIndex ?? 0, "StaticMesh")], StaticMeshComponent.Create());

            actor.WriteProperties([
                new ObjectProperty(component, "StaticMeshComponent"),
                new ObjectProperty(component, "CollisionComponent"),
                CommonStructs.Vector3Prop(location ?? Vector3.Zero, LocationPropertyName(pcc.Game)),
                new NameProperty(actorClassName, "Tag")
            ]);

            RegisterInLevelActorsIfRequested(actor, parent, addToLevelActors);
            return actor;
        }

        private static ExportEntry CreateActorExport(IMEPackage pcc, string className, ExportEntry parent, PackageCache cache)
        {
            ExportEntry actor = ExportCreator.CreateExport(
                pcc,
                className,
                className,
                parent,
                indexed: true,
                createWithStack: false,
                cache: cache);
            if (actor.Class is null)
            {
                throw new InvalidOperationException($"Could not resolve class '{className}' for {pcc.Game}.");
            }

            // StateFrame + NetIndex (-1 / INDEX_NONE) so UE3 does not register a colliding net index.
            // HasStack must be set after resizing the pre-property binary because SetPrePropBinary reads GetPropertyStart().
            byte[] stack = [.. StateFrame.Create(actor.Class.UIndex).ToBytes(pcc), .. BitConverter.GetBytes(-1)];
            actor.SetPrePropBinary(stack, isChangingSize: true);
            actor.ObjectFlags |= NewActorFlags;
            return actor;
        }

        private static void RegisterInLevelActorsIfRequested(ExportEntry actor, ExportEntry parent, bool addToLevelActors)
        {
            if (addToLevelActors && parent is { ClassName: "Level" } levelExport)
            {
                Level level = ObjectBinary.From<Level>(levelExport);
                if (!level.Actors.Contains(actor.UIndex))
                {
                    level.Actors.Add(actor.UIndex);
                    levelExport.WriteBinary(level);
                }
            }
        }

        private static IEntry TryGetOrAddDefaultSubobjectArchetype(
            IMEPackage pcc,
            string definingPackageName,
            string actorClassName,
            string subobjectName,
            string subobjectClassName)
        {
            string defaultObjectName = $"Default__{actorClassName}";
            string localPath = $"{defaultObjectName}.{subobjectName}";
            if (pcc.FindExport(localPath) is { } localExport)
            {
                return localExport;
            }

            string fullPath = $"{definingPackageName}.{localPath}";
            if (pcc.FindEntry(fullPath) is { } existing && existing.ClassName.Equals(subobjectClassName, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }

            string definingFile = pcc.Game == MEGame.ME1
                ? $"{definingPackageName}.u"
                : $"{definingPackageName}.pcc";
            if (!EntryImporter.IsSafeToImportFrom(definingFile, pcc))
            {
                return null;
            }

            pcc.GetEntryOrAddImport(definingPackageName, "Package");
            pcc.GetEntryOrAddImport($"{definingPackageName}.{defaultObjectName}", actorClassName, definingPackageName);
            return pcc.GetEntryOrAddImport(fullPath, subobjectClassName, definingPackageName);
        }

        private static string LocationPropertyName(MEGame game) => game.IsGame3() ? "location" : "Location";

        private static void ValidatePackage(IMEPackage pcc)
        {
            if (pcc is null)
            {
                throw new ArgumentNullException(nameof(pcc));
            }
            if (!pcc.Game.IsMEGame())
            {
                throw new InvalidOperationException($"Actor creation is only supported for Mass Effect packages (package is {pcc.Game}).");
            }
        }
    }
}
