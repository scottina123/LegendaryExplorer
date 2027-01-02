using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetViewer;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.LevelEditor;

/// <summary>
/// Fork: the actor menu, built for the actor (outliner rows and viewport right-clicks). It has upstream's actions (Delete, Duplicate, Copy, Paste,
/// Upgrade to Actor, Focus Camera, Open in Package Editor; upstream's delete and duplicate replace the fork's Trash Actor and Clone Tree) and the fork's:
/// the Create submenu, per-export Properties/Metadata, Snap Selected Actor Here, the live material and morph editors, lighting channels, collision and
/// shadow flags, Generate Lightmass, Strip LightMap/ShadowMap, Replace Static/Skeletal Mesh, Edit volume geometry and the gesture animation importer
/// </summary>
public partial class LevelEditor
{
    private static readonly (string PropertyName, string DisplayName)[] LightingChannelMenuItems =
    [
        ("bInitialized", "bInitialized"),
        ("BSP", "BSP"),
        ("Static", "Static"),
        ("Dynamic", "Dynamic"),
        ("CompositeDynamic", "Composite Dynamic"),
        ("Skybox", "Skybox"),
        ("Unnamed_1", "Unnamed 1"),
        ("Unnamed_2", "Unnamed 2"),
        ("Unnamed_3", "Unnamed 3"),
        ("Unnamed_4", "Unnamed 4"),
        ("Unnamed_5", "Unnamed 5"),
        ("Unnamed_6", "Unnamed 6"),
        ("Cinematic_1", "Cinematic 1"),
        ("Cinematic_2", "Cinematic 2"),
        ("Cinematic_3", "Cinematic 3"),
        ("Cinematic_4", "Cinematic 4"),
        ("Cinematic_5", "Cinematic 5"),
        ("Cinematic_6", "Cinematic 6"),
        ("Cinematic_7", "Cinematic 7"),
        ("Cinematic_8", "Cinematic 8"),
        ("Cinematic_9", "Cinematic 9"),
        ("Cinematic_10", "Cinematic 10"),
        ("Gameplay_1", "Gameplay 1"),
        ("Gameplay_2", "Gameplay 2"),
        ("Gameplay_3", "Gameplay 3"),
        ("Gameplay_4", "Gameplay 4"),
        ("Crowd", "Crowd")
    ];

    private static readonly (string PropertyName, string DisplayName)[] CollisionMenuItems =
    [
        ("CollideActors", "Collide Actors"),
        ("BlockActors", "Block Actors"),
        ("BlockRigidBody", "Block Rigid Body"),
        ("BlockNonZeroExtent", "Block Non Zero Extent"),
        ("BlockZeroExtent", "Block Zero Extent")
    ];

    private static readonly (string PropertyName, string DisplayName)[] LightingMenuItems =
    [
        ("bAcceptsLights", "Accepts Lights"),
        ("bAcceptsDynamicLights", "Accepts Dynamic Lights")
    ];

    private static readonly (string PropertyName, string DisplayName)[] ShadowMenuItems =
    [
        ("bCastDynamicShadow", "Cast Dynamic Shadow"),
        ("CastShadow", "Cast Shadow"),
        ("bCastHiddenShadow", "Cast Hidden Shadow")
    ];

    #region Outliner

