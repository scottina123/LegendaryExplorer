using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore.Gammtek;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorer.Tools.PlotEditor.Dialogs;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;

namespace LegendaryExplorer.Tools.PlotEditor
{
	/// <summary>
	///   Interaction logic for StateEventMapView.xaml
	/// </summary>
	public partial class StateEventMapView : NotifyPropertyChangedControlBase
    {
		public StateEventMapView()
		{
            _showReferencesPane = Settings.PlotEditor_ShowReferencesPane;
			InitializeComponent();
            SetFromStateEventMap(new BioStateEventMap());
            UpdateReferencesPaneLayout();
            UpdateReferencesPresentation();
        }
        private KeyValuePair<int, BioStateEvent> _selectedStateEvent;
        private BioStateEventElement _selectedStateEventElement;
        private BioStateEventElement _subscribedElement;
        private bool _propagatingChanges;
        private ObservableCollection<KeyValuePair<int, BioStateEvent>> _stateEvents;
        private ObservableCollectionExtended<KeyValuePair<int, BioStateEvent>> _visibleStateEvents = new();
        private string _stateEventSearchText;
        private bool _searchStateEventIds = true;
        private bool _searchPlotBools = true;
        private bool _searchPlotInts = true;
        private bool _searchPlotFloats = true;
        private bool _searchPlotNames = true;
        private bool _isUpdatingStateEventLabelTextBox;
        private bool _hasUserStateEventLabel;
        private string _selectedStateEventLabelWatermark = "Add semantic label...";
        private string _selectedStateEventLabelToolTip;
        private MEGame _plotPathCacheGame = MEGame.Unknown;
        private readonly Dictionary<(PlotElementType Type, int Id), string> _plotBasePathCache = new();
        private IMEPackage _package;

        private enum PlotReferenceScope
        {
            StateEvent,
            Element
        }

        private bool _isParentClosing;
        private bool _showReferencesPane;
        private double _referencesPaneWidth = 300;
        private int _referencesLoadVersion;
        private bool _isLoadingReferences;
        private bool _isReferencesDbMissingOrOutdated;
        private string _referencesLoadError;
        private MEGame _referencesTargetGame = MEGame.LE3;
        private PlotReferencesSnapshot _referencesSnapshot;
        private PlotReferenceScope _activeReferenceScope = PlotReferenceScope.StateEvent;
        private IReadOnlyList<PlotReferenceItem> _stateEventReferences = Array.Empty<PlotReferenceItem>();
        private IReadOnlyList<PlotReferenceItem> _elementReferences = Array.Empty<PlotReferenceItem>();
        private string _referencesFilterText = string.Empty;
        private PlotReferenceItem _selectedPlotReference;

        public string ReferenceScopeGroupName { get; } = $"StateEventRefScope_{Guid.NewGuid():N}";
        public ObservableCollectionExtended<PlotReferenceItem> FilteredPlotReferences { get; } = new();

        public bool ShowReferencesPane
        {
            get => _showReferencesPane;
            set
            {
                if (SetProperty(ref _showReferencesPane, value))
                {
                    if (IsLoaded)
                    {
                        Settings.PlotEditor_ShowReferencesPane = value;
                        Settings.Save();
                    }
                    UpdateReferencesPaneLayout();
                    if (value && !_isLoadingReferences)
                    {
                        EnsureReferencesLoadedForCurrentPackage(forceReload: false);
                    }
                }
            }
        }

        public bool IsStateEventScopeSelected
        {
            get => _activeReferenceScope == PlotReferenceScope.StateEvent;
            set
            {
                if (value && _activeReferenceScope != PlotReferenceScope.StateEvent)
                {
                    SetActiveReferenceScope(PlotReferenceScope.StateEvent);
                }
            }
        }

        public bool IsElementScopeSelected
        {
            get => _activeReferenceScope == PlotReferenceScope.Element;
            set
            {
                if (value && _activeReferenceScope != PlotReferenceScope.Element)
                {
                    SetActiveReferenceScope(PlotReferenceScope.Element);
                }
            }
        }

        public string ReferencesFilterText
        {
            get => _referencesFilterText;
            set
            {
                if (SetProperty(ref _referencesFilterText, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(HasReferencesFilterText));
                    ApplyReferencesFilter();
                }
            }
        }

        public bool HasReferencesFilterText => !string.IsNullOrWhiteSpace(ReferencesFilterText);

        public PlotReferenceItem SelectedPlotReference
        {
            get => _selectedPlotReference;
            set
            {
                if (SetProperty(ref _selectedPlotReference, value))
                {
                    OnPropertyChanged(nameof(HasSelectedPlotReference));
                    OnPropertyChanged(nameof(CanOpenSelectedReferenceInPackageEditor));
                }
            }
        }

        public bool HasSelectedPlotReference => SelectedPlotReference != null;

        public bool CanOpenSelectedReferenceInPackageEditor => SelectedPlotReference is { CanOpenInPackageEditor: true };

        public bool HasVisibleReferences => FilteredPlotReferences.Count > 0;

        public bool CanRefreshReferences => !_isLoadingReferences;

        private string _referencesToggleText = "References";
        public string ReferencesToggleText
        {
            get => _referencesToggleText;
            set => SetProperty(ref _referencesToggleText, value);
        }

        private string _referencesHeaderText = "References";
        public string ReferencesHeaderText
        {
            get => _referencesHeaderText;
            set => SetProperty(ref _referencesHeaderText, value);
        }

        private string _referencesHeaderToolTip = "Shows everywhere the selected state event or plot element is referenced in the Asset Database";
        public string ReferencesHeaderToolTip
        {
            get => _referencesHeaderToolTip;
            set => SetProperty(ref _referencesHeaderToolTip, value);
        }

        private string _stateEventScopeLabel = "State Event";
        public string StateEventScopeLabel
        {
            get => _stateEventScopeLabel;
            set => SetProperty(ref _stateEventScopeLabel, value);
        }

        private string _stateEventScopeToolTip = "Show Asset Database references to the selected state event";
        public string StateEventScopeToolTip
        {
            get => _stateEventScopeToolTip;
            set => SetProperty(ref _stateEventScopeToolTip, value);
        }

        private string _elementScopeLabel = "Element";
        public string ElementScopeLabel
        {
            get => _elementScopeLabel;
            set => SetProperty(ref _elementScopeLabel, value);
        }

        private string _elementScopeToolTip = "Show Asset Database references to the selected plot element";
        public string ElementScopeToolTip
        {
            get => _elementScopeToolTip;
            set => SetProperty(ref _elementScopeToolTip, value);
        }

        private string _referencesStatusMessage;
        public string ReferencesStatusMessage
        {
            get => _referencesStatusMessage;
            set
            {
                if (SetProperty(ref _referencesStatusMessage, value))
                {
                    OnPropertyChanged(nameof(HasReferencesStatusMessage));
                    OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                }
            }
        }

        public bool HasReferencesStatusMessage => !string.IsNullOrEmpty(ReferencesStatusMessage);

        public bool ShowOpenAssetDatabaseAction => _isReferencesDbMissingOrOutdated && HasReferencesStatusMessage;

        private string _referencesFooterText = "Asset Database";
        public string ReferencesFooterText
        {
            get => _referencesFooterText;
            set => SetProperty(ref _referencesFooterText, value);
        }

        public bool HasSelectedStateEvent => SelectedStateEvent.Value != null;

        public bool HasUserStateEventLabel
        {
            get => _hasUserStateEventLabel;
            set => SetProperty(ref _hasUserStateEventLabel, value);
        }

        public string SelectedStateEventLabelWatermark
        {
            get => _selectedStateEventLabelWatermark;
            set => SetProperty(ref _selectedStateEventLabelWatermark, value);
        }

        public string SelectedStateEventLabelToolTip
        {
            get => _selectedStateEventLabelToolTip;
            set => SetProperty(ref _selectedStateEventLabelToolTip, value);
        }

        public bool CanAddStateEventElement => StateEvents != null && SelectedStateEvent.Value != null;

        public bool CanRemoveStateEvent => StateEvents != null && SelectedStateEvent.Value != null;

        public bool CanRemoveStateEventElement
        {
            get
            {
                if (StateEvents == null || SelectedStateEvent.Value == null)
                {
                    return false;
                }

                return SelectedStateEventElement != null;
            }
        }

