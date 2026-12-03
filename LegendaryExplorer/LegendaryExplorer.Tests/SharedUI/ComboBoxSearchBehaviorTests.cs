using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xceed.Wpf.Toolkit;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace LegendaryExplorer.Tests.SharedUI;

[TestClass]
public class ComboBoxSearchBehaviorTests
{
    private static void VerifyReadOnlyWatermarkDropdownSearchRemainsEditable()
    {
        var watermarkComboBox = new LegendaryExplorer.SharedUI.Controls.WatermarkComboBox
        {
            ItemsSource = new[] { "cat002_asari_pilot9", "Shepard", "Liara" },
            Width = 180,
            Watermark = "Filter by Speaker"
        };
        var window = CreateTestWindow(watermarkComboBox);
        ComboBox comboBox = null;
        try
        {
            window.Show();
            FlushDispatcher();
            comboBox = FindVisualDescendant<ComboBox>(watermarkComboBox, _ => true);
            Assert.IsNotNull(comboBox);
            Assert.IsTrue(comboBox.IsReadOnly);

            comboBox.IsDropDownOpen = true;
            FlushDispatcher();
            TextBox searchBox = FindSearchBox(GetPopup(comboBox));
            Assert.IsNotNull(searchBox);
            Assert.IsFalse(searchBox.IsReadOnly, "The popup filter must not inherit the dropdown's read-only setting.");

            searchBox.AppendText("pilot");
            FlushDispatcher();
            CollectionAssert.AreEqual(new[] { "cat002_asari_pilot9" }, comboBox.Items.Cast<string>().ToArray());

            comboBox.IsDropDownOpen = false;
            FlushDispatcher();
            CollectionAssert.AreEqual(new[] { "cat002_asari_pilot9", "Shepard", "Liara" }, comboBox.Items.Cast<string>().ToArray());
            Assert.IsTrue(comboBox.IsReadOnly, "The dropdown itself should remain read-only.");
        }
        finally
        {
            if (comboBox != null)
            {
                comboBox.IsDropDownOpen = false;
            }
            window.Close();
        }
    }

    [STATestMethod]
    public void DropdownSearchFiltersRestoresAndSupportsCheckComboBoxItems()
    {
        EnsureApplicationResources();
        VerifyReadOnlyWatermarkDropdownSearchRemainsEditable();

        var comboBox = new ComboBox
        {
            ItemsSource = new[] { "Alpha", "Beta", "Gamma", "Delta" },
            Width = 180
        };
        comboBox.Items.Filter = item => !Equals(item, "Delta");
        var checkComboBox = new CheckComboBox
        {
            ItemsSource = new[] { "Public", "Standalone", "Transactional" },
            Width = 180
        };
        var toolbarComboBox = new ComboBox
        {
            ItemsSource = new[] { "One", "Two", "Three" },
            Width = 180
        };
        var watermarkComboBox = new WatermarkComboBox
        {
            ItemsSource = new[] { "Paragon", "Renegade" },
            Width = 180,
            Watermark = "Alignment"
        };
        var propertyGridComboBox = new PropertyGridEditorComboBox
        {
            ItemsSource = new[] { "Default", "Custom" },
            Width = 180
        };
        var toolbar = new ToolBar { Items = { toolbarComboBox } };
        var content = new StackPanel { Children = { comboBox, checkComboBox, toolbar, watermarkComboBox, propertyGridComboBox } };

        var window = CreateTestWindow(content);
        try
        {
            window.Show();

            comboBox.IsDropDownOpen = true;
            FlushDispatcher();

            Assert.IsTrue(comboBox.IsLoaded, "The test dropdown should be loaded.");
            Popup popup = GetPopup(comboBox);
            Assert.IsNotNull(popup, "The dropdown template should contain a popup.");
            TextBox searchBox = FindSearchBox(popup);
            Assert.IsNotNull(searchBox, "The dropdown should contain a filter box.");

            searchBox.Text = "mm";
            FlushDispatcher();
            CollectionAssert.AreEqual(new[] { "Gamma" }, comboBox.Items.Cast<string>().ToArray());

            comboBox.IsDropDownOpen = false;
            FlushDispatcher();
            CollectionAssert.AreEqual(new[] { "Alpha", "Beta", "Gamma" }, comboBox.Items.Cast<string>().ToArray(),
                "Closing the dropdown should restore its original filter.");

            checkComboBox.IsDropDownOpen = true;
            FlushDispatcher();
            searchBox = FindSearchBox(GetPopup(checkComboBox));
            Assert.IsNotNull(searchBox, "The checkable dropdown should contain a filter box.");

            searchBox.Text = "stand";
            FlushDispatcher();
            CollectionAssert.AreEqual(new[] { "Standalone" }, checkComboBox.Items.Cast<string>().ToArray());

            checkComboBox.IsDropDownOpen = false;
            toolbarComboBox.IsDropDownOpen = true;
            FlushDispatcher();
            Assert.IsNotNull(FindSearchBox(GetPopup(toolbarComboBox)),
                "A ComboBox using the toolbar style should contain a filter box.");

            toolbarComboBox.IsDropDownOpen = false;
            watermarkComboBox.IsDropDownOpen = true;
            FlushDispatcher();
            Assert.IsNotNull(FindSearchBox(GetPopup(watermarkComboBox)),
                "A watermark dropdown should contain a filter box.");

            watermarkComboBox.IsDropDownOpen = false;
            propertyGridComboBox.IsDropDownOpen = true;
            FlushDispatcher();
            Assert.IsNotNull(FindSearchBox(GetPopup(propertyGridComboBox)),
                "A property-grid dropdown should contain a filter box.");

            propertyGridComboBox.IsDropDownOpen = false;
            Application.Current.Resources.MergedDictionaries[0] = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/DarkTheme.xaml", UriKind.Relative));
            var darkThemeComboBox = new ComboBox
            {
                ItemsSource = new[] { "Mass Effect", "Mass Effect 2", "Mass Effect 3" },
                Width = 180
            };
            content.Children.Add(darkThemeComboBox);
            FlushDispatcher();
            darkThemeComboBox.IsDropDownOpen = true;
            FlushDispatcher();
            searchBox = FindSearchBox(GetPopup(darkThemeComboBox));
            Assert.IsNotNull(searchBox, "A dark-theme dropdown should contain a filter box.");

            searchBox.Text = "3";
            FlushDispatcher();
            CollectionAssert.AreEqual(new[] { "Mass Effect 3" }, darkThemeComboBox.Items.Cast<string>().ToArray());
            darkThemeComboBox.IsDropDownOpen = false;

            VerifyDarkThemeComboBoxVirtualizesLargeDropdown(content);
            VerifyInlineEditableWatermarkComboBoxSearchesWithoutOpeningFirst(content);
        }
        finally
        {
            watermarkComboBox.IsDropDownOpen = false;
            propertyGridComboBox.IsDropDownOpen = false;
            toolbarComboBox.IsDropDownOpen = false;
            checkComboBox.IsDropDownOpen = false;
            comboBox.IsDropDownOpen = false;
            window.Close();
        }
    }

