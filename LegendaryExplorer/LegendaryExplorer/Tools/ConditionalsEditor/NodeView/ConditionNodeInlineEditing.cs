using System.Windows;
using System.Windows.Input;

namespace LegendaryExplorer.Tools.ConditionalsEditor.NodeView
{
    /// <summary>
    /// Prevents mouse interactions on inline editors inside Nodify nodes from triggering node drags or canvas zoom.
    /// </summary>
    public static class ConditionNodeInlineEditing
    {
        public static readonly DependencyProperty IsEditorProperty = DependencyProperty.RegisterAttached(
            "IsEditor", typeof(bool), typeof(ConditionNodeInlineEditing), new PropertyMetadata(false, OnIsEditorChanged));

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
            // Keep Alt+Click free for wire/pin breaking, and keep right-click free for context menus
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
