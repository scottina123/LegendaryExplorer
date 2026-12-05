# Agent rules for this fork

These rules apply to every coding agent working in this repository (Claude Code, Copilot, Codex, Cursor and others).

## Log every change in PENDING_CHANGELOG.md

The owner pushes with LEX's **Settings > Development > Push to Beta**. That tab fills in the commit message from `PENDING_CHANGELOG.md` at the repository root, so the message is already written by the time they push. A successful push removes the entries it committed.

**Whenever you change files in this repository, add an entry for that change before you finish your turn.**

- **Where:** `PENDING_CHANGELOG.md` in the root of the main checkout. It is gitignored, so never commit or stage it.
  - In a `git worktree` (for example a Claude Code worktree session), write to the main checkout's file, not the worktree's. Its folder is the parent of `git rev-parse --path-format=absolute --git-common-dir`.
  - Create the file if it doesn't exist.
- **Format:** one entry per change.
  - The first line is `- ` followed by a summary: imperative mood, at most about 72 characters, the way a commit subject is written. For example: `- Give the fork its own AppData folder`.
  - Detail lines go underneath, indented by two spaces. Say what changed and why, in terms the owner would recognise, and name the main files touched.
  - Plain lines only: no headings, dates or agent names.
- **Append** to the end of the file. Never remove or rewrite another agent's entries.
  - If you change the same thing again later in the same task, update your own entry rather than adding a near-duplicate.
  - If you undo your change completely, remove your entry.
- **If you commit the change yourself** (only when asked), remove the entry that commit covers in the same step, so it isn't committed twice.
- Skip changes that touch nothing tracked by git: scratch files, files outside the repository, build output.

## No Xceed: convert upstream Xceed UI to WPF during merges

This fork removed the Xceed Extended WPF Toolkit completely (commit `00aad86f0`). That covers the `Xceed.Wpf.Toolkit` project, every `xctk:` control, and the Xceed styles in the theme dictionaries. Upstream (ME3Tweaks/LegendaryExplorer, remote `upstream`) still uses Xceed. So any merge, cherry-pick or rebase from upstream can bring it back.

**When you take changes from upstream, Xceed must not come back.** Convert every piece of Xceed UI the incoming changes contain to the fork's WPF controls before you finish the merge. Do not just leave it there or comment it out.

### What to do

1. **Keep the toolkit deleted.**
   - If a conflict involves `LegendaryExplorer/Xceed.Wpf.Toolkit/`, resolve it as deleted.
   - Do not re-add the `Xceed.Wpf.Toolkit` ProjectReference to `LegendaryExplorer.csproj`, or the project to `LegendaryExplorer.sln`/`.slnx`.
   - Do not add any Xceed NuGet package (`Extended.Wpf.Toolkit`, `Xceed.*`).
2. **Convert each Xceed usage** the merge brings in:

   | Upstream (Xceed) | Fork replacement |
   |---|---|
   | `xmlns:xctk="http://schemas.xceed.com/wpf/xaml/toolkit"` (or a `clr-namespace:Xceed...` xmlns) | `xmlns:lexui="clr-namespace:LegendaryExplorer.SharedUI.Controls"` |
   | `xctk:IntegerUpDown`, `ByteUpDown`, `SingleUpDown`, `DoubleUpDown` | `lexui:` control of the same name |
   | Another numeric up/down (`LongUpDown`, `DecimalUpDown`, `ShortUpDown`, ...) | Add `public class LongUpDown : NumericUpDown<long> { }` (and so on) in `SharedUI/Controls/NumericUpDown.cs`. It takes the shared `NumericUpDownBase` style automatically. |
   | `xctk:WatermarkTextBox` | `lexui:WatermarkTextBox`, or a `TextBox` with `lexui:Watermark.Content="..."` |
   | `xctk:WatermarkComboBox` | `ComboBox` with `lexui:Watermark.Content="..."` |
   | `xctk:BusyIndicator`, `DropDownButton`, `SplitButton`, `ColorPicker`, `ColorCanvas`, `CheckListBox`, `CheckComboBox` | `lexui:` control of the same name |
   | `Xceed.Wpf.Toolkit.MessageBox` | `LegendaryExplorer.SharedUI.ThemedMessageBox` |
   | `using Xceed.Wpf.Toolkit;` / `.Primitives` | `using LegendaryExplorer.SharedUI.Controls;` |
   | Anything else (`PropertyGrid`, `DateTimePicker`, `TimeSpanUpDown`, `RichTextBox` formatters, ...) | Rebuild that UI from standard WPF controls. If several places need it, add a shared control as described in the next step. |

3. **New shared controls**
   - Put them in `LegendaryExplorer/SharedUI/Controls/`.
   - Put their default style in `LegendaryExplorer/Themes/Generic.xaml`.
   - Colour them only with `DynamicResource` `SystemColors` keys (`WindowBrushKey`, `ControlBrushKey`, `ControlTextBrushKey`, `ActiveBorderBrushKey`, `HighlightBrushKey`, `GrayTextBrushKey`, ...). The dark, LegendaryDark and AudemusDark themes then style them automatically.
   - Never add per-control styles for them to `DarkTheme.xaml`, `LightTheme.xaml` or `AppResources.xaml`.
   - Never re-add upstream's Xceed theme styles.
4. **WPF traps with controls from this assembly**
   - Name them with `x:Name`, not `Name`. A plain `Name=` on a same-assembly type generates no field, which gives CS0103 errors.
   - XAML event handlers on them are connected by name at runtime and need the event's **exact** argument type. For example, `SelectedColorChanged` needs `RoutedPropertyChangedEventArgs<Color?>`, and `ValueChanged` needs `RoutedPropertyChangedEventArgs<object>`. A looser handler such as `RoutedEventArgs` compiles, but it throws a XamlParseException when the view opens.
5. **Check before committing the merge.** This must print nothing:

   ```
   git grep -n -I -i -E "\b(xceed|xctk)" -- . ":!AGENTS.md" ":!.github/copilot-instructions.md"
   ```

   The `\b` matters: without it, the words "exceed" and "exceeds" match too.

   Then build `LegendaryExplorer.sln`, and open or load each view whose UI you converted.
6. Name the converted files in the merge commit message or your summary.
