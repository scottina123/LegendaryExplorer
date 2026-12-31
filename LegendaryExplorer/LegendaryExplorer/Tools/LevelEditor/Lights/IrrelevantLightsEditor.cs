using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.LevelEditor;

/// <summary>Whether a light's <c>LightGuid</c> is present in an actor's components' <c>IrrelevantLights</c></summary>
public enum IrrelevantLightState
{
    None,
    Partial,
    All
}

/// <summary>
/// Reads and writes UE3 <c>IrrelevantLights</c> entries on level actors (static meshes, spline meshes, terrain sections, and BSP model elements)
/// </summary>
public static class IrrelevantLightsEditor
{
    public static bool SupportsIrrelevantLightsProperty(ExportEntry componentExport) =>
        componentExport is not null && (componentExport.IsA("StaticMeshComponent") || componentExport.IsA("TerrainComponent"));

    /// <summary>Reads <c>IrrelevantLights</c> GUIDs from an already-parsed property collection</summary>
    public static HashSet<Guid> ReadPropertyIrrelevantLights(PropertyCollection properties)
    {
        HashSet<Guid> guids = [];
        if (properties?.GetProp<ArrayProperty<StructProperty>>("IrrelevantLights") is { } irrelevantLights)
        {
            foreach (StructProperty guidProp in irrelevantLights)
            {
                guids.Add(CommonStructs.GetGuid(guidProp));
            }
        }
        return guids;
    }

    /// <summary>Reads <c>IrrelevantLights</c> GUIDs directly from a component export's properties</summary>
    public static HashSet<Guid> ReadPropertyIrrelevantLights(ExportEntry componentExport) =>
        componentExport is null ? [] : ReadPropertyIrrelevantLights(componentExport.GetProperties());

    /// <summary>
    /// Adds or removes <paramref name="lightGuid"/> from a component export's <c>IrrelevantLights</c> property.
    /// Removes the property when the array becomes empty. Returns whether the export changed
    /// </summary>
    public static bool SetPropertyIrrelevantLight(ExportEntry componentExport, Guid lightGuid, bool isIrrelevant)
    {
        if (componentExport is null || lightGuid == Guid.Empty) return false;
        PropertyCollection props = componentExport.GetProperties();
        List<Guid> guids = props.GetProp<ArrayProperty<StructProperty>>("IrrelevantLights")
            ?.Select(CommonStructs.GetGuid)
            .ToList() ?? [];

        bool changed;
        if (isIrrelevant)
        {
            if (guids.Contains(lightGuid)) return false;
            guids.Add(lightGuid);
            changed = true;
        }
        else
        {
            changed = guids.RemoveAll(g => g == lightGuid) > 0;
            if (!changed) return false;
        }

        if (guids.Count > 0)
        {
            var array = new ArrayProperty<StructProperty>(
                guids.Select(g => CommonStructs.GuidProp(g)), "IrrelevantLights")
            {
                Reference = "Guid"
            };
            props.AddOrReplaceProp(array);
        }
        else
        {
            props.RemoveNamedProperty("IrrelevantLights");
        }

        componentExport.WriteProperties(props);
        return true;
    }

    /// <summary>
    /// Adds or removes <paramref name="lightGuid"/> from a <c>ModelComponent</c>'s binary <c>Elements[i].IrrelevantLights</c> arrays.
    /// When <paramref name="elementIndices"/> is null, all elements of the component are updated. Returns whether the export changed
    /// </summary>
    public static bool SetModelComponentIrrelevantLight(ExportEntry modelComponentExport, IReadOnlyCollection<int> elementIndices, Guid lightGuid, bool isIrrelevant)
    {
        if (modelComponentExport is null || lightGuid == Guid.Empty) return false;
        ModelComponent mc = modelComponentExport.GetBinaryData<ModelComponent>();
        bool changed = false;
        for (int i = 0; i < mc.Elements.Length; i++)
        {
            if (elementIndices is not null && !elementIndices.Contains(i)) continue;
            List<Guid> list = (mc.Elements[i].IrrelevantLights ?? []).ToList();
            if (isIrrelevant)
            {
                if (!list.Contains(lightGuid))
                {
                    list.Add(lightGuid);
                    mc.Elements[i].IrrelevantLights = list.ToArray();
                    changed = true;
                }
            }
            else if (list.RemoveAll(g => g == lightGuid) > 0)
            {
                mc.Elements[i].IrrelevantLights = list.ToArray();
                changed = true;
            }
        }

        if (!changed) return false;
        modelComponentExport.WriteBinary(mc);
        return true;
    }