    private void MeshExportsList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement fe)
        {
            e.Handled = true;
            return;
        }

        ActorProxy actor = null;
        DependencyObject current = fe;
        while (current is not null)
        {
            if (current is ListBoxItem { DataContext: ActorProxy a })
            {
                actor = a;
                break;
            }
            current = VisualTreeHelper.GetParent(current);
        }

        e.Handled = true;
        if (actor is null) return;

        //(a row of the selection keeps it, so the menu's actions are for every selected actor, as upstream's are)
        if (!RenderContext.IsActorSelected(actor)) SelectActor(actor, false);
        var contextMenu = BuildActorContextMenu(actor);
        contextMenu.PlacementTarget = fe;
        contextMenu.Placement = PlacementMode.MousePoint;
        contextMenu.IsOpen = true;
    }

    private void MeshExportsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject current) return;

        if (ItemsControl.ContainerFromElement(MeshExportsList, current) is ListBoxItem { DataContext: ActorProxy actor })
        {
            // Selecting alone does nothing when the row was already selected, so focus explicitly on every double-click
            SelectActor(actor, false);
            if (actor.HasSpatialRepresentation) FocusOnBounds(actor.GetBounds());
            e.Handled = true;
        }
    }

    #endregion

    #region Viewport

    /// <summary>A right-click on empty viewport space: the Create submenu, Snap Selected Actor Here and Paste</summary>
    private void OnViewportRightClickViewport()
    {
        if (IsDrawingVolume || !HasAnyFileOpen) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            Point viewportPoint = Mouse.GetPosition(SceneViewer);
            viewportMenuPoint = viewportPoint;
            var contextMenu = new ContextMenu
            {
                PlacementTarget = SceneViewer,
                Placement = PlacementMode.MousePoint
            };

            var snapItem = new MenuItem
            {
                Header = "Snap Selected Actor Here",
                IsEnabled = CanMoveSelectedActor()
            };
            snapItem.Click += (_, _) => SnapSelectedActorToViewportPoint(viewportPoint);
            contextMenu.Items.Add(snapItem);
            contextMenu.Items.Add(PasteMenuItem(contextMenu));
            contextMenu.Opened += (_, _) => NotifyPasteRefusal();

            contextMenu.IsOpen = true;
        });
    }

    #endregion

    #region Actor menu

    private ContextMenu BuildActorContextMenu(ActorProxy actor, Point? viewportPoint = null)
    {
        var contextMenu = new ContextMenu { DataContext = actor };
        contextMenu.Opened += (_, _) =>
        {
            actor.NotifyRefusals();
            NotifyPasteRefusal();
        };
        //upstream's actions apply to the whole selection when the actor is in it (ResolveActionTargets): their headers and refusals say so
        UpdateContextMenuState(actor);
        ExportEntry actorExport = actor.Export;
        bool canEdit = CanEditScene && !actor.IsReadOnly;

        if (actorExport is not null)
        {
            AddPropertiesMenuItems(contextMenu, actorExport, $"{actorExport.UIndex}: {actorExport.ObjectName.Instanced} ({actorExport.ClassName})");
            if (canEdit && VolumeGeometryEdit.FindComponent(actorExport) != null)
            {
                var editVolumeItem = new MenuItem { Header = "Edit volume geometry..." };
                editVolumeItem.Click += (_, _) => BeginVolumeEdit(actor);
                contextMenu.Items.Add(editVolumeItem);
            }

            var componentExports = actor.Components.Select(component => component.Export).Where(export => export is not null && export != actorExport).Distinct().ToList();
            if (componentExports.Count > 0)
            {
                contextMenu.Items.Add(new Separator());
                foreach (ExportEntry componentExport in componentExports)
                {
                    AddPropertiesMenuItems(contextMenu, componentExport, $"{componentExport.UIndex}: {componentExport.ObjectName.Instanced} ({componentExport.ClassName})");
                }
            }
            contextMenu.Items.Add(new Separator());
        }

        // Upstream's actions
        if (CanEditScene)
        {
            var deleteItem = CommandMenuItem(MenuDeleteHeader, DeleteActorCommand, actor, MenuDeleteRefusal, "Delete",
                "Removes the actor when changes are committed (the fork's Trash Actor)");
            deleteItem.IsEnabled = MenuCanDelete;
            contextMenu.Items.Add(deleteItem);
            var duplicateItem = CommandMenuItem(MenuDuplicateHeader, DuplicateActorCommand, actor, MenuDuplicateRefusal, null,
                "A copy next to it, committed with the other changes (the fork's Clone Tree). Alt-drag a gizmo axis to duplicate while moving");
            duplicateItem.IsEnabled = MenuCanDuplicate;
            contextMenu.Items.Add(duplicateItem);
            //the viewport menu offers Duplicate only (Ctrl+C still copies); the outliner keeps Copy for pasting into another window
            if (!viewportPoint.HasValue)
            {
                var copyItem = CommandMenuItem(MenuCopyHeader, CopyActorCommand, actor, MenuCopyRefusal, "Ctrl+C", null);
                copyItem.IsEnabled = MenuCanCopy;
                contextMenu.Items.Add(copyItem);
            }
            contextMenu.Items.Add(PasteMenuItem(contextMenu));
            if (MenuShowUpgrade)
            {
                var upgradeItem = CommandMenuItem(MenuUpgradeHeader, UpgradeActorCommand, actor, MenuUpgradeRefusal, null,
                    "Makes this collection member an actor of its own (the StaticMeshActor or light it was cooked from) now. If it has other uncommitted changes, it's made one when changes are committed");
                upgradeItem.IsEnabled = MenuCanUpgrade;
                contextMenu.Items.Add(upgradeItem);
            }
            contextMenu.Items.Add(new Separator());
        }

        if (actor.HasSpatialRepresentation)
        {
            var focusItem = new MenuItem { Header = "Focus Camera", InputGestureText = "F" };
            focusItem.Click += (_, _) =>
            {
                SelectActor(actor, false);
                FocusOnBounds(actor.GetBounds());
            };
            contextMenu.Items.Add(focusItem);
        }

        if (viewportPoint.HasValue)
        {
            var snapHereItem = new MenuItem
            {
                Header = "Snap Selected Actor Here",
                IsEnabled = CanMoveSelectedActor()
            };
            Point snapPoint = viewportPoint.Value;
            snapHereItem.Click += (_, _) => SnapSelectedActorToViewportPoint(snapPoint);
            contextMenu.Items.Add(snapHereItem);
        }

        // Upstream's interactive volume reshaping directly in the viewport
        if (CanEditScene && MenuShowEditShape)
        {
            var editShapeItem = CommandMenuItem(MenuEditShapeHeader, EditVolumeShapeCommand, actor, MenuEditShapeRefusal, null,
                "Edit the volume's vertices, edges and faces directly in the viewport");
            editShapeItem.IsEnabled = MenuCanEditShape;
            contextMenu.Items.Add(editShapeItem);
        }

        // Generate tight shape-matched BlockingVolume(s) around selected mesh actors/components
        if (CanEditScene)
        {
            var volumeTargets = ResolveActionTargets(actor).Where(ActorVolumeGenerator.IsSupportedActor).ToList();
            if (volumeTargets.Count > 0)
            {
                var generateVolumeItem = new MenuItem
                {
                    Header = volumeTargets.Count == 1
                        ? "Generate Blocking Volume"
                        : $"Generate Blocking Volumes ({volumeTargets.Count})",
                    IsEnabled = CanMutateScene && !IsBusy,
                    ToolTip = "Generates a shape-matched BlockingVolume around each selected actor using all of its mesh components. Hidden in normal gameplay and colored in LEX and via show volumes."
                };
                ToolTipService.SetShowOnDisabled(generateVolumeItem, true);
                generateVolumeItem.Click += async (_, _) => await GenerateBlockingVolumesForActorsAsync(volumeTargets);
                contextMenu.Items.Add(generateVolumeItem);
            }
        }

        // Upstream's Terrain editor (which replaced the Terrain tab), on the terrain clicked
        if (CanEditScene && actor is TerrainProxy { IsDisposed: false, PendingDeletion: null })
            contextMenu.Items.Add(new MenuItem { Header = "Open Terrain Editor", Command = OpenTerrainEditorForCommand, CommandParameter = actor });

        if (CanEditScene)
        {
            var openPEItem = new MenuItem
            {
                Header = "Open in Package Editor",
                Icon = TryFindResource("PackageEditorMenuIcon"),
                IsEnabled = actor.PackageEditorRefusal is null,
                ToolTip = actor.PackageEditorRefusal
            };
            ToolTipService.SetShowOnDisabled(openPEItem, true);
            openPEItem.Click += (_, _) =>
            {
                if (actor.Export is { } export) OpenInPackageEditor(export);
            };
            contextMenu.Items.Add(openPEItem);
        }

        // Upstream's bake of the selected actors in the Lightmass Baker window (GPU, CPU or UDK Lightmass), apart from Scottina's Generate Lightmass
        if (CanEditScene)
        {
            var bakeSelectedItem = CommandMenuItem($"{MenuBakeSelectedHeader.TrimEnd('.')} in Lightmass Baker...",
                BakeSelectedActorsCommand, actor, MenuBakeSelectedRefusal, null,
                "Lightmass Baker (not Scottina's): opens it to bake only the selected actors in their saved files, while every other actor and open file only casts shadows and bounces light");
            bakeSelectedItem.IsEnabled = MenuCanBakeSelected;
            contextMenu.Items.Add(bakeSelectedItem);
        }

        if (actorExport is null || !CanEditScene) return contextMenu;

        AddCollectionComponentMenuItems(contextMenu, actor, canEdit);

        if (CanOpenLiveMaterialEditor(actor))
        {
            var liveMaterialEditorItem = new MenuItem { Header = "Open Live Material Editor..." };
            liveMaterialEditorItem.Click += (_, _) => OpenActorPreviewEditor(actor, openMorphEditor: false);
            contextMenu.Items.Add(liveMaterialEditorItem);
        }

        if (ActorHasEditableMorph(actor))
        {
            var morphEditorItem = new MenuItem { Header = "Open Morph Editor..." };
            morphEditorItem.Click += (_, _) => OpenActorPreviewEditor(actor, openMorphEditor: true);
            contextMenu.Items.Add(morphEditorItem);
        }

        if (actor is EmitterActorProxy && actorExport is not null)
        {
            ExportEntry psys = ParticleSystemExportLoader.ResolveParticleSystem(actorExport, RenderContext.PackageCache);
            var vfxItem = new MenuItem
            {
                Header = psys is not null ? "Edit VFX in VFX Creator..." : "Create VFX in VFX Creator...",
                IsEnabled = canEdit
            };
            vfxItem.Click += (_, _) =>
            {
                ExportEntry target = Tools.VfxCreator.UI.VfxCreatorWindow.OpenForAssignment(
                    this, actorExport.FileRef, existingParticleSystem: psys, commitButtonText: "Apply VFX", emitter: actorExport);
                if (target is not null)
                {
                    IEntry comp = actorExport.GetProperty<ObjectProperty>("ParticleSystemComponent")?.ResolveToEntry(actorExport.FileRef)
                                  ?? actorExport.GetChildren<ExportEntry>().FirstOrDefault(c => c.IsA("ParticleSystemComponent"));
                    if (comp is ExportEntry pscExport)
                    {
                        pscExport.WriteProperty(new ObjectProperty(target.UIndex, "Template"));
                    }
                    RenderContext.VfxRenderer?.Invalidate(actorExport.FileRef, [target.UIndex]);
                }
            };
            contextMenu.Items.Add(vfxItem);
        }

        // Lights: their channels, shadows and Enabled are edited through upstream's EditableLight (undoable, committed with the other changes)
        PropertyCollection lightingTargetProps = null;
        if (actor is ILightProxy { Light: { } light })
        {
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(BuildLightChannelsMenu(light, canEdit));
            contextMenu.Items.Add(BuildLightShadowMenu(light, canEdit));
            var enabledItem = new MenuItem
            {
                Header = "Enabled",
                IsCheckable = true,
                IsChecked = light.IsEnabled,
                IsEnabled = canEdit,
                StaysOpenOnClick = true
            };
            enabledItem.Click += (_, _) => EditMenuLight(actor, () => light.IsEnabled = enabledItem.IsChecked);
            contextMenu.Items.Add(enabledItem);

            string irrelevantRefusal = GetIrrelevantLightModeRefusal(actor);
            var irrelevantModeItem = new MenuItem
            {
                Header = "Irrelevant Light Mode...",
                IsEnabled = irrelevantRefusal is null,
                ToolTip = irrelevantRefusal ?? "Click actors in the viewport to add or remove this light from their IrrelevantLights array, then confirm or cancel"
            };
            ToolTipService.SetShowOnDisabled(irrelevantModeItem, true);
            irrelevantModeItem.Click += (_, _) => BeginIrrelevantLightMode(actor);
            contextMenu.Items.Add(irrelevantModeItem);
        }
        else if (GetLightingChannelsTargetExport(actor) is { } lightingTargetExport)
        {
            lightingTargetProps = lightingTargetExport.GetProperties();
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(BuildLightingChannelsMenu(actor, lightingTargetExport, lightingTargetProps, canEdit));
        }

        ExportEntry smcExport = GetStaticMeshComponentExport(actor);
        if (smcExport is not null)
        {
            PropertyCollection smcProps = smcExport == GetLightingChannelsTargetExport(actor) && lightingTargetProps is not null
                ? lightingTargetProps
                : smcExport.GetProperties();
            if (GetCollisionMenu(actor, smcExport, smcProps, canEdit) is { } collisionMenu) contextMenu.Items.Add(collisionMenu);
            contextMenu.Items.Add(BuildShadowMenu(actor, smcExport, smcProps, canEdit));

            if (GetStaticLightingComponents(actor).Length > 0 || GetFoliageLightingComponents(actor).Length > 0)
            {
                var generateLightmassMenu = new MenuItem
                {
                    Header = "Generate Lightmass (Scottina's Baker)",
                    IsEnabled = canEdit && !IsBusy,
                    ToolTip = "Scottina's Lightmass Baker, the Level Editor's own static lighting baker (Create Lightmass), for this actor. Not the Lightmass Baker window: see Bake Lighting in Lightmass Baker"
                };
                generateLightmassMenu.Items.Add(BuildActorLightmassResolutionMenu(actor,
                    "Automatic (detail-aware)", StaticLightingMappingMode.Automatic,
                    "Uses LightMap2D for architectural, large, or broad low-poly receivers and LightMap1D for compact or dense receivers."));
                generateLightmassMenu.Items.Add(BuildActorLightmassResolutionMenu(actor,
                    "LightMap2D (texture)", StaticLightingMappingMode.Texture2D,
                    "Generates a texture mapping at the selected resolution, repairs isolated collapsed UV triangles, and falls back to LightMap1D when no valid runtime lightmap UV exists."));
                var vertexLightmassItem = new MenuItem
                {
                    Header = "LightMap1D (vertex)",
                    ToolTip = "Forces interpolated per-vertex lighting; no lightmap texture is generated."
                };
                vertexLightmassItem.Click += async (_, _) => await GenerateStaticLightingForActor(actor, LightmassResolution, StaticLightingMappingMode.Vertex1D);
                generateLightmassMenu.Items.Add(vertexLightmassItem);
                contextMenu.Items.Add(generateLightmassMenu);
            }

            AddStripStaticLightingItems(contextMenu, actor);

            var replaceMeshItem = new MenuItem
            {
                Header = "Replace Static Mesh...",
                IsEnabled = canEdit,
                ToolTip = "Choose another static mesh for this actor (an uncommitted, undoable change, like the Mesh panel's Choose)"
            };
            replaceMeshItem.Click += (_, _) => ReplaceStaticMesh(actor, smcExport);
            contextMenu.Items.Add(replaceMeshItem);
        }
        else
        {
            //(the clicked actor has no static mesh, but other selected actors may)
            AddStripStaticLightingItems(contextMenu, actor);
        }

        var skeletalMeshComponents = GetSkeletalMeshComponentExports(actor);
        if (skeletalMeshComponents.Count > 0)
        {
            contextMenu.Items.Add(new Separator());
            if (skeletalMeshComponents.Count == 1)
            {
                var replaceSkeletalItem = new MenuItem { Header = "Replace Skeletal Mesh...", IsEnabled = canEdit };
                replaceSkeletalItem.Click += (_, _) => ReplaceSkeletalMesh(actor, skeletalMeshComponents[0]);
                contextMenu.Items.Add(replaceSkeletalItem);
            }
            else
            {
                var skeletalMenu = new MenuItem { Header = "Replace Skeletal Mesh" };
                foreach (var smc in skeletalMeshComponents)
                {
                    var subItem = new MenuItem { Header = $"{smc.UIndex}: {smc.ObjectName.Instanced}", IsEnabled = canEdit };
                    subItem.Click += (_, _) => ReplaceSkeletalMesh(actor, smc);
                    skeletalMenu.Items.Add(subItem);
                }
                contextMenu.Items.Add(skeletalMenu);
            }
        }

        AddGestureImporterItems(contextMenu, actor, canEdit);
        return contextMenu;
    }

    private static MenuItem CommandMenuItem(string header, ICommand command, ActorProxy actor, string refusal, string gesture, string toolTip)
    {
        var item = new MenuItem
        {
            Header = header,
            Command = command,
            CommandParameter = actor,
            InputGestureText = gesture,
            ToolTip = refusal ?? toolTip
        };
        ToolTipService.SetShowOnDisabled(item, true);
        return item;
    }

    /// <summary>Upstream's Paste: a copy of the copied actor, where the menu was opened</summary>
    private MenuItem PasteMenuItem(ContextMenu menu)
    {
        var item = new MenuItem
        {
            Header = "Paste",
            InputGestureText = "Ctrl+V",
            Command = PasteActorCommand,
            CommandParameter = menu
        };
        menu.Opened += (_, _) =>
        {
            item.IsEnabled = CanPaste;
            item.ToolTip = PasteRefusal;
        };
        ToolTipService.SetShowOnDisabled(item, true);
        return item;
    }

    private void AddPropertiesMenuItems(ContextMenu contextMenu, ExportEntry export, string label)
    {
        var parentItem = new MenuItem { Header = label.Replace("_", "__") };

        var propsItem = new MenuItem { Header = "Properties" };
        propsItem.Click += (_, _) => LoadExportIntoTabs(export, 0);
        parentItem.Items.Add(propsItem);

        var metaItem = new MenuItem { Header = "Metadata" };
        metaItem.Click += (_, _) => LoadExportIntoTabs(export, 1);
        parentItem.Items.Add(metaItem);

        contextMenu.Items.Add(parentItem);
    }

    private async Task GenerateBlockingVolumesForActorsAsync(IReadOnlyList<ActorProxy> targets)
    {
        if (targets is not { Count: > 0 } || !CanMutateScene || IsBusy)
            return;

        CancelViewportDrag();
        EndActorPicking();
        if (IsEditingVolumeShape) IsEditingVolumeShape = false;

        var previousSelection = RenderContext.SelectedActors.ToArray();
        var created = new List<ActorProxy>(targets.Count);
        var failures = new List<string>();

        SetBusy(targets.Count == 1
            ? $"Generating BlockingVolume for {targets[0].ActorName}..."
            : $"Generating BlockingVolumes for {targets.Count} actors...");
        try
        {
            await Task.Yield();
            foreach (ActorProxy target in targets)
            {
                if (target.IsDisposed || target.PendingDeletion is not null || target.OwningFile is not { IsReadOnly: false } file || !OpenFiles.Contains(file))
                    continue;
                try
                {
                    // Ensure skeletal actors have their configured animation pose applied before fitting the volume.
                    if (!animationConfiguredActors.TryGetValue(target, out _))
                    {
                        animationConfiguredActors.AddOrUpdate(target, null);
                        try { ConfigurePreviewAnimation(target); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { }
                    }
                    BrushProxy draft = ActorVolumeGenerator.CreateBlockingVolumeDraft(this, target);
                    created.Add(draft);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failures.Add($"{target.ActorName}: {ex.Message}");
                }
            }

            if (created.Count > 0)
            {
                using (var edit = new SceneEdit(this))
                {
                    edit.Attach(created);
                    edit.Select(created);
                    edit.Complete();
                }

                string description = created.Count == 1
                    ? $"Generate {created[0].HistoryName}"
                    : $"Generate {created.Count} BlockingVolumes";
                UndoHistory.Push(new ActorCreation.PlaceAction(created, previousSelection, description));

                if (!ShowVolumes) ShowVolumes = true;
                SceneViewer.MarkRenderDirty();
            }
        }
        finally
        {
            EndBusy();
        }

        if (failures.Count > 0)
        {
            string summary = created.Count > 0
                ? $"Generated {created.Count} BlockingVolume(s), but skipped {failures.Count} actor(s):\n\n{string.Join("\n", failures.Take(10))}"
                : $"Could not generate BlockingVolume:\n\n{string.Join("\n", failures.Take(10))}";
            MessageBox.Show(this, summary, "Generate Blocking Volume", MessageBoxButton.OK,
                created.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Error);
        }
    }

    private void AddGestureImporterItems(ContextMenu contextMenu, ActorProxy actor, bool canEdit)
    {
        object icon = TryFindResource("AnimationImporterMenuIcon");
        if (actor.Export.ClassName == "SFXSkeletalMeshActor" || actor is SkeletalMeshActorProxy && actor.Export.IsA("SFXSkeletalMeshActor"))
        {
            contextMenu.Items.Add(new Separator());
            var gestureItem = new MenuItem { Header = "Open Gesture Animation Importer...", Icon = icon, IsEnabled = canEdit };
            gestureItem.Click += (_, _) => new GestureAnimationImporterDialog(actor.Export, this).ShowDialog();
            contextMenu.Items.Add(gestureItem);
            return;
        }
        if (actor is not SFXStuntActorProxy) return;

        var gestureModules = actor.Export.FileRef.Exports
            .Where(e => e.idxLink == actor.Export.UIndex && e.ClassName == "SFXModule_Gestures")
            .ToList();
        if (gestureModules.Count == 0) return;
        contextMenu.Items.Add(new Separator());
        if (gestureModules.Count == 1)
        {
            var gestureItem = new MenuItem { Header = "Open Gesture Animation Importer...", Icon = icon, IsEnabled = canEdit };
            gestureItem.Click += (_, _) => new GestureAnimationImporterDialog(gestureModules[0], this).ShowDialog();
            contextMenu.Items.Add(gestureItem);
        }
        else
        {
            var gestureMenu = new MenuItem { Header = "Open Gesture Animation Importer", Icon = icon };
            foreach (var module in gestureModules)
            {
                var subItem = new MenuItem { Header = $"{module.UIndex}: {module.ObjectName.Instanced}", Icon = TryFindResource("AnimationImporterMenuIcon"), IsEnabled = canEdit };
                subItem.Click += (_, _) => new GestureAnimationImporterDialog(module, this).ShowDialog();
                gestureMenu.Items.Add(subItem);
            }
            contextMenu.Items.Add(gestureMenu);
        }
    }

    #endregion

    #region Lighting channels, collision and shadow flags

    /// <summary>An edit of the selected light, which upstream records as an undo step (the menu's actor is selected when it opens)</summary>
    private void EditMenuLight(ActorProxy actor, Action edit)
    {
        if (!CanMutateScene) return;
        if (actor != selectedActor) SelectActor(actor, false);
        edit();
    }

    private MenuItem BuildLightChannelsMenu(EditableLight light, bool canEdit)
    {
        var menu = new MenuItem { Header = "Lighting Channels", IsEnabled = canEdit };
        foreach (LightChannelOption channel in light.Channels)
        {
            var channelItem = new MenuItem
            {
                Header = channel.Name,
                IsCheckable = true,
                IsChecked = channel.IsChecked,
                IsEnabled = canEdit,
                StaysOpenOnClick = true
            };
            channelItem.Click += (_, _) => EditMenuLight(light.OwnerActor, () => channel.IsChecked = channelItem.IsChecked);
            menu.Items.Add(channelItem);
        }
        return menu;
    }

    private MenuItem BuildLightShadowMenu(EditableLight light, bool canEdit)
    {
        var menu = new MenuItem { Header = "Shadows", IsEnabled = canEdit };
        AddLightFlag("Cast Dynamic Shadows", () => light.CastDynamicShadows, value => light.CastDynamicShadows = value);
        AddLightFlag("Cast Shadows", () => light.CastShadows, value => light.CastShadows = value);
        AddLightFlag("Cast Static Shadows", () => light.CastStaticShadows, value => light.CastStaticShadows = value);
        return menu;

        void AddLightFlag(string header, Func<bool> get, Action<bool> set)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = get(), IsEnabled = canEdit, StaysOpenOnClick = true };
            item.Click += (_, _) => EditMenuLight(light.OwnerActor, () => set(item.IsChecked));
            menu.Items.Add(item);
        }
    }

    /// <summary>A mesh component's channels, written to its export (the preview refresh rereads it)</summary>
    private MenuItem BuildLightingChannelsMenu(ActorProxy actor, ExportEntry componentExport, PropertyCollection props, bool canEdit)
    {
        var lightingChannelsMenu = new MenuItem { Header = "Lighting Channels", IsEnabled = canEdit };
        StructProperty lightingChannels = props.GetProp<StructProperty>("LightingChannels");

        foreach ((string propertyName, string displayName) in LightingChannelMenuItems)
        {
            var channelItem = new MenuItem
            {
                Header = displayName,
                IsCheckable = true,
                IsChecked = GetLightingChannelValue(lightingChannels, propertyName),
                IsEnabled = canEdit,
                StaysOpenOnClick = true
            };
            channelItem.Click += (_, _) => WriteMenuFlag(() => SetLightingChannelValue(componentExport, propertyName, channelItem.IsChecked));
            lightingChannelsMenu.Items.Add(channelItem);
        }

        if (componentExport.IsA("StaticMeshComponent"))
        {
            var lightingMenu = new MenuItem { Header = "Lighting", IsEnabled = canEdit };
            foreach ((string propertyName, string displayName) in LightingMenuItems)
            {
                var lightingItem = new MenuItem
                {
                    Header = displayName,
                    IsCheckable = true,
                    IsChecked = GetBoolPropertyValue(props, propertyName),
                    IsEnabled = canEdit,
                    StaysOpenOnClick = true
                };
                lightingItem.Click += (_, _) => WriteMenuFlag(() => SetBoolPropertyValue(componentExport, propertyName, lightingItem.IsChecked));
                lightingMenu.Items.Add(lightingItem);
            }

            lightingChannelsMenu.Items.Add(new Separator());
            lightingChannelsMenu.Items.Add(lightingMenu);
        }

        return lightingChannelsMenu;
    }

    private MenuItem GetCollisionMenu(ActorProxy actor, ExportEntry componentExport, PropertyCollection props, bool canEdit)
    {
        var collisionMenu = new MenuItem { Header = "Collision", IsEnabled = canEdit };
        foreach ((string propertyName, string displayName) in CollisionMenuItems)
        {
            if (!ComponentSupportsBoolProperty(componentExport, propertyName)) continue;
            var collisionItem = new MenuItem
            {
                Header = displayName,
                IsCheckable = true,
                IsChecked = GetBoolPropertyValue(props, propertyName),
                IsEnabled = canEdit,
                StaysOpenOnClick = true
            };
            collisionItem.Click += (_, _) => WriteMenuFlag(() => SetBoolPropertyValue(componentExport, propertyName, collisionItem.IsChecked));
            collisionMenu.Items.Add(collisionItem);
        }
        return collisionMenu.Items.Count > 0 ? collisionMenu : null;
    }

    private MenuItem BuildShadowMenu(ActorProxy actor, ExportEntry componentExport, PropertyCollection props, bool canEdit)
    {
        var shadowMenu = new MenuItem { Header = "Shadow", IsEnabled = canEdit };
        foreach ((string propertyName, string displayName) in ShadowMenuItems)
        {
            var shadowItem = new MenuItem
            {
                Header = displayName,
                IsCheckable = true,
                IsChecked = GetBoolPropertyValue(props, propertyName),
                IsEnabled = canEdit,
                StaysOpenOnClick = true
            };
            shadowItem.Click += (_, _) => WriteMenuFlag(() => SetBoolPropertyValue(componentExport, propertyName, shadowItem.IsChecked));
            shadowMenu.Items.Add(shadowItem);
        }
        return shadowMenu;
    }

    /// <summary>
    /// A flag the fork's menus write straight to the package (upstream's change model has no edit for it): upstream's preview refresh then redraws the
    /// component. Not while the scene is being changed or read
    /// </summary>
    private void WriteMenuFlag(Action write)
    {
        if (!CanMutateScene)
        {
            MessageBox.Show(this, "Wait for the current operation (such as a preview refresh) to finish, then try again.", "Level Editor");
            return;
        }
        write();
    }

    private static bool GetLightingChannelValue(StructProperty lightingChannels, string propertyName)
    {
        if (lightingChannels is null) return false;

        if (propertyName == "bInitialized")
        {
            return lightingChannels.Properties.GetProp<BoolProperty>("bInitialized")?.Value
                   ?? lightingChannels.Properties.GetProp<BoolProperty>("bIsInitialized")?.Value
                   ?? false;
        }

        return lightingChannels.Properties.GetProp<BoolProperty>(NameReference.FromInstancedString(propertyName))?.Value ?? false;
    }

    private static bool GetBoolPropertyValue(PropertyCollection props, string propertyName) => props.GetProp<BoolProperty>(propertyName)?.Value ?? false;

    private static bool ComponentSupportsBoolProperty(ExportEntry export, string propertyName) =>
        GlobalUnrealObjectInfo.GetPropertyInfo(export.Game, NameReference.FromInstancedString(propertyName), export.ClassName, containingExport: export)?.Type == PropertyType.BoolProperty;

    private static void SetBoolPropertyValue(ExportEntry export, string propertyName, bool value)
    {
        PropertyCollection props = export.GetProperties();
        props.AddOrReplaceProp(new BoolProperty(value, propertyName));
        export.WriteProperties(props);
    }

    private static void SetLightingChannelValue(ExportEntry export, string propertyName, bool value)
    {
        PropertyCollection props = export.GetProperties();
        StructProperty lightingChannels = GetOrCreateLightingChannelsProperty(props);
        if (propertyName == "bInitialized")
        {
            string initPropertyName = lightingChannels.Properties.GetProp<BoolProperty>("bInitialized") is not null
                ? "bInitialized"
                : lightingChannels.Properties.GetProp<BoolProperty>("bIsInitialized") is not null
                    ? "bIsInitialized"
                    : "bInitialized";
            lightingChannels.Properties.AddOrReplaceProp(new BoolProperty(value, initPropertyName));
        }
        else
        {
            lightingChannels.Properties.AddOrReplaceProp(new BoolProperty(value, NameReference.FromInstancedString(propertyName)));
        }
        props.AddOrReplaceProp(lightingChannels);
        export.WriteProperties(props);
    }

    private static StructProperty GetOrCreateLightingChannelsProperty(PropertyCollection props)
    {
        var lightingChannels = props.GetProp<StructProperty>("LightingChannels");
        if (lightingChannels is null)
        {
            return new StructProperty("LightingChannelContainer", false, new BoolProperty(true, "bInitialized"))
            {
                Name = "LightingChannels"
            };
        }

        if (lightingChannels.Properties.GetProp<BoolProperty>("bIsInitialized") is null
            && lightingChannels.Properties.GetProp<BoolProperty>("bInitialized") is null)
        {
            lightingChannels.Properties.AddOrReplaceProp(new BoolProperty(true, "bInitialized"));
        }

        return lightingChannels;
    }

    private static StructProperty CreateInitializedLightingChannelsProperty(params string[] enabledChannels)
    {
        PropertyCollection properties = [];
        foreach ((string propertyName, _) in LightingChannelMenuItems)
        {
            bool isEnabled = propertyName == "bInitialized" || enabledChannels.Contains(propertyName, StringComparer.Ordinal);
            properties.Add(new BoolProperty(isEnabled, propertyName));
        }

        return new StructProperty("LightingChannelContainer", properties, "LightingChannels");
    }

    private static ExportEntry GetLightingChannelsTargetExport(ActorProxy actor)
    {
        if (actor.Export.IsA("StaticMeshComponent") || actor.Export.IsA("SkeletalMeshComponent") || actor.Export.IsA("LightComponent"))
        {
            return actor.Export;
        }

        return actor.Components
            .Select(component => component.Export)
            .FirstOrDefault(export => export is not null && (export.IsA("StaticMeshComponent") || export.IsA("SkeletalMeshComponent") || export.IsA("LightComponent")));
    }

    #endregion

    #region Lightmass, lightmap and mesh actions

    private MenuItem BuildActorLightmassResolutionMenu(ActorProxy actor, string header, StaticLightingMappingMode mappingMode, string toolTip)
    {
        var mappingMenu = new MenuItem { Header = header, ToolTip = toolTip };
        foreach (int resolution in LightmassResolutions)
        {
            int selectedResolution = resolution;
            var resolutionItem = new MenuItem
            {
                Header = $"{resolution} × {resolution}",
                IsCheckable = true,
                IsChecked = _actorLightmassResolution == resolution
            };
            resolutionItem.Click += async (_, _) => await GenerateStaticLightingForActor(actor, selectedResolution, mappingMode);
            mappingMenu.Items.Add(resolutionItem);
        }
        return mappingMenu;
    }

    private static ExportEntry GetStaticMeshComponentExport(ActorProxy actor)
    {
        if (actor.Export.IsA("StaticMeshComponent")) return actor.Export;
        return actor.Components
            .OfType<StaticMeshComponentProxy>()
            .Select(component => component.Export)
            .FirstOrDefault(export => export is not null && export.IsA("StaticMeshComponent"));
    }

    private static List<ExportEntry> GetSkeletalMeshComponentExports(ActorProxy actor) =>
        actor.Components
            .Select(c => c.Export)
            .Where(e => e is not null && e.IsA("SkeletalMeshComponent"))
            .Distinct()
            .ToList();

    /// <summary>
    /// Strip LightMap / Strip ShadowMap, for the clicked actor or, when it's part of a multi-selection, every selected actor with a static mesh
    /// (the targets upstream's Delete and Duplicate use: <see cref="ResolveActionTargets"/>). Read-only actors are left out
    /// </summary>
    private void AddStripStaticLightingItems(ContextMenu contextMenu, ActorProxy clicked)
    {
        var components = ResolveActionTargets(clicked)
            .Where(target => !target.IsReadOnly && target.Export is not null)
            .Select(GetStaticMeshComponentExport)
            .Where(export => export is not null)
            .Distinct()
            .ToList();
        if (components.Count == 0) return;

        string actors = components.Count > 1 ? $" from {components.Count} Actors" : "";
        bool canEdit = CanEditScene;
        var stripLightMapItem = new MenuItem { Header = $"Strip LightMap{actors}", IsEnabled = canEdit };
        stripLightMapItem.Click += (_, _) => StripStaticLighting(clicked, components, PackageEditorExperimentsM.StripLightmap);
        contextMenu.Items.Add(stripLightMapItem);

        var stripShadowMapItem = new MenuItem { Header = $"Strip ShadowMap{actors}", IsEnabled = canEdit };
        stripShadowMapItem.Click += (_, _) => StripStaticLighting(clicked, components, PackageEditorExperimentsM.StripShadowmap);
        contextMenu.Items.Add(stripShadowMapItem);
    }

    private void StripStaticLighting(ActorProxy clicked, IReadOnlyList<ExportEntry> components, Action<ExportEntry> strip)
    {
        WriteMenuFlag(() =>
        {
            //(a single actor is selected as before; a multi-selection is kept)
            if (ResolveActionTargets(clicked).Count == 1) SelectActor(clicked, false);
            foreach (ExportEntry component in components) strip(component);
        });
    }

    /// <summary>
    /// The fork's asset pickers (local package assets and the asset database, with a live preview) give a file and an export index. The choice is
    /// referred to as upstream's pickers' are: the destination's own entry, or another file's export kept in a package of its own until a commit
    /// copies it in (<see cref="KeepAsset"/>)
    /// </summary>
    private AssetReference ForkPickToAsset((string FilePath, int UIndex) pick, IMEPackage destination)
    {
        if (destination.FilePath is not null
            && string.Equals(Path.GetFullPath(pick.FilePath), Path.GetFullPath(destination.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            return AssetReference.To(destination.GetEntry(pick.UIndex));
        }
        string instancedFullPath;
        using (IMEPackage source = MEPackageHandler.OpenMEPackage(pick.FilePath))
        {
            instancedFullPath = source.GetEntry(pick.UIndex)?.InstancedFullPath
                                ?? throw new InvalidOperationException($"{Path.GetFileName(pick.FilePath)} has no export {pick.UIndex}.");
        }
        return KeepAsset(AssetReference.InFile(pick.FilePath, instancedFullPath), destination);
    }

    /// <summary>
    /// Replace Static Mesh: another mesh for the component, chosen with the fork's static mesh picker, drawn until a commit writes it, as one undo step
    /// (upstream's mesh choice: <see cref="StaticMeshComponentProxy.ChooseMesh"/>)
    /// </summary>
    private void ReplaceStaticMesh(ActorProxy actor, ExportEntry componentExport)
    {
        if (actor.Components.OfType<StaticMeshComponentProxy>().FirstOrDefault(component => component.Export == componentExport) is not { } mesh
            || MeshChangeRefused(mesh))
        {
            return;
        }
        var picker = new StaticMeshPickerDialog(Game, componentExport.FileRef, this);
        if (picker.ShowDialog() != true || picker.SelectedResult is not { } pick) return;
        try
        {
            pickInUse = ForkPickToAsset(pick, mesh.Actor.Package);
            if (pickInUse is { } chosen && !MeshChangeRefused(mesh)) ChangeMesh(() => mesh.ChooseMesh(chosen));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MessageBox.Show(this, $"Failed to replace static mesh:\n{ex.Message}", "Replace Static Mesh");
        }
        finally { ReleaseUnusedPick(); }
    }

    /// <summary>
    /// Replace Skeletal Mesh (upstream has no skeletal mesh choice): the picked mesh is imported and written to the component, its materials matched;
    /// upstream's preview refresh then redraws the actor
    /// </summary>
    private async void ReplaceSkeletalMesh(ActorProxy actor, ExportEntry componentExport)
    {
        if (!CanMutateScene) return;
        var picker = new SkeletalMeshPickerDialog(Game, componentExport.FileRef, this);
        if (picker.ShowDialog() != true || picker.SelectedResult is null || !CanMutateScene) return;

        SetBusy("Replacing skeletal mesh...");
        await Task.Delay(1).ConfigureAwait(true);
        try
        {
            AssetImportResult importResult = AssetImportHelper.GetOrImportAsset(picker.SelectedResult.Value, componentExport.FileRef, "SkeletalMesh");
            var props = componentExport.GetProperties();
            props.AddOrReplaceProp(new ObjectProperty(importResult.Entry.UIndex, "SkeletalMesh"));
            componentExport.WriteProperties(props);

            if (importResult.RelinkWarnings.Count > 0)
            {
                string warnings = string.Join("\n", importResult.RelinkWarnings);
                MessageBox.Show(this, $"Import completed with {importResult.RelinkWarnings.Count} relink warning(s):\n{warnings}", "Import Warnings");
            }

            // Match MaterialInstanceConstants to the new SkeletalMesh
            if (InterpreterExportLoader.CanMatchMaterialsToSkeletalMesh(componentExport))
            {
                InterpreterExportLoader.MatchMaterialsToSkeletalMesh(this, componentExport);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to replace skeletal mesh:\n{ex.Message}", "Error");
        }
        finally
        {
            EndBusy();
        }
    }

    /// <summary>
    /// Fork API (volume editing): shows <paramref name="oldActor"/> as its package now has it, keeping the selection and camera. Its earlier undo steps
    /// are orphaned, as when another tool changes an actor
    /// </summary>
    private void RefreshActorInViewport(ActorProxy oldActor)
    {
        if (oldActor?.Export is not { } export || oldActor.OwningFile is not { } file || !OpenFiles.Contains(file)) return;
        var oldId = oldActor.Id;
        var prevSelected = RenderContext.SelectedActors.Select(a => (Actor: a, a.Export)).ToList();
        bool wasSelected = prevSelected.Any(s => s.Actor == oldActor);
        var camera = RenderContext.Camera;
        var savedCamera = (camera.Position, camera.Pitch, camera.Yaw, camera.Roll);

        Dictionary<ExportEntry, ActorId> oldCollectionIds = null;
        List<ActorProxy> rebuilt;
        if (oldActor.CollectionOwner is { } collection)
        {
            oldCollectionIds = new Dictionary<ExportEntry, ActorId>();
            foreach (var actor in file.Actors)
            {
                if (actor.Export is not null && (actor.Export == collection || actor.CollectionOwner == collection))
                {
                    oldCollectionIds.TryAdd(actor.Export, actor.Id);
                }
            }
            rebuilt = RebuildCollections(new HashSet<ExportEntry> { collection }, file);
        }
        else
        {
            RenderContext.Registry.Invalidate(export);
            RemoveActor(oldActor);
            rebuilt = [];
            if (file.Package.GetEntry(export.UIndex) is ExportEntry actorExport)
            {
                foreach (var view in CreateActorViews(actorExport, file))
                {
                    AddActor(view);
                    rebuilt.Add(view);
                }
            }
            if (rebuilt.Count != 0) file.ReattachTo(rebuilt);
        }
        file.RecalculateDirty();
        UpdateGlobalDirtyState();
        UndoHistory.RemoveOrphaned();

        var replacement = rebuilt.FirstOrDefault(view => view.Export == export);
        var idReplacements = new Dictionary<ActorId, ActorId>();
        if (replacement is not null) idReplacements[oldId] = replacement.Id;
        if (oldCollectionIds is not null)
        {
            foreach (var view in rebuilt)
            {
                if (view.Export is not null && oldCollectionIds.TryGetValue(view.Export, out var prevId))
                {
                    idReplacements.TryAdd(prevId, view.Id);
                }
            }
        }
        if (idReplacements.Count > 0)
        {
            selectionHistory.UpdateActors(id => idReplacements.GetValueOrDefault(id, id));
        }

        if (wasSelected && replacement is not null)
        {
            var rebuiltByExport = ActorProxy.BuildExportLookup(rebuilt);
            SetSelection([.. prevSelected.Select(s => s.Actor == oldActor ? replacement
                : (s.Export is not null && rebuiltByExport.TryGetValue(s.Export, out var rebuiltView) ? rebuiltView : s.Actor))
                .Where(a => a is { IsDisposed: false, IsInScene: true })], focus: false, recordHistory: false);
            (camera.Position, camera.Pitch, camera.Yaw, camera.Roll) = savedCamera;
        }
        PruneSelectionHistory();
    }

    #endregion

    #region Sky Light, Point of Interest, and Static Collection Actors (the Place Actors tab's Other section)

    private ICommand createSkyLightCommand, createPointOfInterestCommand,
        createStaticMeshCollectionActorCommand, createStaticLightCollectionActorCommand;

    /// <summary>Place Actors → Other → SkyLight: a SkyLight in front of the camera</summary>
    public ICommand CreateSkyLightCommand => createSkyLightCommand ??=
        new GenericCommand(() => CreateSkyLight(InFrontOfCamera), () => CanEditScene && CreateTargetFile is not null);

    /// <summary>Place Actors → Other → SFXPointOfInterest: one in front of the camera (Mass Effect 3)</summary>
    public ICommand CreatePointOfInterestCommand => createPointOfInterestCommand ??=
        new GenericCommand(() => CreatePointOfInterest(InFrontOfCamera), () => CanEditScene && CreateTargetFile is { } file && file.Package.Game.IsGame3());

    /// <summary>Place Actors → Other → StaticMeshCollectionActor: a blank static mesh collection actor</summary>
    public ICommand CreateStaticMeshCollectionActorCommand => createStaticMeshCollectionActorCommand ??=
        new GenericCommand(() => CreateBlankCollectionActor(nameof(StaticMeshCollectionActor)), () => CanEditScene && CreateTargetFile is not null);

    /// <summary>Place Actors → Other → StaticLightCollectionActor: a blank static light collection actor</summary>
    public ICommand CreateStaticLightCollectionActorCommand => createStaticLightCollectionActorCommand ??=
        new GenericCommand(() => CreateBlankCollectionActor(nameof(StaticLightCollectionActor)), () => CanEditScene && CreateTargetFile is not null);

    private void CreateBlankCollectionActor(string className)
    {
        CreateActorInPackage(className, file =>
            StaticCollectionActor.CreateBlankCollectionActor(file.Package, className, file.LevelExport, addToLevelActors: false, cache: RenderContext.PackageCache));
    }

    private void AddCollectionComponentMenuItems(ContextMenu contextMenu, ActorProxy actor, bool canEdit)
    {
        ExportEntry collectionExport = actor.Export is { } export && StaticCollectionActor.IsStaticCollectionActor(export)
            ? export
            : actor.CollectionOwner is { } owner && StaticCollectionActor.IsStaticCollectionActor(owner)
                ? owner
                : null;
        if (collectionExport is null || actor.OwningFile is not { } file)
        {
            return;
        }

        contextMenu.Items.Add(new Separator());
        if (collectionExport.ClassName == nameof(StaticMeshCollectionActor))
        {
            var addPickedMeshItem = new MenuItem
            {
                Header = "Add StaticMeshComponent to Collection (Pick Mesh)...",
                IsEnabled = canEdit,
                ToolTip = "Pick a StaticMesh and generate a new StaticMeshComponent in this collection in front of the camera"
            };
            addPickedMeshItem.Click += (_, _) => AddStaticMeshComponentToCollection(collectionExport, file, pickMesh: true);
            contextMenu.Items.Add(addPickedMeshItem);

            var addBlankMeshItem = new MenuItem
            {
                Header = "Add Blank StaticMeshComponent to Collection",
                IsEnabled = canEdit,
                ToolTip = "Generate a new blank StaticMeshComponent in this collection in front of the camera"
            };
            addBlankMeshItem.Click += (_, _) => AddStaticMeshComponentToCollection(collectionExport, file, pickMesh: false);
            contextMenu.Items.Add(addBlankMeshItem);
        }
        else if (collectionExport.ClassName == nameof(StaticLightCollectionActor))
        {
            var addLightSubmenu = new MenuItem
            {
                Header = "Add LightComponent to Collection",
                IsEnabled = canEdit,
                ToolTip = "Generate a new LightComponent in this StaticLightCollectionActor in front of the camera"
            };
            foreach (string lightClass in StaticCollectionActor.GetSupportedLightComponentClasses(collectionExport.Game))
            {
                string className = lightClass;
                var lightItem = new MenuItem { Header = className, IsEnabled = canEdit };
                lightItem.Click += (_, _) => AddLightComponentToCollection(collectionExport, file, className);
                addLightSubmenu.Items.Add(lightItem);
            }
            if (addLightSubmenu.Items.Count > 0)
            {
                contextMenu.Items.Add(addLightSubmenu);
            }
        }
    }

    private bool ConfirmCollectionDirectPackageEdit(OpenLevelFile file, IReadOnlyCollection<ExportEntry> affectedCollections, string actionTitle)
    {
        bool hasDirtyCollectionMembers = file.Actors.Any(a =>
            a.IsDirty && a.CollectionOwner is { } owner && affectedCollections.Contains(owner));
        if (!hasDirtyCollectionMembers)
        {
            return true;
        }

        return MessageBox.Show(this,
            $"This writes directly to {file.FileName} and reloads the affected collection, discarding uncommitted edits on its members. Continue?",
            actionTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private async void AddStaticMeshComponentToCollection(ExportEntry collectionExport, OpenLevelFile file, bool pickMesh)
    {
        if (!CanMutateScene || file.IsReadOnly || !OpenFiles.Contains(file)) return;
        if (!ConfirmCollectionDirectPackageEdit(file, [collectionExport], "Add StaticMeshComponent")) return;

        (string FilePath, int UIndex)? pickedMesh = null;
        if (pickMesh)
        {
            var picker = new StaticMeshPickerDialog(file.Package.Game, file.Package, this);
            if (picker.ShowDialog() != true || picker.SelectedResult is null || !CanMutateScene) return;
            pickedMesh = picker.SelectedResult.Value;
        }

        if (pickedMesh is not null)
        {
            SetBusy("Adding StaticMeshComponent to collection...");
            await Task.Delay(1).ConfigureAwait(true);
        }

        try
        {
            IEntry meshEntry = null;
            IReadOnlyList<string> relinkWarnings = null;
            if (pickedMesh is { } selection)
            {
                AssetImportResult importResult = AssetImportHelper.GetOrImportAsset(selection, file.Package, "StaticMesh");
                meshEntry = importResult.Entry;
                relinkWarnings = importResult.RelinkWarnings;
            }

            ExportEntry component;
            using (var scope = PackageEditScope.Begin(file.Package))
            {
                IEntry archetype = ActorCreation.TryResolveCollectionComponentArchetype(file.Package, "StaticMeshComponent", RenderContext.PackageCache);
                Matrix4x4 transform = Matrix4x4.CreateTranslation(InFrontOfCamera);
                component = StaticCollectionActor.CreateStaticMeshComponentInCollection(collectionExport, meshEntry, transform, archetype, RenderContext.PackageCache);
                _pendingForkSelect = (file.Package, component.UIndex);
                scope.Complete();
            }

            if (relinkWarnings is { Count: > 0 })
            {
                string warnings = string.Join("\n", relinkWarnings);
                MessageBox.Show(this, $"Import completed with {relinkWarnings.Count} relink warning(s):\n{warnings}", "Import Warnings");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _pendingForkSelect = null;
            MessageBox.Show(this, $"Failed to add StaticMeshComponent:\n{ex.Message}", "Add StaticMeshComponent");
        }
        finally
        {
            if (pickedMesh is not null)
            {
                EndBusy();
            }
        }
    }

    private void AddLightComponentToCollection(ExportEntry collectionExport, OpenLevelFile file, string lightComponentClassName)
    {
        if (!CanMutateScene || file.IsReadOnly || !OpenFiles.Contains(file)) return;
        if (!ConfirmCollectionDirectPackageEdit(file, [collectionExport], $"Add {lightComponentClassName}")) return;

        try
        {
            using var scope = PackageEditScope.Begin(file.Package);
            IEntry archetype = ActorCreation.TryResolveCollectionComponentArchetype(file.Package, lightComponentClassName, RenderContext.PackageCache);
            Matrix4x4 transform = Matrix4x4.CreateTranslation(InFrontOfCamera);
            ExportEntry component = StaticCollectionActor.CreateLightComponentInCollection(collectionExport, lightComponentClassName, transform, archetype, RenderContext.PackageCache);
            _pendingForkSelect = (file.Package, component.UIndex);
            scope.Complete();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _pendingForkSelect = null;
            MessageBox.Show(this, $"Failed to add {lightComponentClassName}:\n{ex.Message}", $"Add {lightComponentClassName}");
        }
    }

    private Vector3 InFrontOfCamera => RenderContext.Camera.EyePosition + RenderContext.Camera.CameraForward * 500;

    /// <summary>The level Sky Light and Point of Interest go in: the Place Actors tab's, if it's writable, else the active file, if that is</summary>
    private OpenLevelFile CreateTargetFile =>
        PlacementFile is { IsReadOnly: false } placement && OpenFiles.Contains(placement) ? placement
        : ActiveFile is { IsReadOnly: false } active ? active : null;

    //a new actor the fork's Create menu writes to the package, which the preview refresh adds to the scene: selected once it's there
    private (IMEPackage Package, int UIndex)? _pendingForkSelect;

    /// <summary>
    /// Writes a new actor to the target level directly (for classes upstream has no placement recipe for: SFXPointOfInterest, SkyLight). The preview
    /// refresh adds it to the scene; it's selected then
    /// </summary>
    private void CreateActorInPackage(string description, Func<OpenLevelFile, ExportEntry> create)
    {
        if (!CanMutateScene || CreateTargetFile is not { } file) return;
        if (IsDirty && MessageBox.Show(this, $"The new {description} is written to {file.FileName} now, not as an uncommitted change, and creating it clears the undo history. Create it?",
                $"Create {description}", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        ExportEntry actorExport = null;
        try
        {
            actorExport = create(file);
            _pendingForkSelect = (file.Package, actorExport.UIndex);
            Level level = file.LevelExport.GetBinaryData<Level>();
            level.Actors.Add(actorExport.UIndex);
            file.LevelExport.WriteBinary(level);
            ClearUndoHistory();
        }
        catch (Exception ex)
        {
            _pendingForkSelect = null;
            if (actorExport is not null && !actorExport.IsTrash())
            {
                EntryPruner.TrashEntryAndDescendants(actorExport);
            }
            MessageBox.Show(this, $"Failed to create {description}:\n{ex.Message}", "Error");
        }
    }

    private void CreatePointOfInterest(Vector3 location)
    {
        if (CreateTargetFile is not { } target || !target.Package.Game.IsGame3()) return;
        CreateActorInPackage("SFXPointOfInterest", file =>
        {
            IMEPackage package = file.Package;
            ExportEntry actorExport = ExportCreator.CreateExport(package, "SFXPointOfInterest", "SFXPointOfInterest", file.LevelExport, createWithStack: true);
            ExportEntry selectionModule = ExportCreator.CreateExport(package, "tempSelectionModule", "SFXSimpleUseModule", actorExport, indexed: false);
            selectionModule.ObjectFlags |= UnrealFlags.EObjectFlags.Transactional;
            selectionModule.Archetype = PreviewLevelBuilder.GetImportArchetype(package, "SFXGame", "Default__SFXPointOfInterest.tempSelectionModule");
            selectionModule.WriteProperties([
                new StringRefProperty(0, "m_srGameName"),
                new BoolProperty(false, "m_bTargetable"),
                new EnumProperty("ETargetTipText", package.Game, "m_TargetTipText")
            ]);

            var modules = new ArrayProperty<ObjectProperty>("Modules") { new ObjectProperty(selectionModule) };
            actorExport.WriteProperties([
                modules,
                CommonStructs.Vector3Prop(location, "location"),
                new NameProperty("SFXPointOfInterest", "Tag")
            ]);
            return actorExport;
        });
    }

    private void CreateSkyLight(Vector3 location)
    {
        CreateActorInPackage("SkyLight", file =>
        {
            IMEPackage package = file.Package;
            ExportEntry actorExport = ExportCreator.CreateExport(package, "SkyLight", "SkyLight", file.LevelExport, createWithStack: true);
            ExportEntry componentExport = ExportCreator.CreateExport(package, "SkyLightComponent", "SkyLightComponent", actorExport, prePropBinary: new byte[8]);
            componentExport.ObjectFlags |= UnrealFlags.EObjectFlags.Transactional;
            componentExport.Archetype = PreviewLevelBuilder.GetImportArchetype(package, "Engine", "Default__SkyLight.SkyLightComponent0");

            actorExport.WriteProperties([
                new ObjectProperty(componentExport, "LightComponent"),
                CommonStructs.Vector3Prop(location, "Location")
            ]);
            componentExport.WritePropertiesAndBinary(CreateSkyLightProperties(), LightComponent.Create());
            return actorExport;
        });
    }

    private static PropertyCollection CreateSkyLightProperties() =>
    [
        new FloatProperty(1.1f, "Brightness"),
        CommonStructs.ColorProp(System.Drawing.Color.White, "LightColor"),
        new FloatProperty(1.1f, "LowerBrightness"),
        CommonStructs.ColorProp(System.Drawing.Color.White, "LowerColor"),
        new BoolProperty(true, "bHasLightEverBeenBuiltIntoLightMap"),
        CreateInitializedLightingChannelsProperty(),
        CommonStructs.ColorProp(System.Drawing.Color.White, "LightEnv_BouncedModulationColor"),
        new FloatProperty(0.129841f, "LightEnv_BouncedLightBrightness"),
        CommonStructs.GuidProp(Guid.NewGuid(), "LightGuid"),
        CommonStructs.GuidProp(Guid.NewGuid(), "LightmapGuid"),
        new ArrayProperty<NameProperty>("OtherLevelsToAffect")
    ];

    #endregion
}
