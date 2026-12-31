using System.Windows;
using System.Windows.Controls;

namespace LegendaryExplorer.Tools.LevelEditor;

public partial class LightPanel : UserControl
{
    public LightPanel() => InitializeComponent();

    private LevelEditor Editor => (LevelEditor)Window.GetWindow(this);

    private void IrrelevantLightMode_Click(object sender, RoutedEventArgs e) => Editor?.BeginIrrelevantLightModeForSelectedLight();
}
