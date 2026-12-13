using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Dialogs;

[TestClass]
public class ChoiceDialogTests
{
    public enum TextureChoice
    {
        MoveToTfc,
        KeepInPackage,
        Skip
    }

    [STATestMethod]
    [DataRow(0, TextureChoice.MoveToTfc)]
    [DataRow(1, TextureChoice.KeepInPackage)]
    [DataRow(2, TextureChoice.Skip)]
    public void ClickingAnOptionReturnsThatOptionAndAcceptsDialog(int optionIndex, TextureChoice expected)
    {
        ChoiceOption<TextureChoice>[] options =
        [
            new(TextureChoice.MoveToTfc, "Move to TFC", "Stores textures in a TFC.", isDefault: true),
            new(TextureChoice.KeepInPackage, "Keep in .pcc", "Stores textures in each package."),
            new(TextureChoice.Skip, "Skip textures")
        ];

        var dialog = CreateDialog("Texture Storage", "Choose how to store textures.", options,
            heading: "Port files", details: "BioP_Test.pcc", optionsHeading: "Select an option:");
        try
        {
            bool? result = ClickOption(dialog, optionIndex);
            Assert.IsTrue(result);
            Assert.AreEqual(optionIndex, dialog.SelectedIndex);
            Assert.AreSame(options[optionIndex], dialog.SelectedOption);
            Assert.AreEqual(expected, dialog.SelectedValue);
        }
        finally
        {
            dialog.Close();
        }
    }

