# Agent rules for this fork

These rules apply to every coding agent working in this repository (Claude Code, Copilot, Codex, Cursor and others).

## Mass Effect Legendary Edition outfit meshes

Before creating, fitting, rigging or importing an LE character outfit, read
[the outfit workflow](Documentation/LEOutfits/README.md) and look up the game,
character and outfit in [the vanilla measurements](Documentation/LEOutfits/Reference.md).
Use LECCLI to identify the actual target export. Use Blender for the edit and
Houdini where its tools are available and useful. For LE3 human fitting use
`HMF_ARM_NKDc_MDL` (female) and `HMM_ARM_NKDa_MDL` (male). Take the skeleton,
bind pose and material assignments from the actual destination outfit.
Verify the resulting mesh in LEX, including its LODs and deformation.

## Log every change in PENDING_CHANGELOG.md

The owner pushes with LEX's **Settings > Development > Push to Beta**. That tab fills in the commit message from `PENDING_CHANGELOG.md` at the repository root using **only** entries whose listed files match the currently changed and ticked (staged/selected) files in git. Entries whose files are not in the current changes are ignored, and committed or stale entries are removed on push.

**Whenever you change files in this repository, update `PENDING_CHANGELOG.md` before you finish your turn so it reflects only currently uncommitted or staged changes.**

- **Where:** `PENDING_CHANGELOG.md` in the root of the main checkout. It is gitignored, so never commit or stage it.
  - In a `git worktree` (for example a Claude Code worktree session), write to the main checkout's file, not the worktree's. Its folder is the parent of `git rev-parse --path-format=absolute --git-common-dir`.
  - Create the file if it doesn't exist.
- **Only currently changed or staged work:**
  - Before writing to `PENDING_CHANGELOG.md`, run `git status --short` to see what is actually modified, staged, or untracked right now.
  - **Never** add or leave entries for changes that were already committed or pushed.
  - **Prune stale entries:** remove any existing entry whose files are no longer changed or staged in `git status --short` (for example, changes pushed from Visual Studio or git CLI, or reverted). Keep entries whose files still have uncommitted or staged changes — never remove or rewrite another agent's still-pending entry.
- **Format:** one entry per change.
  - The first line is `- ` followed by a summary: imperative mood, at most about 72 characters, the way a commit subject is written. For example: `- Give the fork its own AppData folder`.
  - Detail lines go underneath, indented by two spaces. Say what changed and why, in terms the owner would recognise.
  - **Required `Files:` line:** end every entry with an indented `Files:` line listing the exact repository-relative paths (forward slashes, comma-separated, matching `git status --short` with no shorthand such as `.xaml(.cs)`) of only the currently changed or staged files that entry covers. Settings > Development uses these paths to include only entries matching the ticked files.
    For example:
    ```markdown
    - Filter pending changelog to currently changed files
      Match each entry against ticked git changes and prune stale entries on push.
      Files: AGENTS.md, LegendaryExplorer/LegendaryExplorer/MainWindow/Development/PendingChangelog.cs
    ```
  - Plain lines only: no headings, dates or agent names.
- **Updating and removing entries:**
  - Append new entries to the end of the file (after pruning any stale entries whose files are no longer in `git status`).
  - If you change the same thing again later in the same task, update your own entry (including its `Files:` line) rather than adding a near-duplicate.
  - If you undo or revert a change, remove its entry (or remove the reverted files from its `Files:` line).
  - **If you commit changes yourself** (only when asked), remove any entry whose files were committed (or remove the committed files from its `Files:` line) in the same step, deleting `PENDING_CHANGELOG.md` if nothing remains.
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

## No WinForms HexBox: convert upstream Be.Windows.Forms.HexBox to HexBoxWPF during merges

This fork replaced the WinForms `Be.Windows.Forms.HexBox` control with the native WPF `HexBoxWPF` (`LegendaryExplorer/SharedUI/Controls/HexBox/`) and deleted the `SharedProjects/Be.Windows.Forms.HexBox` project and `ThemeManager.RegisterHexBox` hooks completely. Upstream (ME3Tweaks/LegendaryExplorer, remote `upstream`) and other branches still use `Be.Windows.Forms.HexBox` hosted inside `WindowsFormsHostEx`. So any merge, cherry-pick or rebase from upstream or another branch can bring it back.

**When you take changes from upstream or other branches, WinForms `Be.Windows.Forms.HexBox` must not come back.** Convert every incoming WinForms HexBox usage to `HexBoxWPF` before you finish the merge. Do not re-add it, leave it disabled, or comment it out.

### What to do

1. **Keep the WinForms project deleted.**
   - If a conflict involves `SharedProjects/Be.Windows.Forms.HexBox/` (or the old `LegendaryExplorer/SharedProjects/Be.Windows.Forms.HexBox/`), resolve it as deleted.
   - Do not re-add the `Be.Windows.Forms.HexBox` `ProjectReference` to `LegendaryExplorer.csproj`, or the project to `LegendaryExplorer.sln`/`.slnx`.
   - Do not add any `Be.Windows.Forms.HexBox` NuGet package or assembly reference, and do not re-add `ThemeManager.RegisterHexBox`, `ApplyHexBoxTheme`, `DarkScrollBar`, or `WindowsFormsHostEx` wrappers for hex views.
