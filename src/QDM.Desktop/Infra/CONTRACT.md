# QDM.Desktop shared UI contract (Avalonia 12.2.2)

Everything a ported window needs lives in `src/QDM.Desktop/Infra`, namespace **`QDM.Desktop.Infra`**
(XAML: `xmlns:infra="using:QDM.Desktop.Infra"`). Infra files are owned by the infrastructure port: do not fork them per
window. If something is missing, add it here in the same style and update this file.

## 0. The rule: identical to the Windows app

The Linux / macOS app must look and behave **exactly** like the Windows app: same layout, colours, sizes, paddings,
margins, corner radii, font sizes / weights, icons, hover / press animations and custom title bars.

* Port values **1:1** from `src/QDM/App.xaml` and the window's WPF `.xaml` / `.xaml.cs`. Do not invent a new look, do not
  "improve" spacing, do not use Fluent defaults where WPF had its own style.
* Use the resource keys and style classes below. Never hard-code a theme colour (`#6C7BFF`…); use
  `{DynamicResource AccentBrush}` in XAML or `x.Bind(Prop, x.GetResourceObservable("AccentBrush"))` / `ThemeManager.Brush("AccentBrush")` in code
  (the `GetResourceObservable` binding follows live theme changes; `ThemeManager.Brush` is a snapshot).
* WPF window-local styles (`Window.Resources`) are ported inside your window, with the same values.
* Do not modify `src/QDM`, `src/QDM.Core`, `src/QDM.Platform.*`, build scripts, installer or workflows.
* Visual check: `QDM_GALLERY=controls|settings|dialogs|prompt|toast|complete|countdown` starts the gallery (`Infra/Gallery.cs`)
  instead of the main window. `work/avalonia/shot.sh THEME LANG MODE NAME [menu|combo] [delay]` takes an Xvfb screenshot
  (display :93, throw-away HOME).

## 1. Theme — `ThemeManager` (Infra/ThemeManager.cs)

```csharp
public class ThemeDef { string Key, NameEn, NameFa; bool Dark; string Bg, Sidebar, Surface, Surface2, Border, Text, TextDim,
                        Accent, Accent2, Hover, Success, Warning, Error; string DisplayName /* by language */; }
public static class ThemeManager {
    static readonly List<ThemeDef> Themes;              // the 15 WPF themes, same keys / names / colours, same order
    static ThemeDef Current; static string CurrentAccent; static bool IsDark;
    static event Action ThemeChanged;
    static void Apply(string key, string accentOverride = null);   // unknown key -> Classic (as WPF)
    static void ApplyFromSettings();                    // CoreHost.Settings.Theme + AccentOverride
    static ThemeDef Find(string key);
    static IBrush Brush(string key); static Color ColorOf(string key);
}
```
Theme keys: `Classic, Midnight, Dark (Graphite), Light (Clean Light), Dracula, Nord, Forest, Sunset, Ocean, Rose, Coffee, Solarized, Purple, Mint, Cyber`.
For the WPF `Motion.CrossFade(() => ThemeManager.Apply(...))` live preview use `Motion.CrossFade` the same way.

### Resource keys (Application.Resources, same as WPF)
| Key | Type | Notes |
|---|---|---|
| `BgBrush` `SidebarBrush` `SurfaceBrush` `Surface2Brush` `BorderBrush` `TextBrush` `TextDimBrush` | brush | theme |
| `AccentBrush` `Accent2Brush` `HoverBrush` `SuccessBrush` `WarningBrush` `ErrorBrush` | brush | accent = override when set |
| `AccentSoftBrush` | brush | accent at 0x40 (dark) / 0x24 (light) — selection |
| `AccentFaintBrush` | brush | accent at 0x18 |
| `AccentGradient` (diagonal) `AccentGradientH` (horizontal) | brush | accent → accent2 |
| `AccentTextBrush` | brush | black or white for text on accent |
| `InkBrush` | brush | Text (dark) / TextDim (light) |
| `ShadowColor` | Color | |
| `IsDarkTheme` | bool | |
| Avalonia extras: `AccentColor` (Color), `CardShadow`, `MenuShadow`, `GlowShadow` (BoxShadows = WPF DropShadowEffects), `AppFont`, `VazirFont`, `InterFont` (FontFamily), `Radius` (CornerRadius 7) | | |

`QTheme` (Theme.cs, namespace `QDM.Desktop`) is a facade kept for old code: `Accent/Success/…` now come from the current theme,
`ForStatus(status)`, `ForCategory(key)` (= WPF FileColors). Prefer ThemeManager in new code.