    [STATestMethod]
    public void ClickingCancelOrClosingClearsSelectionAndReturnsFalse()
    {
        ChoiceOption<string>[] options =
        [
            new("a", "Option A", isDefault: true),
            new("b", "Option B")
        ];

        var cancelDialog = CreateDialog("Pick one", "Choose an option.", options);
        try
        {
            cancelDialog.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                ((Button)cancelDialog.FindName("CancelButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }));
            Assert.AreNotEqual(true, cancelDialog.ShowDialog());
            Assert.IsNull(cancelDialog.SelectedOption);
            Assert.IsNull(cancelDialog.SelectedValue);
            Assert.AreEqual(-1, cancelDialog.SelectedIndex);
        }
        finally
        {
            cancelDialog.Close();
        }

        var closeDialog = CreateDialog("Pick one", "Choose an option.", options);
        try
        {
            closeDialog.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(closeDialog.Close));
            Assert.AreNotEqual(true, closeDialog.ShowDialog());
            Assert.IsNull(closeDialog.SelectedOption);
            Assert.AreEqual(-1, closeDialog.SelectedIndex);
        }
        finally
        {
            closeDialog.Close();
        }
    }

    [STATestMethod]
    public void DisabledOptionCannotBeSelectedAndDoesNotBecomeDefault()
    {
        ChoiceOption<string>[] options =
        [
            new("disabled", "Disabled default", isDefault: true, isEnabled: false),
            new("enabled", "Enabled default", isDefault: true, isEnabled: true),
            new("extra", "Extra default", isDefault: true, isEnabled: true)
        ];

        var dialog = CreateDialog("Defaults", "Only first enabled default should be default.", options);
        try
        {
            Assert.IsFalse(dialog.OptionItems[0].IsEffectiveDefault);
            Assert.IsTrue(dialog.OptionItems[1].IsEffectiveDefault);
            Assert.IsFalse(dialog.OptionItems[2].IsEffectiveDefault);

            Assert.AreNotEqual(true, ClickOption(dialog, 0));
            Assert.IsNull(dialog.SelectedOption);
            Assert.AreEqual(-1, dialog.SelectedIndex);
        }
        finally
        {
            dialog.Close();
        }
    }

    [STATestMethod]
    public void OptionalSectionsHideWhenOmittedAndShowWhenProvided()
    {
        ChoiceOption<int>[] options =
        [
            new(1, "First"),
            new(2, "Second")
        ];

        var minimal = CreateDialog("Minimal", "Just a message.", options, cancelText: null);
        try
        {
            Assert.IsFalse(minimal.HasHeading);
            Assert.IsTrue(minimal.HasMessage);
            Assert.IsFalse(minimal.HasDetails);
            Assert.IsFalse(minimal.HasOptionsHeading);
            Assert.IsFalse(minimal.HasIcon);
            Assert.IsFalse(minimal.ShowCancelButton);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)minimal.FindName("HeadingText")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)minimal.FindName("MessageText")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)minimal.FindName("DetailsBorder")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)minimal.FindName("OptionsHeadingText")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)minimal.FindName("IconImage")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)minimal.FindName("FooterBar")).Visibility);
        }
        finally
        {
            minimal.Close();
        }

        var full = CreateDialog("Full", "Message text.", options,
            heading: "Heading text",
            details: "Line 1\nLine 2",
            optionsHeading: "Pick an action:",
            cancelText: "Abort",
            icon: MessageBoxImage.Question);
        try
        {
            Assert.IsTrue(full.HasHeading);
            Assert.IsTrue(full.HasMessage);
            Assert.IsTrue(full.HasDetails);
            Assert.IsTrue(full.HasOptionsHeading);
            Assert.IsTrue(full.HasIcon);
            Assert.IsTrue(full.ShowCancelButton);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)full.FindName("HeadingText")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)full.FindName("MessageText")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)full.FindName("DetailsBorder")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)full.FindName("OptionsHeadingText")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)full.FindName("IconImage")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)full.FindName("FooterBar")).Visibility);
        }
        finally
        {
            full.Close();
        }
    }

    [STATestMethod]
    public void BuildClipboardTextIncludesAllPopulatedSections()
    {
        ChoiceOption<string>[] options =
        [
            new("tfc", "Move to Textures_DLC_MOD_Test.tfc", "Reuses existing textures."),
            new("pcc", "Keep in .pcc files")
        ];

        var dialog = CreateDialog("Port LE2 level to LE3", "Info message.", options,
            heading: "Port 2 files",
            details: "BioP_Test.pcc",
            optionsHeading: "Choose where to store textures:");
        try
        {
            string clipboard = dialog.BuildClipboardText();
            StringAssert.Contains(clipboard, "Port LE2 level to LE3");
            StringAssert.Contains(clipboard, "Port 2 files");
            StringAssert.Contains(clipboard, "Info message.");
            StringAssert.Contains(clipboard, "BioP_Test.pcc");
            StringAssert.Contains(clipboard, "Choose where to store textures:");
            StringAssert.Contains(clipboard, "- Move to Textures_DLC_MOD_Test.tfc");
            StringAssert.Contains(clipboard, "  Reuses existing textures.");
            StringAssert.Contains(clipboard, "- Keep in .pcc files");
        }
        finally
        {
            dialog.Close();
        }
    }

    [STATestMethod]
    public void ConstructorRejectsMissingOrEmptyOptions()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            new ChoiceDialog(null, "Title", "Message", null));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new ChoiceDialog(null, "Title", "Message", Array.Empty<ChoiceOption>()));
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            new ChoiceDialog(null, "Title", "Message", new ChoiceOption[] { null }));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new ChoiceOption("val", "   "));
    }

    private static ChoiceDialog CreateDialog(
        string title,
        string message,
        IEnumerable<ChoiceOption> options,
        string heading = null,
        string details = null,
        string optionsHeading = null,
        string cancelText = "Cancel",
        MessageBoxImage icon = MessageBoxImage.None) =>
        new(null, title, message, options, heading, details, optionsHeading, cancelText, icon)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false,
            ShowActivated = false,
            Opacity = 0
        };

    private static bool? ClickOption(ChoiceDialog dialog, int index)
    {
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var itemsControl = (ItemsControl)dialog.FindName("OptionsItemsControl");
            itemsControl.ApplyTemplate();
            DependencyObject container = itemsControl.ItemContainerGenerator.ContainerFromIndex(index);
            Button button = FindVisualChild<Button>(container);
            Assert.IsNotNull(button, $"Expected a button for option index {index}.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        }));
        return dialog.ShowDialog();
    }

    private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is null) return null;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualChild<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
