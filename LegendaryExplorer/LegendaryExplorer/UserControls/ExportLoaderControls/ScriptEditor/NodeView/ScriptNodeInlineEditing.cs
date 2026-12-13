using System.Windows;
using System.Windows.Input;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.NodeView
{
    /// <summary>
    /// Prevents mouse interactions on inline editors inside Nodify nodes from triggering node drags.
    /// </summary>
    public static class ScriptNodeInlineEditing
    {
        public static readonly DependencyProperty IsEditorProperty = DependencyProperty.RegisterAttached(
            "IsEditor", typeof(bool), typeof(ScriptNodeInlineEditing), new PropertyMetadata(false, OnIsEditorChanged));

        public static bool GetIsEditor(DependencyObject element) => (bool)element.GetValue(IsEditorProperty);
        public static void SetIsEditor(DependencyObject element, bool value) => element.SetValue(IsEditorProperty, value);

        private static void OnIsEditorChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
        {
            if (obj is not UIElement element)
            {
                return;
            }

            if ((bool)args.NewValue)
            {
                element.MouseDown += StopMouse;
                element.MouseUp += StopMouse;
            }
            else
            {
                element.MouseDown -= StopMouse;
                element.MouseUp -= StopMouse;
            }
        }

        private static void StopMouse(object sender, MouseEventArgs e)
        {
            if (e is MouseButtonEventArgs btn && btn.ChangedButton == MouseButton.Right)
            {
                return;
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                return;
            }

            e.Handled = true;
        }
    }
}