## 2. Fonts and direction — `Ui` (Infra/Motion.cs)
* `AppFont` = Inter with Vazirmatn per-glyph fallback (exactly WPF's `Inter, Vazirmatn`). Every window gets it with
  FontSize 13 from the `:is(Window)` style; Program.cs also makes Inter / Vazirmatn the process default + fallback (popups, tray).
  The `AppFont` resource is republished on `Loc.LanguageChanged` (`Ui.Init()` is called by App at startup).
* `Ui.Flow` (RTL for Persian). `QWindow` applies it; numbers / URLs / paths / file names / progress bars: set
  `FlowDirection="LeftToRight"` on that element as the WPF XAML does.

## 3. Style classes (Infra/Styles.axaml, included from App.axaml after FluentTheme)
Default looks are ControlThemes replacing Fluent's: Window, TextBlock (TextTrimming=CharacterEllipsis), Button, RepeatButton,
TextBox, CheckBox (toggle switch), RadioButton, ComboBox / ComboBoxItem, ProgressBar (6px gradient), Expander, ScrollViewer +
ScrollBar (10px slim, beside the content, no overlay), ContextMenu, MenuItem, Separator, ToolTip, TabControl / TabItem, Slider, ListBox.

WPF `Style="{StaticResource X}"` → Avalonia `Classes="X"`:

| WPF key | Avalonia | Notes |
|---|---|---|
| `Dim` `H1` `H2` `Label` `Icon` (TextBlock) | `TextBlock.Dim/H1/H2/Label/Icon` | `Icon` used Segoe glyph font → use `infra:Glyph` instead |
| `Card` (Border) | `Border.Card` | |
| `PrimaryBtn` | `Button.PrimaryBtn` | |
| `ToolBtn` | `Button.ToolBtn` | `Tag` = glyph code |
| `IconBtn` | `Button.IconBtn` | `Content` = glyph code ("\uE711") |
| `CapBtn` / `CloseBtn` | `Button.CapBtn` / `Button.CloseBtn` | Content = E921 / E922 / E923 / E8BB. Use **one** class (CloseBtn alone) |
| `Tick` (CheckBox) | `CheckBox.Tick` | |
| PasswordBox | `TextBox.Password` | PasswordChar set by the class |
| TextBox hint (`Tag`) | `TextBox.PlaceholderText` | drawn like WPF's hint |
| `NavItem` (ListBoxItem) | `ListBoxItem.NavItem` or `ListBox.NavList` (all items) | |
| `SideTab` / `SideTabs` | `TabItem.SideTab` (Tag = glyph) / `TabControl.SideTabs` | settings layout, 200px sidebar |
| ProgressWindow `TopTab` | `TabItem.TopTab` + `TabControl.TopTabs` | |
| MainWindow `TopMenu` | `MenuItem.TopMenu` inside a `Menu` | |
| MenuItem `Tag` (glyph) / `InputGestureText` | `Tag` (glyph or icon kind) / `infra:Ui.GestureText="Ctrl+N"` | check items: `ToggleType="CheckBox"` |
| DataGrid | **not available**: `ListBox Classes="Grid"` (rows = `QRowItem`: hover, AccentSoft selection, MinHeight 28) + header cells `Border Classes="ColHeader"` (child TextBlock) + cell elements `Classes="Cell"` (margin 8,0) | WPF RowHeight 28 |

## 4. Icons (Infra/Icons.cs)
* `Icons` — the WPF path data 1:1: `Icons.Get(kind)`, `Icons.TileColor(kind)`, `Icons.Has(kind)`, `Icons.Raw`.
* `IconView : Control` — same API as WPF: `Kind` (string), `Brush`, `Accent` (defaults to AccentBrush), `Tile` (bool). Default 20×20.
  It mirrors in RTL like WPF's custom-drawn element.
* `Glyph : Control` — stands in for every Segoe MDL2 / Fluent Icons TextBlock: `Code` (the same "\uE710" char, or an icon kind),
  `Size` (= the WPF FontSize, default 16), `Foreground` (inherited). Always left-to-right (WPF Icon style). Covered codes:
  E8BB E711 E921 E922 E923 E70D E70E E76C E76B E73E E710 E738 E768 E769 E71A E896 E774 E72C E895 E714 E7E8 EC4A E946 E8FD E8B0
  E8A7 E74D E107 E713 EDE1 E8B5 E9F9 E8A5 E9E9 E9D9 E968 E8E5 E8D7 E8D6 E8C8 E8B7 E838 E8AB E8A1 E8A0 E83D E823 E80F E790 E72E
  E721 E71C E71B F012 E8E1 E7BA E783 (every code the WPF app uses). Add a missing one to `Glyph.Map` (24×24 path).

## 5. Motion (Infra/Motion.cs) — same names as WPF
```csharp
Motion.On / Decorative / AppVisible (set false when QDM hides to tray, true on show) / VisibilityChanged / SystemReduceMotion
Motion.Fade(Visual, from, to, ms, Action done = null)   Motion.ZoomIn(Visual, from = .97, ms = 200)
Motion.Pop(Visual, peak = 1.12, ms = 260)   Motion.Nudge(Visual)   Motion.Breathe(Visual, bool on, low = .45)   Motion.Spin(Visual, bool)
Motion.SetTweenText(TextBlock, string) / GetTweenText   Motion.SearchTerm + SetHighlightText(TextBlock, string)
Motion.CrossFade(Action apply)   Motion.Skeleton(Control, bool)   Motion.HookClose(Window) (QWindow does it)
Motion.MarkFresh(item) + OnRowLoading(Control row, item) (call from ContainerPrepared)   Motion.RemoveRows(ItemsControl, items, Action remove)
Motion.SetState(Panel cell, DownloadStatus, bool recycled = false)   // the WPF Motion.State attached property, as a call
Ui.Entrance(Visual, offset = 8, ms = 220)  Ui.FadeIn(Visual, ms = 160)  Ui.Scale(Visual, to, ms = 140)  Ui.Show(Visual, bool, ms = 160)
Ui.SetSmoothValue(RangeBase, double) / attached Ui.SmoothValue (XAML: infra:Ui.SmoothValue="{Binding Progress}")
Tween.Run(target, channel, from, to, TimeSpan, Action<double> apply, ease, done, repeat, autoReverse, fps) / Tween.Stop  // one tween per (target, channel)
Ease.CubicOut / CubicInOut / BackOut(a); XAML easings infra:BackOut Amplitude="…", infra:CubicOut
```
All of it honours `AppSettings.Animations` and the desktop's reduce-motion (GNOME `enable-animations`, macOS Reduce motion,
or `QDM_REDUCE_MOTION=1`). Template hover / press animations are Avalonia Transitions with the WPF durations.