    private static void VerifyDarkThemeComboBoxVirtualizesLargeDropdown(StackPanel content)
    {
        const int speakerCount = 3000;
        var speakers = Enumerable.Range(0, speakerCount).Select(i => $"speaker_{i:D4}").ToArray();
        var largeComboBox = new ComboBox
        {
            ItemsSource = speakers,
            Width = 180
        };
        content.Children.Add(largeComboBox);
        FlushDispatcher();

        try
        {
            largeComboBox.IsDropDownOpen = true;
            FlushDispatcher();

            Popup popup = GetPopup(largeComboBox);
            Assert.IsNotNull(popup);
            int realizedItems = CountVisualDescendants<ComboBoxItem>(popup.Child);
            Assert.IsGreaterThan(0, realizedItems, "Opening the dropdown should realize visible items.");
            Assert.IsLessThan(100, realizedItems,
                $"Dark-theme ComboBox must virtualize large lists instead of realizing all {speakerCount} items (realized {realizedItems}).");
        }
        finally
        {
            largeComboBox.IsDropDownOpen = false;
            content.Children.Remove(largeComboBox);
        }
    }

    private static void VerifyInlineEditableWatermarkComboBoxSearchesWithoutOpeningFirst(StackPanel content)
    {
        var speakers = new List<string> { "cat002_asari_pilot9", "Shepard", "Shepard_Clone", "Liara" };
        speakers.AddRange(Enumerable.Range(0, 1500).Select(i => $"npc_citizen_{i:D4}"));

        var speakerFilter = new LegendaryExplorer.SharedUI.Controls.WatermarkComboBox
        {
            ItemsSource = speakers,
            MinWidth = 170,
            MaxWidth = 260,
            Watermark = "Filter by Speaker",
            IsReadOnly = false
        };
        var hostPanel = new StackPanel { Orientation = Orientation.Horizontal };
        hostPanel.Children.Add(speakerFilter);
        content.Children.Add(hostPanel);
        FlushDispatcher();

        ComboBox comboBox = FindVisualDescendant<ComboBox>(speakerFilter, _ => true);
        Assert.IsNotNull(comboBox);
        Assert.IsFalse(comboBox.IsReadOnly, "Inline-searchable WatermarkComboBox must not be read-only.");
        Assert.IsFalse(comboBox.IsDropDownOpen, "Dropdown should start closed.");

        comboBox.ApplyTemplate();
        var editableTextBox = comboBox.Template.FindName("PART_EditableTextBox", comboBox) as TextBox;
        var watermark = speakerFilter.FindName("PART_Watermark") as TextBlock;
        Assert.IsNotNull(editableTextBox);
        Assert.IsNotNull(watermark);
        Assert.AreEqual(Visibility.Visible, watermark.Visibility);

        try
        {
            // Simulate typing directly into the closed box character by character without expanding first.
            foreach (char ch in "pilot")
            {
                int caret = editableTextBox.SelectionStart;
                string before = editableTextBox.Text.Substring(0, caret);
                string after = editableTextBox.Text.Substring(caret + editableTextBox.SelectionLength);
                editableTextBox.Text = before + ch + after;
                editableTextBox.SelectionStart = caret + 1;
                editableTextBox.SelectionLength = 0;
                FlushDispatcher();
            }

            Assert.AreEqual("pilot", editableTextBox.Text, "Opening the dropdown while typing must not overwrite previous characters.");
            Assert.IsTrue(comboBox.IsDropDownOpen, "Typing directly into the box should automatically show matching speakers.");
            Assert.AreEqual(Visibility.Collapsed, watermark.Visibility, "Watermark must hide while search text is present.");
            Assert.IsNull(FindSearchBox(GetPopup(comboBox)), "Inline-searchable WatermarkComboBox should not inject a duplicate popup filter box.");
            CollectionAssert.AreEqual(new[] { "cat002_asari_pilot9" }, comboBox.Items.Cast<string>().ToArray());

            // Pressing Enter commits the best match and restores the full speaker list for next time.
            comboBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(comboBox)!, 0, Key.Enter)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            });
            FlushDispatcher();

            Assert.AreEqual("cat002_asari_pilot9", speakerFilter.SelectedItem);
            Assert.IsFalse(comboBox.IsDropDownOpen);
            Assert.HasCount(speakers.Count, comboBox.Items);

            // Opening the dropdown directly should also virtualize the 1,500+ speaker entries.
            var openWatch = System.Diagnostics.Stopwatch.StartNew();
            comboBox.IsDropDownOpen = true;
            FlushDispatcher();
            openWatch.Stop();
            int realizedItems = CountVisualDescendants<ComboBoxItem>(GetPopup(comboBox)?.Child);
            Assert.IsGreaterThan(0, realizedItems);
            Assert.IsLessThan(100, realizedItems, $"Speaker dropdown must virtualize items (realized {realizedItems}).");
            Assert.IsLessThan(500, openWatch.ElapsedMilliseconds, $"Opening virtualized speaker dropdown took {openWatch.ElapsedMilliseconds} ms.");
            comboBox.IsDropDownOpen = false;
            FlushDispatcher();

            // Clearing the selection and text restores the watermark.
            speakerFilter.SelectedIndex = -1;
            speakerFilter.Text = string.Empty;
            FlushDispatcher();
            Assert.IsNull(speakerFilter.SelectedItem);
            Assert.AreEqual(string.Empty, editableTextBox.Text);
            Assert.AreEqual(Visibility.Visible, watermark.Visibility);
        }
        finally
        {
            comboBox.IsDropDownOpen = false;
            content.Children.Remove(hostPanel);
        }
    }

    private static int CountVisualDescendants<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null)
        {
            return 0;
        }

        int count = 0;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T)
            {
                count++;
            }

            count += CountVisualDescendants<T>(child);
        }

        return count;
    }

    private static void EnsureApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(App).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static Window CreateTestWindow(UIElement content) => new()
    {
        Content = content,
        Width = 240,
        Height = 210,
        Left = -10000,
        Top = -10000,
        ShowActivated = false,
        ShowInTaskbar = false
    };

    private static Popup GetPopup(Control control)
    {
        control.ApplyTemplate();
        return control.Template.FindName("PART_Popup", control) as Popup
               ?? control.Template.FindName("Popup", control) as Popup;
    }

    private static TextBox FindSearchBox(Popup popup) =>
        FindVisualDescendant<TextBox>(popup?.Child, textBox =>
            AutomationProperties.GetName(textBox) == "Filter dropdown items");

    private static T FindVisualDescendant<T>(DependencyObject parent, Func<T, bool> predicate) where T : DependencyObject
    {
        if (parent == null)
        {
            return null;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T result && predicate(result))
            {
                return result;
            }

            result = FindVisualDescendant(child, predicate);
            if (result != null)
            {
                return result;
            }
        }

        return null;
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