    /// <summary>Why <paramref name="actor"/> cannot have its <c>IrrelevantLights</c> edited, or null if it can</summary>
    public static string GetActorRefusal(ActorProxy actor)
    {
        if (actor is null || actor.IsDisposed) return "Actor is no longer in the scene";
        if (actor is ILightProxy) return "Lights don't have IrrelevantLights";
        if (actor.IsDraft) return "Commit this actor before editing IrrelevantLights";
        if (actor.IsReadOnly) return "Actor's file is read-only";

        if (actor.Components.OfType<StaticMeshComponentProxy>().Any(c => c.ChosenMesh is not null))
            return "Commit or undo the pending mesh replacement first";

        if (HasEditableTargets(actor)) return null;

        if (actor.Components.OfType<FoliageComponentProxy>().Any())
            return "Foliage uses StaticallyIrrelevantLights rather than IrrelevantLights";

        return "Actor has no StaticMesh, Terrain, or BSP components";
    }

    /// <summary>Whether <paramref name="actor"/> has at least one component whose <c>IrrelevantLights</c> can be edited</summary>
    private static bool HasEditableTargets(ActorProxy actor) =>
        GetPropertyComponents(actor).Count > 0 || GetBspElements(actor).Count > 0;

    /// <summary>Checks whether <paramref name="lightGuid"/> is in none, some, or all of <paramref name="actor"/>'s supported components</summary>
    public static IrrelevantLightState GetActorState(ActorProxy actor, Guid lightGuid)
    {
        if (actor is null || actor.IsDisposed || lightGuid == Guid.Empty) return IrrelevantLightState.None;

        int total = 0;
        int present = 0;

        foreach (PrimitiveComponentProxy cmp in GetPropertyComponents(actor))
        {
            total++;
            // Always read directly from the export so immediate edits aren't masked by a pending preview refresh
            if (ReadPropertyIrrelevantLights(cmp.Export).Contains(lightGuid)) present++;
        }

        Dictionary<ExportEntry, List<int>> bspGroups = GetBspElements(actor);
        foreach ((ExportEntry modelComponentExport, List<int> elementIndices) in bspGroups)
        {
            try
            {
                ModelComponent mc = modelComponentExport.GetBinaryData<ModelComponent>();
                foreach (int elementIndex in elementIndices)
                {
                    if (elementIndex < 0 || elementIndex >= mc.Elements.Length) continue;
                    total++;
                    if (mc.Elements[elementIndex].IrrelevantLights?.Contains(lightGuid) == true) present++;
                }
            }
            catch
            {
                // Ignore unreadable model components
            }
        }

        if (total == 0 || present == 0) return IrrelevantLightState.None;
        return present == total ? IrrelevantLightState.All : IrrelevantLightState.Partial;
    }

    /// <summary>
    /// Writes <paramref name="lightGuid"/> into (or removes it from) <c>IrrelevantLights</c> on every supported component of <paramref name="actor"/>.
    /// Returns the exports that were actually modified
    /// </summary>
    public static List<ExportEntry> SetActorIrrelevantLight(ActorProxy actor, Guid lightGuid, bool isIrrelevant)
    {
        List<ExportEntry> modified = [];
        if (actor is null || actor.IsDisposed || actor.IsReadOnly || actor.IsDraft || lightGuid == Guid.Empty) return modified;

        foreach (PrimitiveComponentProxy cmp in GetPropertyComponents(actor))
        {
            if (SetPropertyIrrelevantLight(cmp.Export, lightGuid, isIrrelevant))
            {
                modified.Add(cmp.Export);
            }
        }

        foreach ((ExportEntry modelComponentExport, List<int> elementIndices) in GetBspElements(actor))
        {
            if (SetModelComponentIrrelevantLight(modelComponentExport, elementIndices, lightGuid, isIrrelevant))
            {
                modified.Add(modelComponentExport);
            }
        }

        return modified;
    }

    private static List<PrimitiveComponentProxy> GetPropertyComponents(ActorProxy actor)
    {
        List<PrimitiveComponentProxy> result = [];
        HashSet<ExportEntry> seen = new(ReferenceEqualityComparer.Instance);
        foreach (PrimitiveComponentProxy component in actor.Components)
        {
            if (component is not (StaticMeshComponentProxy or TerrainComponentProxy)) continue;
            if (component.IsStandIn || component.Export is null) continue;
            if (!SupportsIrrelevantLightsProperty(component.Export)) continue;
            if (seen.Add(component.Export)) result.Add(component);
        }
        return result;
    }

    private static Dictionary<ExportEntry, List<int>> GetBspElements(ActorProxy actor)
    {
        Dictionary<ExportEntry, List<int>> result = new(ReferenceEqualityComparer.Instance);
        foreach (BspElementProxy bsp in actor.Components.OfType<BspElementProxy>())
        {
            if (bsp.Export is null || bsp.IsStandIn) continue;
            if (!result.TryGetValue(bsp.Export, out List<int> indices))
            {
                indices = [];
                result[bsp.Export] = indices;
            }
            if (!indices.Contains(bsp.ElementIndex)) indices.Add(bsp.ElementIndex);
        }
        return result;
    }
}

