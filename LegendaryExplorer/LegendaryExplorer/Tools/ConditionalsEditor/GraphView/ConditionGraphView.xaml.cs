using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.ConditionalsEditor.GraphView
{
    /// <summary>
    /// Interaction logic for ConditionGraphView.xaml
    /// </summary>
    public partial class ConditionGraphView : UserControl
    {
        public ConditionGraphView()
        {
            InitializeComponent();
        }

        private void PickPlotForNode_Click(object sender, RoutedEventArgs e)
        {
            object context = (sender as FrameworkElement)?.DataContext;
            Window owner = Window.GetWindow(this);
            MEGame game = owner is ConditionalsEditorWindow cndWin
                ? AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(cndWin.CurrentFilePath, MEGame.LE3)
                : AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3);

            if (context is ConditionLeafViewModel leaf)
            {
                PlotRecordType initialType = ToPlotRecordType(leaf.PlotType);
                int? currentId = leaf.PlotIndex >= 0 ? leaf.PlotIndex : null;
                if (!PlotPickerDialog.TryPickPlot(owner, game, initialType, out int pickedId, out PlotRecordType pickedType, currentId))
                {
                    return;
                }

                if (TryToPlotVarType(pickedType, out PlotVarType newVarType) && leaf.PlotType != newVarType)
                {
                    leaf.PlotType = newVarType;
                }
                leaf.PlotIndex = pickedId;
            }
            else if (context is PlotRefExpressionViewModel plotRef)
            {
                PlotRecordType initialType = ToPlotRecordType(plotRef.PlotType);
                int? currentId = plotRef.PlotIndex >= 0 ? plotRef.PlotIndex : null;
                if (!PlotPickerDialog.TryPickPlot(owner, game, initialType, out int pickedId, out PlotRecordType pickedType, currentId))
                {
                    return;
                }

                if (TryToPlotVarType(pickedType, out PlotVarType newVarType) && plotRef.PlotType != newVarType)
                {
                    plotRef.PlotType = newVarType;
                }
                plotRef.PlotIndex = pickedId;
            }
        }

        private static PlotRecordType ToPlotRecordType(PlotVarType varType) => varType switch
        {
            PlotVarType.Int => PlotRecordType.Int,
            PlotVarType.Float => PlotRecordType.Float,
            _ => PlotRecordType.Bool
        };

        private static bool TryToPlotVarType(PlotRecordType recordType, out PlotVarType varType)
        {
            switch (recordType)
            {
                case PlotRecordType.Bool:
                    varType = PlotVarType.Bool;
                    return true;
                case PlotRecordType.Int:
                    varType = PlotVarType.Int;
                    return true;
                case PlotRecordType.Float:
                    varType = PlotVarType.Float;
                    return true;
                default:
                    varType = PlotVarType.Bool;
                    return false;
            }
        }
    }
}