## 6. Windows (Infra/QWindow.cs)
```csharp
public enum QChrome { Standard, Custom, Native }
public class QWindow : Window {
    QChrome Chrome;            // set in the constructor. Standard (default): QDM draws the Windows-style caption (LTR, like the native one)
                               // Custom: no caption; put a QTitleBar in your layout (WPF WindowChrome windows: MainWindow, ProgressWindow)
    Control Body;              // what you assigned to Content (Content itself is QDM's frame)
    QTitleBar TitleBar;        // Standard only
    bool IsMainWindow, Animate;
    Task ShowAndWait(Window owner = null);   // dialog of owner (default: visible main window) or normal window; completes on close
    static Window DefaultOwner(); static TextBlock L(string key, string cls = "Label"); static Bitmap Logo; void ApplyFlow();
}
public class QTitleBar : Grid {  // SidebarBrush, 16px logo, 12px title, CapBtn min / max, CloseBtn
    string Title; double BarHeight (32; MainWindow 34); bool? ShowMinimize, ShowMaximize (null = when CanResize);
    StackPanel Extra (caption buttons before minimise, e.g. ProgressWindow's Hide); Border Center (search box); Action CloseAction;
    Button MinButton, MaxButton, CloseButton; TextBlock TitleText; Image LogoImage; void SyncButtons();
}
```
Derive every window from `QWindow` (code: `class X : QWindow`; XAML root `<infra:QWindow …>` with `x:Class`). Size,
`CanResize=false` (= WPF ResizeMode NoResize: caption shows close only) and `SizeToContent` as in WPF. QWindow gives the
theme background, frame, icon, flow, open zoom / entrance and close fade, and resize edges for undecorated windows.
Persian: Standard caption stays LTR; Custom windows mirror the whole layout incl. their QTitleBar, as in WPF.

## 7. Dialogs (Infra/Dialogs.cs) — async versions of WPF `QDM.Views.Dialog`
```csharp
Task<bool>   Dialog.Confirm(string message, string title = null, Window owner = null)
Task<int>    Dialog.Choose(string message, params string[] options)   /  Dialog.ChooseIn(Window owner, string message, params string[] options)
Task         Dialog.Info(string message, string title = null, Window owner = null)
Task<string> Dialog.Prompt(string title, string message, string initial, bool allowEmpty = false, Window owner = null, bool multiline = false)
ToastWindow.Show(string title, string msg, bool error, Action onClick, DownloadItem item = null)   // = CoreHost.NotifyHandler
new CountdownWindow(PostAction a).Show()                                                         // = CoreHost.PowerCountdownHandler
DownloadCompleteWindow.ShowFor(DownloadItem)  /  DownloadDonePanel(item) {DragHandle, DoneName, DoneInfo, Refresh()} / DownloadDonePanel.BarBox(out ProgressBar)
FileDrag.Start(PointerPressedEventArgs press, Visual source, IEnumerable<string> paths) : Task<bool>;  FileDrag.Active;  FileDrag.Moved(Point, Point)
```
Wired in App.axaml.cs: NotifyHandler → ToastWindow, PowerCountdownHandler → CountdownWindow, ConfirmHandler → Dialog.Confirm.
`Views/Dialogs.cs` is gone; old `Dialogs.Confirm(owner, msg, title)` is now `Dialog.Confirm(msg, title, owner)`.

## 8. Gotchas
* WPF `Visibility=Collapsed` → `IsVisible=false`; `Loaded` → `Opened` / `AttachedToVisualTree`; `MouseLeftButtonUp` → `PointerReleased`.
* Template part names `hv`, `bd`, `sel` are QDM's; Fluent part names (`PART_ContentPresenter`…) are avoided on purpose so Fluent selectors don't leak in.
* Popups (menus, combo drop-downs) and the toast use transparent margins for shadows; on an X11 session without a compositor that
  margin is painted solid (the toast detects it and drops its margin).
* Do not set `Transitions` on a control's own `Opacity` / `RenderTransform` if Motion animates it too (they would fight).
