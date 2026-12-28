using System.IO;
using Newtonsoft.Json;
using System.Collections.Generic;
using System;
using System.Diagnostics;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using Newtonsoft.Json.Linq;
using System.Threading;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor;

namespace LegendaryExplorer.Misc.AppSettings
{
    /// <summary>
    /// Auto-generated settings: DO NOT MANUALLY EDIT THIS .CS FILE, RUN SETTINGSBUILDER.TT, DEFINE IN SETTINGSDEFINTIIONS.XML!
    /// </summary>
    public static partial class Settings
    {
        private static readonly Lock settingsSyncObj = new();
        private static bool _mainwindow_disabletransparencyandanimations = false;
        public static bool MainWindow_DisableTransparencyAndAnimations {
            get => _mainwindow_disabletransparencyandanimations;
            set => SetProperty(ref _mainwindow_disabletransparencyandanimations, value);
        }
        private static string _mainwindow_favorites = "";
        public static string MainWindow_Favorites {
            get => _mainwindow_favorites;
            set => SetProperty(ref _mainwindow_favorites, value);
        }
        private static string _mainwindow_taskbarpins = "";
        public static string MainWindow_TaskbarPins {
            get => _mainwindow_taskbarpins;
            set => SetProperty(ref _mainwindow_taskbarpins, value);
        }
        private static bool _mainwindow_completedinitialsetup = false;
        public static bool MainWindow_CompletedInitialSetup {
            get => _mainwindow_completedinitialsetup;
            set => SetProperty(ref _mainwindow_completedinitialsetup, value);
        }
        private static string _gestureanimationimporter_favoritetracks = "";
        public static string GestureAnimationImporter_FavoriteTracks {
            get => _gestureanimationimporter_favoritetracks;
            set => SetProperty(ref _gestureanimationimporter_favoritetracks, value);
        }
        private static bool _packageeditor_livefiltering = false;
        public static bool PackageEditor_LiveFiltering {
            get => _packageeditor_livefiltering;
            set => SetProperty(ref _packageeditor_livefiltering, value);
        }
        private static bool _packageeditor_hideinterpreterhexbox = true;
        public static bool PackageEditor_HideInterpreterHexBox {
            get => _packageeditor_hideinterpreterhexbox;
            set => SetProperty(ref _packageeditor_hideinterpreterhexbox, value);
        }
        private static bool _packageeditor_touchcomfymode = false;
        public static bool PackageEditor_TouchComfyMode {
            get => _packageeditor_touchcomfymode;
            set => SetProperty(ref _packageeditor_touchcomfymode, value);
        }
        private static bool _packageeditor_showimpexpprefix = true;
        public static bool PackageEditor_ShowImpExpPrefix {
            get => _packageeditor_showimpexpprefix;
            set => SetProperty(ref _packageeditor_showimpexpprefix, value);
        }
        private static bool _packageeditor_showexporttypeicons = true;
        public static bool PackageEditor_ShowExportTypeIcons {
            get => _packageeditor_showexporttypeicons;
            set => SetProperty(ref _packageeditor_showexporttypeicons, value);
        }
        private static bool _packageeditor_showtreeentrysubtext = true;
        public static bool PackageEditor_ShowTreeEntrySubText {
            get => _packageeditor_showtreeentrysubtext;
            set => SetProperty(ref _packageeditor_showtreeentrysubtext, value);
        }
        private static bool _packageeditor_showexperiments = false;
        public static bool PackageEditor_ShowExperiments {
            get => _packageeditor_showexperiments;
            set => SetProperty(ref _packageeditor_showexperiments, value);
        }
        private static bool _packageeditor_defaultmemorysafeimportporting = false;
        public static bool PackageEditor_DefaultMemorySafeImportPorting {
            get => _packageeditor_defaultmemorysafeimportporting;
            set => SetProperty(ref _packageeditor_defaultmemorysafeimportporting, value);
        }
        private static bool _packageeditor_movedlcmodtexturestocurrentdlctfcwhenporting = false;
        public static bool PackageEditor_MoveDlcModTexturesToCurrentDlcTfcWhenPorting {
            get => _packageeditor_movedlcmodtexturestocurrentdlctfcwhenporting;
            set => SetProperty(ref _packageeditor_movedlcmodtexturestocurrentdlctfcwhenporting, value);
        }
        private static Dictionary<string, string> _packageeditor_boundexperimentshortcuts = new Dictionary<string, string>();
        public static Dictionary<string, string> PackageEditor_BoundExperimentShortcuts {
            get => _packageeditor_boundexperimentshortcuts;
            set => SetProperty(ref _packageeditor_boundexperimentshortcuts, value);
        }
        private static bool _entryselector_usetreeview = false;
        public static bool EntrySelector_UseTreeView {
            get => _entryselector_usetreeview;
            set => SetProperty(ref _entryselector_usetreeview, value);
        }
        private static int _sequenceeditor_maxvarstringlength = 40;
        public static int SequenceEditor_MaxVarStringLength {
            get => _sequenceeditor_maxvarstringlength;
            set => SetProperty(ref _sequenceeditor_maxvarstringlength, value);
        }
        private static bool _sequenceeditor_showparsedinfo = true;
        public static bool SequenceEditor_ShowParsedInfo {
            get => _sequenceeditor_showparsedinfo;
            set => SetProperty(ref _sequenceeditor_showparsedinfo, value);
        }
        private static bool _sequenceeditor_autosaveviewv2 = true;
        public static bool SequenceEditor_AutoSaveViewV2 {
            get => _sequenceeditor_autosaveviewv2;
            set => SetProperty(ref _sequenceeditor_autosaveviewv2, value);
        }
        private static bool _sequenceeditor_usesavedviews = true;
        public static bool SequenceEditor_UseSavedViews {
            get => _sequenceeditor_usesavedviews;
            set => SetProperty(ref _sequenceeditor_usesavedviews, value);
        }
        private static bool _sequenceeditor_showoutputnumbers = false;
        public static bool SequenceEditor_ShowOutputNumbers {
            get => _sequenceeditor_showoutputnumbers;
            set => SetProperty(ref _sequenceeditor_showoutputnumbers, value);
        }
        private static int _sequenceeditor_backgroundcolor = -8355840;
        public static int SequenceEditor_BackgroundColor {
            get => _sequenceeditor_backgroundcolor;
            set => SetProperty(ref _sequenceeditor_backgroundcolor, value);
        }
        private static int _sequenceeditor_boxfillcolor = -7892495;
        public static int SequenceEditor_BoxFillColor {
            get => _sequenceeditor_boxfillcolor;
            set => SetProperty(ref _sequenceeditor_boxfillcolor, value);
        }
        private static int _sequenceeditor_titleboxcolor = -8553424;
        public static int SequenceEditor_TitleBoxColor {
            get => _sequenceeditor_titleboxcolor;
            set => SetProperty(ref _sequenceeditor_titleboxcolor, value);
        }
        private static int _sequenceeditor_commenttextcolor = -5978694;
        public static int SequenceEditor_CommentTextColor {
            get => _sequenceeditor_commenttextcolor;
            set => SetProperty(ref _sequenceeditor_commenttextcolor, value);
        }
        private static int _sequenceeditor_boxtextcolor = -1;
        public static int SequenceEditor_BoxTextColor {
            get => _sequenceeditor_boxtextcolor;
            set => SetProperty(ref _sequenceeditor_boxtextcolor, value);
        }
        private static int _sequenceeditor_connectioncolor = -16777216;
        public static int SequenceEditor_ConnectionColor {
            get => _sequenceeditor_connectioncolor;
            set => SetProperty(ref _sequenceeditor_connectioncolor, value);
        }
        private static int _sequenceeditor_varlinkcolor = -16777216;
        public static int SequenceEditor_VarLinkColor {
            get => _sequenceeditor_varlinkcolor;
            set => SetProperty(ref _sequenceeditor_varlinkcolor, value);
        }
        private static string _sequenceeditor_favorites_me1 = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_ME1 {
            get => _sequenceeditor_favorites_me1;
            set => SetProperty(ref _sequenceeditor_favorites_me1, value);
        }
        private static string _sequenceeditor_favorites_me2 = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_ME2 {
            get => _sequenceeditor_favorites_me2;
            set => SetProperty(ref _sequenceeditor_favorites_me2, value);
        }
        private static string _sequenceeditor_favorites_me3 = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_ME3 {
            get => _sequenceeditor_favorites_me3;
            set => SetProperty(ref _sequenceeditor_favorites_me3, value);
        }
        private static string _sequenceeditor_favorites_le1 = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_LE1 {
            get => _sequenceeditor_favorites_le1;
            set => SetProperty(ref _sequenceeditor_favorites_le1, value);
        }
        private static string _sequenceeditor_favorites_le2 = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_LE2 {
            get => _sequenceeditor_favorites_le2;
            set => SetProperty(ref _sequenceeditor_favorites_le2, value);
        }
        private static string _sequenceeditor_favorites_le3 = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_LE3 {
            get => _sequenceeditor_favorites_le3;
            set => SetProperty(ref _sequenceeditor_favorites_le3, value);
        }
        private static string _sequenceeditor_favorites_lmp = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_LMP {
            get => _sequenceeditor_favorites_lmp;
            set => SetProperty(ref _sequenceeditor_favorites_lmp, value);
        }
        private static string _sequenceeditor_favorites_udk = "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent";
        public static string SequenceEditor_Favorites_UDK {
            get => _sequenceeditor_favorites_udk;
            set => SetProperty(ref _sequenceeditor_favorites_udk, value);
        }
        private static bool _soundplorer_reverseiddisplayendianness = false;
        public static bool Soundplorer_ReverseIDDisplayEndianness {
            get => _soundplorer_reverseiddisplayendianness;
            set => SetProperty(ref _soundplorer_reverseiddisplayendianness, value);
        }
        private static bool _soundplorer_autoplayentriesonselection = false;
        public static bool Soundplorer_AutoplayEntriesOnSelection {
            get => _soundplorer_autoplayentriesonselection;
            set => SetProperty(ref _soundplorer_autoplayentriesonselection, value);
        }
        private static string _meshplorer_backgroundcolor = "#999999";
        public static string Meshplorer_BackgroundColor {
            get => _meshplorer_backgroundcolor;
            set => SetProperty(ref _meshplorer_backgroundcolor, value);
        }
        private static bool _meshplorer_viewfirstperson = false;
        public static bool Meshplorer_ViewFirstPerson {
            get => _meshplorer_viewfirstperson;
            set => SetProperty(ref _meshplorer_viewfirstperson, value);
        }
        private static bool _meshplorer_viewrotating = false;
        public static bool Meshplorer_ViewRotating {
            get => _meshplorer_viewrotating;
            set => SetProperty(ref _meshplorer_viewrotating, value);
        }
        private static bool _meshplorer_view_solidenabled = true;
        public static bool Meshplorer_View_SolidEnabled {
            get => _meshplorer_view_solidenabled;
            set => SetProperty(ref _meshplorer_view_solidenabled, value);
        }
        private static bool _meshplorer_viewwireframeenabled = false;
        public static bool Meshplorer_ViewWireframeEnabled {
            get => _meshplorer_viewwireframeenabled;
            set => SetProperty(ref _meshplorer_viewwireframeenabled, value);
        }
        private static string _actorpreview_backgroundcolor = "#999999";
        public static string ActorPreview_BackgroundColor {
            get => _actorpreview_backgroundcolor;
            set => SetProperty(ref _actorpreview_backgroundcolor, value);
        }
        private static bool _morpheditor_showregionlabels = true;
        public static bool MorphEditor_ShowRegionLabels {
            get => _morpheditor_showregionlabels;
            set => SetProperty(ref _morpheditor_showregionlabels, value);
        }
        private static string _morpheditor_lightingpreset = "Studio";
        public static string MorphEditor_LightingPreset {
            get => _morpheditor_lightingpreset;
            set => SetProperty(ref _morpheditor_lightingpreset, value);
        }
        private static bool _pathfindingeditor_shownodesizes = false;
        public static bool PathfindingEditor_ShowNodeSizes {
            get => _pathfindingeditor_shownodesizes;
            set => SetProperty(ref _pathfindingeditor_shownodesizes, value);
        }
        private static bool _pathfindingeditor_showpathfindingnodeslayer = true;
        public static bool PathfindingEditor_ShowPathfindingNodesLayer {
            get => _pathfindingeditor_showpathfindingnodeslayer;
            set => SetProperty(ref _pathfindingeditor_showpathfindingnodeslayer, value);
        }
        private static bool _pathfindingeditor_showactorslayer = false;
        public static bool PathfindingEditor_ShowActorsLayer {
            get => _pathfindingeditor_showactorslayer;
            set => SetProperty(ref _pathfindingeditor_showactorslayer, value);
        }
        private static bool _pathfindingeditor_showartlayer = false;
        public static bool PathfindingEditor_ShowArtLayer {
            get => _pathfindingeditor_showartlayer;
            set => SetProperty(ref _pathfindingeditor_showartlayer, value);
        }
        private static bool _pathfindingeditor_showsplineslayer = false;
        public static bool PathfindingEditor_ShowSplinesLayer {
            get => _pathfindingeditor_showsplineslayer;
            set => SetProperty(ref _pathfindingeditor_showsplineslayer, value);
        }
        private static bool _pathfindingeditor_showeverythingelselayer = false;
        public static bool PathfindingEditor_ShowEverythingElseLayer {
            get => _pathfindingeditor_showeverythingelselayer;
            set => SetProperty(ref _pathfindingeditor_showeverythingelselayer, value);
        }
        private static int _pathfindingeditor_backgroundcolor = -8224126;
        public static int PathfindingEditor_BackgroundColor {
            get => _pathfindingeditor_backgroundcolor;
            set => SetProperty(ref _pathfindingeditor_backgroundcolor, value);
        }
        private static bool _leveleditor_showstatsoverlay = true;
        public static bool LevelEditor_ShowStatsOverlay {
            get => _leveleditor_showstatsoverlay;
            set => SetProperty(ref _leveleditor_showstatsoverlay, value);
        }
        private static bool _leveleditor_showcollision = false;
        public static bool LevelEditor_ShowCollision {
            get => _leveleditor_showcollision;
            set => SetProperty(ref _leveleditor_showcollision, value);
        }
        private static bool _leveleditor_showselectedlightwireframe = true;
        public static bool LevelEditor_ShowSelectedLightWireframe {
            get => _leveleditor_showselectedlightwireframe;
            set => SetProperty(ref _leveleditor_showselectedlightwireframe, value);
        }
        private static bool _leveleditor_showlighticons = true;
        public static bool LevelEditor_ShowLightIcons {
            get => _leveleditor_showlighticons;
            set => SetProperty(ref _leveleditor_showlighticons, value);
        }
        private static bool _leveleditor_showlensflareicons = true;
        public static bool LevelEditor_ShowLensFlareIcons {
            get => _leveleditor_showlensflareicons;
            set => SetProperty(ref _leveleditor_showlensflareicons, value);
        }
        private static bool _leveleditor_usegamemeshshaders = true;
        public static bool LevelEditor_UseGameMeshShaders {
            get => _leveleditor_usegamemeshshaders;
            set => SetProperty(ref _leveleditor_usegamemeshshaders, value);
        }
        private static bool _leveleditor_unlit = false;
        public static bool LevelEditor_Unlit {
            get => _leveleditor_unlit;
            set => SetProperty(ref _leveleditor_unlit, value);
        }
        private static bool _leveleditor_showemitters = true;
        public static bool LevelEditor_ShowEmitters {
            get => _leveleditor_showemitters;
            set => SetProperty(ref _leveleditor_showemitters, value);
        }
        private static bool _leveleditor_showemittervfx = false;
        public static bool LevelEditor_ShowEmitterVfx {
            get => _leveleditor_showemittervfx;
            set => SetProperty(ref _leveleditor_showemittervfx, value);
        }
        private static bool _leveleditor_showvolumes = true;
        public static bool LevelEditor_ShowVolumes {
            get => _leveleditor_showvolumes;
            set => SetProperty(ref _leveleditor_showvolumes, value);
        }
        private static bool _leveleditor_showvolumetrics = true;
        public static bool LevelEditor_ShowVolumetrics {
            get => _leveleditor_showvolumetrics;
            set => SetProperty(ref _leveleditor_showvolumetrics, value);
        }
        private static double _pathfindingnetworkeditor_rotationarrowminzoom = 1.0;
        public static double PathfindingNetworkEditor_RotationArrowMinZoom {
            get => _pathfindingnetworkeditor_rotationarrowminzoom;
            set => SetProperty(ref _pathfindingnetworkeditor_rotationarrowminzoom, value);
        }
        private static int _leveleditor_cameraspeed = 500;
        public static int LevelEditor_CameraSpeed {
            get => _leveleditor_cameraspeed;
            set => SetProperty(ref _leveleditor_cameraspeed, value);
        }
        private static Dictionary<string, string> _leveleditor_gamepadbindings = new Dictionary<string, string>();
        public static Dictionary<string, string> LevelEditor_GamepadBindings {
            get => _leveleditor_gamepadbindings;
            set => SetProperty(ref _leveleditor_gamepadbindings, value);
        }
        private static bool _leveleditor_showselectionoutline = false;
        public static bool LevelEditor_ShowSelectionOutline {
            get => _leveleditor_showselectionoutline;
            set => SetProperty(ref _leveleditor_showselectionoutline, value);
        }
        private static bool _leveleditor_showopenlevelspane = true;
        public static bool LevelEditor_ShowOpenLevelsPane {
            get => _leveleditor_showopenlevelspane;
            set => SetProperty(ref _leveleditor_showopenlevelspane, value);
        }
        private static bool _leveleditor_showoutlinerpane = true;
        public static bool LevelEditor_ShowOutlinerPane {
            get => _leveleditor_showoutlinerpane;
            set => SetProperty(ref _leveleditor_showoutlinerpane, value);
        }
        private static bool _leveleditor_showdetailspane = true;
        public static bool LevelEditor_ShowDetailsPane {
            get => _leveleditor_showdetailspane;
            set => SetProperty(ref _leveleditor_showdetailspane, value);
        }
        private static bool _leveleditor_solidvolumes = true;
        public static bool LevelEditor_SolidVolumes {
            get => _leveleditor_solidvolumes;
            set => SetProperty(ref _leveleditor_solidvolumes, value);
        }
        private static Dictionary<string, string> _leveleditor_volumecolors = new Dictionary<string, string>();
        public static Dictionary<string, string> LevelEditor_VolumeColors {
            get => _leveleditor_volumecolors;
            set => SetProperty(ref _leveleditor_volumecolors, value);
        }
        private static Dictionary<string, string> _leveleditor_categoryvisibility = new Dictionary<string, string>();
        public static Dictionary<string, string> LevelEditor_CategoryVisibility {
            get => _leveleditor_categoryvisibility;
            set => SetProperty(ref _leveleditor_categoryvisibility, value);
        }
        private static bool _lightmassbaker_openpreviewafterbake = true;
        public static bool LightmassBaker_OpenPreviewAfterBake {
            get => _lightmassbaker_openpreviewafterbake;
            set => SetProperty(ref _lightmassbaker_openpreviewafterbake, value);
        }
        private static string _assetdb_defaultgame = "";
        public static string AssetDB_DefaultGame {
            get => _assetdb_defaultgame;
            set => SetProperty(ref _assetdb_defaultgame, value);
        }
        private static string _assetdbgame = "LE3";
        public static string AssetDBGame {
            get => _assetdbgame;
            set => SetProperty(ref _assetdbgame, value);
        }
        private static string _assetdbpath = "";
        public static string AssetDBPath {
            get => _assetdbpath;
            set => SetProperty(ref _assetdbpath, value);
        }
        private static bool _assetdb_hidemics = false;
        public static bool AssetDB_HideMICs {
            get => _assetdb_hidemics;
            set => SetProperty(ref _assetdb_hidemics, value);
        }
        private static string _assetdb_ambperfmasterpccpath = "";
        public static string AssetDB_AmbPerfMasterPccPath {
            get => _assetdb_ambperfmasterpccpath;
            set => SetProperty(ref _assetdb_ambperfmasterpccpath, value);
        }
        private static string _coalescededitor_sourcepath = "";
        public static string CoalescedEditor_SourcePath {
            get => _coalescededitor_sourcepath;
            set => SetProperty(ref _coalescededitor_sourcepath, value);
        }
        private static string _coalescededitor_destinationpath = "";
        public static string CoalescedEditor_DestinationPath {
            get => _coalescededitor_destinationpath;
            set => SetProperty(ref _coalescededitor_destinationpath, value);
        }
        private static bool _conditionalseditor_defaultgraphview = false;
        public static bool ConditionalsEditor_DefaultGraphView {
            get => _conditionalseditor_defaultgraphview;
            set => SetProperty(ref _conditionalseditor_defaultgraphview, value);
        }
        private static string _conditionalseditor_defaultview = "";
        public static string ConditionalsEditor_DefaultView {
            get => _conditionalseditor_defaultview;
            set => SetProperty(ref _conditionalseditor_defaultview, value);
        }
        private static bool _conditionalseditor_showreferencespane = false;
        public static bool ConditionalsEditor_ShowReferencesPane {
            get => _conditionalseditor_showreferencespane;
            set => SetProperty(ref _conditionalseditor_showreferencespane, value);
        }
        private static bool _ploteditor_showreferencespane = false;
        public static bool PlotEditor_ShowReferencesPane {
            get => _ploteditor_showreferencespane;
            set => SetProperty(ref _ploteditor_showreferencespane, value);
        }
        private static bool _wwisegrapheditor_autosaveview = false;
        public static bool WwiseGraphEditor_AutoSaveView {
            get => _wwisegrapheditor_autosaveview;
            set => SetProperty(ref _wwisegrapheditor_autosaveview, value);
        }
        private static int _wwisegrapheditor_backgroundcolor = -5789785;
        public static int WwiseGraphEditor_BackgroundColor {
            get => _wwisegrapheditor_backgroundcolor;
            set => SetProperty(ref _wwisegrapheditor_backgroundcolor, value);
        }
        private static int _wwisegrapheditor_boxfillcolor = -7566196;
        public static int WwiseGraphEditor_BoxFillColor {
            get => _wwisegrapheditor_boxfillcolor;
            set => SetProperty(ref _wwisegrapheditor_boxfillcolor, value);
        }
        private static int _wwisegrapheditor_titleboxcolor = -9408400;
        public static int WwiseGraphEditor_TitleBoxColor {
            get => _wwisegrapheditor_titleboxcolor;
            set => SetProperty(ref _wwisegrapheditor_titleboxcolor, value);
        }
        private static int _wwisegrapheditor_commenttextcolor = -11911234;
        public static int WwiseGraphEditor_CommentTextColor {
            get => _wwisegrapheditor_commenttextcolor;
            set => SetProperty(ref _wwisegrapheditor_commenttextcolor, value);
        }
        private static int _wwisegrapheditor_boxtextcolor = -128;
        public static int WwiseGraphEditor_BoxTextColor {
            get => _wwisegrapheditor_boxtextcolor;
            set => SetProperty(ref _wwisegrapheditor_boxtextcolor, value);
        }
        private static int _wwisegrapheditor_boxoutlinecolor = -16777216;
        public static int WwiseGraphEditor_BoxOutlineColor {
            get => _wwisegrapheditor_boxoutlinecolor;
            set => SetProperty(ref _wwisegrapheditor_boxoutlinecolor, value);
        }
        private static int _wwisegrapheditor_connectioncolor = -16777216;
        public static int WwiseGraphEditor_ConnectionColor {
            get => _wwisegrapheditor_connectioncolor;
            set => SetProperty(ref _wwisegrapheditor_connectioncolor, value);
        }
        private static bool _binaryinterpreter_skipautoparsesizecheck = false;
        public static bool BinaryInterpreter_SkipAutoParseSizeCheck {
            get => _binaryinterpreter_skipautoparsesizecheck;
            set => SetProperty(ref _binaryinterpreter_skipautoparsesizecheck, value);
        }
        private static bool _textureviewer_autoloadmip = true;
        public static bool TextureViewer_AutoLoadMip {
            get => _textureviewer_autoloadmip;
            set => SetProperty(ref _textureviewer_autoloadmip, value);
        }
        private static string _textureviewer_backgroundcolor = "#808080";
        public static string TextureViewer_BackgroundColor {
            get => _textureviewer_backgroundcolor;
            set => SetProperty(ref _textureviewer_backgroundcolor, value);
        }
        private static bool _interpreter_limitarraypropertysize = true;
        public static bool Interpreter_LimitArrayPropertySize {
            get => _interpreter_limitarraypropertysize;
            set => SetProperty(ref _interpreter_limitarraypropertysize, value);
        }
        private static bool _interpreter_advanceddisplay = true;
        public static bool Interpreter_AdvancedDisplay {
            get => _interpreter_advanceddisplay;
            set => SetProperty(ref _interpreter_advanceddisplay, value);
        }
        private static bool _interpreter_colorize = true;
        public static bool Interpreter_Colorize {
            get => _interpreter_colorize;
            set => SetProperty(ref _interpreter_colorize, value);
        }
        private static bool _interpreter_hidetopselector = false;
        public static bool Interpreter_HideTopSelector {
            get => _interpreter_hidetopselector;
            set => SetProperty(ref _interpreter_hidetopselector, value);
        }
        private static bool _interpreter_hidequickmetadatabar = false;
        public static bool Interpreter_HideQuickMetadataBar {
            get => _interpreter_hidequickmetadatabar;
            set => SetProperty(ref _interpreter_hidequickmetadatabar, value);
        }
        private static bool _soundpanel_loopaudio = false;
        public static bool Soundpanel_LoopAudio {
            get => _soundpanel_loopaudio;
            set => SetProperty(ref _soundpanel_loopaudio, value);
        }
        private static List<string> _tlkeditor_opentabs = new List<string>();
        public static List<string> TLKEditor_OpenTabs {
            get => _tlkeditor_opentabs;
            set => SetProperty(ref _tlkeditor_opentabs, value);
        }
        private static string _tlkeditor_selectedtab = "";
        public static string TLKEditor_SelectedTab {
            get => _tlkeditor_selectedtab;
            set => SetProperty(ref _tlkeditor_selectedtab, value);
        }
        private static bool _dialogueeditor_rememberbulkcloneinterpreplacements = false;
        public static bool DialogueEditor_RememberBulkCloneInterpReplacements {
            get => _dialogueeditor_rememberbulkcloneinterpreplacements;
            set => SetProperty(ref _dialogueeditor_rememberbulkcloneinterpreplacements, value);
        }
        private static List<string> _dialogueeditor_bulkcloneinterpreplacements = new List<string>();
        public static List<string> DialogueEditor_BulkCloneInterpReplacements {
            get => _dialogueeditor_bulkcloneinterpreplacements;
            set => SetProperty(ref _dialogueeditor_bulkcloneinterpreplacements, value);
        }
        private static bool _dialogueeditor_rememberbulkinterpreplacements = false;
        public static bool DialogueEditor_RememberBulkInterpReplacements {
            get => _dialogueeditor_rememberbulkinterpreplacements;
            set => SetProperty(ref _dialogueeditor_rememberbulkinterpreplacements, value);
        }
        private static List<string> _dialogueeditor_bulkinterpreplacements = new List<string>();
        public static List<string> DialogueEditor_BulkInterpReplacements {
            get => _dialogueeditor_bulkinterpreplacements;
            set => SetProperty(ref _dialogueeditor_bulkinterpreplacements, value);
        }
        private static string _tfccompactor_laststagingpath = "";
        public static string TFCCompactor_LastStagingPath {
            get => _tfccompactor_laststagingpath;
            set => SetProperty(ref _tfccompactor_laststagingpath, value);
        }
        private static bool _global_propertyparsing_parseunknownarraytypeasobject = false;
        public static bool Global_PropertyParsing_ParseUnknownArrayTypeAsObject {
            get => _global_propertyparsing_parseunknownarraytypeasobject;
            set => SetProperty(ref _global_propertyparsing_parseunknownarraytypeasobject, value);
        }
        private static bool _global_analytics_enabled = true;
        public static bool Global_Analytics_Enabled {
            get => _global_analytics_enabled;
            set => SetProperty(ref _global_analytics_enabled, value);
        }
        private static string _global_theme = "Dark";
        public static string Global_Theme {
            get => _global_theme;
            set => SetProperty(ref _global_theme, ThemeManager.ParseThemeName(value).ToString());
        }
        private static bool _global_useownerfriendlynames = false;
        public static bool Global_UseOwnerFriendlyNames {
            get => _global_useownerfriendlynames;
            set => SetProperty(ref _global_useownerfriendlynames, value);
        }
        private static bool _global_useorbitcameracontrols = false;
        public static bool Global_UseOrbitCameraControls {
            get => _global_useorbitcameracontrols;
            set => SetProperty(ref _global_useorbitcameracontrols, value);
        }
        private static string _global_me1directory = "";
        public static string Global_ME1Directory {
            get => _global_me1directory;
            set => SetProperty(ref _global_me1directory, value);
        }
        private static string _global_me2directory = "";
        public static string Global_ME2Directory {
            get => _global_me2directory;
            set => SetProperty(ref _global_me2directory, value);
        }
        private static string _global_me3directory = "";
        public static string Global_ME3Directory {
            get => _global_me3directory;
            set => SetProperty(ref _global_me3directory, value);
        }
        private static string _global_ledirectory = "";
        public static string Global_LEDirectory {
            get => _global_ledirectory;
            set => SetProperty(ref _global_ledirectory, value);
        }
        private static string _global_udkcustomdirectory = "";
        public static string Global_UDKCustomDirectory {
            get => _global_udkcustomdirectory;
            set => SetProperty(ref _global_udkcustomdirectory, value);
        }
        private static string _global_tlk_language = "INT";
        public static string Global_TLK_Language {
            get => _global_tlk_language;
            set => SetProperty(ref _global_tlk_language, value);
        }
        private static bool _global_tlk_ismale = true;
        public static bool Global_TLK_IsMale {
            get => _global_tlk_ismale;
            set => SetProperty(ref _global_tlk_ismale, value);
        }
        private static Dictionary<string, string> _global_lastuseddirectories = new Dictionary<string, string>();
        public static Dictionary<string, string> Global_LastUsedDirectories {
            get => _global_lastuseddirectories;
            set => SetProperty(ref _global_lastuseddirectories, value);
        }
        private static Dictionary<string, string> _experimentsbrowser_lastusedexperiments = new Dictionary<string, string>();
        public static Dictionary<string, string> ExperimentsBrowser_LastUsedExperiments {
            get => _experimentsbrowser_lastusedexperiments;
            set => SetProperty(ref _experimentsbrowser_lastusedexperiments, value);
        }
        private static List<string> _customstartupfiles = new List<string>();
        public static List<string> CustomStartupFiles {
            get => _customstartupfiles;
            set => SetProperty(ref _customstartupfiles, value);
        }
        private static List<string> _customassetdirectories = new List<string>();
        public static List<string> CustomAssetDirectories {
            get => _customassetdirectories;
            set => SetProperty(ref _customassetdirectories, value);
        }
        private static string _scriptide_activetheme = "";
        public static string ScriptIDE_ActiveTheme {
            get => _scriptide_activetheme;
            set => SetProperty(ref _scriptide_activetheme, value);
        }
        private static Dictionary<string, ThemeData> _scriptide_savedthemes = new Dictionary<string, ThemeData>();
        public static Dictionary<string, ThemeData> ScriptIDE_SavedThemes {
            get => _scriptide_savedthemes;
            set => SetProperty(ref _scriptide_savedthemes, value);
        }
        private static string _development_repositorypath = "";
        public static string Development_RepositoryPath {
            get => _development_repositorypath;
            set => SetProperty(ref _development_repositorypath, value);
        }
        private static string _development_buildconfiguration = "Debug";
        public static string Development_BuildConfiguration {
            get => _development_buildconfiguration;
            set => SetProperty(ref _development_buildconfiguration, value);
        }
        private static string _development_githubaccount = "";
        public static string Development_GitHubAccount {
            get => _development_githubaccount;
            set => SetProperty(ref _development_githubaccount, value);
        }

