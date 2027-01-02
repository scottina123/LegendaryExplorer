using System.Windows;
using LegendaryExplorer.SharedUI.Bases;

namespace LegendaryExplorer.Tools.VfxCreator.UI;

public enum CreateEmitterWorkflowChoice
{
    Cancel,
    UseExistingVfx,
    VfxCreator
}

public partial class CreateEmitterChoiceDialog : TrackingNotifyPropertyChangedWindowBase
{
    public CreateEmitterWorkflowChoice Choice { get; private set; } = CreateEmitterWorkflowChoice.Cancel;

    public CreateEmitterChoiceDialog() : base("Create Emitter Choice", false)
    {
        InitializeComponent();
    }

    public static CreateEmitterWorkflowChoice Prompt(Window owner)
    {
        var dialog = new CreateEmitterChoiceDialog { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Choice : CreateEmitterWorkflowChoice.Cancel;
    }

    private void UseExisting_Click(object sender, RoutedEventArgs e)
    {
        Choice = CreateEmitterWorkflowChoice.UseExistingVfx;
        DialogResult = true;
    }

    private void VfxCreator_Click(object sender, RoutedEventArgs e)
    {
        Choice = CreateEmitterWorkflowChoice.VfxCreator;
        DialogResult = true;
    }
}
