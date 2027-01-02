using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.Tools.InterpEditor
{
    public sealed partial class InterpData
    {
        public ExportEntry Export;

        public ObservableCollectionExtended<InterpGroup> Groups { get; } = [];

        public InterpData(ExportEntry export)
        {
            Export = export;
            var pcc = export.FileRef;
            var props = export.GetCondensedProperties();
            var groupsProp = props.GetProp<ArrayProperty<ObjectProperty>>("InterpGroups");
            if (groupsProp != null)
            {
                var groups = new List<InterpGroup>(groupsProp.Count);
                foreach (var groupExport in groupsProp.Where(prop => pcc.IsUExport(prop.Value)).Select(prop => pcc.GetUExport(prop.Value)))
                {
                    var group = new InterpGroup(groupExport) { Parent = this };
                    groups.Add(group);
                }
                Groups.ReplaceAll(groups);
            }
        }

        public int ShiftTrackTimes(float timeOffset) => Groups.Sum(group => group.ShiftTrackTimes(timeOffset));
    }

    public partial class InterpGroup : NotifyPropertyChangedBase
    {
        public ExportEntry Export { get; }

        private string _groupName;
        public string GroupName {
            get => _groupName;
            set
            {
                if (SetProperty(ref _groupName, value))
                {
                    OnPropertyChanged(nameof(DisplayGroupName));
                }
            }
        }

        public string DisplayGroupName => ActorTagLookup.FormatTag(GroupName, Export?.FileRef);

        public Color GroupColor { get; set; } = Color.FromArgb(0, 0, 0, 0);

        public ObservableCollectionExtended<InterpTrack> Tracks { get; } = [];

        public InterpGroup(ExportEntry export)
        {
            Export = export;
            var props = Export.GetProperties();
            GroupName = props.GetProp<NameProperty>("GroupName")?.Value.Instanced ?? Export.ObjectName.Instanced;

            if (props.GetProp<StructProperty>("GroupColor") is { } colorStruct)
            {
                var color = CommonStructs.GetColor(colorStruct);
                GroupColor = Color.FromArgb(color.A, color.R, color.G, color.B);
            }

            RefreshTracks(props);
        }

        public void RefreshTracks() => RefreshTracks(Export.GetProperties());

        private void RefreshTracks(PropertyCollection props)
        {
            var tracksProp = props.GetProp<ArrayProperty<ObjectProperty>>("InterpTracks");
            if (tracksProp != null)
            {
                var tracks = new List<InterpTrack>(tracksProp.Count);
                foreach (ObjectProperty prop in tracksProp)
                {
                    if (!Export.FileRef.TryGetUExport(prop.Value, out ExportEntry trackExport))
                    {
                        continue;
                    }
                    InterpTrack track = InterpTrack.CreateInterpTrackForExport(trackExport);
                    track.Group = this;
                    tracks.Add(track);
                }
                Tracks.ReplaceAll(tracks);
            }
            else
            {
                Tracks.ClearEx();
            }
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        /// <summary>
        /// Attempts to find the str ref value of the first track with an m_nStrRefID property
        /// </summary>
        /// <remarks>Calls GetProperties on all tracks, so may be expensive</remarks>
        /// <returns>StrRef ID if found, null otherwise</returns>
        public int? TryGetStrRefId()
        {
            return Tracks.OfType<BioInterpTrack>()
                .Select(t => t.Export.GetProperty<IntProperty>("m_nStrRefID")?.Value)
                .FirstOrDefault(i => i != null);
        }

        public int ShiftTrackTimes(float timeOffset)
        {
            if (timeOffset == 0 || !float.IsFinite(timeOffset))
            {
                return 0;
            }

            int shiftCount = 0;
            var tracksProp = Export.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks");
            if (tracksProp != null)
            {
                foreach (var trackExport in tracksProp.Where(prop => Export.FileRef.IsUExport(prop.Value)).Select(prop => Export.FileRef.GetUExport(prop.Value)))
                {
                    shiftCount += InterpTrack.ShiftTimeProperties(trackExport, timeOffset);
                }
            }

            return shiftCount;
        }
    }

    public abstract partial class InterpTrack : NotifyPropertyChangedBase
    {
        private static readonly HashSet<string> ShiftableTimePropertyNames = new(StringComparer.Ordinal)
        {
            "Time",
            "fTime",
            "StartTime",
            "InVal",
            "m_fSceneLength"
        };
        public ExportEntry Export { get; }

        public InterpGroup Group { get; set; }

        private string _trackTitle;
        public string TrackTitle
        {
            get => _trackTitle;
            set => SetProperty(ref _trackTitle, value);
        }

        public ObservableCollectionExtended<Key> Keys { get; } = [];

        /// <summary>
        /// Factory method to create the appropriate <see cref="InterpTrack"/> subclass for an export
        /// </summary>
        /// <param name="trackExport">Export to create InterpTrack for</param>
        /// <returns>New instance of InterpTrack subclass</returns>
        /// <exception cref="FormatException">Export has no supported InterpTrack subclass</exception>
        public static InterpTrack CreateInterpTrackForExport(ExportEntry trackExport)
        {
            if (trackExport.IsA("BioEvtSysTrackDOF"))
            {
                //Depth of Field
                return new BioEvtSysTrackDOF(trackExport);
            }
            else if (trackExport.IsA("BioEvtSysTrackSubtitles"))
            {
                return new BioEvtSysTrackSubtitles(trackExport);
            }
            else if (trackExport.IsA("BioEvtSysTrackGesture"))
            {
                return new BioEvtSysTrackGesture(trackExport);
            }
            else if (trackExport.IsA("BioInterpTrack"))
            {
                string secondaryArrayName = null;
                if (trackExport.IsA("BioEvtSysTrackLighting"))
                {
                    secondaryArrayName = "m_aLightingKeys";
                }
                else if (trackExport.IsA("BioEvtSysTrackLookAt"))
                {
                    secondaryArrayName = "m_aLookAtKeys";
                }
                else if (trackExport.IsA("BioEvtSysTrackProp"))
                {
                    secondaryArrayName = "m_aPropKeys";
                }
                else if (trackExport.IsA("BioEvtSysTrackSetFacing"))
                {
                    secondaryArrayName = "m_aFacingKeys";
                }
                else if (trackExport.IsA("SFXGameInterpTrackProcFoley"))
                {
                    secondaryArrayName = "m_aProcFoleyStartStopKeys";
                }
                else if (trackExport.IsA("SFXInterpTrackPlayFaceOnlyVO"))
                {
                    secondaryArrayName = "m_aFOVOKeys";
                }
                if (secondaryArrayName is not null)
                {
                    return new SFXGameActorInterpTrack(trackExport, secondaryArrayName);
                }

                if (trackExport.IsA("SFXInterpTrackToggleBase"))
                {
                    secondaryArrayName = "m_aToggleKeyData";
                }
                else if (trackExport.IsA("BioEvtSysTrackInterrupt"))
                {
                    secondaryArrayName = "m_aInterruptData";
                }
                else if (trackExport.IsA("BioEvtSysTrackSwitchCamera"))
                {
                    secondaryArrayName = "m_aCameras";
                }
                else if (trackExport.IsA("BioInterpTrackRotationMode"))
                {
                    secondaryArrayName = "EventTrack";
                }
                else if (trackExport.IsA("SFXGameInterpTrackWwiseMicLock"))
                {
                    secondaryArrayName = "m_aMicLockKeys";
                }
                else if (trackExport.IsA("SFXInterpTrackAttachCrustEffect"))
                {
                    secondaryArrayName = "m_aCrustEffectKeyData";
                }
                else if (trackExport.IsA("SFXInterpTrackBlackScreen"))
                {
                    secondaryArrayName = "m_aBlackScreenKeyData";
                }
                else if (trackExport.IsA("SFXInterpTrackLightEnvQuality"))
                {
                    secondaryArrayName = "m_aLightEnvKeyData";
                }
                else if (trackExport.IsA("SFXInterpTrackMovieBase"))
                {
                    secondaryArrayName = "m_aMovieKeyData";
                }
                else if (trackExport.IsA("SFXInterpTrackSetPlayerNearClipPlane"))
                {
                    secondaryArrayName = "m_aNearClipKeyData";
                }
                else if (trackExport.IsA("SFXInterpTrackSetWeaponInstant"))
                {
                    secondaryArrayName = "m_aWeaponClassKeyData";
                }
                else if (trackExport.IsA("BioConvNodeTrackDebug"))
                {
                    return new BioConvNodeTrackDebug(trackExport);
                }
                return new BioInterpTrack(trackExport, secondaryArrayName);
            }
            else if (trackExport.ClassName == "InterpTrackSound")
            {
                return new InterpTrackSound(trackExport);
            }
            else if (trackExport.IsA("InterpTrackEvent"))
            {
                return new InterpTrackEvent(trackExport);
            }
            else if (trackExport.IsA("InterpTrackFaceFX"))
            {
                return new InterpTrackFaceFX(trackExport);
            }
            else if (trackExport.IsA("InterpTrackAnimControl"))
            {
                return new InterpTrackAnimControl(trackExport);
            }
            else if (trackExport.IsA("InterpTrackMove"))
            {
                return new InterpTrackMove(trackExport);
            }
            else if (trackExport.IsA("InterpTrackVisibility"))
            {
                return new InterpTrackVisibility(trackExport);
            }
            else if (trackExport.IsA("InterpTrackToggle"))
            {
                return new InterpTrackToggle(trackExport);
            }
            else if (trackExport.IsA("InterpTrackWwiseEvent"))
            {
                return new InterpTrackWwiseEvent(trackExport);
            }
            else if (trackExport.IsA("InterpTrackDirector"))
            {
                return new InterpTrackDirector(trackExport);
            }
            else if (trackExport.IsA("InterpTrackFloatBase"))
            {
                return new InterpTrackFloatBase(trackExport);
            }
            else if (trackExport.IsA("InterpTrackVectorBase"))
            {
                return new InterpTrackVectorBase(trackExport);
            }
            //in ME1, these three are not subclasses of BioInterpTrack, but are otherwise identical
            else if (trackExport.IsA("BioEvtSysTrackVOElements") && trackExport.Game == MEGame.ME1)
            {
                return new BioInterpTrack(trackExport, null);
            }
            else if (trackExport.IsA("BioEvtSysTrackSwitchCamera") && trackExport.Game == MEGame.ME1)
            {
                return new BioInterpTrack(trackExport, "m_aCameras");
            }
            else if (trackExport.IsA("BioEvtSysTrackSetFacing") && trackExport.Game == MEGame.ME1)
            {
                return new BioInterpTrack(trackExport, "m_aFacingKeys");
            }
            else if (trackExport.IsA("InterpTrackParticleReplay"))
            {
                return new InterpTrackParticleReplay(trackExport);
            }
            else
            {
                return new UnknownInterpTrack(trackExport);
            }
        }

        protected InterpTrack(ExportEntry export)
        {
            Export = export;
            RefreshTrackTitle();
            LoadTrack();
        }

        public void RefreshTrackTitle()
        {
            TrackTitle = Export.GetProperty<StrProperty>("TrackTitle")?.Value ?? Export.ObjectName.Instanced;
            ResolveActorTagInTrackTitle();
        }

        /// <summary>
        /// Appends the resolved TLK display name (and resolved Owner tag when enabled) to actor tags in the track title.
        /// </summary>
        private void ResolveActorTagInTrackTitle()
        {
            if (string.IsNullOrWhiteSpace(TrackTitle))
                return;

            var findActor = Export.GetProperty<NameProperty>("m_nmSFXFindActor")
                         ?? Export.GetProperty<NameProperty>("m_nmFindActor");
            if (findActor == null || findActor.Value.Name == "None")
                return;

            string actorTag = findActor.Value.Instanced;
            if (actorTag == "Owner")
            {
                if (!Settings.Global_UseOwnerFriendlyNames || !TrackTitle.Contains("Owner", StringComparison.Ordinal))
                    return;

                if (ConversationOwnerFriendlyNameResolver.TryGetOwnerFriendlyNameForExport(Export, out var cachedOwnerTag))
                {
                    if (!string.IsNullOrEmpty(cachedOwnerTag))
                    {
                        TrackTitle = TrackTitle.Replace("Owner", ActorTagLookup.FormatOwnerTag(cachedOwnerTag, Export.FileRef, "Owner"));
                    }
                }
                else
                {
                    var capturedExport = Export;
                    _ = ConversationOwnerFriendlyNameResolver.ResolveOwnerFriendlyNameForExportAsync(capturedExport)
                        .ContinueWith(task =>
                        {
                            if (task.IsFaulted || task.IsCanceled)
                                return;

                            var resolved = task.Result;
                            if (!string.IsNullOrEmpty(resolved) && Settings.Global_UseOwnerFriendlyNames)
                            {
                                var resolvedName = ActorTagLookup.FormatOwnerTag(resolved, capturedExport.FileRef, "Owner");
                                Application.Current?.Dispatcher?.BeginInvoke(() =>
                                {
                                    if (Settings.Global_UseOwnerFriendlyNames &&
                                        TrackTitle != null &&
                                        TrackTitle.Contains("Owner", StringComparison.Ordinal) &&
                                        !TrackTitle.Contains("Owner (", StringComparison.Ordinal))
                                    {
                                        TrackTitle = TrackTitle.Replace("Owner", resolvedName);
                                    }
                                }, DispatcherPriority.Background);
                            }
                        }, TaskScheduler.Default);
                }
                return;
            }

            string formattedTag = ActorTagLookup.FormatTag(actorTag, Export.FileRef);
            if (!string.Equals(formattedTag, actorTag, StringComparison.Ordinal))
            {
                int idx = TrackTitle.IndexOf(actorTag, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && !TrackTitle.Contains(formattedTag, StringComparison.OrdinalIgnoreCase))
                {
                    TrackTitle = string.Concat(TrackTitle.AsSpan(0, idx), formattedTag, TrackTitle.AsSpan(idx + actorTag.Length));
                }
            }
        }

        public abstract void LoadTrack();

        /// <summary>
        /// Updates the time value of a key at the given index and writes it back to the export.
        /// Subclasses should override this to handle their specific property structures.
        /// </summary>
        public abstract void UpdateKeyTime(int keyIndex, float newTime);

        /// <summary>
        /// Deletes a key at the given index. Reloads the track afterward.
        /// Subclasses should override this to handle their specific property structures.
        /// </summary>
        public abstract void DeleteKey(int keyIndex);

        /// <summary>
        /// Inserts a new key with default values at the given time.
        /// The key is inserted at the correct sorted position.
        /// </summary>
        public abstract void InsertKey(float time);

        public virtual int ShiftKeyTimes(float timeOffset)
        {
            return ShiftTimeProperties(Export, timeOffset);
        }

        public static int ShiftTimeProperties(ExportEntry export, float timeOffset)
        {
            if (export is null || timeOffset == 0 || !float.IsFinite(timeOffset))
            {
                return 0;
            }

            if (!IsTimeShiftableTrack(export) && export.ClassName != "SFXSceneGroup")
            {
                return 0;
            }

            var props = export.GetProperties();
            int shiftedPropertyCount = ShiftTimeProperties(props, timeOffset);
            if (shiftedPropertyCount > 0)
            {
                export.WriteProperties(props);
            }

            return shiftedPropertyCount;
        }

        public static bool IsTimeShiftableTrack(ExportEntry export)
        {
            if (export is null)
            {
                return false;
            }

            return export.IsA("InterpTrack")
                   || export.IsA("BioInterpTrack")
                   || export.ClassName == "SFXSceneGroup"
                   || export.ClassName.Contains("InterpTrack", StringComparison.Ordinal)
                   || export.ClassName.StartsWith("BioEvtSysTrack", StringComparison.Ordinal);
        }

        public static int ShiftTimePropertiesUnderExport(ExportEntry rootExport, float timeOffset)
        {
            if (rootExport is null || timeOffset == 0 || !float.IsFinite(timeOffset))
            {
                return 0;
            }

            int shiftedPropertyCount = 0;
            foreach (ExportEntry export in rootExport.FileRef.Exports.Where(exp => exp == rootExport || exp.IsDescendantOf(rootExport)))
            {
                shiftedPropertyCount += ShiftTimeProperties(export, timeOffset);
            }

            return shiftedPropertyCount;
        }

        private static int ShiftTimeProperties(PropertyCollection props, float timeOffset)
        {
            int shiftedPropertyCount = 0;
            foreach (Property property in props)
            {
                switch (property)
                {
                    case FloatProperty floatProperty when ShiftableTimePropertyNames.Contains(floatProperty.Name.Instanced):
                        floatProperty.Value += timeOffset;
                        shiftedPropertyCount++;
                        break;
                    case StructProperty structProperty:
                        shiftedPropertyCount += ShiftTimeProperties(structProperty.Properties, timeOffset);
                        break;
                    case ArrayProperty<StructProperty> structArray:
                        foreach (var structElement in structArray)
                        {
                            shiftedPropertyCount += ShiftTimeProperties(structElement.Properties, timeOffset);
                        }
                        break;
                }
            }

            return shiftedPropertyCount;
        }

        #region Key Manipulation Helpers
        protected static float GetFloatOrDefault(StructProperty structProp, string propName) =>
            structProp?.GetProp<FloatProperty>(propName)?.Value ?? 0f;

        protected static void SetOrAddFloat(StructProperty structProp, string propName, float value)
        {
            if (structProp is null) return;
            if (structProp.GetProp<FloatProperty>(propName) is { } floatProp)
            {
                floatProp.Value = value;
            }
            else
            {
                structProp.Properties.AddOrReplaceProp(new FloatProperty(value, propName));
            }
        }

        protected static void MoveElementSafely<T>(ArrayProperty<T> list, int fromIndex, int toIndex) where T : Property
        {
            if (list is null || fromIndex < 0 || fromIndex >= list.Count)
            {
                return;
            }

            int clampedTo = Math.Clamp(toIndex, 0, list.Count - 1);
            if (fromIndex == clampedTo)
            {
                return;
            }

            T item = list[fromIndex];
            list.RemoveAt(fromIndex);
            list.Insert(clampedTo, item);
        }

        /// <summary>
        /// Generates a StructProperty with default values for insertion into an array.
        /// Uses the Unreal object info database to look up the struct type and its defaults.
        /// </summary>
        protected static StructProperty GenerateDefaultStruct(MEGame game, string arrayPropName, string containingClassName)
        {
            PropertyInfo p = GlobalUnrealObjectInfo.GetPropertyInfo(game, arrayPropName, containingClassName);
            if (p is null || string.IsNullOrEmpty(p.Reference))
            {
                return null;
            }
            string typeName = p.Reference;
            PropertyCollection props = GlobalUnrealObjectInfo.getDefaultStructValue(game, typeName, true, null);
            return new StructProperty(typeName, props, isImmutable: GlobalUnrealObjectInfo.IsImmutable(typeName, game));
        }

        /// <summary>
        /// Helper to insert a key with default values into a flat array property.
        /// </summary>
        protected void InsertKeyInArray(string arrayPropName, float time, string timePropName, string containingClassName)
        {
            if (!float.IsFinite(time)) return;
            var element = GenerateDefaultStruct(Export.Game, arrayPropName, containingClassName);
            if (element is null) return;

            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array == null)
            {
                props.Add(array = new ArrayProperty<StructProperty>(arrayPropName));
            }
            SetOrAddFloat(element, timePropName, time);
            int index = FindSortedInsertionIndex(array, time, timePropName);
            array.Insert(index, element);
            Export.WriteProperties(props);
            LoadTrack();
        }

        /// <summary>
        /// Helper to insert a key with default values into a nested struct/array property.
        /// </summary>
        protected void InsertKeyInNestedArray(string outerPropName, string arrayPropName, float time, string timePropName, string containingClassName)
        {
            if (!float.IsFinite(time)) return;
            var element = GenerateDefaultStruct(Export.Game, arrayPropName, containingClassName);
            if (element is null) return;

            var props = Export.GetProperties();
            var outer = props.GetProp<StructProperty>(outerPropName);
            if (outer == null)
            {
                outer = new StructProperty(containingClassName, new PropertyCollection(), outerPropName);
                props.Add(outer);
            }
            var array = outer.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array == null)
            {
                array = new ArrayProperty<StructProperty>(arrayPropName);
                outer.Properties.Add(array);
            }
            SetOrAddFloat(element, timePropName, time);
            int index = FindSortedInsertionIndex(array, time, timePropName);
            array.Insert(index, element);
            Export.WriteProperties(props);
            LoadTrack();
        }

        /// <summary>
        /// Helper to insert a key into a flat array and a synchronized secondary array.
        /// </summary>
        protected void InsertKeyInArrayWithSecondary(string arrayPropName, float time, string timePropName, string containingClassName, string secondaryArrayPropName)
        {
            if (!float.IsFinite(time)) return;
            var element = GenerateDefaultStruct(Export.Game, arrayPropName, containingClassName);
            var secondaryElement = GenerateDefaultStruct(Export.Game, secondaryArrayPropName, containingClassName);
            if (element is null || secondaryElement is null) return;

            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array == null)
            {
                props.Add(array = new ArrayProperty<StructProperty>(arrayPropName));
            }
            SetOrAddFloat(element, timePropName, time);
            int index = FindSortedInsertionIndex(array, time, timePropName);
            array.Insert(index, element);

            var secondary = props.GetProp<ArrayProperty<StructProperty>>(secondaryArrayPropName);
            if (secondary == null)
            {
                props.Add(secondary = new ArrayProperty<StructProperty>(secondaryArrayPropName));
            }
            secondary.Insert(Math.Min(index, secondary.Count), secondaryElement);

            Export.WriteProperties(props);
            LoadTrack();
        }

        /// <summary>
        /// Helper to delete a key from a flat array property and reload.
        /// </summary>
        protected void DeleteKeyFromArray(string arrayPropName, int keyIndex)
        {
            if (keyIndex < 0) return;
            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array != null && keyIndex < array.Count)
            {
                array.RemoveAt(keyIndex);
                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        /// <summary>
        /// Helper to delete a key from a flat array and a synchronized secondary array and reload.
        /// </summary>
        protected void DeleteKeyFromArrayWithSecondary<TSecondaryElement>(string arrayPropName, int keyIndex, string secondaryArrayName) where TSecondaryElement : Property
        {
            if (keyIndex < 0) return;
            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array != null && keyIndex < array.Count)
            {
                array.RemoveAt(keyIndex);
                var secondary = props.GetProp<ArrayProperty<TSecondaryElement>>(secondaryArrayName);
                if (secondary != null && keyIndex < secondary.Count)
                {
                    secondary.RemoveAt(keyIndex);
                }
                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        /// <summary>
        /// Helper to delete a key from a nested struct/array property and reload.
        /// </summary>
        protected void DeleteKeyFromNestedArray(string outerPropName, string arrayPropName, int keyIndex)
        {
            if (keyIndex < 0) return;
            var props = Export.GetProperties();
            var outer = props.GetProp<StructProperty>(outerPropName);
            var array = outer?.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array != null && keyIndex < array.Count)
            {
                array.RemoveAt(keyIndex);
                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        /// <summary>
        /// Finds the correct sorted insertion index for a key with the given time, within an array
        /// that has already had the element removed.
        /// </summary>
        protected static int FindSortedInsertionIndex(ArrayProperty<StructProperty> array, float time, string timePropName)
        {
            for (int i = 0; i < array.Count; i++)
            {
                if (GetFloatOrDefault(array[i], timePropName) > time)
                    return i;
            }
            return array.Count;
        }

        /// <summary>
        /// Helper to update time in a flat array property (e.g., m_aTrackKeys[i].fTime).
        /// Maintains chronological sort order and reloads the track.
        /// </summary>
        protected void UpdateTimeInArray(string arrayPropName, int keyIndex, float newTime, string timePropName)
        {
            if (keyIndex < 0 || !float.IsFinite(newTime)) return;
            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array != null && keyIndex < array.Count)
            {
                var element = array[keyIndex];
                SetOrAddFloat(element, timePropName, newTime);
                array.RemoveAt(keyIndex);
                int newIndex = FindSortedInsertionIndex(array, newTime, timePropName);
                array.Insert(newIndex, element);
                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        /// <summary>
        /// Helper to update time in a flat array while also reordering a synchronized secondary array.
        /// </summary>
        protected void UpdateTimeInArrayWithSecondary<TSecondaryElement>(string arrayPropName, int keyIndex, float newTime, string timePropName, string secondaryArrayPropName) where TSecondaryElement : Property
        {
            if (keyIndex < 0 || !float.IsFinite(newTime)) return;
            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array != null && keyIndex < array.Count)
            {
                var element = array[keyIndex];
                SetOrAddFloat(element, timePropName, newTime);
                array.RemoveAt(keyIndex);
                int newIndex = FindSortedInsertionIndex(array, newTime, timePropName);
                array.Insert(newIndex, element);

                var secondary = props.GetProp<ArrayProperty<TSecondaryElement>>(secondaryArrayPropName);
                MoveElementSafely(secondary, keyIndex, newIndex);

                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        /// <summary>
        /// Helper to update time in a nested struct/array property (e.g., FloatTrack.Points[i].InVal).
        /// Maintains chronological sort order and reloads the track.
        /// </summary>
        protected void UpdateTimeInNestedArray(string outerPropName, string arrayPropName, int keyIndex, float newTime, string timePropName)
        {
            if (keyIndex < 0 || !float.IsFinite(newTime)) return;
            var props = Export.GetProperties();
            var outer = props.GetProp<StructProperty>(outerPropName);
            var array = outer?.GetProp<ArrayProperty<StructProperty>>(arrayPropName);
            if (array != null && keyIndex < array.Count)
            {
                var element = array[keyIndex];
                SetOrAddFloat(element, timePropName, newTime);
                array.RemoveAt(keyIndex);
                int newIndex = FindSortedInsertionIndex(array, newTime, timePropName);
                array.Insert(newIndex, element);
                Export.WriteProperties(props);
                LoadTrack();
            }
        }
        #endregion

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }
    }

    public class UnknownInterpTrack : InterpTrack
    {
        public UnknownInterpTrack(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack() => Keys.ClearEx();
        public override void UpdateKeyTime(int keyIndex, float newTime) { }
        public override void DeleteKey(int keyIndex) { }
        public override void InsertKey(float time) { }
    }

    public class BioInterpTrack : InterpTrack
    {
        public string SecondaryArrayName { get; set; }

        public BioInterpTrack(ExportEntry export, string secondaryArrayName) : base(export)
        {
            SecondaryArrayName = secondaryArrayName;
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (StructProperty bioTrackKey in trackKeys)
                {
                    float fTime = GetFloatOrDefault(bioTrackKey, "fTime");
                    keys.Add(new Key(fTime, index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime)
        {
            if (SecondaryArrayName is null)
            {
                UpdateTimeInArray("m_aTrackKeys", keyIndex, newTime, "fTime");
                return;
            }

            UpdateTimeInArrayWithSecondary<StructProperty>("m_aTrackKeys", keyIndex, newTime, "fTime", SecondaryArrayName);
        }

        public override void DeleteKey(int keyIndex)
        {
            if (SecondaryArrayName is null)
            {
                DeleteKeyFromArray("m_aTrackKeys", keyIndex);
                return;
            }

            DeleteKeyFromArrayWithSecondary<StructProperty>("m_aTrackKeys", keyIndex, SecondaryArrayName);
        }

        public override void InsertKey(float time)
        {
            if (SecondaryArrayName is null)
            {
                InsertKeyInArray("m_aTrackKeys", time, "fTime", Export.ClassName);
                return;
            }

            InsertKeyInArrayWithSecondary("m_aTrackKeys", time, "fTime", Export.ClassName, SecondaryArrayName);
        }
    }

    public partial class SFXGameActorInterpTrack : BioInterpTrack
    {
        public SFXGameActorInterpTrack(ExportEntry export,string secondaryArrayName) : base(export, secondaryArrayName)
        {
        }
    }

    public class BioConvNodeTrackDebug : BioInterpTrack
    {
        public BioConvNodeTrackDebug(ExportEntry export) : base(export, "m_aDbgStrings")
        {
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArrayWithSecondary<StrProperty>("m_aTrackKeys", keyIndex, newTime, "fTime", SecondaryArrayName);

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArrayWithSecondary<StrProperty>("m_aTrackKeys", keyIndex, SecondaryArrayName);

        public override void InsertKey(float time)
        {
            if (!float.IsFinite(time)) return;
            var element = GenerateDefaultStruct(Export.Game, "m_aTrackKeys", Export.ClassName);
            if (element is null) return;

            var props = Export.GetProperties();
            var array = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys");
            if (array == null)
            {
                props.Add(array = new ArrayProperty<StructProperty>("m_aTrackKeys"));
            }
            SetOrAddFloat(element, "fTime", time);
            int index = FindSortedInsertionIndex(array, time, "fTime");
            array.Insert(index, element);
            var secondary = props.GetProp<ArrayProperty<StrProperty>>(SecondaryArrayName);
            if (secondary == null)
            {
                props.Add(secondary = new ArrayProperty<StrProperty>(SecondaryArrayName));
            }
            secondary.Insert(Math.Min(index, secondary.Count), new StrProperty(""));
            Export.WriteProperties(props);
            LoadTrack();
        }
    }

    public class InterpTrackFloatBase : InterpTrack
    {
        public InterpTrackFloatBase(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var floatTrackProp = Export.GetProperty<StructProperty>("FloatTrack");
            if (floatTrackProp?.GetProp<ArrayProperty<StructProperty>>("Points") is { } pointsArray)
            {
                var keys = new List<Key>(pointsArray.Count);
                int i = 0;
                foreach (var curvePoint in pointsArray)
                {
                    float inVal = GetFloatOrDefault(curvePoint, "InVal");
                    float outVal = GetFloatOrDefault(curvePoint, "OutVal");
                    keys.Add(new Key(inVal, outVal.ToString(), index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInNestedArray("FloatTrack", "Points", keyIndex, newTime, "InVal");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromNestedArray("FloatTrack", "Points", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInNestedArray("FloatTrack", "Points", time, "InVal", "InterpCurveFloat");
    }
    public class InterpTrackVectorBase : InterpTrack
    {
        public InterpTrackVectorBase(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var vectorTrackProp = Export.GetProperty<StructProperty>("VectorTrack");
            if (vectorTrackProp?.GetProp<ArrayProperty<StructProperty>>("Points") is { } pointsArray)
            {
                var keys = new List<Key>(pointsArray.Count);
                int i = 0;
                foreach (var curvePoint in pointsArray)
                {
                    StructProperty outVal = curvePoint.GetProp<StructProperty>("OutVal");
                    string tooltip = outVal != null
                        ? FormatVector3(CommonStructs.GetVector3(outVal))
                        : "X=0,Y=0,Z=0";
                    keys.Add(new Key(GetFloatOrDefault(curvePoint, "InVal"), tooltip, index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        private static string FormatVector3(Vector3 v) => $"X={v.X},Y={v.Y},Z={v.Z}";

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInNestedArray("VectorTrack", "Points", keyIndex, newTime, "InVal");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromNestedArray("VectorTrack", "Points", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInNestedArray("VectorTrack", "Points", time, "InVal", "InterpCurveVector");
    }
    public class InterpTrackSound : InterpTrack
    {
        public InterpTrackSound(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var props = Export.GetProperties();
            var vectorTrackProp = props.GetProp<StructProperty>("VectorTrack");
            var sounds = props.GetProp<ArrayProperty<StructProperty>>("Sounds");
            if (vectorTrackProp?.GetProp<ArrayProperty<StructProperty>>("Points") is { } points)
            {
                var keys = new List<Key>(points.Count);
                int keyindex = 0;
                foreach (var curvePoint in points)
                {
                    int? soundUIndex = sounds?.Count > keyindex ? sounds[keyindex].GetProp<ObjectProperty>("Sound")?.Value : null;
                    string tooltip = null;
                    if (soundUIndex.HasValue && Export.FileRef.TryGetEntry(soundUIndex.Value, out var entry))
                    {
                        tooltip = $"Sound: {entry.FullPath}\n" +
                                  $"Volume: {sounds[keyindex].GetProp<FloatProperty>("Volume")?.Value}\n" +
                                  $"Pitch: {sounds[keyindex].GetProp<FloatProperty>("Pitch")?.Value}\n" +
                                  $"Length: {sounds[keyindex].GetProp<FloatProperty>("Time")?.Value}";
                    }
                    keys.Add(new Key(GetFloatOrDefault(curvePoint, "InVal"), tooltip, index: keyindex, parentTrack: this));
                    keyindex++;
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime)
        {
            if (keyIndex < 0 || !float.IsFinite(newTime)) return;
            var props = Export.GetProperties();
            var vectorTrack = props.GetProp<StructProperty>("VectorTrack");
            var points = vectorTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            if (points != null && keyIndex < points.Count)
            {
                var element = points[keyIndex];
                SetOrAddFloat(element, "InVal", newTime);
                points.RemoveAt(keyIndex);
                int newIndex = FindSortedInsertionIndex(points, newTime, "InVal");
                points.Insert(newIndex, element);

                var sounds = props.GetProp<ArrayProperty<StructProperty>>("Sounds");
                MoveElementSafely(sounds, keyIndex, newIndex);

                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        public override void DeleteKey(int keyIndex)
        {
            if (keyIndex < 0) return;
            var props = Export.GetProperties();
            var vectorTrack = props.GetProp<StructProperty>("VectorTrack");
            var points = vectorTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            var sounds = props.GetProp<ArrayProperty<StructProperty>>("Sounds");
            if (points != null && keyIndex < points.Count)
            {
                points.RemoveAt(keyIndex);
                if (sounds != null && keyIndex < sounds.Count)
                    sounds.RemoveAt(keyIndex);
                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        public override void InsertKey(float time)
        {
            if (!float.IsFinite(time)) return;
            var element = GenerateDefaultStruct(Export.Game, "Points", "InterpCurveVector");
            if (element is null) return;

            var props = Export.GetProperties();
            var vectorTrack = props.GetProp<StructProperty>("VectorTrack");
            if (vectorTrack == null)
            {
                vectorTrack = new StructProperty("InterpCurveVector", new PropertyCollection(), "VectorTrack");
                props.Add(vectorTrack);
            }
            var points = vectorTrack.GetProp<ArrayProperty<StructProperty>>("Points");
            if (points == null)
            {
                points = new ArrayProperty<StructProperty>("Points");
                vectorTrack.Properties.Add(points);
            }

            SetOrAddFloat(element, "InVal", time);
            int index = FindSortedInsertionIndex(points, time, "InVal");
            points.Insert(index, element);

            var sounds = props.GetProp<ArrayProperty<StructProperty>>("Sounds");
            if (sounds == null)
            {
                sounds = new ArrayProperty<StructProperty>("Sounds");
                props.Add(sounds);
            }
            var soundElement = GenerateDefaultStruct(Export.Game, "Sounds", Export.ClassName);
            if (soundElement != null)
            {
                sounds.Insert(Math.Min(index, sounds.Count), soundElement);
            }

            Export.WriteProperties(props);
            LoadTrack();
        }
    }
    public class InterpTrackEvent : InterpTrack
    {
        public InterpTrackEvent(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("EventTrack");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "Time"), trackKey.GetProp<NameProperty>("EventName")?.Value.Instanced, index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("EventTrack", keyIndex, newTime, "Time");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("EventTrack", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("EventTrack", time, "Time", Export.ClassName);
    }
    public class InterpTrackParticleReplay : InterpTrack
    {
        public InterpTrackParticleReplay(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("TrackKeys");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "Time"), $"{trackKey.GetProp<IntProperty>("ClipIDNumber")?.Value}", index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("TrackKeys", keyIndex, newTime, "Time");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("TrackKeys", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("TrackKeys", time, "Time", Export.ClassName);
    }
    public class InterpTrackFaceFX : InterpTrack
    {
        public InterpTrackFaceFX(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("FaceFXSeqs");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (StructProperty trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "StartTime"), trackKey.GetProp<StrProperty>("FaceFXSeqName")?.Value, index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("FaceFXSeqs", keyIndex, newTime, "StartTime");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("FaceFXSeqs", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("FaceFXSeqs", time, "StartTime", Export.ClassName);
    }
    public partial class InterpTrackAnimControl : InterpTrack
    {
        public InterpTrackAnimControl(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("AnimSeqs");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "StartTime"), trackKey.GetProp<NameProperty>("AnimSeqName")?.Value.Instanced, index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("AnimSeqs", keyIndex, newTime, "StartTime");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("AnimSeqs", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("AnimSeqs", time, "StartTime", Export.ClassName);
    }
    public partial class InterpTrackMove : InterpTrack
    {
        public InterpTrackMove(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var props = Export.GetProperties();
            var lookupstruct = props.GetProp<StructProperty>("LookupTrack");
            if (lookupstruct?.GetProp<ArrayProperty<StructProperty>>("Points") is { } trackKeys)
            {
                var posTrack = props.GetProp<StructProperty>("PosTrack");
                var points = posTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
                var keys = new List<Key>(trackKeys.Count);
                int keyindex = 0;
                foreach (var trackKey in trackKeys)
                {
                    string tooltip = null;
                    if (points != null && points.Count > keyindex)
                    {
                        StructProperty vector = points[keyindex].GetProp<StructProperty>("OutVal");
                        if (vector != null)
                        {
                            (float x, float y, float z) = CommonStructs.GetVector3(vector);
                            tooltip = $"X={x},Y={y},Z={z}";
                        }
                    }

                    float time = GetFloatOrDefault(trackKey, "Time");
                    keys.Add(new Key(time, tooltip, index: keyindex, parentTrack: this));
                    keyindex++;
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime)
        {
            if (keyIndex < 0 || !float.IsFinite(newTime)) return;
            var props = Export.GetProperties();
            var lookupTrack = props.GetProp<StructProperty>("LookupTrack");
            var posTrack = props.GetProp<StructProperty>("PosTrack");
            var eulerTrack = props.GetProp<StructProperty>("EulerTrack");

            var lookupPoints = lookupTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            if (lookupPoints != null && keyIndex < lookupPoints.Count)
            {
                var element = lookupPoints[keyIndex];
                SetOrAddFloat(element, "Time", newTime);
                lookupPoints.RemoveAt(keyIndex);
                int newIndex = FindSortedInsertionIndex(lookupPoints, newTime, "Time");
                lookupPoints.Insert(newIndex, element);

                // Move corresponding elements in synchronized tracks
                var posPoints = posTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
                if (posPoints != null && keyIndex < posPoints.Count)
                {
                    MoveElementSafely(posPoints, keyIndex, newIndex);
                    int targetPosIdx = Math.Clamp(newIndex, 0, posPoints.Count - 1);
                    SetOrAddFloat(posPoints[targetPosIdx], "InVal", newTime);
                }

                var eulerPoints = eulerTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
                if (eulerPoints != null && keyIndex < eulerPoints.Count)
                {
                    MoveElementSafely(eulerPoints, keyIndex, newIndex);
                    int targetEulerIdx = Math.Clamp(newIndex, 0, eulerPoints.Count - 1);
                    SetOrAddFloat(eulerPoints[targetEulerIdx], "InVal", newTime);
                }

                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        public override void DeleteKey(int keyIndex)
        {
            if (keyIndex < 0) return;
            var props = Export.GetProperties();
            var lookupTrack = props.GetProp<StructProperty>("LookupTrack");
            var posTrack = props.GetProp<StructProperty>("PosTrack");
            var eulerTrack = props.GetProp<StructProperty>("EulerTrack");

            var lookupPoints = lookupTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            var posPoints = posTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            var eulerPoints = eulerTrack?.GetProp<ArrayProperty<StructProperty>>("Points");

            bool modified = false;
            if (lookupPoints != null && keyIndex < lookupPoints.Count) { lookupPoints.RemoveAt(keyIndex); modified = true; }
            if (posPoints != null && keyIndex < posPoints.Count) { posPoints.RemoveAt(keyIndex); modified = true; }
            if (eulerPoints != null && keyIndex < eulerPoints.Count) { eulerPoints.RemoveAt(keyIndex); modified = true; }

            if (modified)
            {
                Export.WriteProperties(props);
                LoadTrack();
            }
        }

        public CameraOrigin? GetCameraOriginNearestTime(float time)
        {
            var props = Export.GetProperties();
            var lookupPoints = props.GetProp<StructProperty>("LookupTrack")?.GetProp<ArrayProperty<StructProperty>>("Points");
            var posPoints = props.GetProp<StructProperty>("PosTrack")?.GetProp<ArrayProperty<StructProperty>>("Points");
            var eulerPoints = props.GetProp<StructProperty>("EulerTrack")?.GetProp<ArrayProperty<StructProperty>>("Points");
            int count = Math.Min(lookupPoints?.Count ?? 0, Math.Min(posPoints?.Count ?? 0, eulerPoints?.Count ?? 0));
            if (count == 0)
            {
                return null;
            }

            int nearestIndex = 0;
            float nearestDistance = Math.Abs(GetFloatOrDefault(lookupPoints[0], "Time") - time);
            for (int i = 1; i < count; i++)
            {
                float distance = Math.Abs(GetFloatOrDefault(lookupPoints[i], "Time") - time);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearestIndex = i;
                }
            }

            StructProperty posOut = posPoints[nearestIndex].GetProp<StructProperty>("OutVal");
            StructProperty rotOut = eulerPoints[nearestIndex].GetProp<StructProperty>("OutVal");
            Vector3 location = posOut != null ? CommonStructs.GetVector3(posOut) : Vector3.Zero;
            Vector3 rotation = rotOut != null ? CommonStructs.GetVector3(rotOut) : Vector3.Zero;
            return new CameraOrigin(location, rotation);
        }

        public void InsertCameraPresetKeys(float startTime, IReadOnlyList<GeneratedCameraKey> generatedKeys)
            => ReplaceCameraPresetKeys(startTime, generatedKeys);

        public void ReplaceCameraPresetKeys(float startTime, IReadOnlyList<GeneratedCameraKey> generatedKeys)
        {
            if (generatedKeys is null || generatedKeys.Count == 0)
            {
                return;
            }

            var props = Export.GetProperties();
            var lookupPoints = props.GetProp<StructProperty>("LookupTrack")?.GetProp<ArrayProperty<StructProperty>>("Points");
            var posPoints = props.GetProp<StructProperty>("PosTrack")?.GetProp<ArrayProperty<StructProperty>>("Points");
            var eulerPoints = props.GetProp<StructProperty>("EulerTrack")?.GetProp<ArrayProperty<StructProperty>>("Points");
            if (lookupPoints is null || posPoints is null || eulerPoints is null)
            {
                return;
            }

            lookupPoints.Clear();
            posPoints.Clear();
            eulerPoints.Clear();

            var rotations = UnwrapRotations(generatedKeys);
            for (int i = 0; i < generatedKeys.Count; i++)
            {
                GeneratedCameraKey key = generatedKeys[i];
                float time = startTime + key.TimeOffset;
                lookupPoints.Add(new StructProperty("InterpLookupPoint", false,
                    new NameProperty("None", "GroupName"), new FloatProperty(time, "Time")));

                EInterpCurveMode interpMode = GetInterpCurveMode(key.Interpolation, Export.Game);
                Vector3 positionTangent = GetContinuousTangent(generatedKeys, i, static key => key.Location);
                Vector3 rotationTangent = GetContinuousTangent(generatedKeys, rotations, i);
                var posPoint = new InterpCurvePoint<Vector3>(time, key.Location, positionTangent, positionTangent, interpMode);
                var eulerPoint = new InterpCurvePoint<Vector3>(time, rotations[i], rotationTangent, rotationTangent, interpMode);
                posPoints.Add(posPoint.ToStructProperty(Export.Game));
                eulerPoints.Add(eulerPoint.ToStructProperty(Export.Game));
            }

            Export.WriteProperties(props);
            LoadTrack();
        }

        private static List<Vector3> UnwrapRotations(IReadOnlyList<GeneratedCameraKey> keys)
        {
            var rotations = new List<Vector3>(keys.Count);
            if (keys.Count == 0)
            {
                return rotations;
            }

            rotations.Add(keys[0].Rotation);
            for (int i = 1; i < keys.Count; i++)
            {
                Vector3 previous = rotations[i - 1];
                Vector3 current = keys[i].Rotation;
                rotations.Add(new Vector3(
                    UnwrapAngle(previous.X, current.X),
                    UnwrapAngle(previous.Y, current.Y),
                    UnwrapAngle(previous.Z, current.Z)));
            }

            return rotations;
        }

        private static float UnwrapAngle(float previous, float current)
        {
            while (current - previous > 180f)
            {
                current -= 360f;
            }

            while (current - previous < -180f)
            {
                current += 360f;
            }

            return current;
        }

        private static Vector3 GetContinuousTangent(IReadOnlyList<GeneratedCameraKey> keys, int index,
            Func<GeneratedCameraKey, Vector3> getValue)
        {
            if (keys.Count < 2 || keys[index].Interpolation is CameraKeyInterpolation.Constant or CameraKeyInterpolation.Linear)
            {
                return Vector3.Zero;
            }

            int previousIndex = Math.Max(0, index - 1);
            int nextIndex = Math.Min(keys.Count - 1, index + 1);
            float timeDelta = keys[nextIndex].TimeOffset - keys[previousIndex].TimeOffset;
            return timeDelta > float.Epsilon
                ? (getValue(keys[nextIndex]) - getValue(keys[previousIndex])) / timeDelta
                : Vector3.Zero;
        }

        private static Vector3 GetContinuousTangent(IReadOnlyList<GeneratedCameraKey> keys, IReadOnlyList<Vector3> values, int index)
        {
            if (keys.Count < 2 || keys[index].Interpolation is CameraKeyInterpolation.Constant or CameraKeyInterpolation.Linear)
            {
                return Vector3.Zero;
            }

            int previousIndex = Math.Max(0, index - 1);
            int nextIndex = Math.Min(keys.Count - 1, index + 1);
            float timeDelta = keys[nextIndex].TimeOffset - keys[previousIndex].TimeOffset;
            return timeDelta > float.Epsilon
                ? (values[nextIndex] - values[previousIndex]) / timeDelta
                : Vector3.Zero;
        }

        private static EInterpCurveMode GetInterpCurveMode(CameraKeyInterpolation interpolation, MEGame game) =>
            interpolation switch
            {
                CameraKeyInterpolation.Constant => EInterpCurveMode.CIM_Constant,
                CameraKeyInterpolation.Linear => EInterpCurveMode.CIM_Linear,
                CameraKeyInterpolation.Smooth => EInterpCurveMode.CIM_CurveUser,
                CameraKeyInterpolation.SmoothClamped => EInterpCurveMode.CIM_CurveUser,
                _ => EInterpCurveMode.CIM_Linear
            };

        public override void InsertKey(float time)
        {
            if (!float.IsFinite(time)) return;
            var lookupElement = GenerateDefaultStruct(Export.Game, "Points", "InterpLookupTrack");
            var posElement = GenerateDefaultStruct(Export.Game, "Points", "InterpCurveVector");
            var eulerElement = GenerateDefaultStruct(Export.Game, "Points", "InterpCurveVector");
            if (lookupElement is null || posElement is null || eulerElement is null) return;

            var props = Export.GetProperties();
            var lookupTrack = props.GetProp<StructProperty>("LookupTrack");
            if (lookupTrack == null)
            {
                lookupTrack = new StructProperty("InterpLookupTrack", new PropertyCollection(), "LookupTrack");
                props.Add(lookupTrack);
            }
            var lookupPoints = lookupTrack.GetProp<ArrayProperty<StructProperty>>("Points");
            if (lookupPoints == null)
            {
                lookupPoints = new ArrayProperty<StructProperty>("Points");
                lookupTrack.Properties.Add(lookupPoints);
            }

            SetOrAddFloat(lookupElement, "Time", time);
            int index = FindSortedInsertionIndex(lookupPoints, time, "Time");
            lookupPoints.Insert(index, lookupElement);

            var posTrack = props.GetProp<StructProperty>("PosTrack");
            if (posTrack == null)
            {
                posTrack = new StructProperty("InterpCurveVector", new PropertyCollection(), "PosTrack");
                props.Add(posTrack);
            }
            var posPoints = posTrack.GetProp<ArrayProperty<StructProperty>>("Points");
            if (posPoints == null)
            {
                posPoints = new ArrayProperty<StructProperty>("Points");
                posTrack.Properties.Add(posPoints);
            }
            SetOrAddFloat(posElement, "InVal", time);
            posPoints.Insert(Math.Min(index, posPoints.Count), posElement);

            var eulerTrack = props.GetProp<StructProperty>("EulerTrack");
            if (eulerTrack == null)
            {
                eulerTrack = new StructProperty("InterpCurveVector", new PropertyCollection(), "EulerTrack");
                props.Add(eulerTrack);
            }
            var eulerPoints = eulerTrack.GetProp<ArrayProperty<StructProperty>>("Points");
            if (eulerPoints == null)
            {
                eulerPoints = new ArrayProperty<StructProperty>("Points");
                eulerTrack.Properties.Add(eulerPoints);
            }
            SetOrAddFloat(eulerElement, "InVal", time);
            eulerPoints.Insert(Math.Min(index, eulerPoints.Count), eulerElement);

            Export.WriteProperties(props);
            LoadTrack();
        }
    }
    public class InterpTrackVisibility : InterpTrack
    {
        public InterpTrackVisibility(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("VisibilityTrack");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "Time"), index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("VisibilityTrack", keyIndex, newTime, "Time");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("VisibilityTrack", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("VisibilityTrack", time, "Time", Export.ClassName);
    }
    public class InterpTrackToggle : InterpTrack
    {
        public InterpTrackToggle(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("ToggleTrack");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "Time"), index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("ToggleTrack", keyIndex, newTime, "Time");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("ToggleTrack", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("ToggleTrack", time, "Time", Export.ClassName);
    }
    public class InterpTrackWwiseEvent : InterpTrack
    {
        public InterpTrackWwiseEvent(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("WwiseEvents");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "Time"), index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("WwiseEvents", keyIndex, newTime, "Time");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("WwiseEvents", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("WwiseEvents", time, "Time", Export.ClassName);
    }
    public class InterpTrackDirector : InterpTrack
    {
        public InterpTrackDirector(ExportEntry export) : base(export)
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("CutTrack");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    string targetCamGroup = trackKey.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced;
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "Time"), targetCamGroup, index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }

        public override void UpdateKeyTime(int keyIndex, float newTime) =>
            UpdateTimeInArray("CutTrack", keyIndex, newTime, "Time");

        public override void DeleteKey(int keyIndex) =>
            DeleteKeyFromArray("CutTrack", keyIndex);

        public override void InsertKey(float time) =>
            InsertKeyInArray("CutTrack", time, "Time", Export.ClassName);

        public void ReplaceCuts(IReadOnlyList<MulticamDirectorKey> cuts)
        {
            PropertyInfo cutTrackInfo = GlobalUnrealObjectInfo.GetPropertyInfo(Export.Game, "CutTrack", "InterpTrackDirector");
            if (cutTrackInfo is null) return;
            var cutTrack = new ArrayProperty<StructProperty>("CutTrack");
            foreach (MulticamDirectorKey cut in cuts.OrderBy(cut => cut.TimeOffset))
            {
                PropertyCollection properties = GlobalUnrealObjectInfo.getDefaultStructValue(Export.Game,
                    cutTrackInfo.Reference, true, Export.FileRef);
                properties.AddOrReplaceProp(new NameProperty(cut.GroupName, "TargetCamGroup"));
                properties.AddOrReplaceProp(new FloatProperty(cut.TimeOffset, "Time"));
                cutTrack.Add(new StructProperty(cutTrackInfo.Reference, properties,
                    isImmutable: GlobalUnrealObjectInfo.IsImmutable(cutTrackInfo.Reference, Export.Game)));
            }

            Export.WriteProperty(cutTrack);
            LoadTrack();
        }
    }

    public class BioEvtSysTrackDOF : BioInterpTrack
    {
        public BioEvtSysTrackDOF(ExportEntry export) : base(export, "m_aDOFData")
        {
        }
    }

    public class BioEvtSysTrackSubtitles : BioInterpTrack
    {
        public BioEvtSysTrackSubtitles(ExportEntry export) : base(export, "m_aSubtitleData")
        {
        }

        public override void LoadTrack()
        {
            var props = Export.GetProperties();
            var trackKeys = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys");
            var subtitleData = props.GetProp<ArrayProperty<StructProperty>>("m_aSubtitleData");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int keyindex = 0;
                foreach (var trackKey in trackKeys)
                {
                    string tooltip = null;
                    if (subtitleData != null && keyindex < subtitleData.Count
                        && subtitleData[keyindex].GetProp<IntProperty>("nStrRefID") is { } strRefProp)
                    {
                        tooltip = TLKManagerWPF.GlobalFindStrRefbyID(strRefProp.Value, Export.FileRef);
                    }
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "fTime"), tooltip, index: keyindex, parentTrack: this));
                    keyindex++;
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }
    }

    public partial class BioEvtSysTrackGesture : SFXGameActorInterpTrack
    {
        public BioEvtSysTrackGesture(ExportEntry export) : base(export, "m_aGestures")
        {
        }

        public override void LoadTrack()
        {
            var trackKeys = Export.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
            if (trackKeys != null)
            {
                var keys = new List<Key>(trackKeys.Count);
                int i = 0;
                foreach (var trackKey in trackKeys)
                {
                    keys.Add(new Key(GetFloatOrDefault(trackKey, "fTime"), index: i++, parentTrack: this));
                }
                Keys.ReplaceAll(keys);
            }
            else
            {
                Keys.ClearEx();
            }
        }
    }
}