/// <summary>
/// Tracks pending actor toggles during an interactive Irrelevant Light Mode session before the user clicks Confirm or Cancel
/// </summary>
public sealed class IrrelevantLightEditSession
{
    public ActorId LightActorId { get; }
    public Guid LightGuid { get; }
    public string LightName { get; }

    private readonly Dictionary<ActorId, IrrelevantLightState> initialStates = [];
    private readonly Dictionary<ActorId, bool> pendingChanges = [];

    public IrrelevantLightEditSession(ActorId lightActorId, Guid lightGuid, string lightName)
    {
        if (lightGuid == Guid.Empty) throw new ArgumentException("Light must have a non-empty LightGuid.", nameof(lightGuid));
        LightActorId = lightActorId;
        LightGuid = lightGuid;
        LightName = lightName;
    }

    /// <summary>Actors whose pending irrelevant state differs from their initial saved state</summary>
    public IReadOnlyDictionary<ActorId, bool> PendingChanges => pendingChanges;

    public bool HasPendingChanges => pendingChanges.Count > 0;

    public int PendingAddCount => pendingChanges.Values.Count(v => v);

    public int PendingRemoveCount => pendingChanges.Values.Count(v => !v);

    public IrrelevantLightState GetInitialState(ActorProxy actor)
    {
        if (actor is null) return IrrelevantLightState.None;
        if (!initialStates.TryGetValue(actor.Id, out IrrelevantLightState state))
        {
            state = IrrelevantLightsEditor.GetActorState(actor, LightGuid);
            initialStates[actor.Id] = state;
        }
        return state;
    }

    /// <summary>Seeds a known initial state for <paramref name="actorId"/> (for unit tests or pre-scanning)</summary>
    public void SeedInitialState(ActorId actorId, IrrelevantLightState state) => initialStates[actorId] = state;

    /// <summary>Whether <paramref name="actorId"/> is currently marked irrelevant in this session (considering pending toggles)</summary>
    public bool IsMarkedIrrelevant(ActorId actorId, IrrelevantLightState initialState) =>
        pendingChanges.TryGetValue(actorId, out bool pending) ? pending : initialState == IrrelevantLightState.All;

    public bool IsMarkedIrrelevant(ActorProxy actor) =>
        actor is not null && IsMarkedIrrelevant(actor.Id, GetInitialState(actor));

    /// <summary>Toggles <paramref name="actorId"/>'s irrelevant state relative to <paramref name="initialState"/>; returns its new effective state</summary>
    public bool Toggle(ActorId actorId, IrrelevantLightState initialState)
    {
        initialStates[actorId] = initialState;
        bool currentlyIrrelevant = IsMarkedIrrelevant(actorId, initialState);
        bool nextIrrelevant = !currentlyIrrelevant;

        bool matchesInitial = (nextIrrelevant && initialState == IrrelevantLightState.All)
                              || (!nextIrrelevant && initialState == IrrelevantLightState.None);
        if (matchesInitial)
        {
            pendingChanges.Remove(actorId);
        }
        else
        {
            pendingChanges[actorId] = nextIrrelevant;
        }
        return nextIrrelevant;
    }

    public bool Toggle(ActorProxy actor) => Toggle(actor.Id, GetInitialState(actor));

    public string FormatPrompt()
    {
        if (!HasPendingChanges)
        {
            return $"Irrelevant Light Mode ({LightName}) — Click actors to toggle this light in their IrrelevantLights.";
        }
        int adds = PendingAddCount;
        int removes = PendingRemoveCount;
        string summary = (adds, removes) switch
        {
            ( > 0, > 0) => $"{adds} to exclude, {removes} to include",
            ( > 0, 0) => $"{adds} to exclude",
            (0, > 0) => $"{removes} to include",
            _ => "no changes"
        };
        return $"Irrelevant Light Mode ({LightName}) — {summary}. Click Confirm to apply or Cancel to discard.";
    }

    public string FormatActorStatus(ActorProxy actor)
    {
        if (pendingChanges.TryGetValue(actor.Id, out bool pending))
        {
            return pending
                ? " - will exclude light (click to undo)"
                : " - will include light (click to undo)";
        }
        return GetInitialState(actor) switch
        {
            IrrelevantLightState.All => " - light is irrelevant (click to include)",
            IrrelevantLightState.Partial => " - partially irrelevant (click to exclude on all components)",
            _ => " - click to mark light irrelevant"
        };
    }
}