        public static string Get_SequenceEditor_Favorites (MEGame game) => game switch
        {
            MEGame.ME1 => SequenceEditor_Favorites_ME1,
            MEGame.ME2 => SequenceEditor_Favorites_ME2,
            MEGame.ME3 => SequenceEditor_Favorites_ME3,
            MEGame.LE1 => SequenceEditor_Favorites_LE1,
            MEGame.LE2 => SequenceEditor_Favorites_LE2,
            MEGame.LE3 => SequenceEditor_Favorites_LE3,
            MEGame.LMP => SequenceEditor_Favorites_LMP,
            MEGame.UDK => SequenceEditor_Favorites_UDK,
            _ => default
        };

        public static void Set_SequenceEditor_Favorites (MEGame game, string value)
        {
            switch (game)
            {
                case MEGame.ME1:
                    SequenceEditor_Favorites_ME1 = value;
                    break;
                case MEGame.ME2:
                    SequenceEditor_Favorites_ME2 = value;
                    break;
                case MEGame.ME3:
                    SequenceEditor_Favorites_ME3 = value;
                    break;
                case MEGame.LE1:
                    SequenceEditor_Favorites_LE1 = value;
                    break;
                case MEGame.LE2:
                    SequenceEditor_Favorites_LE2 = value;
                    break;
                case MEGame.LE3:
                    SequenceEditor_Favorites_LE3 = value;
                    break;
                case MEGame.LMP:
                    SequenceEditor_Favorites_LMP = value;
                    break;
                case MEGame.UDK:
                    SequenceEditor_Favorites_UDK = value;
                    break;
            }
        }