        public KeyValuePair<int, BioStateEvent> SelectedStateEvent
        {
            get => _selectedStateEvent;
            set
            {
                CommitPendingStateEventLabelEdit();
                if (_selectedStateEvent.Value != value.Value)
                {
                    StateEventElementSearchBox?.Clear();
                }
                SetProperty(ref _selectedStateEvent, value);
                SyncSelectedStateEventLabel();
                OnPropertyChanged(nameof(HasSelectedStateEvent));
                OnPropertyChanged(nameof(CanAddStateEventElement));
                OnPropertyChanged(nameof(CanRemoveStateEvent));
                OnPropertyChanged(nameof(CanRemoveStateEventElement));
                RefreshReferences();
            }
        }

        public BioStateEventElement SelectedStateEventElement
        {
            get => _selectedStateEventElement;
            set
            {
                if (_subscribedElement != null)
                {
                    _subscribedElement.PropertyChanged -= SelectedElement_PropertyChanged;
                }
                SetProperty(ref _selectedStateEventElement, value);
                _subscribedElement = value;
                if (_subscribedElement != null)
                {
                    _subscribedElement.PropertyChanged += SelectedElement_PropertyChanged;
                }
                OnPropertyChanged(nameof(CanRemoveStateEventElement));
                RefreshReferences();
            }
        }

        public ObservableCollection<KeyValuePair<int, BioStateEvent>> StateEvents
        {
            get => _stateEvents;
            set
            {
                SetProperty(ref _stateEvents, value);
                ApplyStateEventSearchFilter();
            }
        }

        public bool SearchStateEventIds
        {
            get => _searchStateEventIds;
            set
            {
                SetProperty(ref _searchStateEventIds, value);
                ApplyStateEventSearchFilter();
            }
        }

        public bool SearchPlotBools
        {
            get => _searchPlotBools;
            set
            {
                SetProperty(ref _searchPlotBools, value);
                ApplyStateEventSearchFilter();
            }
        }

        public bool SearchPlotInts
        {
            get => _searchPlotInts;
            set
            {
                SetProperty(ref _searchPlotInts, value);
                ApplyStateEventSearchFilter();
            }
        }

        public bool SearchPlotFloats
        {
            get => _searchPlotFloats;
            set
            {
                SetProperty(ref _searchPlotFloats, value);
                ApplyStateEventSearchFilter();
            }
        }

        public bool SearchPlotNames
        {
            get => _searchPlotNames;
            set
            {
                SetProperty(ref _searchPlotNames, value);
                ApplyStateEventSearchFilter();
            }
        }

        public ObservableCollection<KeyValuePair<int, BioStateEvent>> VisibleStateEvents
        {
            get => _visibleStateEvents;
            set
            {
                if (value is ObservableCollectionExtended<KeyValuePair<int, BioStateEvent>> extended)
                {
                    SetProperty(ref _visibleStateEvents, extended);
                }
                else
                {
                    _visibleStateEvents.ReplaceAll(value ?? Enumerable.Empty<KeyValuePair<int, BioStateEvent>>());
                    OnPropertyChanged();
                }
            }
        }

        public string StateEventSearchText
        {
            get => _stateEventSearchText;
            set
            {
                SetProperty(ref _stateEventSearchText, value);
                ApplyStateEventSearchFilter();
            }
        }

        public void AddStateEvent()
        {
            if (StateEvents == null)
            {
                StateEvents = InitCollection<KeyValuePair<int, BioStateEvent>>();
            }

            int maxId = GetMaxStateEventId();
            var dlg = new NewObjectDialog
            {
                ContentText = "New state event",
                ObjectId = maxId < int.MaxValue ? maxId + 1 : int.MaxValue
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0)
            {
                return;
            }

            if (StateEvents.Any(pair => pair.Key == dlg.ObjectId))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), $"State event #{dlg.ObjectId} already exists.", "Plot Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AddStateEvent(dlg.ObjectId);
        }

        public void AddStateEvent(int id, BioStateEvent stateEvent = null)
        {
            if (StateEvents == null)
            {
                StateEvents = InitCollection<KeyValuePair<int, BioStateEvent>>();
            }

            if (StateEvents.Any(pair => pair.Key == id))
            {
                return;
            }

            var stateEventPair = PrepareStateEventPair(id, stateEvent);

            StateEvents.Add(stateEventPair);

            ApplyStateEventSearchFilter();

            SelectedStateEvent = stateEventPair;
        }

        private KeyValuePair<int, BioStateEvent> PrepareStateEventPair(int id, BioStateEvent stateEvent)
        {
            if (stateEvent == null)
            {
                stateEvent = new BioStateEvent(InitCollection<BioStateEventElement>());
            }

            if (stateEvent.Elements is not ObservableCollection<BioStateEventElement>)
            {
                stateEvent.Elements = InitCollection(stateEvent.Elements ?? Enumerable.Empty<BioStateEventElement>());
            }

            foreach (var substate in stateEvent.Elements.OfType<BioStateEventElementSubstate>())
            {
                if (substate.SiblingIndices is not ObservableCollection<int>)
                {
                    substate.SiblingIndices = InitCollection(substate.SiblingIndices ?? Enumerable.Empty<int>());
                }
            }

            if (package != null)
            {
                stateEvent.PlotPath = PlotDatabases.FindPlotTransitionPathByID(id, package.Game);
            }

            return new KeyValuePair<int, BioStateEvent>(id, stateEvent);
        }

        public void AddStateEventElement(BioStateEventElementType elementType)
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            StateEventElementSearchBox.Clear();
            switch (elementType)
            {
                case BioStateEventElementType.Bool:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementBool());