2. **Convert each WinForms HexBox usage** the merge brings in:

   | Upstream (WinForms `Be.Windows.Forms.HexBox`) | Fork replacement (`HexBoxWPF`) |
   |---|---|
   | `xmlns:hb1="clr-namespace:Be.Windows.Forms;assembly=Be.Windows.Forms.HexBox"` (or `xmlns:forms=...`) | `xmlns:hb1="clr-namespace:LegendaryExplorer.SharedUI.Controls"` |
   | `<sharedUi:WindowsFormsHostEx ...><hb1:HexBox ... /></sharedUi:WindowsFormsHostEx>` | `<hb1:HexBoxWPF x:Name="..." ... />` directly in WPF (drop the `WindowsFormsHostEx` wrapper and any airspace `Image` substitution such as `hexboxImageSub`) |
   | `using Be.Windows.Forms;` | `using LegendaryExplorer.SharedUI.Controls;` (and `using LegendaryExplorerCore.Misc;` for `IByteProvider` / `ReadOptimizedByteProvider`) |
   | `HexBox` field populated via `(HexBox)host.Child` and disposed with `host.Child.Dispose()` | Use the `x:Name`d `HexBoxWPF` field directly; drop the host disposal calls |
   | `DynamicByteProvider`, `FileByteProvider`, `DynamicFileByteProvider` | `LegendaryExplorerCore.Misc.ReadOptimizedByteProvider` (or implement `LegendaryExplorerCore.Misc.IByteProvider` if file-backed streaming is needed) |
   | `hexBox.MinWidth` / `hexBox.MaxWidth` bindings for `ColumnDefinition` | `hexBox.MinimumContentWidth` / `hexBox.MaximumContentWidth` |
   | `hexBox.Invalidate()` | `hexBox.Refresh()` |
   | `FindOptions`, `FindType`, `IByteCharConverter`, `DefaultByteCharConverter`, `HighlightRegion` | `HexBoxFindOptions`, `HexBoxFindType`, `IHexBoxCharConverter`, `DefaultHexBoxCharConverter`, `HexBoxHighlightRegion` |
   | `System.Drawing.Color` passed to `Highlight(...)` or colour properties | `System.Windows.Media.Color` |
   | `BorderStyle="None"` | `BorderThickness="0"` |
   | `ThemeManager.RegisterHexBox(hexBox)` | Remove — `HexBoxWPF` follows `ThemeManager.ThemeChanged` automatically |

3. **WPF traps with `HexBoxWPF`**
   - Name it with `x:Name`, not `Name`. A plain `Name=` on a same-assembly type generates no field, which gives CS0103 errors.
   - Remove WinForms-only attributes (`BorderStyle`, WinForms `Font`) and airspace workarounds (`SubstituteImageForHexBox` bitmap snapshots, width-jiggle layout hacks).
4. **Check before committing the merge.** This must print nothing:

   ```
   git grep -n -I -i -E "Be\.Windows\.Forms|DynamicByteProvider|DynamicFileByteProvider|FileByteProvider|RegisterHexBox" -- . ":!AGENTS.md" ":!.github/copilot-instructions.md" ":!LegendaryExplorer/LegendaryExplorer/MainWindow/About.xaml" ":!LegendaryExplorer/LegendaryExplorer/SharedUI/Controls/HexBox/HexBoxWPF.cs" ":!LegendaryExplorer/LegendaryExplorerCore/Misc/ReadOptimizedByteProvider.cs"
   ```

   Then build `LegendaryExplorer.sln`, and open or load each view whose hex editor you converted.
5. Name the converted files in the merge commit message or your summary.

## Universal themed MessageBox interception

`LegendaryExplorer.SourceGenerators` (`MessageBoxInterceptorGenerator`) automatically intercepts every compile-time call to `System.Windows.MessageBox.Show` and `System.Windows.Forms.MessageBox.Show` in `LegendaryExplorer` and `LE1GalaxyMapEditor` and routes it to `LegendaryExplorer.SharedUI.ThemedMessageBox` (via `LE1GalaxyMapEditor.Theming.EditorMessageBox` when called from the Galaxy Map Editor). This guarantees Light, Dark, and Modern Dark themes apply to every message box—including new tools and upstream merges—without requiring per-file `using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;` aliases.

- **During merges or `.csproj` edits:** keep `<InterceptorsNamespaces>LegendaryExplorer.Generated</InterceptorsNamespaces>`, `<CompilerVisibleProperty Include="InterceptorsNamespaces" />`, and the `LegendaryExplorer.SourceGenerators` analyzer `ProjectReference` intact in `LegendaryExplorer.csproj` and `LE1GalaxyMapEditor.csproj`.
- **Verification:** `ThemedMessageBoxTests.CompiledAssembliesInterceptAllNativeMessageBoxShowCalls` audits the compiled IL to fail if any unintercepted native `MessageBox.Show` call slips through.