        // Settings converters
        public static float TryGetSetting(Dictionary<string, object> settings, string key, float defaultValue) => settings.TryGetValue(key, out var value) && value is string svalue && float.TryParse(svalue, out var fvalue) ? fvalue : defaultValue;
        public static double TryGetSetting(Dictionary<string, object> settings, string key, double defaultValue) => settings.TryGetValue(key, out var value) && value is string svalue && double.TryParse(svalue, out var dvalue) ? dvalue : defaultValue;
        public static int TryGetSetting(Dictionary<string, object> settings, string key, int defaultValue) => settings.TryGetValue(key, out var value) && value is string svalue && int.TryParse(svalue, out var ivalue) ? ivalue : defaultValue;
        public static bool TryGetSetting(Dictionary<string, object> settings, string key, bool defaultValue) => settings.TryGetValue(key, out var value) && value is string svalue && bool.TryParse(svalue, out var bvalue) ? bvalue : defaultValue;
        public static string TryGetSetting(Dictionary<string, object> settings, string key, string defaultValue) => settings.TryGetValue(key, out var value) && value is string svalue ? svalue : defaultValue;
        public static List<string> TryGetSetting(Dictionary<string, object> settings, string key, List<string> defaultValue) => settings.TryGetValue(key, out var value) && value is JArray listValue ? listValue.ToObject<List<string>>() : defaultValue;
        public static Dictionary<string, string> TryGetSetting(Dictionary<string, object> settings, string key, Dictionary<string, string> defaultValue)
        {
            if (settings.TryGetValue(key, out var value) && value is JObject jObj)
            {
                try { return jObj.ToObject<Dictionary<string, string>>() ?? defaultValue; }
                catch { return defaultValue; }
            }
            return defaultValue;
        }
        public static Dictionary<string, T> TryGetSetting<T>(Dictionary<string, object> settings, string key, Dictionary<string, T> defaultValue)
        {
            if (settings.TryGetValue(key, out var value) && value is JObject jObj)
            {
                try { return jObj.ToObject<Dictionary<string, T>>() ?? defaultValue; }
                catch { return defaultValue; }
            }
            return defaultValue;
        }