                        break;
                    }
                case BioStateEventElementType.Consequence:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementConsequence());

                        break;
                    }
                case BioStateEventElementType.Float:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementFloat());

                        break;
                    }
                case BioStateEventElementType.Function:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementFunction());

                        break;
                    }
                case BioStateEventElementType.Int:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementInt());

                        break;
                    }
                case BioStateEventElementType.LocalBool:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalBool());

                        break;
                    }
                case BioStateEventElementType.LocalFloat:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalFloat());

                        break;
                    }
                case BioStateEventElementType.LocalInt:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalInt());

                        break;
                    }
                case BioStateEventElementType.Substate:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementSubstate(siblingIndices: InitCollection<int>()));

                        break;
                    }
            }
        }

        public void AddMultipleStateEventElements(BioStateEventElementType elementType)
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            var dlg = new AddMultipleStateEventElementsDialog
            {
                ContentText = $"Add multiple {elementType} elements",
                StartingValue = 0,
                Count = 1
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.Count <= 0)
            {
                return;
            }

            int startValue = dlg.StartingValue;
            int count = dlg.Count;
            if ((long)startValue + count - 1 > int.MaxValue)
            {
                ThemedMessageBox.Show(Window.GetWindow(this), "The specified starting value and count exceed the maximum 32-bit integer value.", "Plot Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            StateEventElementSearchBox.Clear();

            for (int i = 0; i < count; i++)
            {
                int value = startValue + i;
                switch (elementType)
                {
                    case BioStateEventElementType.Bool:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementBool(globalBool: value));
                        break;
                    case BioStateEventElementType.Consequence:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementConsequence(consequence: value));
                        break;
                    case BioStateEventElementType.Float:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementFloat(globalFloat: value));
                        break;
                    case BioStateEventElementType.Function:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementFunction(parameter: value));
                        break;
                    case BioStateEventElementType.Int:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementInt(globalInt: value));
                        break;
                    case BioStateEventElementType.LocalBool:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalBool());
                        break;
                    case BioStateEventElementType.LocalFloat:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalFloat());
                        break;
                    case BioStateEventElementType.LocalInt:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalInt(newValue: value));
                        break;
                    case BioStateEventElementType.Substate:
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementSubstate(globalBool: value, siblingIndices: InitCollection<int>()));
                        break;
                }
            }
        }

        public void AddSubstateSiblingIndex()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null || SelectedStateEventElement == null)
            {
                return;
            }

            var selectedSubstate = SelectedStateEventElement as BioStateEventElementSubstate;

            if (selectedSubstate == null)
            {
                return;
            }

            if (!(selectedSubstate.SiblingIndices is ObservableCollection<int>))
            {
                selectedSubstate.SiblingIndices = InitCollection(selectedSubstate.SiblingIndices);
            }

            var dlg = new NewObjectDialog
            {
                ContentText = "New substate sibling index",
                ObjectId = 0
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0)
            {
                return;
            }

            selectedSubstate.SiblingIndices.Add(dlg.ObjectId);
        }

        public void CopyStateEvent()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            int maxId = GetMaxStateEventId();
            var dlg = new CopyObjectDialog
            {
                ContentText = $"Copy state event #{SelectedStateEvent.Key}",
                ObjectId = maxId < int.MaxValue ? maxId + 1 : SelectedStateEvent.Key
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0)
            {
                return;
            }

            if (StateEvents.Any(pair => pair.Key == dlg.ObjectId))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), $"State event #{dlg.ObjectId} already exists.", "Plot Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AddStateEvent(dlg.ObjectId, new BioStateEvent(SelectedStateEvent.Value));
        }

        public void CloneStateEvent()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            int maxId = GetMaxStateEventId();
            if (maxId >= int.MaxValue)
            {
                ThemedMessageBox.Show(Window.GetWindow(this), "Cannot clone state event: maximum ID reached.", "Plot Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var newId = maxId + 1;
            AddStateEvent(newId, new BioStateEvent(SelectedStateEvent.Value));
        }

        public void CloneMultipleStateEvents()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            int maxStateEventId = GetMaxStateEventId();

            var dlg = new AddMultipleStateEventElementsDialog
            {
                Title = "Clone Multiple State Events",
                HeaderText = "Specify the first state event ID and number of clones.",
                ContentText = $"Clone state event #{SelectedStateEvent.Key} and increment its plot properties",
                StartingValue = maxStateEventId < int.MaxValue ? maxStateEventId + 1 : int.MaxValue,
                Count = 1
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.Count <= 0 || dlg.StartingValue < 0)
            {
                return;
            }

            long lastId = (long)dlg.StartingValue + dlg.Count - 1;
            if (lastId > int.MaxValue)
            {
                ThemedMessageBox.Show(Window.GetWindow(this), "The requested clone ID range exceeds the maximum 32-bit integer value.", "Clone Multiple State Events", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            HashSet<int> existingIds = StateEvents.Select(pair => pair.Key).ToHashSet();
            if (Enumerable.Range(dlg.StartingValue, dlg.Count).Any(existingIds.Contains))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), "One or more state event IDs in the requested range already exist.", "Clone Multiple State Events", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            BioStateEvent sourceStateEvent = SelectedStateEvent.Value;
            var clones = new List<KeyValuePair<int, BioStateEvent>>(dlg.Count);
            try
            {
                for (int i = 0; i < dlg.Count; i++)
                {
                    var clone = new BioStateEvent(sourceStateEvent);
                    IncrementStateEventProperties(clone, i + 1);
                    clones.Add(PrepareStateEventPair(dlg.StartingValue + i, clone));
                }
            }
            catch (OverflowException)
            {
                ThemedMessageBox.Show(Window.GetWindow(this), "Incrementing plot properties overflowed the 32-bit integer range.", "Clone Multiple State Events", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            foreach (KeyValuePair<int, BioStateEvent> clonePair in clones)
            {
                StateEvents.Add(clonePair);
            }

            ApplyStateEventSearchFilter();
            if (clones.Count > 0)
            {
                SelectedStateEvent = clones[^1];
            }
        }

        private static void IncrementStateEventProperties(BioStateEvent stateEvent, int increment)
        {
            foreach (BioStateEventElement element in stateEvent.Elements)
            {
                switch (element)
                {
                    case BioStateEventElementBool boolElement:
                        boolElement.GlobalBool = checked(boolElement.GlobalBool + increment);
                        break;
                    case BioStateEventElementConsequence consequenceElement:
                        consequenceElement.Consequence = checked(consequenceElement.Consequence + increment);
                        break;
                    case BioStateEventElementFloat floatElement:
                        floatElement.GlobalFloat = checked(floatElement.GlobalFloat + increment);
                        break;
                    case BioStateEventElementFunction functionElement:
                        functionElement.Parameter = checked(functionElement.Parameter + increment);
                        break;
                    case BioStateEventElementInt intElement:
                        intElement.GlobalInt = checked(intElement.GlobalInt + increment);
                        break;
                    case BioStateEventElementLocalInt localIntElement:
                        localIntElement.NewValue = checked(localIntElement.NewValue + increment);
                        break;
                    case BioStateEventElementSubstate substateElement:
                        substateElement.GlobalBool = checked(substateElement.GlobalBool + increment);
                        break;
                }
            }
        }

        public void CopyStateEventElement()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null || SelectedStateEventElement == null)
            {
                return;
            }

            var elementType = SelectedStateEventElement.ElementType;

            switch (elementType)
            {
                case BioStateEventElementType.Bool:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementBool(SelectedStateEventElement as BioStateEventElementBool));

                        break;
                    }
                case BioStateEventElementType.Consequence:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementConsequence(SelectedStateEventElement as BioStateEventElementConsequence));

                        break;
                    }
                case BioStateEventElementType.Float:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementFloat(SelectedStateEventElement as BioStateEventElementFloat));

                        break;
                    }
                case BioStateEventElementType.Function:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementFunction(SelectedStateEventElement as BioStateEventElementFunction));

                        break;
                    }
                case BioStateEventElementType.Int:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementInt(SelectedStateEventElement as BioStateEventElementInt));

                        break;
                    }
                case BioStateEventElementType.LocalBool:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalBool(SelectedStateEventElement as BioStateEventElementLocalBool));

                        break;
                    }
                case BioStateEventElementType.LocalFloat:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalFloat(SelectedStateEventElement as BioStateEventElementLocalFloat));

                        break;
                    }
                case BioStateEventElementType.LocalInt:
                    {
                        SelectedStateEvent.Value.Elements.Add(new BioStateEventElementLocalInt(SelectedStateEventElement as BioStateEventElementLocalInt));

                        break;
                    }
                case BioStateEventElementType.Substate:
                    {
                        var copiedSubstate = new BioStateEventElementSubstate(SelectedStateEventElement as BioStateEventElementSubstate);
                        copiedSubstate.SiblingIndices = InitCollection(copiedSubstate.SiblingIndices);
                        SelectedStateEvent.Value.Elements.Add(copiedSubstate);

                        break;
                    }
            }
        }

        public static bool TryFindStateEventMap(IMEPackage pcc, out ExportEntry export, string objectName="StateTransitionMap")
        {
            // ME1 has 2 BioStateEventMaps. We generally want the one called StateTransitionMap, but there is an optional
            // parameter for other ones, such as ConsequenceMap.

            // BioConsequenceMaps have the same format as BioStateEventMaps
            string[] stateEventClasses = { "BioStateEventMap", "BioConsequenceMap" };
            export = pcc.Exports.FirstOrDefault(exp => stateEventClasses.Contains(exp.ClassName) && exp.ObjectName == objectName);

            return export != null;
        }

        public IMEPackage package
        {
            get => _package;
            private set
            {
                if (SetProperty(ref _package, value))
                {
                    OnPropertyChanged(nameof(MaxNameIndex));
                }
            }
        }

        public int MaxNameIndex => package != null && package.NameCount > 0 ? package.NameCount - 1 : int.MaxValue;

        public void Open(IMEPackage pcc, string objectName = "StateTransitionMap")
        {
            package = pcc;
            if (pcc == null || _plotPathCacheGame != pcc.Game)
            {
                _plotBasePathCache.Clear();
                _plotPathCacheGame = pcc?.Game ?? MEGame.Unknown;
            }

            SelectedStateEventElement = null;
            _selectedStateEvent = default;

            if (pcc == null || !TryFindStateEventMap(pcc, out ExportEntry export, objectName))
            {
                StateEvents = InitCollection<KeyValuePair<int, BioStateEvent>>();
                SelectedStateEvent = default;
                SyncSelectedStateEventLabel();
                if (ShowReferencesPane)
                {
                    EnsureReferencesLoadedForCurrentPackage(forceReload: false);
                }
                return;
            }

            var stateEventMap = BinaryBioStateEventMap.Load(export);
            var orderedEvents = new ObservableCollection<KeyValuePair<int, BioStateEvent>>();
            foreach (var stateEvent in stateEventMap.StateEvents.OrderBy(stateEvent => stateEvent.Key))
            {
                stateEvent.Value.PlotPath = PlotDatabases.FindPlotTransitionPathByID(stateEvent.Key, pcc.Game);
                stateEvent.Value.Elements = InitCollection(stateEvent.Value.Elements);
                foreach (var substate in stateEvent.Value.Elements.OfType<BioStateEventElementSubstate>())
                {
                    substate.SiblingIndices = InitCollection(substate.SiblingIndices);
                }
                orderedEvents.Add(stateEvent);
            }

            StateEvents = orderedEvents;
            SyncSelectedStateEventLabel();
            if (ShowReferencesPane)
            {
                EnsureReferencesLoadedForCurrentPackage(forceReload: false);
            }
        }

        
        public BioStateEventMap ToStateEventMap()
        {
            var stateEventMap = new BioStateEventMap
            {
                StateEvents = StateEvents.ToDictionary(pair => pair.Key, pair => pair.Value)
            };

            return stateEventMap;
        }

        public void ChangeStateEventId()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            var dlg = new ChangeObjectIdDialog
            {
                ContentText = $"Change id of state event #{SelectedStateEvent.Key}",
                ObjectId = SelectedStateEvent.Key
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0 || dlg.ObjectId == SelectedStateEvent.Key)
            {
                return;
            }

            if (StateEvents.Any(pair => pair.Key == dlg.ObjectId))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), $"State event #{dlg.ObjectId} already exists.", "Change Object Id", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var stateEvent = SelectedStateEvent.Value;

            StateEvents.Remove(SelectedStateEvent);

            AddStateEvent(dlg.ObjectId, stateEvent);
        }

        public void RemoveStateEvent()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            int visibleIndex = VisibleStateEvents.IndexOf(SelectedStateEvent);

            if (!StateEvents.Remove(SelectedStateEvent))
            {
                return;
            }

            ApplyStateEventSearchFilter();

            if (VisibleStateEvents.Count > 0)
            {
                int nextIndex = visibleIndex >= 0
                    ? Math.Clamp(visibleIndex - 1, 0, VisibleStateEvents.Count - 1)
                    : 0;
                SelectedStateEvent = VisibleStateEvents[nextIndex];
            }
            else
            {
                SelectedStateEvent = default;
            }
        }

        public void RemoveStateEventElement()
        {
            if (StateEvents == null || SelectedStateEvent.Value == null)
            {
                return;
            }

            var toRemove = StateEventElementsListBox?.SelectedItems.OfType<BioStateEventElement>().ToList() ?? [];
            if (toRemove.Count == 0 && SelectedStateEventElement != null)
            {
                toRemove.Add(SelectedStateEventElement);
            }

            if (toRemove.Count == 0)
            {
                return;
            }

            int index = StateEventElementsListBox?.SelectedIndex ?? -1;

            bool removedAny = false;
            foreach (BioStateEventElement element in toRemove)
            {
                if (SelectedStateEvent.Value.Elements.Remove(element))
                {
                    removedAny = true;
                }
            }

            if (!removedAny)
            {
                return;
            }

            if (StateEventElementsListBox != null)
            {
                StateEventElementsListBox.SelectedIndex = StateEventElementsListBox.HasItems
                    ? Math.Clamp(index - 1, 0, StateEventElementsListBox.Items.Count - 1)
                    : -1;
            }
            else
            {
                SelectedStateEventElement = SelectedStateEvent.Value.Elements.FirstOrDefault();
            }
        }

        public void RemoveSubstateSiblingIndex(int siblingIndex)
        {
            if (StateEvents != null && SelectedStateEvent.Value != null && SelectedStateEventElement != null 
                && SelectedStateEventElement is BioStateEventElementSubstate selectedSubstate 
                && siblingIndex >= 0 
                && siblingIndex < selectedSubstate.SiblingIndices.Count)
            {
                selectedSubstate.SiblingIndices.RemoveAt(siblingIndex);
            }
        }

        public void SelectStateEvent(KeyValuePair<int, BioStateEvent> stateEvent)
        {
            if (stateEvent.Value == null)
            {
                return;
            }

            if (!VisibleStateEvents.Contains(stateEvent) && !string.IsNullOrWhiteSpace(StateEventSearchText))
            {
                StateEventSearchText = string.Empty;
            }

            SelectedStateEvent = stateEvent;
            StateEventMapListBox.ScrollIntoView(SelectedStateEvent);
            StateEventMapListBox.Focus();
        }

        protected void SetListsAsBindable()
        {
            //StateEvents = new ObservableCollection<KeyValuePair<int, BioStateEvent>>(StateEvents);

            foreach (var stateEvent in StateEvents)
            {
                stateEvent.Value.Elements = InitCollection(stateEvent.Value.Elements);

                foreach (var substateStateEventElement in stateEvent.Value.Elements
                    .OfType<BioStateEventElementSubstate>().Select(stateEventElement => stateEventElement))
                {
                    substateStateEventElement.SiblingIndices = InitCollection(substateStateEventElement.SiblingIndices);
                }
            }

            ApplyStateEventSearchFilter();
        }

        
        private static ObservableCollection<T> InitCollection<T>()
        {
            return new ObservableCollection<T>();
        }

        
        private static ObservableCollection<T> InitCollection<T>(IEnumerable<T> collection)
        {
            if (collection == null)
            {
                ThrowHelper.ThrowArgumentNullException(nameof(collection));
            }

            return new ObservableCollection<T>(collection);
        }

        private void SelectedElement_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_propagatingChanges || e == null || string.IsNullOrEmpty(e.PropertyName))
                return;

            if (StateEventElementsListBox != null && StateEventElementsListBox.SelectedItems.Count > 1)
            {
                _propagatingChanges = true;
                try
                {
                    var sourceElement = (BioStateEventElement)sender;
                    var sourceType = sourceElement.GetType();
                    System.Reflection.PropertyInfo propertyInfo = sourceType.GetProperty(e.PropertyName);

                    if (propertyInfo != null && propertyInfo.CanRead && propertyInfo.CanWrite)
                    {
                        Type propType = propertyInfo.PropertyType;
                        if (propType == typeof(int) || propType == typeof(float) || propType == typeof(bool) || propType == typeof(string))
                        {
                            object newValue = propertyInfo.GetValue(sourceElement);

                            foreach (BioStateEventElement element in StateEventElementsListBox.SelectedItems)
                            {
                                if (element != sourceElement && element.GetType() == sourceType)
                                {
                                    propertyInfo.SetValue(element, newValue);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    _propagatingChanges = false;
                }
            }

            if (e.PropertyName is nameof(BioStateEventElementBool.GlobalBool)
                or nameof(BioStateEventElementInt.GlobalInt)
                or nameof(BioStateEventElementFloat.GlobalFloat)
                or nameof(BioStateEventElementConsequence.Consequence))
            {
                RefreshReferences();
            }
        }

        private int GetMaxStateEventId()
        {
            return StateEvents.Any() ? StateEvents.Max(pair => pair.Key) : -1;
        }

        private void ApplyStateEventSearchFilter()
        {
            if (StateEvents == null)
            {
                _visibleStateEvents.ClearEx();
                SelectedStateEvent = default;
                return;
            }

            if (string.IsNullOrWhiteSpace(StateEventSearchText))
            {
                _visibleStateEvents.ReplaceAll(StateEvents);
            }
            else
            {
                string searchText = StateEventSearchText.Trim();
                bool canMatchInt = IsNumericSearch(searchText);
                MEGame game = GetCurrentGame();
                var filtered = new List<KeyValuePair<int, BioStateEvent>>();
                foreach (KeyValuePair<int, BioStateEvent> stateEvent in StateEvents)
                {
                    if (StateEventMatchesSearch(stateEvent, searchText, canMatchInt, game))
                    {
                        filtered.Add(stateEvent);
                    }
                }
                _visibleStateEvents.ReplaceAll(filtered);
            }

            if (SelectedStateEvent.Value != null
                && _visibleStateEvents.Any(stateEvent => stateEvent.Key == SelectedStateEvent.Key && ReferenceEquals(stateEvent.Value, SelectedStateEvent.Value)))
            {
                return;
            }

            SelectedStateEvent = _visibleStateEvents.FirstOrDefault();
        }

        private void StateEventElementSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string searchText = StateEventElementSearchBox.Text.Trim();
            if (searchText.Length == 0)
            {
                StateEventElementsListBox.Items.Filter = null;
            }
            else
            {
                bool canMatchInt = IsNumericSearch(searchText);
                MEGame game = GetCurrentGame();
                StateEventElementsListBox.Items.Filter = item => item is BioStateEventElement el && StateEventElementMatchesSearch(el, searchText, canMatchInt, game, withinEvent: true);
            }

            if (StateEventElementsListBox.SelectedIndex < 0 && StateEventElementsListBox.HasItems)
            {
                StateEventElementsListBox.SelectedIndex = 0;
            }
        }

        private bool StateEventMatchesSearch(KeyValuePair<int, BioStateEvent> stateEventPair, string searchText, bool canMatchInt, MEGame game)
        {
            BioStateEvent stateEvent = stateEventPair.Value;
            if (SearchStateEventIds && canMatchInt && SearchTextMatches(stateEventPair.Key, searchText))
            {
                return true;
            }

            if (SearchPlotNames && (SearchTextMatches(stateEvent?.PlotPath, searchText)
                || PlotNameMatchesSearch(stateEventPair.Key, PlotElementType.Transition, searchText, game)))
            {
                return true;
            }

            if (stateEvent?.Elements == null)
            {
                return false;
            }

            for (int i = 0; i < stateEvent.Elements.Count; i++)
            {
                if (StateEventElementMatchesSearch(stateEvent.Elements[i], searchText, canMatchInt, game))
                {
                    return true;
                }
            }

            return false;
        }

        private bool StateEventElementMatchesSearch(BioStateEventElement element, string searchText, bool canMatchInt, MEGame game, bool withinEvent = false)
        {
            // The element filter is independent of the map's search checkboxes.
            bool PlotMatches(int id, PlotElementType type, bool searchIds) =>
                (canMatchInt && (withinEvent || searchIds) && SearchTextMatches(id, searchText))
                || ((withinEvent || SearchPlotNames) && PlotNameMatchesSearch(id, type, searchText, game));

            bool ValueMatches(object value) => withinEvent && value != null && searchText.Equals(value.ToString(), StringComparison.OrdinalIgnoreCase);

            return element switch
            {
                BioStateEventElementBool b => PlotMatches(b.GlobalBool, PlotElementType.State, SearchPlotBools) || ValueMatches(b.NewState),
                BioStateEventElementInt i => PlotMatches(i.GlobalInt, PlotElementType.Integer, SearchPlotInts) || ValueMatches(i.NewValue),
                BioStateEventElementFloat f => PlotMatches(f.GlobalFloat, PlotElementType.Float, SearchPlotFloats) || ValueMatches(f.NewValue),
                BioStateEventElementConsequence c => PlotMatches(c.Consequence, PlotElementType.Transition, SearchStateEventIds),
                BioStateEventElementSubstate s => PlotMatches(s.GlobalBool, PlotElementType.State, SearchPlotBools)
                    || PlotMatches(s.ParentIndex, PlotElementType.State, SearchPlotBools)
                    || (s.SiblingIndices != null && s.SiblingIndices.Any(id => PlotMatches(id, PlotElementType.State, SearchPlotBools)))
                    || ValueMatches(s.NewState),
                BioStateEventElementLocalBool b => ValueMatches(b.NewValue),
                BioStateEventElementLocalInt i => ValueMatches(i.NewValue),
                BioStateEventElementLocalFloat f => ValueMatches(f.NewValue),
                BioStateEventElementFunction f => ValueMatches(f.Parameter),
                _ => false
            };
        }

        private bool PlotNameMatchesSearch(int id, PlotElementType type, string searchText, MEGame game)
        {
            // A semantic label replaces the displayed path, but both names should still find the plot.
            if (PlotDatabases.TryGetUserPlotLabel(id, type, game, out string label) && SearchTextMatches(label, searchText))
            {
                return true;
            }

            if (_plotPathCacheGame != game)
            {
                _plotBasePathCache.Clear();
                _plotPathCacheGame = game;
            }

            var key = (type, id);
            if (!_plotBasePathCache.TryGetValue(key, out string basePath))
            {
                basePath = PlotDatabases.FindPlotElementFromID(id, type, game)?.Path;
                _plotBasePathCache[key] = basePath;
            }

            return SearchTextMatches(basePath, searchText);
        }

        private static bool IsNumericSearch(string searchText)
        {
            if (string.IsNullOrEmpty(searchText))
            {
                return false;
            }

            int start = searchText[0] == '-' ? 1 : 0;
            if (start == searchText.Length)
            {
                return false;
            }

            for (int i = start; i < searchText.Length; i++)
            {
                if (!char.IsAsciiDigit(searchText[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool SearchTextMatches(string value, string searchText)
        {
            return !string.IsNullOrWhiteSpace(value)
                   && value.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                   && !value.Equals("No Data", StringComparison.OrdinalIgnoreCase);
        }

        private static bool SearchTextMatches(int value, string searchText)
        {
            Span<char> buffer = stackalloc char[16];
            return value.TryFormat(buffer, out int written)
                   && buffer[..written].Contains(searchText, StringComparison.OrdinalIgnoreCase);
        }

        private void SetDialogOwner(Window dialog)
        {
            Window owner = Window.GetWindow(this);
            if (owner != null && owner.IsLoaded)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
        }

        private void SetFromStateEventMap(BioStateEventMap bioStateEventMap)
        {
            if (bioStateEventMap == null)
            {
                return;
            }

            StateEvents = InitCollection(bioStateEventMap.StateEvents);

            SetListsAsBindable();
        }

        private void ChangeStateEventId_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            ChangeStateEventId();
        }

        private void CopyStateEvent_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CopyStateEvent();
        }

        private void CloneStateEvent_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CloneStateEvent();
        }

        private void CloneMultipleStateEvents_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CloneMultipleStateEvents();
        }

        private void RemoveStateEvent_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveStateEvent();
        }

        private void AddStateEvent_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddStateEvent();
        }

        private void CopyStateEventElement_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CopyStateEventElement();
        }

        private void RemoveStateEventElement_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveStateEventElement();
        }

        private void AddStateEventElement_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (NewStateEventElementComboBox.Tag is BioStateEventElementType elementType)
            {
                AddStateEventElement(elementType);
            }
        }

        private void AddMultipleStateEventElements_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (NewStateEventElementComboBox.Tag is BioStateEventElementType elementType)
            {
                AddMultipleStateEventElements(elementType);
            }
        }

        private void AddSubstateSiblingIndex_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddSubstateSiblingIndex();
        }

        private void RemoveSubstateSiblingIndex_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (sender is Button { Tag: int siblingIndex })
            {
                RemoveSubstateSiblingIndex(siblingIndex);
            }
        }

        private void BooleanNewValue_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // The first click only focuses the field. Let the ToggleButton handle the second.
            if (e.ClickCount != 2)
            {
                ((UIElement)sender).Focus();
                e.Handled = true;
            }
        }

        private void PickStateEventPlot_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedStateEventElement == null)
            {
                return;
            }

            string target = (sender as FrameworkElement)?.Tag as string;
            MEGame game = GetCurrentGame();
            Window owner = Window.GetWindow(this);

            switch (target)
            {
                case "Bool" when SelectedStateEventElement is BioStateEventElementBool boolEl:
                {
                    int? currentId = boolEl.GlobalBool >= 0 ? boolEl.GlobalBool : null;
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Bool, out int pickedId, out _, currentId))
                    {
                        boolEl.GlobalBool = pickedId;
                    }
                    break;
                }
                case "Int" when SelectedStateEventElement is BioStateEventElementInt intEl:
                {
                    int? currentId = intEl.GlobalInt >= 0 ? intEl.GlobalInt : null;
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Int, out int pickedId, out _, currentId))
                    {
                        intEl.GlobalInt = pickedId;
                    }
                    break;
                }
                case "Float" when SelectedStateEventElement is BioStateEventElementFloat floatEl:
                {
                    int? currentId = floatEl.GlobalFloat >= 0 ? floatEl.GlobalFloat : null;
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Float, out int pickedId, out _, currentId))
                    {
                        floatEl.GlobalFloat = pickedId;
                    }
                    break;
                }
                case "Consequence" when SelectedStateEventElement is BioStateEventElementConsequence consEl:
                {
                    int? currentId = consEl.Consequence >= 0 ? consEl.Consequence : null;
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Transition, out int pickedId, out _, currentId))
                    {
                        consEl.Consequence = pickedId;
                    }
                    break;
                }
                case "SubstateGlobalBool" when SelectedStateEventElement is BioStateEventElementSubstate subEl:
                {
                    int? currentId = subEl.GlobalBool >= 0 ? subEl.GlobalBool : null;
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Bool, out int pickedId, out _, currentId))
                    {
                        subEl.GlobalBool = pickedId;
                    }
                    break;
                }
                case "SubstateParentIndex" when SelectedStateEventElement is BioStateEventElementSubstate subEl:
                {
                    int? currentId = subEl.ParentIndex >= 0 ? subEl.ParentIndex : null;
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Bool, out int pickedId, out _, currentId))
                    {
                        subEl.ParentIndex = pickedId;
                    }
                    break;
                }
                case "SubstateAddSibling" when SelectedStateEventElement is BioStateEventElementSubstate subEl:
                {
                    if (PlotPickerDialog.TryPickPlot(owner, game, PlotRecordType.Bool, out int pickedId, out _))
                    {
                        if (subEl.SiblingIndices is not ObservableCollection<int>)
                        {
                            subEl.SiblingIndices = InitCollection(subEl.SiblingIndices);
                        }
                        subEl.SiblingIndices.Add(pickedId);
                    }
                    break;
                }
            }
        }

        private MEGame GetCurrentGame() => package?.Game ?? MEGame.LE3;

        private void SyncSelectedStateEventLabel()
        {
            if (StateEventLabelTextBox == null)
            {
                return;
            }

            if (SelectedStateEvent.Value == null)
            {
                _isUpdatingStateEventLabelTextBox = true;
                try
                {
                    StateEventLabelTextBox.Text = string.Empty;
                }
                finally
                {
                    _isUpdatingStateEventLabelTextBox = false;
                }
                HasUserStateEventLabel = false;
                SelectedStateEventLabelWatermark = "Add semantic label...";
                SelectedStateEventLabelToolTip = null;
                return;
            }

            MEGame game = GetCurrentGame();
            int id = SelectedStateEvent.Key;
            bool hasUserLabel = PlotDatabases.TryGetUserTransitionLabel(id, game, out string userLabel);
            string fallbackPath = PlotDatabases.FindPlotTransitionByID(id, game)?.Path;

            _isUpdatingStateEventLabelTextBox = true;
            try
            {
                StateEventLabelTextBox.Text = userLabel ?? string.Empty;
            }
            finally
            {
                _isUpdatingStateEventLabelTextBox = false;
            }

            HasUserStateEventLabel = hasUserLabel;
            SelectedStateEventLabelWatermark = !string.IsNullOrEmpty(fallbackPath)
                ? $"Fallback: {fallbackPath} (type to override)"
                : "Add semantic label...";
            SelectedStateEventLabelToolTip = hasUserLabel
                ? !string.IsNullOrEmpty(fallbackPath)
                    ? $"User semantic label (overrides BioWare / Plot Database: {fallbackPath}) — press Enter to save"
                    : "User semantic label — press Enter to save"
                : !string.IsNullOrEmpty(fallbackPath)
                    ? $"Using BioWare / Plot Database fallback: {fallbackPath} — type a name and press Enter to override"
                    : "Type a semantic label and press Enter to save";
        }

        public void CommitPendingStateEventLabelEdit()
        {
            if (_isUpdatingStateEventLabelTextBox || SelectedStateEvent.Value == null || StateEventLabelTextBox == null)
            {
                return;
            }

            MEGame game = GetCurrentGame();
            int id = SelectedStateEvent.Key;
            string edited = StateEventLabelTextBox.Text?.Trim() ?? string.Empty;
            PlotDatabases.TryGetUserTransitionLabel(id, game, out string current);
            if (!string.Equals(edited, current ?? string.Empty, StringComparison.Ordinal))
            {
                ApplyStateEventLabel(id, edited);
            }
        }

        private void ApplyStateEventLabel(int id, string newLabel)
        {
            MEGame game = GetCurrentGame();
            PlotDatabases.SetUserTransitionLabel(id, game, newLabel, AppDirectories.AppDataFolder);
            string resolvedPath = PlotDatabases.FindPlotTransitionPathByID(id, game);

            if (StateEvents != null)
            {
                foreach (var pair in StateEvents.Where(p => p.Key == id))
                {
                    pair.Value.PlotPath = resolvedPath;
                }
            }

            SyncSelectedStateEventLabel();
        }

        private void SetStateEventLabel_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedStateEvent.Value == null)
            {
                return;
            }

            MEGame game = GetCurrentGame();
            int id = SelectedStateEvent.Key;
            PlotDatabases.TryGetUserTransitionLabel(id, game, out string current);
            string fallback = PlotDatabases.FindPlotTransitionByID(id, game)?.Path;
            string fallbackLine = !string.IsNullOrEmpty(fallback)
                ? $"\nFallback (BioWare / Plot Database): {fallback}"
                : string.Empty;
            string prompt = $"Enter semantic label for state event / transition {id} (leave blank to clear):{fallbackLine}";
            if (PromptDialog.Prompt(Window.GetWindow(this), prompt, "Set Transition Label", current ?? string.Empty, selectText: true) is string label)
            {
                ApplyStateEventLabel(id, label);
            }
        }

        private void ClearStateEventLabel_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedStateEvent.Value == null)
            {
                return;
            }

            ApplyStateEventLabel(SelectedStateEvent.Key, string.Empty);
        }

        private void StateEventLabelTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitPendingStateEventLabelEdit();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                SyncSelectedStateEventLabel();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void StateEventLabelTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitPendingStateEventLabelEdit();
        }

        #region Asset Database References Side Pane

        public void NotifyParentClosing()
        {
            _isParentClosing = true;
            if (_subscribedElement != null)
            {
                _subscribedElement.PropertyChanged -= SelectedElement_PropertyChanged;
                _subscribedElement = null;
            }
            package = null;
        }

        internal void ApplyExternalReferencesUpdate(PlotReferencesLoadResult updatedResult)
        {
            if (updatedResult == null || _isParentClosing)
            {
                return;
            }

            MEGame targetGame = ResolveTargetDatabaseGame();
            if (updatedResult.Game == targetGame && (ShowReferencesPane || _referencesSnapshot != null))
            {
                ApplyReferencesLoadResult(updatedResult);
            }
        }

        internal static bool TryGetElementPlotTarget(
            BioStateEventElement element,
            out PlotRecordType recordType,
            out int plotId,
            out string shortLabel)
        {
            switch (element)
            {
                case BioStateEventElementBool b:
                    recordType = PlotRecordType.Bool;
                    plotId = b.GlobalBool;
                    shortLabel = $"Bool #{b.GlobalBool}";
                    return true;
                case BioStateEventElementSubstate s:
                    recordType = PlotRecordType.Bool;
                    plotId = s.GlobalBool;
                    shortLabel = $"Substate #{s.GlobalBool}";
                    return true;
                case BioStateEventElementInt i:
                    recordType = PlotRecordType.Int;
                    plotId = i.GlobalInt;
                    shortLabel = $"Int #{i.GlobalInt}";
                    return true;
                case BioStateEventElementFloat f:
                    recordType = PlotRecordType.Float;
                    plotId = f.GlobalFloat;
                    shortLabel = $"Float #{f.GlobalFloat}";
                    return true;
                case BioStateEventElementConsequence c:
                    recordType = PlotRecordType.Transition;
                    plotId = c.Consequence;
                    shortLabel = $"Consequence #{c.Consequence}";
                    return true;
                default:
                    recordType = default;
                    plotId = -1;
                    shortLabel = null;
                    return false;
            }
        }

        private void StateEventMapView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible && _showReferencesPane != Settings.PlotEditor_ShowReferencesPane)
            {
                _showReferencesPane = Settings.PlotEditor_ShowReferencesPane;
                OnPropertyChanged(nameof(ShowReferencesPane));
                UpdateReferencesPaneLayout();
                if (_showReferencesPane && !_isLoadingReferences)
                {
                    EnsureReferencesLoadedForCurrentPackage(forceReload: false);
                }
            }
        }

        private void SetActiveReferenceScope(PlotReferenceScope scope)
        {
            if (_activeReferenceScope == scope)
            {
                return;
            }

            _activeReferenceScope = scope;
            OnPropertyChanged(nameof(IsStateEventScopeSelected));
            OnPropertyChanged(nameof(IsElementScopeSelected));
            ApplyReferencesFilter();
        }

        private void UpdateReferencesPaneLayout()
        {
            if (ReferencesPane == null || ReferencesPaneSplitter == null || ReferencesPaneColumn == null || ReferencesSplitterColumn == null)
            {
                return;
            }

            if (ShowReferencesPane)
            {
                ReferencesSplitterColumn.Width = new GridLength(5);
                ReferencesPaneColumn.MinWidth = 220;
                ReferencesPaneColumn.Width = new GridLength(Math.Max(220, _referencesPaneWidth));
                ReferencesPaneSplitter.Visibility = Visibility.Visible;
                ReferencesPane.Visibility = Visibility.Visible;
            }
            else
            {
                if (ReferencesPane.Visibility == Visibility.Visible && ReferencesPaneColumn.ActualWidth >= 220)
                {
                    _referencesPaneWidth = ReferencesPaneColumn.ActualWidth;
                }

                ReferencesPaneSplitter.Visibility = Visibility.Collapsed;
                ReferencesPane.Visibility = Visibility.Collapsed;
                ReferencesSplitterColumn.Width = new GridLength(0);
                ReferencesPaneColumn.MinWidth = 0;
                ReferencesPaneColumn.Width = new GridLength(0);
            }
        }

        private void ReferencesPaneSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            if (ReferencesPaneColumn != null && ReferencesPaneColumn.ActualWidth >= 220)
            {
                _referencesPaneWidth = ReferencesPaneColumn.ActualWidth;
            }
        }

        private MEGame ResolveTargetDatabaseGame()
        {
            if (package != null && package.Game != MEGame.Unknown)
            {
                return package.Game;
            }

            return AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3);
        }

        private async void EnsureReferencesLoadedForCurrentPackage(bool forceReload)
        {
            if (_isParentClosing)
            {
                return;
            }

            MEGame targetGame = ResolveTargetDatabaseGame();
            int loadVersion = ++_referencesLoadVersion;

            if (!forceReload && _referencesSnapshot != null && _referencesSnapshot.Game == targetGame)
            {
                string dbPath = AssetDatabaseWindow.GetDBPath(targetGame);
                DateTime currentWrite = !string.IsNullOrEmpty(dbPath) && File.Exists(dbPath)
                    ? File.GetLastWriteTimeUtc(dbPath)
                    : default;
                if (currentWrite == _referencesSnapshot.DatabaseWriteTimeUtc)
                {
                    _referencesTargetGame = targetGame;
                    RefreshReferences();
                    return;
                }
            }

            _referencesTargetGame = targetGame;
            _isLoadingReferences = true;
            _referencesLoadError = null;
            _isReferencesDbMissingOrOutdated = false;
            OnPropertyChanged(nameof(CanRefreshReferences));
            UpdateReferencesPresentation();

            PlotReferencesLoadResult result;
            try
            {
                result = await PlotReferencesStore.LoadAsync(targetGame, forceReload);
            }
            catch (Exception ex)
            {
                if (_isParentClosing || loadVersion != _referencesLoadVersion)
                {
                    return;
                }
                result = new PlotReferencesLoadResult(targetGame, null, $"Failed to load Asset Database references: {ex.Message}", IsDatabaseMissingOrOutdated: false);
            }

            if (_isParentClosing || loadVersion != _referencesLoadVersion)
            {
                return;
            }

            ApplyReferencesLoadResult(result);
        }

        internal void ApplyReferencesLoadResult(PlotReferencesLoadResult result)
        {
            _isLoadingReferences = false;
            if (result == null)
            {
                _referencesSnapshot = null;
                _referencesLoadError = "Failed to load Asset Database references.";
                _isReferencesDbMissingOrOutdated = false;
            }
            else
            {
                _referencesTargetGame = result.Game;
                _referencesSnapshot = result.Snapshot;
                _referencesLoadError = result.ErrorMessage;
                _isReferencesDbMissingOrOutdated = result.IsDatabaseMissingOrOutdated;
            }

            OnPropertyChanged(nameof(CanRefreshReferences));
            RefreshReferences();
        }

        private void RefreshReferences()
        {
            if (_referencesSnapshot == null || SelectedStateEvent.Value == null)
            {
                _stateEventReferences = Array.Empty<PlotReferenceItem>();
            }
            else
            {
                _stateEventReferences = _referencesSnapshot.GetReferences(PlotRecordType.Transition, SelectedStateEvent.Key);
            }

            if (_referencesSnapshot != null
                && TryGetElementPlotTarget(SelectedStateEventElement, out PlotRecordType elementRecordType, out int elementId, out _))
            {
                _elementReferences = _referencesSnapshot.GetReferences(elementRecordType, elementId);
            }
            else
            {
                _elementReferences = Array.Empty<PlotReferenceItem>();
            }

            ApplyReferencesFilter();
        }

        private IReadOnlyList<PlotReferenceItem> GetActiveReferences() =>
            _activeReferenceScope == PlotReferenceScope.Element ? _elementReferences : _stateEventReferences;

        private void ApplyReferencesFilter()
        {
            IReadOnlyList<PlotReferenceItem> activeList = GetActiveReferences();
            FilteredPlotReferences.ClearEx();
            if (activeList.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(ReferencesFilterText))
                {
                    FilteredPlotReferences.AddRange(activeList);
                }
                else
                {
                    FilteredPlotReferences.AddRange(activeList.Where(r => r.MatchesFilter(ReferencesFilterText)));
                }
            }

            if (SelectedPlotReference != null && !FilteredPlotReferences.Contains(SelectedPlotReference))
            {
                SelectedPlotReference = null;
            }

            OnPropertyChanged(nameof(HasVisibleReferences));
            UpdateReferencesPresentation();
        }

        private void UpdateReferencesPresentation()
        {
            string gameLabel = _referencesTargetGame != MEGame.Unknown ? _referencesTargetGame.ToString() : "Asset";

            // Scope tab labels
            if (SelectedStateEvent.Value != null)
            {
                StateEventScopeLabel = _referencesSnapshot != null
                    ? $"Event #{SelectedStateEvent.Key} ({_stateEventReferences.Count})"
                    : $"Event #{SelectedStateEvent.Key}";
                StateEventScopeToolTip = $"Show {gameLabel} Asset Database references for State Event {SelectedStateEvent.Key}";
            }
            else
            {
                StateEventScopeLabel = "State Event";
                StateEventScopeToolTip = "Select a state event to view its Asset Database references";
            }

            bool hasElementPlotTarget = TryGetElementPlotTarget(SelectedStateEventElement, out _, out _, out string elementShortLabel);
            if (hasElementPlotTarget)
            {
                ElementScopeLabel = _referencesSnapshot != null
                    ? $"{elementShortLabel} ({_elementReferences.Count})"
                    : elementShortLabel;
                ElementScopeToolTip = $"Show {gameLabel} Asset Database references for {elementShortLabel}";
            }
            else if (SelectedStateEventElement != null)
            {
                ElementScopeLabel = SelectedStateEventElement.ElementType.ToString();
                ElementScopeToolTip = $"{SelectedStateEventElement.ElementType} elements are not tracked as global plot elements in the Asset Database";
            }
            else
            {
                ElementScopeLabel = "Element";
                ElementScopeToolTip = "Select a plot element inside the state event to view its Asset Database references";
            }

            if (_isLoadingReferences)
            {
                ReferencesToggleText = "References (...)";
                ReferencesHeaderText = "References";
                ReferencesHeaderToolTip = $"Loading {gameLabel} Asset Database...";
                ReferencesStatusMessage = $"Loading {gameLabel} Asset Database...";
                ReferencesFooterText = $"Loading {gameLabel} Asset DB...";
                OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                return;
            }

            if (!string.IsNullOrEmpty(_referencesLoadError))
            {
                ReferencesToggleText = "References";
                ReferencesHeaderText = "References";
                ReferencesHeaderToolTip = _referencesLoadError;
                ReferencesStatusMessage = _referencesLoadError;
                ReferencesFooterText = $"{gameLabel} Asset DB unavailable";
                OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                return;
            }

            IReadOnlyList<PlotReferenceItem> activeList = GetActiveReferences();
            int totalCount = activeList.Count;
            int visibleCount = FilteredPlotReferences.Count;

            if (_referencesSnapshot != null && (SelectedStateEvent.Value != null || hasElementPlotTarget))
            {
                ReferencesToggleText = $"References ({totalCount})";
            }
            else
            {
                ReferencesToggleText = "References";
            }

            string activeTargetName = _activeReferenceScope == PlotReferenceScope.Element
                ? (hasElementPlotTarget ? elementShortLabel : "Element")
                : (SelectedStateEvent.Value != null ? $"State Event #{SelectedStateEvent.Key}" : "State Event");

            ReferencesHeaderText = _referencesSnapshot != null
                ? (HasReferencesFilterText && visibleCount != totalCount
                    ? $"References ({visibleCount} / {totalCount})"
                    : $"References ({totalCount})")
                : "References";

            ReferencesHeaderToolTip = $"Shows everywhere {activeTargetName} is referenced in the {gameLabel} Asset Database.\nDouble-click or right-click a reference to open it in the relevant tool.";

            if (_referencesSnapshot == null)
            {
                ReferencesStatusMessage = "Expand References to load usages from the Asset Database.";
            }
            else if (_activeReferenceScope == PlotReferenceScope.StateEvent && SelectedStateEvent.Value == null)
            {
                ReferencesStatusMessage = "Select a state event to view its Asset Database references.";
            }
            else if (_activeReferenceScope == PlotReferenceScope.Element && SelectedStateEventElement == null)
            {
                ReferencesStatusMessage = "Select a plot element in this state event to view its Asset Database references.";
            }
            else if (_activeReferenceScope == PlotReferenceScope.Element && !hasElementPlotTarget)
            {
                ReferencesStatusMessage = $"{SelectedStateEventElement.ElementType} elements are not tracked as global plot elements in the Asset Database.";
            }
            else if (totalCount == 0)
            {
                ReferencesStatusMessage = $"No references found in {gameLabel} Asset Database for {activeTargetName}.";
            }
            else if (visibleCount == 0)
            {
                ReferencesStatusMessage = "No references match the current filter.";
            }
            else
            {
                ReferencesStatusMessage = null;
            }

            ReferencesFooterText = totalCount > 0 && activeList.Any(r => r.IsMod)
                ? $"{gameLabel} Asset DB • Mod files in red • Double-click to open"
                : $"{gameLabel} Asset DB • Double-click to open";
            OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
        }

        private void StateEventMapListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject) != null)
            {
                SetActiveReferenceScope(PlotReferenceScope.StateEvent);
            }
        }

        private void StateEventElementsListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject) != null)
            {
                SetActiveReferenceScope(PlotReferenceScope.Element);
            }
        }

        private void ShowStateEventReferences_Click(object sender, RoutedEventArgs e)
        {
            SetActiveReferenceScope(PlotReferenceScope.StateEvent);
            ShowReferencesPane = true;
        }

        private void ShowElementReferences_Click(object sender, RoutedEventArgs e)
        {
            SetActiveReferenceScope(PlotReferenceScope.Element);
            ShowReferencesPane = true;
        }

        private void ReferencesListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            ListBoxItem item = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item != null)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private void ReferencesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            ListBoxItem item = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item?.DataContext is PlotReferenceItem clickedReference)
            {
                SelectedPlotReference = clickedReference;
                OpenSelectedReference(forcePackageEditor: false);
                e.Handled = true;
            }
        }

        private void OpenSelectedReference_Click(object sender, RoutedEventArgs e)
        {
            OpenSelectedReference(forcePackageEditor: false);
        }

        private void OpenSelectedReferenceInPackageEditor_Click(object sender, RoutedEventArgs e)
        {
            OpenSelectedReference(forcePackageEditor: true);
        }

        private void OpenSelectedReference(bool forcePackageEditor)
        {
            if (SelectedPlotReference == null)
            {
                return;
            }

            Window owner = Window.GetWindow(this);
            PlotReferenceLauncher.OpenReference(
                owner,
                _referencesTargetGame,
                SelectedPlotReference,
                forcePackageEditor,
                tryHandleInCurrentWindow: (resolvedPath, reference) =>
                {
                    if (!string.Equals(reference.Tool, "PlotEd", StringComparison.Ordinal)
                        || !reference.ContainerID.HasValue
                        || string.IsNullOrWhiteSpace(package?.FilePath)
                        || !string.Equals(Path.GetFullPath(resolvedPath), Path.GetFullPath(package.FilePath), StringComparison.OrdinalIgnoreCase)
                        || owner is not PlotEditorWindow plotEditor)
                    {
                        return false;
                    }

                    switch (reference.Context)
                    {
                        case PlotUsageContext.Transition:
                            plotEditor.GoToStateEvent(reference.ContainerID.Value);
                            return true;
                        case PlotUsageContext.Quest:
                            plotEditor.GoToQuest(reference.ContainerID.Value);
                            return true;
                        case PlotUsageContext.Codex:
                            plotEditor.GoToCodex(reference.ContainerID.Value);
                            return true;
                        default:
                            return false;
                    }
                });
        }

        private void OpenSelectedReferenceInExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPlotReference != null)
            {
                PlotReferenceLauncher.OpenInWindowsExplorer(Window.GetWindow(this), _referencesTargetGame, SelectedPlotReference, "PlotEditor.OpenReferenceFileLocation");
            }
        }

        private void CopySelectedReference_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPlotReference != null)
            {
                try
                {
                    Clipboard.SetText(SelectedPlotReference.ClipboardText);
                }
                catch (ExternalException)
                {
                }
            }
        }

        private void CopyAllReferences_Click(object sender, RoutedEventArgs e)
        {
            if (FilteredPlotReferences.Count == 0)
            {
                return;
            }

            var sb = new StringBuilder();
            foreach (PlotReferenceItem reference in FilteredPlotReferences)
            {
                sb.AppendLine(reference.ClipboardText);
            }
            try
            {
                Clipboard.SetText(sb.ToString().TrimEnd());
            }
            catch (ExternalException)
            {
            }
        }

        private void RefreshReferences_Click(object sender, RoutedEventArgs e)
        {
            EnsureReferencesLoadedForCurrentPackage(forceReload: true);
        }

        private void OpenAssetDatabase_Click(object sender, RoutedEventArgs e)
        {
            PlotReferenceLauncher.OpenAssetDatabaseWindow();
        }

        private void ClearReferencesFilter_Click(object sender, RoutedEventArgs e)
        {
            ReferencesFilterText = string.Empty;
        }

        private static T FindVisualParent<T>(DependencyObject source) where T : DependencyObject
        {
            while (source != null)
            {
                if (source is T typedSource)
                {
                    return typedSource;
                }

                source = source is Visual or Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            return null;
        }

        #endregion
    }

    /// <summary>
	///   Resolves a name entry for a given Pcc
	/// </summary>
    public class NameConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values != null && values.Length >= 3 && values[0] is IMEPackage pcc && values[1] is int index && values[2] is int instanceNum && pcc.IsName(index))
            {
                return new LegendaryExplorerCore.Unreal.NameReference(pcc.GetNameEntry(index), instanceNum).Instanced;

            }
            return "";
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// Gets a plot path
    /// </summary>
    public class PlotPathConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values != null && values.Length >= 2 && values[0] is MEGame game && values[1] is int index)
            {
                switch((string)parameter)
                {
                    case "bool":
                        return PlotDatabases.FindPlotBoolPathByID(index, game);
                    case "int":
                        return PlotDatabases.FindPlotIntPathByID(index, game);
                    case "float":
                        return PlotDatabases.FindPlotFloatPathByID(index, game);
                    case "conditional":
                        return PlotDatabases.FindPlotConditionalPathByID(index, game);
                    case "transition":
                        return PlotDatabases.FindPlotTransitionPathByID(index, game);
                }
            }
            return "";
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