        private static string AppSettingsFile => Path.Combine(AppDirectories.AppDataFolder, "appsettings.json");
        /// <summary>
        /// Loads settings from disk.
        /// </summary>
        public static void LoadSettings()
        {
            if (Loaded)
                return;
            
            var settingsJson = File.Exists(AppSettingsFile)
                ? JsonConvert.DeserializeObject<Dictionary<string, object>>(File.ReadAllText(AppSettingsFile))
                : new Dictionary<string, object>();

            //if the settings file has been corrupted somehow, the JSON deserializer will return null.
            settingsJson ??= new();

            MainWindow_DisableTransparencyAndAnimations = TryGetSetting(settingsJson, "mainwindow_disabletransparencyandanimations", false);
            MainWindow_Favorites = TryGetSetting(settingsJson, "mainwindow_favorites", "");
            MainWindow_TaskbarPins = TryGetSetting(settingsJson, "mainwindow_taskbarpins", "");
            MainWindow_CompletedInitialSetup = TryGetSetting(settingsJson, "mainwindow_completedinitialsetup", false);
            GestureAnimationImporter_FavoriteTracks = TryGetSetting(settingsJson, "gestureanimationimporter_favoritetracks", "");
            PackageEditor_LiveFiltering = TryGetSetting(settingsJson, "packageeditor_livefiltering", false);
            PackageEditor_HideInterpreterHexBox = TryGetSetting(settingsJson, "packageeditor_hideinterpreterhexbox", true);
            PackageEditor_TouchComfyMode = TryGetSetting(settingsJson, "packageeditor_touchcomfymode", false);
            PackageEditor_ShowImpExpPrefix = TryGetSetting(settingsJson, "packageeditor_showimpexpprefix", true);
            PackageEditor_ShowExportTypeIcons = TryGetSetting(settingsJson, "packageeditor_showexporttypeicons", true);
            PackageEditor_ShowTreeEntrySubText = TryGetSetting(settingsJson, "packageeditor_showtreeentrysubtext", true);
            PackageEditor_ShowExperiments = TryGetSetting(settingsJson, "packageeditor_showexperiments", false);
            PackageEditor_DefaultMemorySafeImportPorting = TryGetSetting(settingsJson, "packageeditor_defaultmemorysafeimportporting", false);
            PackageEditor_MoveDlcModTexturesToCurrentDlcTfcWhenPorting = TryGetSetting(settingsJson, "packageeditor_movedlcmodtexturestocurrentdlctfcwhenporting", false);
            PackageEditor_BoundExperimentShortcuts = TryGetSetting(settingsJson, "packageeditor_boundexperimentshortcuts", new Dictionary<string, string>());
            EntrySelector_UseTreeView = TryGetSetting(settingsJson, "entryselector_usetreeview", false);
            SequenceEditor_MaxVarStringLength = TryGetSetting(settingsJson, "sequenceeditor_maxvarstringlength", 40);
            SequenceEditor_ShowParsedInfo = TryGetSetting(settingsJson, "sequenceeditor_showparsedinfo", true);
            SequenceEditor_AutoSaveViewV2 = TryGetSetting(settingsJson, "sequenceeditor_autosaveviewv2", true);
            SequenceEditor_UseSavedViews = TryGetSetting(settingsJson, "sequenceeditor_usesavedviews", true);
            SequenceEditor_ShowOutputNumbers = TryGetSetting(settingsJson, "sequenceeditor_showoutputnumbers", false);
            SequenceEditor_BackgroundColor = TryGetSetting(settingsJson, "sequenceeditor_backgroundcolor", -8355840);
            SequenceEditor_BoxFillColor = TryGetSetting(settingsJson, "sequenceeditor_boxfillcolor", -7892495);
            SequenceEditor_TitleBoxColor = TryGetSetting(settingsJson, "sequenceeditor_titleboxcolor", -8553424);
            SequenceEditor_CommentTextColor = TryGetSetting(settingsJson, "sequenceeditor_commenttextcolor", -5978694);
            SequenceEditor_BoxTextColor = TryGetSetting(settingsJson, "sequenceeditor_boxtextcolor", -1);
            SequenceEditor_ConnectionColor = TryGetSetting(settingsJson, "sequenceeditor_connectioncolor", -16777216);
            SequenceEditor_VarLinkColor = TryGetSetting(settingsJson, "sequenceeditor_varlinkcolor", -16777216);
            SequenceEditor_Favorites_ME1 = TryGetSetting(settingsJson, "sequenceeditor_favorites_me1", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_ME2 = TryGetSetting(settingsJson, "sequenceeditor_favorites_me2", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_ME3 = TryGetSetting(settingsJson, "sequenceeditor_favorites_me3", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_LE1 = TryGetSetting(settingsJson, "sequenceeditor_favorites_le1", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_LE2 = TryGetSetting(settingsJson, "sequenceeditor_favorites_le2", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_LE3 = TryGetSetting(settingsJson, "sequenceeditor_favorites_le3", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_LMP = TryGetSetting(settingsJson, "sequenceeditor_favorites_lmp", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            SequenceEditor_Favorites_UDK = TryGetSetting(settingsJson, "sequenceeditor_favorites_udk", "Sequence;SeqAct_Interp;InterpData;BioSeqAct_EndCurrentConvNode;BioSeqEvt_ConvNode;BioSeqVar_ObjectFindByTag;SeqVar_Object;SeqAct_ActivateRemoteEvent;SeqEvent_SequenceActivated;SeqAct_Delay;SeqAct_Gate;BioSeqAct_PMCheckState;BioSeqAct_PMExecuteTransition;SeqAct_FinishSequence;SeqEvent_RemoteEvent");
            Soundplorer_ReverseIDDisplayEndianness = TryGetSetting(settingsJson, "soundplorer_reverseiddisplayendianness", false);
            Soundplorer_AutoplayEntriesOnSelection = TryGetSetting(settingsJson, "soundplorer_autoplayentriesonselection", false);
            Meshplorer_BackgroundColor = TryGetSetting(settingsJson, "meshplorer_backgroundcolor", "#999999");
            Meshplorer_ViewFirstPerson = TryGetSetting(settingsJson, "meshplorer_viewfirstperson", false);
            Meshplorer_ViewRotating = TryGetSetting(settingsJson, "meshplorer_viewrotating", false);
            Meshplorer_View_SolidEnabled = TryGetSetting(settingsJson, "meshplorer_view_solidenabled", true);
            Meshplorer_ViewWireframeEnabled = TryGetSetting(settingsJson, "meshplorer_viewwireframeenabled", false);
            ActorPreview_BackgroundColor = TryGetSetting(settingsJson, "actorpreview_backgroundcolor", "#999999");
            MorphEditor_ShowRegionLabels = TryGetSetting(settingsJson, "morpheditor_showregionlabels", true);
            MorphEditor_LightingPreset = TryGetSetting(settingsJson, "morpheditor_lightingpreset", "Studio");
            PathfindingEditor_ShowNodeSizes = TryGetSetting(settingsJson, "pathfindingeditor_shownodesizes", false);
            PathfindingEditor_ShowPathfindingNodesLayer = TryGetSetting(settingsJson, "pathfindingeditor_showpathfindingnodeslayer", true);
            PathfindingEditor_ShowActorsLayer = TryGetSetting(settingsJson, "pathfindingeditor_showactorslayer", false);
            PathfindingEditor_ShowArtLayer = TryGetSetting(settingsJson, "pathfindingeditor_showartlayer", false);
            PathfindingEditor_ShowSplinesLayer = TryGetSetting(settingsJson, "pathfindingeditor_showsplineslayer", false);
            PathfindingEditor_ShowEverythingElseLayer = TryGetSetting(settingsJson, "pathfindingeditor_showeverythingelselayer", false);
            PathfindingEditor_BackgroundColor = TryGetSetting(settingsJson, "pathfindingeditor_backgroundcolor", -8224126);
            LevelEditor_ShowStatsOverlay = TryGetSetting(settingsJson, "leveleditor_showstatsoverlay", true);
            LevelEditor_ShowCollision = TryGetSetting(settingsJson, "leveleditor_showcollision", false);
            LevelEditor_ShowSelectedLightWireframe = TryGetSetting(settingsJson, "leveleditor_showselectedlightwireframe", true);
            LevelEditor_ShowLightIcons = TryGetSetting(settingsJson, "leveleditor_showlighticons", true);
            LevelEditor_ShowLensFlareIcons = TryGetSetting(settingsJson, "leveleditor_showlensflareicons", true);
            LevelEditor_UseGameMeshShaders = TryGetSetting(settingsJson, "leveleditor_usegamemeshshaders", true);
            LevelEditor_Unlit = TryGetSetting(settingsJson, "leveleditor_unlit", false);
            LevelEditor_ShowEmitters = TryGetSetting(settingsJson, "leveleditor_showemitters", true);
            LevelEditor_ShowEmitterVfx = TryGetSetting(settingsJson, "leveleditor_showemittervfx", false);
            LevelEditor_ShowVolumes = TryGetSetting(settingsJson, "leveleditor_showvolumes", true);
            LevelEditor_ShowVolumetrics = TryGetSetting(settingsJson, "leveleditor_showvolumetrics", true);
            PathfindingNetworkEditor_RotationArrowMinZoom = TryGetSetting(settingsJson, "pathfindingnetworkeditor_rotationarrowminzoom", 1.0);
            LevelEditor_CameraSpeed = TryGetSetting(settingsJson, "leveleditor_cameraspeed", 500);
            LevelEditor_GamepadBindings = TryGetSetting(settingsJson, "leveleditor_gamepadbindings", new Dictionary<string, string>());
            LevelEditor_ShowSelectionOutline = TryGetSetting(settingsJson, "leveleditor_showselectionoutline", false);
            LevelEditor_ShowOpenLevelsPane = TryGetSetting(settingsJson, "leveleditor_showopenlevelspane", true);
            LevelEditor_ShowOutlinerPane = TryGetSetting(settingsJson, "leveleditor_showoutlinerpane", true);
            LevelEditor_ShowDetailsPane = TryGetSetting(settingsJson, "leveleditor_showdetailspane", true);
            LevelEditor_SolidVolumes = TryGetSetting(settingsJson, "leveleditor_solidvolumes", true);
            LevelEditor_VolumeColors = TryGetSetting(settingsJson, "leveleditor_volumecolors", new Dictionary<string, string>());
            LevelEditor_CategoryVisibility = TryGetSetting(settingsJson, "leveleditor_categoryvisibility", new Dictionary<string, string>());
            LightmassBaker_OpenPreviewAfterBake = TryGetSetting(settingsJson, "lightmassbaker_openpreviewafterbake", true);
            AssetDB_DefaultGame = TryGetSetting(settingsJson, "assetdb_defaultgame", "");
            AssetDBGame = TryGetSetting(settingsJson, "assetdbgame", "LE3");
            AssetDBPath = TryGetSetting(settingsJson, "assetdbpath", "");
            AssetDB_HideMICs = TryGetSetting(settingsJson, "assetdb_hidemics", false);
            AssetDB_AmbPerfMasterPccPath = TryGetSetting(settingsJson, "assetdb_ambperfmasterpccpath", "");
            CoalescedEditor_SourcePath = TryGetSetting(settingsJson, "coalescededitor_sourcepath", "");
            CoalescedEditor_DestinationPath = TryGetSetting(settingsJson, "coalescededitor_destinationpath", "");
            ConditionalsEditor_DefaultGraphView = TryGetSetting(settingsJson, "conditionalseditor_defaultgraphview", false);
            ConditionalsEditor_DefaultView = TryGetSetting(settingsJson, "conditionalseditor_defaultview", "");
            ConditionalsEditor_ShowReferencesPane = TryGetSetting(settingsJson, "conditionalseditor_showreferencespane", false);
            PlotEditor_ShowReferencesPane = TryGetSetting(settingsJson, "ploteditor_showreferencespane", false);
            WwiseGraphEditor_AutoSaveView = TryGetSetting(settingsJson, "wwisegrapheditor_autosaveview", false);
            WwiseGraphEditor_BackgroundColor = TryGetSetting(settingsJson, "wwisegrapheditor_backgroundcolor", -5789785);
            WwiseGraphEditor_BoxFillColor = TryGetSetting(settingsJson, "wwisegrapheditor_boxfillcolor", -7566196);
            WwiseGraphEditor_TitleBoxColor = TryGetSetting(settingsJson, "wwisegrapheditor_titleboxcolor", -9408400);
            WwiseGraphEditor_CommentTextColor = TryGetSetting(settingsJson, "wwisegrapheditor_commenttextcolor", -11911234);
            WwiseGraphEditor_BoxTextColor = TryGetSetting(settingsJson, "wwisegrapheditor_boxtextcolor", -128);
            WwiseGraphEditor_BoxOutlineColor = TryGetSetting(settingsJson, "wwisegrapheditor_boxoutlinecolor", -16777216);
            WwiseGraphEditor_ConnectionColor = TryGetSetting(settingsJson, "wwisegrapheditor_connectioncolor", -16777216);
            BinaryInterpreter_SkipAutoParseSizeCheck = TryGetSetting(settingsJson, "binaryinterpreter_skipautoparsesizecheck", false);
            TextureViewer_AutoLoadMip = TryGetSetting(settingsJson, "textureviewer_autoloadmip", true);
            TextureViewer_BackgroundColor = TryGetSetting(settingsJson, "textureviewer_backgroundcolor", "#808080");
            Interpreter_LimitArrayPropertySize = TryGetSetting(settingsJson, "interpreter_limitarraypropertysize", true);
            Interpreter_AdvancedDisplay = TryGetSetting(settingsJson, "interpreter_advanceddisplay", true);
            Interpreter_Colorize = TryGetSetting(settingsJson, "interpreter_colorize", true);
            Interpreter_HideTopSelector = TryGetSetting(settingsJson, "interpreter_hidetopselector", false);
            Interpreter_HideQuickMetadataBar = TryGetSetting(settingsJson, "interpreter_hidequickmetadatabar", false);
            Soundpanel_LoopAudio = TryGetSetting(settingsJson, "soundpanel_loopaudio", false);
            TLKEditor_OpenTabs = TryGetSetting(settingsJson, "tlkeditor_opentabs", new List<string>());
            TLKEditor_SelectedTab = TryGetSetting(settingsJson, "tlkeditor_selectedtab", "");
            DialogueEditor_RememberBulkCloneInterpReplacements = TryGetSetting(settingsJson, "dialogueeditor_rememberbulkcloneinterpreplacements", false);
            DialogueEditor_BulkCloneInterpReplacements = TryGetSetting(settingsJson, "dialogueeditor_bulkcloneinterpreplacements", new List<string>());
            DialogueEditor_RememberBulkInterpReplacements = TryGetSetting(settingsJson, "dialogueeditor_rememberbulkinterpreplacements", false);
            DialogueEditor_BulkInterpReplacements = TryGetSetting(settingsJson, "dialogueeditor_bulkinterpreplacements", new List<string>());
            TFCCompactor_LastStagingPath = TryGetSetting(settingsJson, "tfccompactor_laststagingpath", "");
            Global_PropertyParsing_ParseUnknownArrayTypeAsObject = TryGetSetting(settingsJson, "global_propertyparsing_parseunknownarraytypeasobject", false);
            Global_Analytics_Enabled = TryGetSetting(settingsJson, "global_analytics_enabled", true);
            Global_Theme = GetThemeSetting(settingsJson);
            Global_UseOwnerFriendlyNames = TryGetSetting(settingsJson, "global_useownerfriendlynames", false);
            Global_UseOrbitCameraControls = TryGetSetting(settingsJson, "global_useorbitcameracontrols", false);
            Global_ME1Directory = TryGetSetting(settingsJson, "global_me1directory", "");
            Global_ME2Directory = TryGetSetting(settingsJson, "global_me2directory", "");
            Global_ME3Directory = TryGetSetting(settingsJson, "global_me3directory", "");
            Global_LEDirectory = TryGetSetting(settingsJson, "global_ledirectory", "");
            Global_UDKCustomDirectory = TryGetSetting(settingsJson, "global_udkcustomdirectory", "");
            Global_TLK_Language = TryGetSetting(settingsJson, "global_tlk_language", "INT");
            Global_TLK_IsMale = TryGetSetting(settingsJson, "global_tlk_ismale", true);
            Global_LastUsedDirectories = TryGetSetting(settingsJson, "global_lastuseddirectories", new Dictionary<string, string>());
            ExperimentsBrowser_LastUsedExperiments = TryGetSetting(settingsJson, "experimentsbrowser_lastusedexperiments", new Dictionary<string, string>());
            CustomStartupFiles = TryGetSetting(settingsJson, "customstartupfiles", new List<string>());
            CustomAssetDirectories = TryGetSetting(settingsJson, "customassetdirectories", new List<string>());
            ScriptIDE_ActiveTheme = TryGetSetting(settingsJson, "scriptide_activetheme", "");
            ScriptIDE_SavedThemes = TryGetSetting(settingsJson, "scriptide_savedthemes", new Dictionary<string, ThemeData>());
            Development_RepositoryPath = TryGetSetting(settingsJson, "development_repositorypath", "");
            Development_BuildConfiguration = TryGetSetting(settingsJson, "development_buildconfiguration", "Debug");
            Development_GitHubAccount = TryGetSetting(settingsJson, "development_githubaccount", "");

            // Settings Bridge Init
            LegendaryExplorerCoreLibSettings.Instance.ParseUnknownArrayTypesAsObject = Global_PropertyParsing_ParseUnknownArrayTypeAsObject;
            LegendaryExplorerCoreLibSettings.Instance.ME1Directory = Global_ME1Directory;
            LegendaryExplorerCoreLibSettings.Instance.ME2Directory = Global_ME2Directory;
            LegendaryExplorerCoreLibSettings.Instance.ME3Directory = Global_ME3Directory;
            LegendaryExplorerCoreLibSettings.Instance.LEDirectory = Global_LEDirectory;
            LegendaryExplorerCoreLibSettings.Instance.UDKCustomDirectory = Global_UDKCustomDirectory;
            LegendaryExplorerCoreLibSettings.Instance.TLKDefaultLanguage = Global_TLK_Language;
            LegendaryExplorerCoreLibSettings.Instance.TLKGenderIsMale = Global_TLK_IsMale;

            Loaded = true;
        }

        /// <summary>
        /// Commits settings to disk.
        /// </summary>
        public static void Save() => Save(throwOnError: false);

        private static void Save(bool throwOnError)
        {
            // Never before LoadSettings: what's in memory then is only the defaults, which would overwrite the user's settings (favorites, game
            // paths, completed setup). A process that never loads them (the tests, a tool that creates a window that saves) mustn't write them
            if (_deferSaving || !Loaded) return;
            var settingsJson = new Dictionary<string,object>();
                    settingsJson["mainwindow_disabletransparencyandanimations"] = MainWindow_DisableTransparencyAndAnimations.ToString();
                    settingsJson["mainwindow_favorites"] = MainWindow_Favorites.ToString();
                    settingsJson["mainwindow_taskbarpins"] = MainWindow_TaskbarPins.ToString();
                    settingsJson["mainwindow_completedinitialsetup"] = MainWindow_CompletedInitialSetup.ToString();
                    settingsJson["gestureanimationimporter_favoritetracks"] = GestureAnimationImporter_FavoriteTracks.ToString();
                    settingsJson["packageeditor_livefiltering"] = PackageEditor_LiveFiltering.ToString();
                    settingsJson["packageeditor_hideinterpreterhexbox"] = PackageEditor_HideInterpreterHexBox.ToString();
                    settingsJson["packageeditor_touchcomfymode"] = PackageEditor_TouchComfyMode.ToString();
                    settingsJson["packageeditor_showimpexpprefix"] = PackageEditor_ShowImpExpPrefix.ToString();
                    settingsJson["packageeditor_showexporttypeicons"] = PackageEditor_ShowExportTypeIcons.ToString();
                    settingsJson["packageeditor_showtreeentrysubtext"] = PackageEditor_ShowTreeEntrySubText.ToString();
                    settingsJson["packageeditor_showexperiments"] = PackageEditor_ShowExperiments.ToString();
                    settingsJson["packageeditor_defaultmemorysafeimportporting"] = PackageEditor_DefaultMemorySafeImportPorting.ToString();
                    settingsJson["packageeditor_movedlcmodtexturestocurrentdlctfcwhenporting"] = PackageEditor_MoveDlcModTexturesToCurrentDlcTfcWhenPorting.ToString();
                    settingsJson["packageeditor_boundexperimentshortcuts"] = PackageEditor_BoundExperimentShortcuts;
                    settingsJson["entryselector_usetreeview"] = EntrySelector_UseTreeView.ToString();
                    settingsJson["sequenceeditor_maxvarstringlength"] = SequenceEditor_MaxVarStringLength.ToString();
                    settingsJson["sequenceeditor_showparsedinfo"] = SequenceEditor_ShowParsedInfo.ToString();
                    settingsJson["sequenceeditor_autosaveviewv2"] = SequenceEditor_AutoSaveViewV2.ToString();
                    settingsJson["sequenceeditor_usesavedviews"] = SequenceEditor_UseSavedViews.ToString();
                    settingsJson["sequenceeditor_showoutputnumbers"] = SequenceEditor_ShowOutputNumbers.ToString();
                    settingsJson["sequenceeditor_backgroundcolor"] = SequenceEditor_BackgroundColor.ToString();
                    settingsJson["sequenceeditor_boxfillcolor"] = SequenceEditor_BoxFillColor.ToString();
                    settingsJson["sequenceeditor_titleboxcolor"] = SequenceEditor_TitleBoxColor.ToString();
                    settingsJson["sequenceeditor_commenttextcolor"] = SequenceEditor_CommentTextColor.ToString();
                    settingsJson["sequenceeditor_boxtextcolor"] = SequenceEditor_BoxTextColor.ToString();
                    settingsJson["sequenceeditor_connectioncolor"] = SequenceEditor_ConnectionColor.ToString();
                    settingsJson["sequenceeditor_varlinkcolor"] = SequenceEditor_VarLinkColor.ToString();
                    settingsJson["sequenceeditor_favorites_me1"] = SequenceEditor_Favorites_ME1.ToString();
                    settingsJson["sequenceeditor_favorites_me2"] = SequenceEditor_Favorites_ME2.ToString();
                    settingsJson["sequenceeditor_favorites_me3"] = SequenceEditor_Favorites_ME3.ToString();
                    settingsJson["sequenceeditor_favorites_le1"] = SequenceEditor_Favorites_LE1.ToString();
                    settingsJson["sequenceeditor_favorites_le2"] = SequenceEditor_Favorites_LE2.ToString();
                    settingsJson["sequenceeditor_favorites_le3"] = SequenceEditor_Favorites_LE3.ToString();
                    settingsJson["sequenceeditor_favorites_lmp"] = SequenceEditor_Favorites_LMP.ToString();
                    settingsJson["sequenceeditor_favorites_udk"] = SequenceEditor_Favorites_UDK.ToString();
                    settingsJson["soundplorer_reverseiddisplayendianness"] = Soundplorer_ReverseIDDisplayEndianness.ToString();
                    settingsJson["soundplorer_autoplayentriesonselection"] = Soundplorer_AutoplayEntriesOnSelection.ToString();
                    settingsJson["meshplorer_backgroundcolor"] = Meshplorer_BackgroundColor.ToString();
                    settingsJson["meshplorer_viewfirstperson"] = Meshplorer_ViewFirstPerson.ToString();
                    settingsJson["meshplorer_viewrotating"] = Meshplorer_ViewRotating.ToString();
                    settingsJson["meshplorer_view_solidenabled"] = Meshplorer_View_SolidEnabled.ToString();
                    settingsJson["meshplorer_viewwireframeenabled"] = Meshplorer_ViewWireframeEnabled.ToString();
                    settingsJson["actorpreview_backgroundcolor"] = ActorPreview_BackgroundColor.ToString();
                    settingsJson["morpheditor_showregionlabels"] = MorphEditor_ShowRegionLabels.ToString();
                    settingsJson["morpheditor_lightingpreset"] = MorphEditor_LightingPreset.ToString();
                    settingsJson["pathfindingeditor_shownodesizes"] = PathfindingEditor_ShowNodeSizes.ToString();
                    settingsJson["pathfindingeditor_showpathfindingnodeslayer"] = PathfindingEditor_ShowPathfindingNodesLayer.ToString();
                    settingsJson["pathfindingeditor_showactorslayer"] = PathfindingEditor_ShowActorsLayer.ToString();
                    settingsJson["pathfindingeditor_showartlayer"] = PathfindingEditor_ShowArtLayer.ToString();
                    settingsJson["pathfindingeditor_showsplineslayer"] = PathfindingEditor_ShowSplinesLayer.ToString();
                    settingsJson["pathfindingeditor_showeverythingelselayer"] = PathfindingEditor_ShowEverythingElseLayer.ToString();
                    settingsJson["pathfindingeditor_backgroundcolor"] = PathfindingEditor_BackgroundColor.ToString();
                    settingsJson["leveleditor_showstatsoverlay"] = LevelEditor_ShowStatsOverlay.ToString();
                    settingsJson["leveleditor_showcollision"] = LevelEditor_ShowCollision.ToString();
                    settingsJson["leveleditor_showselectedlightwireframe"] = LevelEditor_ShowSelectedLightWireframe.ToString();
                    settingsJson["leveleditor_showlighticons"] = LevelEditor_ShowLightIcons.ToString();
                    settingsJson["leveleditor_showlensflareicons"] = LevelEditor_ShowLensFlareIcons.ToString();
                    settingsJson["leveleditor_usegamemeshshaders"] = LevelEditor_UseGameMeshShaders.ToString();
                    settingsJson["leveleditor_unlit"] = LevelEditor_Unlit.ToString();
                    settingsJson["leveleditor_showemitters"] = LevelEditor_ShowEmitters.ToString();
                    settingsJson["leveleditor_showemittervfx"] = LevelEditor_ShowEmitterVfx.ToString();
                    settingsJson["leveleditor_showvolumes"] = LevelEditor_ShowVolumes.ToString();
                    settingsJson["leveleditor_showvolumetrics"] = LevelEditor_ShowVolumetrics.ToString();
                    settingsJson["pathfindingnetworkeditor_rotationarrowminzoom"] = PathfindingNetworkEditor_RotationArrowMinZoom.ToString();
                    settingsJson["leveleditor_cameraspeed"] = LevelEditor_CameraSpeed.ToString();
                    settingsJson["leveleditor_gamepadbindings"] = LevelEditor_GamepadBindings;
                    settingsJson["leveleditor_showselectionoutline"] = LevelEditor_ShowSelectionOutline.ToString();
                    settingsJson["leveleditor_showopenlevelspane"] = LevelEditor_ShowOpenLevelsPane.ToString();
                    settingsJson["leveleditor_showoutlinerpane"] = LevelEditor_ShowOutlinerPane.ToString();
                    settingsJson["leveleditor_showdetailspane"] = LevelEditor_ShowDetailsPane.ToString();
                    settingsJson["leveleditor_solidvolumes"] = LevelEditor_SolidVolumes.ToString();
                    settingsJson["leveleditor_volumecolors"] = LevelEditor_VolumeColors;
                    settingsJson["leveleditor_categoryvisibility"] = LevelEditor_CategoryVisibility;
                    settingsJson["lightmassbaker_openpreviewafterbake"] = LightmassBaker_OpenPreviewAfterBake.ToString();
                    settingsJson["assetdb_defaultgame"] = AssetDB_DefaultGame.ToString();
                    settingsJson["assetdbgame"] = AssetDBGame.ToString();
                    settingsJson["assetdbpath"] = AssetDBPath.ToString();
                    settingsJson["assetdb_hidemics"] = AssetDB_HideMICs.ToString();
                    settingsJson["assetdb_ambperfmasterpccpath"] = AssetDB_AmbPerfMasterPccPath.ToString();
                    settingsJson["coalescededitor_sourcepath"] = CoalescedEditor_SourcePath.ToString();
                    settingsJson["coalescededitor_destinationpath"] = CoalescedEditor_DestinationPath.ToString();
                    settingsJson["conditionalseditor_defaultgraphview"] = ConditionalsEditor_DefaultGraphView.ToString();
                    settingsJson["conditionalseditor_defaultview"] = ConditionalsEditor_DefaultView.ToString();
                    settingsJson["conditionalseditor_showreferencespane"] = ConditionalsEditor_ShowReferencesPane.ToString();
                    settingsJson["ploteditor_showreferencespane"] = PlotEditor_ShowReferencesPane.ToString();
                    settingsJson["wwisegrapheditor_autosaveview"] = WwiseGraphEditor_AutoSaveView.ToString();
                    settingsJson["wwisegrapheditor_backgroundcolor"] = WwiseGraphEditor_BackgroundColor.ToString();
                    settingsJson["wwisegrapheditor_boxfillcolor"] = WwiseGraphEditor_BoxFillColor.ToString();
                    settingsJson["wwisegrapheditor_titleboxcolor"] = WwiseGraphEditor_TitleBoxColor.ToString();
                    settingsJson["wwisegrapheditor_commenttextcolor"] = WwiseGraphEditor_CommentTextColor.ToString();
                    settingsJson["wwisegrapheditor_boxtextcolor"] = WwiseGraphEditor_BoxTextColor.ToString();
                    settingsJson["wwisegrapheditor_boxoutlinecolor"] = WwiseGraphEditor_BoxOutlineColor.ToString();
                    settingsJson["wwisegrapheditor_connectioncolor"] = WwiseGraphEditor_ConnectionColor.ToString();
                    settingsJson["binaryinterpreter_skipautoparsesizecheck"] = BinaryInterpreter_SkipAutoParseSizeCheck.ToString();
                    settingsJson["textureviewer_autoloadmip"] = TextureViewer_AutoLoadMip.ToString();
                    settingsJson["textureviewer_backgroundcolor"] = TextureViewer_BackgroundColor.ToString();
                    settingsJson["interpreter_limitarraypropertysize"] = Interpreter_LimitArrayPropertySize.ToString();
                    settingsJson["interpreter_advanceddisplay"] = Interpreter_AdvancedDisplay.ToString();
                    settingsJson["interpreter_colorize"] = Interpreter_Colorize.ToString();
                    settingsJson["interpreter_hidetopselector"] = Interpreter_HideTopSelector.ToString();
                    settingsJson["interpreter_hidequickmetadatabar"] = Interpreter_HideQuickMetadataBar.ToString();
                    settingsJson["soundpanel_loopaudio"] = Soundpanel_LoopAudio.ToString();
                    settingsJson["tlkeditor_opentabs"] = TLKEditor_OpenTabs;
                    settingsJson["tlkeditor_selectedtab"] = TLKEditor_SelectedTab.ToString();
                    settingsJson["dialogueeditor_rememberbulkcloneinterpreplacements"] = DialogueEditor_RememberBulkCloneInterpReplacements.ToString();
                    settingsJson["dialogueeditor_bulkcloneinterpreplacements"] = DialogueEditor_BulkCloneInterpReplacements;
                    settingsJson["dialogueeditor_rememberbulkinterpreplacements"] = DialogueEditor_RememberBulkInterpReplacements.ToString();
                    settingsJson["dialogueeditor_bulkinterpreplacements"] = DialogueEditor_BulkInterpReplacements;
                    settingsJson["tfccompactor_laststagingpath"] = TFCCompactor_LastStagingPath.ToString();
                    settingsJson["global_propertyparsing_parseunknownarraytypeasobject"] = Global_PropertyParsing_ParseUnknownArrayTypeAsObject.ToString();
                    settingsJson["global_analytics_enabled"] = Global_Analytics_Enabled.ToString();
                    settingsJson["global_theme"] = Global_Theme.ToString();
                    settingsJson["global_useownerfriendlynames"] = Global_UseOwnerFriendlyNames.ToString();
                    settingsJson["global_useorbitcameracontrols"] = Global_UseOrbitCameraControls.ToString();
                    settingsJson["global_me1directory"] = Global_ME1Directory.ToString();
                    settingsJson["global_me2directory"] = Global_ME2Directory.ToString();
                    settingsJson["global_me3directory"] = Global_ME3Directory.ToString();
                    settingsJson["global_ledirectory"] = Global_LEDirectory.ToString();
                    settingsJson["global_udkcustomdirectory"] = Global_UDKCustomDirectory.ToString();
                    settingsJson["global_tlk_language"] = Global_TLK_Language.ToString();
                    settingsJson["global_tlk_ismale"] = Global_TLK_IsMale.ToString();
                    settingsJson["global_lastuseddirectories"] = Global_LastUsedDirectories;
                    settingsJson["experimentsbrowser_lastusedexperiments"] = ExperimentsBrowser_LastUsedExperiments;
                    settingsJson["customstartupfiles"] = CustomStartupFiles;
                    settingsJson["customassetdirectories"] = CustomAssetDirectories;
                    settingsJson["scriptide_activetheme"] = ScriptIDE_ActiveTheme.ToString();
                    settingsJson["scriptide_savedthemes"] = ScriptIDE_SavedThemes;
                    settingsJson["development_repositorypath"] = Development_RepositoryPath.ToString();
                    settingsJson["development_buildconfiguration"] = Development_BuildConfiguration.ToString();
                    settingsJson["development_githubaccount"] = Development_GitHubAccount.ToString();

            // Retain the old key for downgrade compatibility. New versions read
            // Global_Theme; older versions still receive a meaningful dark-mode value.
            settingsJson["global_darkmode_enabled"] = Global_DarkMode_Enabled.ToString();

            var settingsText = JsonConvert.SerializeObject(settingsJson, Formatting.Indented);
            try
            {
                lock (settingsSyncObj) {
                    File.WriteAllText(AppSettingsFile, settingsText);
                }
            }
            catch (Exception e)
            {
                if (throwOnError) throw;
                Debug.WriteLine($"Could not save settings: {e.Message}");
            }
        }
    }
}
