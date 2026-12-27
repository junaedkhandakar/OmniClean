using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

[assembly: AssemblyTitle("OmniClean")]
[assembly: AssemblyProduct("OmniClean Universal Windows Performance & Storage Suite")]
[assembly: AssemblyCompany("Junaed Khandakar")]
[assembly: AssemblyCopyright("Copyright 2026 Junaed Khandakar")]
[assembly: AssemblyVersion("3.0.2.0")]
[assembly: AssemblyFileVersion("3.0.2.0")]

namespace OmniClean {
    public class CategoryItem {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string IconText { get; set; }
        public string IconBgHex { get; set; }
        public double SizeMB { get; set; }
        public bool IsInstalled { get; set; }
        public CheckBox CheckBoxRef { get; set; }
        public TextBlock BadgeRef { get; set; }
        public Border CardRef { get; set; }
    }

    public class LargeFileInfo {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public string Extension { get; set; }
        public long Bytes { get; set; }
        public double SizeMB { get; set; }
        public Border CardRef { get; set; }
    }

    public class DuplicateFileGroup {
        public string Hash { get; set; }
        public long Bytes { get; set; }
        public double SizeMB { get; set; }
        public List<string> FilePaths { get; set; }
    }

    public class StartupAppItem {
        public string Name { get; set; }
        public string Command { get; set; }
        public bool IsEnabled { get; set; }
        // True when the entry lives in HKLM and therefore needs
        // Administrator rights to toggle.
        public bool IsMachine { get; set; }
        public Border CardRef { get; set; }
        public Button ToggleBtnRef { get; set; }
        public TextBlock StatusTextRef { get; set; }
    }

    partial class Program {
        const string CURRENT_VERSION = "v3.0.2";
        const string REPO_URL = "https://github.com/Junaed93/OmniClean";
        const string RELEASES_API = "https://api.github.com/repos/Junaed93/OmniClean/releases/latest";
        const string TASK_NAME = "OmniCleanUniversalAutoClean";
        // The web edition schedules the same maintenance job under a different
        // name. Both are queried so the UI never shows "no schedule" while a
        // job created by the other edition is actually running.
        const string WEB_TASK_NAME = "StorageOptimizerAutoClean";

        [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);
        const uint SHERB_NOCONFIRMATION = 0x00000001;
        const uint SHERB_NOPROGRESSUI   = 0x00000002;
        const uint SHERB_NOSOUND        = 0x00000004;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct SHQUERYRBINFO {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("psapi.dll")]
        static extern int EmptyWorkingSet(IntPtr hwProc);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWM_WINDOW_CORNER_ROUND = 2;
        const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        const int DWMSBT_MAINWINDOW = 2; // Windows 11 Mica

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public class MEMORYSTATUSEX {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() { this.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        static Window mainWindow;
        static Border titleBar;
        static Button btnMinimize;
        static Button btnMaximize;
        static Button btnClose;

        // Navigation Controls. The order matches the TabItem order in the
        // embedded XAML: dashboard first, then the tools, then the new
        // uninstaller / history / restore pages.
        static Button btnNavDashboard;
        static Button btnNavCleaner;
        static Button btnNavLargeFiles;
        static Button btnNavDuplicates;
        static Button btnNavStartup;
        static Button btnNavDebloat;
        static Button btnNavSettings;
        static Button btnNavUninstall;
        static Button btnNavHistory;
        static Button btnNavRestore;
        static Border barNavDashboard;
        static Border barNavCleaner;
        static Border barNavLargeFiles;
        static Border barNavDuplicates;
        static Border barNavStartup;
        static Border barNavDebloat;
        static Border barNavSettings;
        static Border barNavUninstall;
        static Border barNavHistory;
        static Border barNavRestore;
        static TabControl mainTabControl;

        const int TAB_DASHBOARD = 0;
        const int TAB_CLEANER = 1;
        const int TAB_LARGE_FILES = 2;
        const int TAB_DUPLICATES = 3;
        const int TAB_STARTUP = 4;
        const int TAB_DEBLOAT = 5;
        const int TAB_UNINSTALL = 6;
        const int TAB_HISTORY = 7;
        const int TAB_RESTORE = 8;
        const int TAB_SETTINGS = 9;

        // Sidebar Telemetry
        static TextBlock txtSidebarCpu;
        static TextBlock txtSidebarRam;
        static ProgressBar barSidebarRam;
        static Button btnQuickFlushRam;
        static TextBlock txtSidebarUptime;

        // Update banner
        static Border bannerUpdate;
        static TextBlock txtUpdateNotice;
        static Button btnDownloadUpdate;

        // Tab 1: Storage Cleaner
        static ComboBox cmbDrive;
        static ProgressBar diskProgress;
        static TextBlock txtDiskPercent;
        static TextBlock txtDiskRatio;
        static TextBlock txtStatFree;
        static TextBlock txtStatUsed;
        static TextBlock txtStatTotal;
        static TextBlock txtSelectedSize;
        static TextBlock txtHeaderUptimePill;
        static Button btnClean;
        static Button btnRescan;
        static Button btnOptimizeRam;
        static Button btnSelectAll;
        static Button btnSelectSafe;
        static Button btnClearAll;
        static CheckBox chkDryRun;
        static TextBox txtConsole;
        static Border cleanProgressPanel;
        static ProgressBar cleanProgressBar;
        static TextBlock txtCleanProgressLabel;
        static TextBlock txtCleanProgressCount;
        static TextBlock txtCleanProgressDetail;
        static TextBlock txtCleanProgressSummary;
        static StackPanel pnlCleanProgressItems;
        static StackPanel pnlCategories;
        static Border bannerSuccess;
        static TextBlock txtSuccessMsg;

        // Tab 2: Large Files
        static Button btnScanLargeFiles;
        static Button btnFilterAll100;
        static Button btnFilter500MB;
        static Button btnFilter1GB;
        static StackPanel pnlLargeFiles;
        static TextBlock txtLargeFilesSummary;

        // Tab 3: Duplicate Finder
        static Button btnScanDuplicates;
        static Button btnCleanAllDuplicates;
        static StackPanel pnlDuplicates;
        static TextBlock txtDuplicatesSummary;

        // Tab 4: Startup Apps
        static Button btnScanStartup;
        static StackPanel pnlStartupApps;
        static TextBlock txtStartupSummary;

        // Tab 5: Scheduler & Settings
        static CheckBox chkAutoClean;
        static TextBlock txtScheduleStatus;
        static Button btnCreateShortcut;
        static Button btnTestSilentClean;
        static Button btnCheckUpdates;
        static Button btnOpenGitHub;
        static TextBlock txtSysSpecOs;
        static TextBlock txtSysSpecCpu;
        static TextBlock txtSysSpecRam;
        static TextBlock txtSysSpecGpu;

        static List<CategoryItem> categories = new List<CategoryItem>();
        static List<LargeFileInfo> allLargeFiles = new List<LargeFileInfo>();
        static List<DuplicateFileGroup> duplicateGroups = new List<DuplicateFileGroup>();
        static List<StartupAppItem> startupApps = new List<StartupAppItem>();

        static bool isScanning = false;
        static bool isCleaning = false;
        static string selectedDriveLetter = "C";
        static long currentMinLargeFileBytes = 100 * 1024 * 1024;

        // v1.0.4: cancellation, single instance, and clean audit trail
        static Button btnStopLargeFiles;
        static Button btnStopDuplicates;
        static CancellationTokenSource largeFilesCts;
        static CancellationTokenSource duplicatesCts;
        static Mutex singleInstanceMutex;
        static StreamWriter cleanManifest;
        static string lastCleanLogPath;
        static long cleanDeletedCount;
        static long cleanFailedCount;
        static double cleanFreedMB;

        [STAThread]
        static void Main(string[] args) {
            bool createdNew;
            singleInstanceMutex = new Mutex(true, @"Local\OmniClean_SingleInstance", out createdNew);
            if (!createdNew) {
                if (args == null || args.Length == 0) {
                    MessageBox.Show("OmniClean is already running.", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            if (args != null && args.Length > 0 && args[0].Equals("--silent-clean", StringComparison.OrdinalIgnoreCase)) {
                PerformSilentCleanup();
                return;
            }

            try {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Application app = new Application();
                app.DispatcherUnhandledException += OnDispatcherUnhandledException;
                AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;

                string xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        xmlns:sys='clr-namespace:System;assembly=mscorlib'
        Title='OmniClean - Windows 11 Storage &amp; Performance Suite'
        Width='1220' Height='800'
        MinWidth='1060' MinHeight='720'
        WindowStartupLocation='CenterScreen'
        WindowStyle='None'
        AllowsTransparency='False'
        Background='{DynamicResource BrushWindowBg}'
        Foreground='{DynamicResource BrushTitleText}'
        FontFamily='Segoe UI Variable Text, Segoe UI'
        UseLayoutRounding='True'
        TextOptions.TextFormattingMode='Display'>
    <Window.Resources>
        <!-- Typography and spacing scale, mirroring Tokens in
             OmniClean.Theme.cs. Nothing renders below FontCaption. -->
        <sys:Double x:Key='FontCaption'>12</sys:Double>
        <sys:Double x:Key='FontBody'>13</sys:Double>
        <sys:Double x:Key='FontStrong'>14</sys:Double>
        <sys:Double x:Key='FontSubtitle'>16</sys:Double>
        <sys:Double x:Key='FontMetric'>18</sys:Double>
        <sys:Double x:Key='FontTitle'>20</sys:Double>
        <sys:Double x:Key='FontDisplay'>28</sys:Double>
        <sys:Double x:Key='FontHero'>40</sys:Double>
        <sys:Double x:Key='SpaceTight'>4</sys:Double>
        <sys:Double x:Key='SpaceSmall'>8</sys:Double>
        <sys:Double x:Key='SpaceMedium'>12</sys:Double>
        <sys:Double x:Key='SpaceLarge'>16</sys:Double>
        <sys:Double x:Key='SpaceXLarge'>20</sys:Double>
        <sys:Double x:Key='RadiusSmall'>4</sys:Double>
        <sys:Double x:Key='RadiusMedium'>6</sys:Double>
        <sys:Double x:Key='RadiusLarge'>8</sys:Double>

        <!-- ============ Windows 11 Fluent Design (WinUI 3 Dark) Brushes ============ -->
        <SolidColorBrush x:Key='BrushWindowBg' Color='#202020'/>
        <SolidColorBrush x:Key='BrushTitleBar' Color='#202020'/>
        <SolidColorBrush x:Key='BrushSidebar' Color='#202020'/>
        <SolidColorBrush x:Key='BrushWorkspace' Color='#272727'/>
        <SolidColorBrush x:Key='BrushCard' Color='#2C2C2C'/>
        <SolidColorBrush x:Key='BrushInnerPanel' Color='#1F1F1F'/>
        <SolidColorBrush x:Key='BrushHealthCard' Color='#292929'/>
        <SolidColorBrush x:Key='BrushCardBorder' Color='#3A3A3A'/>
        <SolidColorBrush x:Key='BrushDivider' Color='#303030'/>

        <SolidColorBrush x:Key='BrushAccent' Color='#60CDFF'/>
        <SolidColorBrush x:Key='BrushAccentHover' Color='#4CC2FF'/>
        <SolidColorBrush x:Key='BrushTitleText' Color='#FFFFFF'/>
        <SolidColorBrush x:Key='BrushProgressMint' Color='#60CDFF'/>
        <SolidColorBrush x:Key='BrushProgressSky' Color='#60CDFF'/>
        <SolidColorBrush x:Key='BrushBannerUpdate' Color='#2C2C2C'/>

        <!-- Design-system tokens. Every colour in the window resolves through
             DynamicResource so OmniClean.Theme.cs can repaint the whole shell
             by replacing these entries at runtime. -->
        <SolidColorBrush x:Key='BrushDock' Color='#222222'/>
        <SolidColorBrush x:Key='BrushTextSecondary' Color='#C5C5C5'/>
        <SolidColorBrush x:Key='BrushTextMuted' Color='#9A9A9A'/>
        <SolidColorBrush x:Key='BrushProgressTrack' Color='#1A1A1A'/>
        <SolidColorBrush x:Key='BrushButtonBg' Color='#323232'/>
        <SolidColorBrush x:Key='BrushButtonHover' Color='#3B3B3B'/>
        <SolidColorBrush x:Key='BrushButtonPressed' Color='#292929'/>
        <SolidColorBrush x:Key='BrushButtonBorder' Color='#7E7E7E'/>
        <SolidColorBrush x:Key='BrushButtonBorderHover' Color='#949494'/>
        <SolidColorBrush x:Key='BrushNavHover' Color='#2D2D2D'/>
        <SolidColorBrush x:Key='BrushNavActive' Color='#2D2D2D'/>
        <SolidColorBrush x:Key='BrushCheckboxBg' Color='#1F1F1F'/>
        <SolidColorBrush x:Key='BrushCheckboxBorder' Color='#909090'/>
        <SolidColorBrush x:Key='BrushCheckboxHover' Color='#2B2B2B'/>
        <SolidColorBrush x:Key='BrushComboBg' Color='#323232'/>
        <SolidColorBrush x:Key='BrushComboBorder' Color='#7E7E7E'/>
        <SolidColorBrush x:Key='BrushComboDrop' Color='#2C2C2C'/>
        <SolidColorBrush x:Key='BrushComboItemHover' Color='#383838'/>
        <SolidColorBrush x:Key='BrushComboItemSelected' Color='#404040'/>
        <SolidColorBrush x:Key='BrushScrollThumb' Color='#7A7A7A'/>
        <SolidColorBrush x:Key='BrushCaptionHover' Color='#2E2E2E'/>
        <SolidColorBrush x:Key='BrushCloseHover' Color='#C42B1C'/>
        <SolidColorBrush x:Key='BrushSuccess' Color='#6CCB5F'/>
        <SolidColorBrush x:Key='BrushWarning' Color='#FCE100'/>
        <SolidColorBrush x:Key='BrushDanger' Color='#FF99A4'/>
        <SolidColorBrush x:Key='BrushDisabledFg' Color='#8F8F8F'/>
        <SolidColorBrush x:Key='BrushAccentText' Color='#002030'/>
        <SolidColorBrush x:Key='BrushSuccessBg' Color='#1E2E22'/>
        <SolidColorBrush x:Key='BrushWarningBg' Color='#33291A'/>
        <SolidColorBrush x:Key='BrushAccentBg' Color='#1C2936'/>
        <SolidColorBrush x:Key='BrushFocusRing' Color='#60CDFF'/>
        <SolidColorBrush x:Key='BrushFocusRingInner' Color='#202020'/>

        <!-- Win11 Thin Scrollbar -->
        <ControlTemplate x:Key='VScrollBarTemplate' TargetType='ScrollBar'>
            <Grid Background='Transparent'>
                <Track Name='PART_Track' IsDirectionReversed='True'>
                    <Track.DecreaseRepeatButton>
                        <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False' IsTabStop='False'/>
                    </Track.DecreaseRepeatButton>
                    <Track.Thumb>
                        <Thumb Name='thumb' Margin='2,0'>
                            <Thumb.Template>
                                <ControlTemplate TargetType='Thumb'>
                                    <Border Background='{DynamicResource BrushScrollThumb}' CornerRadius='3' Width='4'/>
                                </ControlTemplate>
                            </Thumb.Template>
                        </Thumb>
                    </Track.Thumb>
                    <Track.IncreaseRepeatButton>
                        <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False' IsTabStop='False'/>
                    </Track.IncreaseRepeatButton>
                </Track>
            </Grid>
        </ControlTemplate>
        <ControlTemplate x:Key='HScrollBarTemplate' TargetType='ScrollBar'>
            <Grid Background='Transparent'>
                <Track Name='PART_Track'>
                    <Track.DecreaseRepeatButton>
                        <RepeatButton Command='ScrollBar.PageLeftCommand' Opacity='0' Focusable='False' IsTabStop='False'/>
                    </Track.DecreaseRepeatButton>
                    <Track.Thumb>
                        <Thumb Name='thumb' Margin='0,2'>
                            <Thumb.Template>
                                <ControlTemplate TargetType='Thumb'>
                                    <Border Background='{DynamicResource BrushScrollThumb}' CornerRadius='3' Height='4'/>
                                </ControlTemplate>
                            </Thumb.Template>
                        </Thumb>
                    </Track.Thumb>
                    <Track.IncreaseRepeatButton>
                        <RepeatButton Command='ScrollBar.PageRightCommand' Opacity='0' Focusable='False' IsTabStop='False'/>
                    </Track.IncreaseRepeatButton>
                </Track>
            </Grid>
        </ControlTemplate>
        <!-- Dynamic atmospheric gradient fallbacks (replaced at runtime by ApplyTheme) -->
        <SolidColorBrush x:Key='BrushHeroBg' Color='#222732'/>
        <SolidColorBrush x:Key='BrushPrimaryGrad' Color='#60CDFF'/>
        <SolidColorBrush x:Key='BrushWorkspaceGlow' Color='Transparent'/>
        <SolidColorBrush x:Key='BrushSparkFill' Color='#17283A'/>

        <Style TargetType='ScrollBar'>
            <Setter Property='Width' Value='8'/>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Template' Value='{StaticResource VScrollBarTemplate}'/>
            <Style.Triggers>
                <Trigger Property='Orientation' Value='Horizontal'>
                    <Setter Property='Height' Value='8'/>
                    <Setter Property='Width' Value='Auto'/>
                    <Setter Property='Template' Value='{StaticResource HScrollBarTemplate}'/>
                </Trigger>
                <Trigger Property='IsEnabled' Value='False'>
                    <Setter Property='Visibility' Value='Hidden'/>
                </Trigger>
            </Style.Triggers>
        </Style>

        <Style TargetType='Border'>
            <Setter Property='CornerRadius' Value='8'/>
        </Style>

        <!-- Keyboard focus ring.

             Windows draws its own focus rectangle around default templates,
             but every control in this window supplies a custom template, so
             that rectangle never appears. This style is the shared fallback
             for any control still using a stock template; the styled controls
             below carry the same ring inline.

             The ring is two strokes: an inner stroke in the surrounding
             surface colour so the outer accent stroke stays visible even when
             the control sits on a surface of a similar tone. -->
        <Style x:Key='FocusRing' TargetType='Control'>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate>
                        <Grid Margin='-3'>
                            <Border BorderBrush='{DynamicResource BrushFocusRingInner}' BorderThickness='4' CornerRadius='7'/>
                            <Border BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='7'/>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style TargetType='TextBox'>
            <Setter Property='FocusVisualStyle' Value='{StaticResource FocusRing}'/>
            <Setter Property='CaretBrush' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='SelectionBrush' Value='{DynamicResource BrushAccent}'/>
        </Style>

        <!-- Win11 Fluent CheckBox -->
        <Style TargetType='CheckBox'>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='FontSize' Value='13'/>
            <Setter Property='VerticalContentAlignment' Value='Center'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='CheckBox'>
                        <StackPanel Orientation='Horizontal' Background='Transparent'>
                            <Grid Width='18' Height='18' VerticalAlignment='Center'>
                                <Border Name='box' CornerRadius='4' BorderBrush='{DynamicResource BrushCheckboxBorder}' BorderThickness='1' Background='{DynamicResource BrushCheckboxBg}'/>
                                <Path Name='glyph' Data='M 3.5 9 L 7 12.5 L 14 4.5' Stroke='{DynamicResource BrushAccentText}' StrokeThickness='2' StrokeStartLineCap='Round' StrokeEndLineCap='Round' Visibility='Collapsed'/>
                                <Border Name='ring' Margin='-3' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='7' Visibility='Collapsed'/>
                            </Grid>
                            <ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center'/>
                        </StackPanel>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='box' Property='Background' Value='{DynamicResource BrushCheckboxHover}'/>
                                <Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource BrushTextSecondary}'/>
                            </Trigger>
                            <Trigger Property='IsChecked' Value='True'>
                                <Setter TargetName='box' Property='Background' Value='{DynamicResource BrushAccent}'/>
                                <Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource BrushAccent}'/>
                                <Setter TargetName='glyph' Property='Visibility' Value='Visible'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Win11 Dark ComboBox -->
        <Style TargetType='ComboBoxItem'>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='FontSize' Value='12'/>
            <Setter Property='FontWeight' Value='Normal'/>
            <Setter Property='Padding' Value='10,6'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='ComboBoxItem'>
                        <Grid Margin='2'>
                            <Border Name='itemBdr' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}' CornerRadius='4'>
                                <ContentPresenter VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-2' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='6' Visibility='Collapsed'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='itemBdr' Property='Background' Value='{DynamicResource BrushComboItemHover}'/>
                            </Trigger>
                            <Trigger Property='IsSelected' Value='True'>
                                <Setter TargetName='itemBdr' Property='Background' Value='{DynamicResource BrushComboItemSelected}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <ControlTemplate x:Key='DarkComboBoxTemplate' TargetType='ComboBox'>
            <Grid Name='MainGrid'>
                <ToggleButton Name='ToggleButton'
                              Focusable='False'
                              IsChecked='{Binding Path=IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'
                              ClickMode='Press'>
                    <ToggleButton.Template>
                        <ControlTemplate TargetType='ToggleButton'>
                            <Border Name='Border' Background='{DynamicResource BrushComboBg}' BorderBrush='{DynamicResource BrushComboBorder}' BorderThickness='1' CornerRadius='4' Padding='6,3'>
                                <Grid>
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width='*'/>
                                        <ColumnDefinition Width='Auto'/>
                                    </Grid.ColumnDefinitions>
                                    <Path Name='Arrow' Grid.Column='1' Margin='4,0,2,0' HorizontalAlignment='Center' VerticalAlignment='Center'
                                          Data='M 0 0 L 4 4 L 8 0' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.3'/>
                                </Grid>
                            </Border>
                            <ControlTemplate.Triggers>
                                <Trigger Property='IsMouseOver' Value='True'>
                                    <Setter TargetName='Border' Property='Background' Value='{DynamicResource BrushButtonHover}'/>
                                </Trigger>
                            </ControlTemplate.Triggers>
                        </ControlTemplate>
                    </ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter Name='ContentSite'
                                  IsHitTestVisible='False'
                                  Content='{TemplateBinding SelectionBoxItem}'
                                  ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                                  ContentTemplateSelector='{TemplateBinding ItemTemplateSelector}'
                                  Margin='8,0,20,0'
                                  VerticalAlignment='Center'
                                  HorizontalAlignment='Left'/>
                <Border Name='ring'
                        Margin='-3'
                        BorderBrush='{DynamicResource BrushFocusRing}'
                        BorderThickness='2'
                        CornerRadius='7'
                        Visibility='Collapsed'
                        IsHitTestVisible='False'/>
                <Popup Name='Popup'
                       Placement='Bottom'
                       IsOpen='{TemplateBinding IsDropDownOpen}'
                       AllowsTransparency='True'
                       Focusable='False'
                       PopupAnimation='Slide'>
                    <Grid Name='DropDown'
                          SnapsToDevicePixels='True'
                          MinWidth='{TemplateBinding ActualWidth}'
                          MaxHeight='{TemplateBinding MaxDropDownHeight}'
                          Margin='0,4,0,0'>
                        <Border Name='DropDownBorder' Background='{DynamicResource BrushComboDrop}' BorderBrush='{DynamicResource BrushComboBorder}' BorderThickness='1' CornerRadius='6' Padding='4'>
                            <ScrollViewer SnapsToDevicePixels='True'>
                                <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Contained'/>
                            </ScrollViewer>
                        </Border>
                    </Grid>
                </Popup>
            </Grid>
            <ControlTemplate.Triggers>
                <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                    <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                </Trigger>
            </ControlTemplate.Triggers>
        </ControlTemplate>

        <Style TargetType='ComboBox'>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='FontSize' Value='12'/>
            <Setter Property='FontWeight' Value='Normal'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Template' Value='{StaticResource DarkComboBoxTemplate}'/>
        </Style>

        <!-- Win11 NavigationView Item Style (Sculpted frosted active pill) -->
        <Style x:Key='SidebarNavBtn' TargetType='Button'>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTextSecondary}'/>
            <Setter Property='FontSize' Value='13'/>
            <Setter Property='FontWeight' Value='Normal'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='BorderBrush' Value='Transparent'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Padding' Value='10,8'/>
            <Setter Property='Margin' Value='0,0,0,2'/>
            <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='10' Padding='{TemplateBinding Padding}'>
                                <ContentPresenter VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-3' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='12' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushNavHover}'/>
                                <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Win11 Primary Accent Button (Gradient fill) -->
        <Style x:Key='PrimaryBtn' TargetType='Button'>
            <Setter Property='Background' Value='{DynamicResource BrushPrimaryGrad}'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushAccentText}'/>
            <Setter Property='FontSize' Value='13'/>
            <Setter Property='FontWeight' Value='SemiBold'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Padding' Value='18,9'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
                                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ringInner' Margin='-4' BorderBrush='{DynamicResource BrushFocusRingInner}' BorderThickness='4' CornerRadius='11' Visibility='Collapsed' IsHitTestVisible='False'/>
                            <Border Name='ring' Margin='-3' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='11' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                                <Setter TargetName='ringInner' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushAccentHover}'/>
                            </Trigger>
                            <Trigger Property='IsPressed' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushAccentHover}'/>
                            </Trigger>
                            <Trigger Property='IsEnabled' Value='False'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushProgressTrack}'/>
                                <Setter Property='Foreground' Value='{DynamicResource BrushDisabledFg}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Sleek Ghost / Subtle Pill Button (zero wireframe clutter) -->
        <Style x:Key='GhostBtn' TargetType='Button'>
            <Setter Property='Background' Value='{DynamicResource BrushInnerPanel}'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='FontSize' Value='12'/>
            <Setter Property='FontWeight' Value='Medium'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='BorderBrush' Value='{DynamicResource BrushCardBorder}'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Padding' Value='12,6'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7' Padding='{TemplateBinding Padding}'>
                                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-3' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='10' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushButtonHover}'/>
                                <Setter TargetName='bdr' Property='BorderBrush' Value='{DynamicResource BrushAccent}'/>
                            </Trigger>
                            <Trigger Property='IsPressed' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushButtonPressed}'/>
                                <Setter Property='Foreground' Value='{DynamicResource BrushTextSecondary}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Win11 Standard Secondary Button -->
        <Style x:Key='SecondaryBtn' TargetType='Button'>
            <Setter Property='Background' Value='{DynamicResource BrushButtonBg}'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='FontSize' Value='12'/>
            <Setter Property='FontWeight' Value='Medium'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='BorderBrush' Value='{DynamicResource BrushButtonBorder}'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Padding' Value='13,7'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='7' Padding='{TemplateBinding Padding}'>
                                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-3' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='10' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushButtonHover}'/>
                                <Setter TargetName='bdr' Property='BorderBrush' Value='{DynamicResource BrushButtonBorderHover}'/>
                            </Trigger>
                            <Trigger Property='IsPressed' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushButtonPressed}'/>
                                <Setter Property='Foreground' Value='{DynamicResource BrushTextSecondary}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Fluent Quick Action Row Button (for Dashboard Quick Tools) -->
        <Style x:Key='QuickActionBtn' TargetType='Button'>
            <Setter Property='Background' Value='{DynamicResource BrushInnerPanel}'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='BorderBrush' Value='{DynamicResource BrushCardBorder}'/>
            <Setter Property='Cursor' Value='Hand'/>
            <Setter Property='Padding' Value='12,10'/>
            <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8' Padding='{TemplateBinding Padding}'>
                                <ContentPresenter VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-3' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='11' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushButtonHover}'/>
                                <Setter TargetName='bdr' Property='BorderBrush' Value='{DynamicResource BrushAccent}'/>
                            </Trigger>
                            <Trigger Property='IsPressed' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushButtonPressed}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Shared page-shell styles.

             Every page follows one shape: a title, a one-line description,
             then actions on the right. These styles let each page ask for that
             shape by name instead of repeating the same FontSize, Foreground
             and Margin attributes, which is what let the Cleaner and the
             Uninstaller drift apart from the rest of the shell. -->
        <Style x:Key='PageTitle' TargetType='TextBlock'>
            <Setter Property='FontSize' Value='{DynamicResource FontTitle}'/>
            <Setter Property='FontWeight' Value='SemiBold'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
        </Style>

        <Style x:Key='PageDescription' TargetType='TextBlock'>
            <Setter Property='FontSize' Value='{DynamicResource FontCaption}'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTextSecondary}'/>
            <Setter Property='Margin' Value='0,2,0,0'/>
            <Setter Property='TextWrapping' Value='Wrap'/>
        </Style>

        <Style x:Key='SectionTitle' TargetType='TextBlock'>
            <Setter Property='FontSize' Value='{DynamicResource FontStrong}'/>
            <Setter Property='FontWeight' Value='SemiBold'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
        </Style>

        <Style x:Key='FieldLabel' TargetType='TextBlock'>
            <Setter Property='FontSize' Value='{DynamicResource FontCaption}'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTextMuted}'/>
        </Style>

        <Style x:Key='Card' TargetType='Border'>
            <Setter Property='Background' Value='{DynamicResource BrushCard}'/>
            <Setter Property='BorderBrush' Value='{DynamicResource BrushCardBorder}'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='CornerRadius' Value='14'/>
            <Setter Property='Padding' Value='18'/>
        </Style>

        <!-- Inset panel for progress and result lists inside a card. -->
        <Style x:Key='InsetPanel' TargetType='Border'>
            <Setter Property='Background' Value='{DynamicResource BrushInnerPanel}'/>
            <Setter Property='BorderBrush' Value='{DynamicResource BrushCardBorder}'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='CornerRadius' Value='10'/>
            <Setter Property='Padding' Value='14'/>
        </Style>

        <!-- The action bar pinned to the bottom of a page. -->
        <Style x:Key='ActionDock' TargetType='Border'>
            <Setter Property='Background' Value='{DynamicResource BrushDock}'/>
            <Setter Property='BorderBrush' Value='{DynamicResource BrushCardBorder}'/>
            <Setter Property='BorderThickness' Value='1'/>
            <Setter Property='CornerRadius' Value='10'/>
            <Setter Property='Padding' Value='14,10'/>
        </Style>

        <!-- Rounded Win11 ProgressBar template -->
        <Style TargetType='ProgressBar'>
            <Setter Property='Focusable' Value='False'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='ProgressBar'>
                        <Grid x:Name='TemplateRoot'>
                            <Border x:Name='PART_Track' Background='{TemplateBinding Background}' CornerRadius='4'/>
                            <Border x:Name='PART_Indicator' HorizontalAlignment='Left' Background='{TemplateBinding Foreground}' CornerRadius='4'/>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Native Win11 Caption Buttons (46x32) -->
        <Style x:Key='WinControlBtn' TargetType='Button'>
            <Setter Property='Width' Value='46'/>
            <Setter Property='Height' Value='32'/>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTextSecondary}'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='Cursor' Value='Arrow'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' CornerRadius='0'>
                                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-2' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='0' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushCaptionHover}'/>
                                <Setter Property='Foreground' Value='{DynamicResource BrushTitleText}'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Native Win11 Close Button (#C42B1C on Hover) -->
        <Style x:Key='WinCloseBtn' TargetType='Button'>
            <Setter Property='Width' Value='46'/>
            <Setter Property='Height' Value='32'/>
            <Setter Property='Background' Value='Transparent'/>
            <Setter Property='Foreground' Value='{DynamicResource BrushTextSecondary}'/>
            <Setter Property='BorderThickness' Value='0'/>
            <Setter Property='Cursor' Value='Arrow'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='Button'>
                        <Grid>
                            <Border Name='bdr' Background='{TemplateBinding Background}' CornerRadius='0'>
                                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                            </Border>
                            <Border Name='ring' Margin='-2' BorderBrush='{DynamicResource BrushFocusRing}' BorderThickness='2' CornerRadius='0' Visibility='Collapsed' IsHitTestVisible='False'/>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property='IsKeyboardFocusWithin' Value='True'>
                                <Setter TargetName='ring' Property='Visibility' Value='Visible'/>
                            </Trigger>
                            <Trigger Property='IsMouseOver' Value='True'>
                                <Setter TargetName='bdr' Property='Background' Value='{DynamicResource BrushCloseHover}'/>
                                <Setter Property='Foreground' Value='#FFFFFF'/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <!-- Outer Win11 Mica Window Frame -->
    <Border Background='{DynamicResource BrushWindowBg}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='8'>
        <Grid>
            <Grid.RowDefinitions>
                <RowDefinition Height='34'/>
                <RowDefinition Height='Auto'/>
                <RowDefinition Height='Auto'/>
                <RowDefinition Height='*'/>
            </Grid.RowDefinitions>

            <!-- Minimal Glass Titlebar -->
            <Border Grid.Row='0' Name='titleBar' Background='{DynamicResource BrushTitleBar}' Padding='14,0,0,0'>
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='Auto'/>
                    </Grid.ColumnDefinitions>

                    <TextBlock Grid.Column='0' Name='txtHeaderUptimePill' Text='' Visibility='Collapsed'/>

                    <!-- Native Win11 Caption Buttons -->
                    <StackPanel Grid.Column='1' Orientation='Horizontal' VerticalAlignment='Top'>
                        <Button Name='btnMinimize' Style='{StaticResource WinControlBtn}' AutomationProperties.Name='Minimise window'>
                            <Path Data='M 3 8 H 13' Stroke='{DynamicResource BrushTitleText}' StrokeThickness='1.2' Stretch='Uniform' Width='10' Height='10' HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Button>
                        <Button Name='btnMaximize' Style='{StaticResource WinControlBtn}' AutomationProperties.Name='Maximise window'>
                            <Path Data='M 3 3 H 13 V 13 H 3 Z' Stroke='{DynamicResource BrushTitleText}' StrokeThickness='1.2' Stretch='Uniform' Width='10' Height='10' HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Button>
                        <Button Name='btnClose' Style='{StaticResource WinCloseBtn}' AutomationProperties.Name='Close window'>
                            <Path Data='M 3.6 3.6 L 12.4 12.4 M 12.4 3.6 L 3.6 12.4' Stroke='{DynamicResource BrushTitleText}' StrokeThickness='1.2' Stretch='Uniform' Width='10' Height='10' HorizontalAlignment='Center' VerticalAlignment='Center'/>
                        </Button>
                    </StackPanel>
                </Grid>
            </Border>

            <!-- Row 1 kept collapsed; unified progress bar docks cleanly inside the right workspace. -->
            <Border Grid.Row='1' Visibility='Collapsed'/>

            <!-- Win11 InfoBar Update Banner -->
            <Border Grid.Row='2' Name='bannerUpdate' Background='{DynamicResource BrushBannerUpdate}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='0,1,0,1' Padding='16,8' Visibility='Collapsed' CornerRadius='0'>
                <Grid>
                    <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                        <Ellipse Width='8' Height='8' Fill='{DynamicResource BrushAccent}' Margin='0,0,10,0' VerticalAlignment='Center'/>
                        <TextBlock Name='txtUpdateNotice' Text='A new release of OmniClean is available!' FontSize='{DynamicResource FontCaption}' FontWeight='Normal' Foreground='{DynamicResource BrushTitleText}' VerticalAlignment='Center'/>
                    </StackPanel>
                    <Button Name='btnDownloadUpdate' Content='View Release on GitHub' HorizontalAlignment='Right' Style='{StaticResource PrimaryBtn}' Padding='12,4' FontSize='{DynamicResource FontCaption}'/>
                </Grid>
            </Border>

            <!-- Main App Body: Clean 2-Column Warm Stone Shell (OmniPC-inspired) -->
            <Grid Grid.Row='3'>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width='246'/>
                    <ColumnDefinition Width='*'/>
                </Grid.ColumnDefinitions>

                <!-- LEFT: Rounded Warm Alabaster Sidebar Card -->
                <Border Grid.Column='0' Background='{DynamicResource BrushSidebar}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='14' Margin='10,2,8,10' Padding='12,14'>
                    <Grid>
                        <Grid.RowDefinitions>
                            <RowDefinition Height='Auto'/>
                            <RowDefinition Height='*'/>
                            <RowDefinition Height='Auto'/>
                        </Grid.RowDefinitions>

                        <!-- Brand Header inside Sidebar -->
                        <StackPanel Grid.Row='0' Margin='6,0,6,14'>
                            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                                <TextBlock Text='OmniClean' FontSize='{DynamicResource FontSubtitle}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' VerticalAlignment='Center'/>
                                <Border Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='5' Padding='6,1' Margin='8,0,0,0' VerticalAlignment='Center'>
                                    <TextBlock Name='txtTitleVersion' Text='v3.0.2' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTextSecondary}'/>
                                </Border>
                            </StackPanel>
                            <TextBlock Name='txtSidebarCpu' Text='' Visibility='Collapsed'/>
                        </StackPanel>

                        <!-- Navigation Items -->
                        <ScrollViewer Grid.Row='1' VerticalScrollBarVisibility='Auto' Margin='0,0,0,8'>
                            <StackPanel Name='pnlNavItems'/>
                        </ScrollViewer>

                        <!-- Minimal Bottom Theme Toggle -->
                        <Border Grid.Row='2' BorderBrush='{DynamicResource BrushDivider}' BorderThickness='0,1,0,0' Padding='2,10,2,0'>
                            <StackPanel>
                                <Button Name='btnSidebarTheme' Content='Light Mode' Style='{StaticResource GhostBtn}' Padding='10,7' FontSize='{DynamicResource FontCaption}' HorizontalAlignment='Stretch' ToolTip='Switch between True Black Dark and True White Light themes'/>
                                <TextBlock Name='txtSidebarRam' Text='' Visibility='Collapsed'/>
                                <ProgressBar Name='barSidebarRam' Height='4' Value='40' Maximum='100' Visibility='Collapsed'/>
                                <TextBlock Name='txtFooterLastRun' Text='' Visibility='Collapsed'/>
                                <TextBlock Name='txtFooterVersion' Text='v3.0.2' Visibility='Collapsed'/>
                                <TextBlock Name='txtFooterTheme' Text='Theme: Dark' Visibility='Collapsed'/>
                                <TextBlock Name='txtSidebarUptime' Text='' Visibility='Collapsed'/>
                                <Button Name='btnQuickFlushRam' Content='Flush Standby RAM' Visibility='Collapsed'/>
                            </StackPanel>
                        </Border>
                    </Grid>
                </Border>

                <!-- RIGHT: Rounded Warm Alabaster Workspace -->
                <Border Grid.Column='1' Background='{DynamicResource BrushWorkspace}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='16' Margin='0,2,10,10' Padding='24,20'>
                    <Grid>
                        <Grid.RowDefinitions>
                            <RowDefinition Height='Auto'/>
                            <RowDefinition Height='*'/>
                        </Grid.RowDefinitions>

                        <!-- Unified Global Progress Bar (slim single-row Win11 InfoBar docked in workspace) -->
                        <Border Grid.Row='0' Name='hubStrip' Background='{DynamicResource BrushCard}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='7' Padding='12,7' Margin='0,0,0,12' Visibility='Collapsed'>
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width='Auto'/>
                                    <ColumnDefinition Width='*'/>
                                    <ColumnDefinition Width='150'/>
                                    <ColumnDefinition Width='Auto'/>
                                    <ColumnDefinition Width='Auto'/>
                                </Grid.ColumnDefinitions>
                                <Ellipse Grid.Column='0' Width='7' Height='7' Fill='{DynamicResource BrushAccent}' Margin='0,0,10,0' VerticalAlignment='Center'/>
                                <StackPanel Grid.Column='1' Orientation='Horizontal' VerticalAlignment='Center' Margin='0,0,14,0'>
                                    <TextBlock Name='txtHubTitle' Text='Working...' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' VerticalAlignment='Center' Margin='0,0,10,0'/>
                                    <TextBlock Name='txtHubDetail' Text='' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' MaxWidth='320'/>
                                </StackPanel>
                                <ProgressBar Grid.Column='2' Name='barHub' Height='5' Value='0' Maximum='100' Foreground='{DynamicResource BrushAccent}' Background='{DynamicResource BrushProgressTrack}' BorderThickness='0' VerticalAlignment='Center' Margin='0,0,12,0'/>
                                <StackPanel Grid.Column='3' Orientation='Horizontal' VerticalAlignment='Center' Margin='0,0,12,0'>
                                    <TextBlock Name='txtHubCount' Text='' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushAccent}' VerticalAlignment='Center' Margin='0,0,8,0'/>
                                    <TextBlock Name='txtHubElapsed' Text='00:00' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center'/>
                                </StackPanel>
                                <Button Grid.Column='4' Name='btnHubCancel' Content='Cancel' Style='{StaticResource GhostBtn}' Padding='10,3' FontSize='{DynamicResource FontCaption}' VerticalAlignment='Center'/>
                            </Grid>
                        </Border>

                        <TabControl Grid.Row='1' Name='mainTabControl' Background='Transparent' BorderThickness='0'>
                        <TabControl.ItemContainerStyle>
                            <Style TargetType='TabItem'>
                                <Setter Property='Visibility' Value='Collapsed'/>
                            </Style>
                        </TabControl.ItemContainerStyle>

                        <!-- ================= TAB 0: DASHBOARD (OMNIPC 3-ROW WARM GRID) ================= -->
                        <TabItem>
                            <ScrollViewer Name='dashScrollViewer' VerticalScrollBarVisibility='Auto'>
                                <StackPanel>
                                    <!-- Page Header with subtle divider -->
                                    <Border BorderBrush='{DynamicResource BrushDivider}' BorderThickness='0,0,0,1' Padding='0,0,0,12' Margin='0,0,0,14'>
                                        <StackPanel>
                                            <TextBlock Name='txtHealthHeadline' Text='Dashboard' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtHealthVerdict' Text='Your PC health, storage, and performance at a glance.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                    </Border>

                                    <!-- ROW 1: 3 Equal Sculpted Metric Cards -->
                                    <Grid Margin='0,0,0,14'>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='1.08*'/>
                                            <ColumnDefinition Width='1*'/>
                                            <ColumnDefinition Width='0.92*'/>
                                        </Grid.ColumnDefinitions>

                                        <!-- Card 1: Health Score -->
                                        <Border Grid.Column='0' Style='{StaticResource Card}' Margin='0,0,7,0'>
                                            <Grid>
                                                <Grid.RowDefinitions>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='*'/>
                                                    <RowDefinition Height='Auto'/>
                                                </Grid.RowDefinitions>
                                                <TextBlock Grid.Row='0' Text='Health Score' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTextMuted}'/>
                                                <StackPanel Grid.Row='1' Orientation='Horizontal' VerticalAlignment='Center' Margin='0,4,0,2'>
                                                    <TextBlock Name='txtHealthScore' Text='--' FontSize='{DynamicResource FontHero}' FontWeight='Light' Foreground='{DynamicResource BrushTitleText}' Margin='0,-6,0,-4'/>
                                                    <Border Name='bdrHealthBadge' Background='{DynamicResource BrushSuccessBg}' CornerRadius='6' Padding='9,3' Margin='12,0,0,0' VerticalAlignment='Center'>
                                                        <TextBlock Name='txtHealthBadge' Text='Optimal' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushSuccess}'/>
                                                    </Border>
                                                </StackPanel>
                                                <StackPanel Grid.Row='2' Name='pnlHealthFactors' Margin='0,4,0,10'/>
                                                <Grid Grid.Row='3' VerticalAlignment='Bottom'>
                                                    <Button Name='btnDashboardRefresh' Content='Rescan' Style='{StaticResource GhostBtn}' Padding='10,5' HorizontalAlignment='Left'/>
                                                    <Button Name='btnQuickClean' Content='Quick Clean' Style='{StaticResource PrimaryBtn}' Padding='16,7' HorizontalAlignment='Right'/>
                                                </Grid>
                                                <Path Name='ringHealth' Visibility='Collapsed'/>
                                            </Grid>
                                        </Border>

                                        <!-- Card 2: Processor Load + Live Sparkline -->
                                        <Border Grid.Column='1' Style='{StaticResource Card}' Margin='7,0,7,0'>
                                            <Grid>
                                                <Grid.RowDefinitions>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='*'/>
                                                    <RowDefinition Height='Auto'/>
                                                </Grid.RowDefinitions>
                                                <Grid Grid.Row='0'>
                                                    <TextBlock Text='Processor Load' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center'/>
                                                    <Border Background='{DynamicResource BrushInnerPanel}' CornerRadius='5' Padding='7,2' HorizontalAlignment='Right'>
                                                        <TextBlock Name='txtDashCpuCores' Text='-- Threads' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}'/>
                                                    </Border>
                                                </Grid>
                                                <TextBlock Grid.Row='1' Name='txtDashCpuLoad' Text='--%' FontSize='{DynamicResource FontDisplay}' FontWeight='Light' Foreground='{DynamicResource BrushTitleText}' Margin='0,6,0,4'/>
                                                <Canvas Grid.Row='2' Height='40' Margin='0,4,0,8' ClipToBounds='True'>
                                                    <Polygon Name='areaRamSpark' Fill='{DynamicResource BrushSparkFill}'/>
                                                    <Polyline Name='polyRamSpark' Stroke='{DynamicResource BrushTitleText}' StrokeThickness='1.5' StrokeLineJoin='Round'/>
                                                </Canvas>
                                                <Grid Grid.Row='3'>
                                                    <Grid.ColumnDefinitions>
                                                        <ColumnDefinition Width='*'/>
                                                        <ColumnDefinition Width='Auto'/>
                                                    </Grid.ColumnDefinitions>
                                                    <TextBlock Grid.Column='0' Name='txtDashCpuName' Text='Detecting processor...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' TextTrimming='CharacterEllipsis' Margin='0,0,8,0'/>
                                                    <TextBlock Grid.Column='1' Name='txtDashStartup' Text='Ready' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTextSecondary}'/>
                                                </Grid>
                                            </Grid>
                                        </Border>

                                        <!-- Card 3: Power & System -->
                                        <Border Grid.Column='2' Style='{StaticResource Card}' Margin='7,0,0,0'>
                                            <Grid>
                                                <Grid.RowDefinitions>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='*'/>
                                                    <RowDefinition Height='Auto'/>
                                                </Grid.RowDefinitions>
                                                <Grid Grid.Row='0'>
                                                    <TextBlock Text='Power' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center'/>
                                                    <Path Data='M 2 5 H 12 V 11 H 2 Z M 12 7 H 14 V 9 H 12 Z' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.2' Width='15' Height='11' Stretch='Uniform' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>
                                                <TextBlock Grid.Row='1' Name='txtDashPower' Text='--' FontSize='{DynamicResource FontDisplay}' FontWeight='Light' Foreground='{DynamicResource BrushTitleText}' Margin='0,6,0,2'/>
                                                <TextBlock Grid.Row='2' Name='txtDashPowerSub' Text='Checking power...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' Margin='0,0,0,10' TextTrimming='CharacterEllipsis'/>
                                                <StackPanel Grid.Row='3' VerticalAlignment='Bottom'>
                                                    <Grid Margin='0,0,0,4'>
                                                        <TextBlock Text='OS' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                                        <TextBlock Name='txtDashOs' Text='Windows 11' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Right'/>
                                                    </Grid>
                                                    <Grid>
                                                        <TextBlock Text='Uptime' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                                        <TextBlock Name='txtDashUptime' Text='--' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Right'/>
                                                    </Grid>
                                                </StackPanel>
                                            </Grid>
                                        </Border>
                                    </Grid>

                                    <!-- ROW 2: Resource Utilization + SSD & Disk Health -->
                                    <Grid Margin='0,0,0,14'>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='1.12*'/>
                                            <ColumnDefinition Width='1*'/>
                                        </Grid.ColumnDefinitions>

                                        <!-- Resource Utilization -->
                                        <Border Grid.Column='0' Style='{StaticResource Card}' Margin='0,0,7,0'>
                                            <StackPanel>
                                                <Grid Margin='0,0,0,14'>
                                                    <TextBlock Text='Resource Utilization' FontSize='{DynamicResource FontStrong}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}'/>
                                                    <TextBlock Name='txtDashRamDetail' Text='RAM: -- / -- GB' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>

                                                <Grid Margin='0,0,0,12'>
                                                    <Grid.ColumnDefinitions>
                                                        <ColumnDefinition Width='76'/>
                                                        <ColumnDefinition Width='*'/>
                                                        <ColumnDefinition Width='54'/>
                                                    </Grid.ColumnDefinitions>
                                                    <TextBlock Grid.Column='0' Text='Memory' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center'/>
                                                    <ProgressBar Grid.Column='1' Name='barDashRam' Height='6' Value='0' Maximum='100' Foreground='{DynamicResource BrushAccent}' Background='{DynamicResource BrushProgressTrack}' BorderThickness='0' VerticalAlignment='Center' Margin='8,0'/>
                                                    <TextBlock Grid.Column='2' Name='txtDashRam' Text='--%' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>

                                                <Grid Margin='0,0,0,12'>
                                                    <Grid.ColumnDefinitions>
                                                        <ColumnDefinition Width='76'/>
                                                        <ColumnDefinition Width='*'/>
                                                        <ColumnDefinition Width='54'/>
                                                    </Grid.ColumnDefinitions>
                                                    <TextBlock Grid.Column='0' Text='Storage' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center'/>
                                                    <ProgressBar Grid.Column='1' Name='barDashStorage' Height='6' Value='0' Maximum='100' Foreground='{DynamicResource BrushAccent}' Background='{DynamicResource BrushProgressTrack}' BorderThickness='0' VerticalAlignment='Center' Margin='8,0'/>
                                                    <TextBlock Grid.Column='2' Name='txtDashStoragePct' Text='--%' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>

                                                <Grid>
                                                    <Grid.ColumnDefinitions>
                                                        <ColumnDefinition Width='76'/>
                                                        <ColumnDefinition Width='*'/>
                                                        <ColumnDefinition Width='Auto'/>
                                                    </Grid.ColumnDefinitions>
                                                    <TextBlock Grid.Column='0' Text='Caches' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center'/>
                                                    <TextBlock Grid.Column='1' Name='txtDashReclaimNote' Text='Scanning targets...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center' Margin='8,0' TextTrimming='CharacterEllipsis'/>
                                                    <TextBlock Grid.Column='2' Name='txtDashReclaim' Text='-- MB' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>
                                            </StackPanel>
                                        </Border>

                                        <!-- Physical SSD & Disk Health -->
                                        <Border Grid.Column='1' Style='{StaticResource Card}' Margin='7,0,0,0'>
                                            <StackPanel>
                                                <Grid Margin='0,0,0,12'>
                                                    <TextBlock Text='SSD &amp; Disk Health' FontSize='{DynamicResource FontStrong}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' VerticalAlignment='Center'/>
                                                    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                                        <TextBlock Name='txtDashSsdStatus' Text='Checking...' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushSuccess}' VerticalAlignment='Center' Margin='0,0,8,0'/>
                                                        <Button Name='btnRefreshSsdHealth' Content='Recheck' Style='{StaticResource GhostBtn}' Padding='8,3'/>
                                                    </StackPanel>
                                                </Grid>
                                                <StackPanel Name='pnlDashSsdHealth'/>
                                                <TextBlock Name='txtDashSsdPool' Text='' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' Margin='2,2,0,0' TextTrimming='CharacterEllipsis'/>
                                            </StackPanel>
                                        </Border>
                                    </Grid>

                                    <!-- ROW 3: Mounted Volumes + Quick Actions (3x2) -->
                                    <Grid>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='1.12*'/>
                                            <ColumnDefinition Width='1*'/>
                                        </Grid.ColumnDefinitions>

                                        <!-- Mounted Volumes -->
                                        <Border Grid.Column='0' Style='{StaticResource Card}' Margin='0,0,7,0'>
                                            <StackPanel>
                                                <Grid Margin='0,0,0,12'>
                                                    <TextBlock Text='Mounted Volumes' FontSize='{DynamicResource FontStrong}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' VerticalAlignment='Center'/>
                                                    <TextBlock Name='txtDashDriveCount' Text='-- volumes' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>
                                                <StackPanel Name='pnlDashAllDrives'/>
                                            </StackPanel>
                                        </Border>

                                        <!-- Quick Actions (3x2 warm recessed tiles) -->
                                        <Border Grid.Column='1' Style='{StaticResource Card}' Margin='7,0,0,0'>
                                            <StackPanel>
                                                <TextBlock Text='Quick Actions' FontSize='{DynamicResource FontStrong}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,12'/>
                                                <UniformGrid Columns='3' Rows='2'>
                                                    <Button Name='btnQaCleaner' Style='{StaticResource QuickActionBtn}' Margin='0,0,6,6' Padding='8,12'>
                                                        <StackPanel HorizontalAlignment='Center'>
                                                            <Path Data='M 9.5 1 L 2.5 10.5 H 7.2 L 5.8 17 L 13.5 7.5 H 8.8 Z' Fill='{DynamicResource BrushTextSecondary}' Width='14' Height='14' Stretch='Uniform' HorizontalAlignment='Center' Margin='0,0,0,6'/>
                                                            <TextBlock Text='Cleaner' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Center'/>
                                                        </StackPanel>
                                                    </Button>
                                                    <Button Name='btnQaLarge' Style='{StaticResource QuickActionBtn}' Margin='3,0,3,6' Padding='8,12'>
                                                        <StackPanel HorizontalAlignment='Center'>
                                                            <Path Data='M 2 4 H 7 L 9 6 H 14 V 13 H 2 Z' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.3' Width='15' Height='14' Stretch='Uniform' HorizontalAlignment='Center' Margin='0,0,0,6'/>
                                                            <TextBlock Text='Large Files' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Center'/>
                                                        </StackPanel>
                                                    </Button>
                                                    <Button Name='btnQaDupes' Style='{StaticResource QuickActionBtn}' Margin='6,0,0,6' Padding='8,12'>
                                                        <StackPanel HorizontalAlignment='Center'>
                                                            <Path Data='M 3 3 H 10 V 10 H 3 Z M 6 6 H 13 V 13 H 6 Z' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.3' Width='14' Height='14' Stretch='Uniform' HorizontalAlignment='Center' Margin='0,0,0,6'/>
                                                            <TextBlock Text='Duplicates' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Center'/>
                                                        </StackPanel>
                                                    </Button>
                                                    <Button Name='btnQaStartup' Style='{StaticResource QuickActionBtn}' Margin='0,6,6,0' Padding='8,12'>
                                                        <StackPanel HorizontalAlignment='Center'>
                                                            <Path Data='M 8 2 A 6 6 0 1 1 2 8 M 8 5 V 8 L 10.5 9.5' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.3' StrokeStartLineCap='Round' StrokeEndLineCap='Round' Width='14' Height='14' Stretch='Uniform' HorizontalAlignment='Center' Margin='0,0,0,6'/>
                                                            <TextBlock Text='Startup' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Center'/>
                                                        </StackPanel>
                                                    </Button>
                                                    <Button Name='btnQaDebloat' Style='{StaticResource QuickActionBtn}' Margin='3,6,3,0' Padding='8,12'>
                                                        <StackPanel HorizontalAlignment='Center'>
                                                            <Path Data='M 8 1.5 L 14 4 V 8.5 C 14 12 11.4 14.2 8 15 C 4.6 14.2 2 12 2 8.5 V 4 Z' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.3' Width='14' Height='14' Stretch='Uniform' HorizontalAlignment='Center' Margin='0,0,0,6'/>
                                                            <TextBlock Text='Debloater' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Center'/>
                                                        </StackPanel>
                                                    </Button>
                                                    <Button Name='btnQaFlushRam' Style='{StaticResource QuickActionBtn}' Margin='6,6,0,0' Padding='8,12'>
                                                        <StackPanel HorizontalAlignment='Center'>
                                                            <Path Data='M 2 6 H 14 V 11 H 2 Z M 5 6 V 4 M 8 6 V 4 M 11 6 V 4' Stroke='{DynamicResource BrushTextSecondary}' StrokeThickness='1.3' Width='15' Height='14' Stretch='Uniform' HorizontalAlignment='Center' Margin='0,0,0,6'/>
                                                            <TextBlock Text='Flush RAM' FontSize='{DynamicResource FontCaption}' FontWeight='Medium' Foreground='{DynamicResource BrushTitleText}' HorizontalAlignment='Center'/>
                                                        </StackPanel>
                                                    </Button>
                                                </UniformGrid>
                                            </StackPanel>
                                        </Border>
                                    </Grid>
                                </StackPanel>
                            </ScrollViewer>
                        </TabItem>

                        <!-- ================= TAB 1: STORAGE CLEANER ================= -->
                        <TabItem>
                            <Grid>
                                <Grid.RowDefinitions>
                                    <RowDefinition Height='Auto'/>
                                    <RowDefinition Height='*'/>
                                </Grid.RowDefinitions>

                                <!-- Page Header -->
                                <Grid Grid.Row='0' Margin='0,0,0,16'>
                                    <StackPanel VerticalAlignment='Center'>
                                        <TextBlock Text='Storage Cleaner' Style='{StaticResource PageTitle}'/>
                                        <TextBlock Text='Inspect drives and safely purge temporary caches' Style='{StaticResource PageDescription}'/>
                                    </StackPanel>
                                    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                        <Border Style='{StaticResource Card}' CornerRadius='4' Padding='8,3' Margin='0,0,8,0'>
                                            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                                                <TextBlock Text='Drive' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center' Margin='0,0,8,0'/>
                                                <ComboBox Name='cmbDrive' Width='110' Height='24'/>
                                            </StackPanel>
                                        </Border>
                                        <Button Name='btnRescan' Content='Rescan' Style='{StaticResource SecondaryBtn}' Margin='0,0,6,0'/>
                                        <Button Name='btnOptimizeRam' Content='Flush RAM' Style='{StaticResource SecondaryBtn}'/>
                                    </StackPanel>
                                </Grid>

                                <!-- Two-Column Content -->
                                <Grid Grid.Row='1'>
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width='330'/>
                                        <ColumnDefinition Width='*'/>
                                    </Grid.ColumnDefinitions>

                                    <!-- Left Column: Drive Capacity + Activity Console -->
                                    <Grid Grid.Column='0' Margin='0,0,14,0'>
                                        <Grid.RowDefinitions>
                                            <RowDefinition Height='Auto'/>
                                            <RowDefinition Height='*'/>
                                        </Grid.RowDefinitions>

                                        <!-- Win11 Storage Sense Style Drive Card -->
                                        <Border Grid.Row='0' Style='{StaticResource Card}' Margin='0,0,0,12'>
                                            <StackPanel>
                                                <TextBlock Text='Local Disk Capacity' Style='{StaticResource FieldLabel}' Margin='0,0,0,6'/>
                                                <TextBlock Name='txtDiskPercent' Text='--% Free' FontSize='{DynamicResource FontDisplay}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,2'/>
                                                <TextBlock Name='txtDiskRatio' Text='-- GB Free / -- GB' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' Margin='0,0,0,10'/>
                                                <ProgressBar Name='diskProgress' Height='8' Value='30' Maximum='100' Foreground='{DynamicResource BrushProgressMint}' Background='{DynamicResource BrushProgressTrack}' BorderThickness='0' Margin='0,0,0,14'/>

                                                <Grid>
                                                    <Grid.ColumnDefinitions>
                                                        <ColumnDefinition Width='*'/>
                                                        <ColumnDefinition Width='*'/>
                                                        <ColumnDefinition Width='*'/>
                                                    </Grid.ColumnDefinitions>
                                                    <Border Grid.Column='0' Background='{DynamicResource BrushDock}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' Padding='8,8' Margin='0,0,4,0' CornerRadius='4'>
                                                        <StackPanel>
                                                            <TextBlock Text='Free' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                                            <TextBlock Name='txtStatFree' Text='-- GB' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushSuccess}'/>
                                                        </StackPanel>
                                                    </Border>
                                                    <Border Grid.Column='1' Background='{DynamicResource BrushDock}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' Padding='8,8' Margin='2,0,2,0' CornerRadius='4'>
                                                        <StackPanel>
                                                            <TextBlock Text='Used' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                                            <TextBlock Name='txtStatUsed' Text='-- GB' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushAccent}'/>
                                                        </StackPanel>
                                                    </Border>
                                                    <Border Grid.Column='2' Background='{DynamicResource BrushDock}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' Padding='8,8' Margin='4,0,0,0' CornerRadius='4'>
                                                        <StackPanel>
                                                            <TextBlock Text='Total' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                                            <TextBlock Name='txtStatTotal' Text='-- GB' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}'/>
                                                        </StackPanel>
                                                    </Border>
                                                </Grid>
                                            </StackPanel>
                                        </Border>

                                        <!-- Live Cleaning Progress Card (clean warm card, no empty grey void) -->
                                        <Border Grid.Row='1' Name='cleanProgressPanel' Style='{StaticResource Card}'>
                                            <Grid>
                                                <Grid.RowDefinitions>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='*'/>
                                                </Grid.RowDefinitions>
                                                <Grid Grid.Row='0' Margin='0,0,0,8'>
                                                    <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                                                        <Ellipse Width='6' Height='6' Fill='{DynamicResource BrushAccent}' Margin='0,0,6,0'/>
                                                        <TextBlock Text='Cleaning Progress' Style='{StaticResource FieldLabel}'/>
                                                    </StackPanel>
                                                    <TextBlock Name='txtCleanProgressCount' Text='0 / 0' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushAccent}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                                </Grid>
                                                <TextBlock Grid.Row='1' Name='txtCleanProgressLabel' Text='Ready to clean' FontSize='{DynamicResource FontCaption}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,6' TextTrimming='CharacterEllipsis'/>
                                                <ProgressBar Grid.Row='2' Name='cleanProgressBar' Height='8' Value='0' Maximum='100' Foreground='{DynamicResource BrushProgressMint}' Background='{DynamicResource BrushProgressTrack}' BorderThickness='0' Margin='0,0,0,6'/>
                                                <Grid Grid.Row='3' Margin='0,0,0,8'>
                                                    <TextBlock Name='txtCleanProgressDetail' Text='Select targets on the right, then start.' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' TextTrimming='CharacterEllipsis'/>
                                                    <TextBlock Name='txtCleanProgressSummary' Text='' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushSuccess}' HorizontalAlignment='Right'/>
                                                </Grid>
                                                <ScrollViewer Grid.Row='4' VerticalScrollBarVisibility='Auto'>
                                                    <StackPanel Name='pnlCleanProgressItems'/>
                                                </ScrollViewer>
                                            </Grid>
                                        </Border>
                                    </Grid>

                                    <!-- Right Column: Cleanable Targets & Bottom Action Dock -->
                                    <Border Grid.Column='1' Style='{StaticResource Card}'>
                                        <Grid>
                                            <Grid.RowDefinitions>
                                                <RowDefinition Height='Auto'/>
                                                <RowDefinition Height='Auto'/>
                                                <RowDefinition Height='*'/>
                                                <RowDefinition Height='Auto'/>
                                            </Grid.RowDefinitions>

                                            <!-- Categories Filter Header (2-column Grid prevents text overlap with buttons) -->
                                            <Grid Grid.Row='0' Margin='0,0,0,12'>
                                                <Grid.ColumnDefinitions>
                                                    <ColumnDefinition Width='*'/>
                                                    <ColumnDefinition Width='Auto'/>
                                                </Grid.ColumnDefinitions>
                                                <StackPanel Grid.Column='0' Margin='0,0,12,0'>
                                                    <TextBlock Text='Temporary Files &amp; Caches' Style='{StaticResource SectionTitle}' TextTrimming='CharacterEllipsis'/>
                                                    <TextBlock Text='Personal files and browser passwords are never touched' Style='{StaticResource FieldLabel}' TextTrimming='CharacterEllipsis'/>
                                                </StackPanel>
                                                <StackPanel Grid.Column='1' Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                                    <Button Name='btnSelectAll' Content='Select All' Style='{StaticResource SecondaryBtn}' Padding='9,4' FontSize='{DynamicResource FontCaption}' Margin='0,0,5,0'/>
                                                    <Button Name='btnSelectSafe' Content='Recommended' Style='{StaticResource SecondaryBtn}' Padding='9,4' FontSize='{DynamicResource FontCaption}' Margin='0,0,5,0'/>
                                                    <Button Name='btnClearAll' Content='Clear' Style='{StaticResource SecondaryBtn}' Padding='9,4' FontSize='{DynamicResource FontCaption}'/>
                                                </StackPanel>
                                            </Grid>

                                            <!-- In-App Success Banner -->
                                            <Border Grid.Row='1' Name='bannerSuccess' Background='{DynamicResource BrushSuccessBg}' BorderBrush='{DynamicResource BrushSuccess}' BorderThickness='1' Padding='12,8' Margin='0,0,0,10' CornerRadius='4' Visibility='Collapsed'>
                                                <TextBlock Name='txtSuccessMsg' Text='Cleanup completed successfully.' FontSize='{DynamicResource FontCaption}' FontWeight='Normal' Foreground='{DynamicResource BrushSuccess}'/>
                                            </Border>

                                            <!-- Scrollable Category Cards -->
                                            <ScrollViewer Grid.Row='2' VerticalScrollBarVisibility='Auto' Margin='0,0,0,12'>
                                                <StackPanel Name='pnlCategories'/>
                                            </ScrollViewer>

                                            <!-- Bottom Action Dock -->
                                            <Border Grid.Row='3' Style='{StaticResource ActionDock}'>
                                                <Grid>
                                                    <StackPanel VerticalAlignment='Center'>
                                                        <TextBlock Text='Selected to Reclaim' Style='{StaticResource FieldLabel}'/>
                                                        <TextBlock Name='txtSelectedSize' Text='0.00 MB' FontSize='{DynamicResource FontTitle}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}'/>
                                                    </StackPanel>
                                                    <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                                        <CheckBox Name='chkDryRun' Content='Preview only (Dry Run)' FontSize='{DynamicResource FontCaption}' Margin='0,0,16,0' VerticalAlignment='Center'/>
                                                        <Button Name='btnClean' Content='Clean Selected Storage' Style='{StaticResource PrimaryBtn}' Padding='20,9' FontSize='{DynamicResource FontBody}'/>
                                                    </StackPanel>
                                                </Grid>
                                            </Border>
                                        </Grid>
                                    </Border>
                                </Grid>
                            </Grid>
                        </TabItem>

                        <!-- ================= TAB 1: LARGE FILES FINDER ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,14'>
                                        <StackPanel>
                                            <TextBlock Text='Large Files Profiler' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtLargeFilesSummary' Text='Click Start Scan to locate files larger than 100 MB on this drive.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                        <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
                                            <Button Name='btnStopLargeFiles' Content='Stop' Style='{StaticResource SecondaryBtn}' Padding='14,8' Margin='0,0,8,0' Visibility='Collapsed'/>
                                            <Button Name='btnScanLargeFiles' Content='Start Scan' Style='{StaticResource PrimaryBtn}' Padding='18,8'/>
                                        </StackPanel>
                                    </Grid>

                                    <StackPanel Grid.Row='1' Orientation='Horizontal' Margin='0,0,0,12'>
                                        <TextBlock Text='Minimum Size:' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center' Margin='0,0,8,0'/>
                                        <Button Name='btnFilterAll100' Content='All (&gt;100 MB)' Style='{StaticResource SecondaryBtn}' Padding='10,4' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                        <Button Name='btnFilter500MB' Content='&gt;500 MB' Style='{StaticResource SecondaryBtn}' Padding='10,4' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                        <Button Name='btnFilter1GB' Content='&gt;1 GB' Style='{StaticResource SecondaryBtn}' Padding='10,4' FontSize='{DynamicResource FontCaption}'/>
                                    </StackPanel>

                                    <ScrollViewer Grid.Row='2' VerticalScrollBarVisibility='Auto'>
                                        <StackPanel Name='pnlLargeFiles'/>
                                    </ScrollViewer>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 2: DUPLICATE FINDER ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,14'>
                                        <StackPanel>
                                            <TextBlock Text='Duplicate Finder' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtDuplicatesSummary' Text='Click Start Scan to find byte-identical duplicates using SHA-256 hashing.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                        <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
                                            <Button Name='btnCleanAllDuplicates' Content='Delete All Duplicate Copies' Style='{StaticResource SecondaryBtn}' Margin='0,0,8,0' Padding='14,8'/>
                                            <Button Name='btnStopDuplicates' Content='Stop' Style='{StaticResource SecondaryBtn}' Padding='14,8' Margin='0,0,8,0' Visibility='Collapsed'/>
                                            <Button Name='btnScanDuplicates' Content='Start Scan' Style='{StaticResource PrimaryBtn}' Padding='18,8'/>
                                        </StackPanel>
                                    </Grid>

                                    <ScrollViewer Grid.Row='1' VerticalScrollBarVisibility='Auto'>
                                        <StackPanel Name='pnlDuplicates'/>
                                    </ScrollViewer>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 3: STARTUP OPTIMIZER ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,14'>
                                        <StackPanel>
                                            <TextBlock Text='Startup Apps' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtStartupSummary' Text='Configure apps that start automatically when you sign in to Windows.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                        <Button Name='btnScanStartup' Content='Refresh List' Style='{StaticResource SecondaryBtn}' HorizontalAlignment='Right' Padding='14,8'/>
                                    </Grid>

                                    <ScrollViewer Grid.Row='1' VerticalScrollBarVisibility='Auto'>
                                        <StackPanel Name='pnlStartupApps'/>
                                    </ScrollViewer>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 4: WINDOWS DEBLOATER ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                        <RowDefinition Height='Auto'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,12'>
                                        <StackPanel>
                                            <TextBlock Text='Windows Debloater' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtDebloatSummary' Text='Remove built-in bloat apps and disable telemetry, ads and tracking.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                        <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                            <Button Name='btnDebloatSafe' Content='Safe Preset' Style='{StaticResource SecondaryBtn}' Padding='12,5' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                            <Button Name='btnDebloatAll' Content='Select All' Style='{StaticResource SecondaryBtn}' Padding='12,5' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                            <Button Name='btnDebloatNone' Content='Clear' Style='{StaticResource SecondaryBtn}' Padding='12,5' FontSize='{DynamicResource FontCaption}'/>
                                        </StackPanel>
                                    </Grid>

                                    <!-- Live progress bar: replaces the log-file view with
                                         real step-by-step progress. -->
                                    <Border Grid.Row='1' Name='debloatProgressPanel' Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='6' Padding='14' Margin='0,0,0,12' Visibility='Collapsed'>
                                        <StackPanel>
                                            <Grid Margin='0,0,0,8'>
                                                <TextBlock Name='txtDebloatProgressLabel' Text='Preparing...' FontSize='{DynamicResource FontBody}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
                                                <TextBlock Name='txtDebloatProgressCount' Text='0 / 0' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushAccent}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                            </Grid>
                                            <ProgressBar Name='debloatProgressBar' Height='10' Value='0' Maximum='100' Foreground='{DynamicResource BrushProgressMint}' Background='{DynamicResource BrushProgressTrack}' BorderThickness='0' Margin='0,0,0,8'/>
                                            <Grid Margin='0,0,0,10'>
                                                <TextBlock Name='txtDebloatProgressDetail' Text='' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
                                                <TextBlock Name='txtDebloatProgressSummary' Text='' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
                                            </Grid>
                                            <ScrollViewer Height='150' VerticalScrollBarVisibility='Auto'>
                                                <StackPanel Name='pnlDebloatProgressItems'/>
                                            </ScrollViewer>
                                        </StackPanel>
                                    </Border>

                                    <!-- Debloat target list -->
                                    <ScrollViewer Name='debloatScrollViewer' Grid.Row='2' VerticalScrollBarVisibility='Auto' Margin='0,0,0,12'>
                                        <StackPanel Name='pnlDebloat'>
                                            <TextBlock Text='Loading debloat catalogue...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                        </StackPanel>
                                    </ScrollViewer>

                                    <!-- Action dock -->
                                    <Border Grid.Row='3' Background='{DynamicResource BrushDock}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' Padding='14,10' CornerRadius='6'>
                                        <Grid>
                                            <StackPanel VerticalAlignment='Center'>
                                                <TextBlock Text='Selected Debloat Targets' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                                <TextBlock Name='txtDebloatSelection' Text='0 selected' FontSize='{DynamicResource FontSubtitle}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}'/>
                                            </StackPanel>
                                            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                                <CheckBox Name='chkDebloatDryRun' Content='Preview only (Dry Run)' IsChecked='True' FontSize='{DynamicResource FontCaption}' Margin='0,0,16,0' VerticalAlignment='Center'/>
                                                <Button Name='btnDebloatRun' Content='Preview Debloat' Style='{StaticResource PrimaryBtn}' Padding='20,9' FontSize='{DynamicResource FontBody}' IsEnabled='False'/>
                                            </StackPanel>
                                        </Grid>
                                    </Border>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 6: APP UNINSTALLER ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='Auto'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,12'>
                                        <StackPanel>
                                            <TextBlock Text='App Uninstaller' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtUninstallSummary' Text='Installed programs read from the Windows uninstall registry.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                        <Button Name='btnUninstallRefresh' Content='Refresh List' Style='{StaticResource SecondaryBtn}' HorizontalAlignment='Right' Padding='14,8'/>
                                    </Grid>

                                    <Grid Grid.Row='1' Margin='0,0,0,10'>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='*'/>
                                            <ColumnDefinition Width='Auto'/>
                                        </Grid.ColumnDefinitions>
                                        <TextBox Name='txtUninstallSearch' Grid.Column='0' Height='26' Margin='0,0,10,0' Background='{DynamicResource BrushCheckboxBg}' Foreground='{DynamicResource BrushTitleText}' BorderBrush='{DynamicResource BrushComboBorder}' BorderThickness='1' Padding='6,3'/>
                                        <ComboBox Name='cmbUninstallSort' Grid.Column='1' Width='170' Height='26'/>
                                    </Grid>

                                    <ScrollViewer Grid.Row='2' VerticalScrollBarVisibility='Auto'>
                                        <StackPanel Name='pnlUninstallList'/>
                                    </ScrollViewer>

                                    <!-- Leftovers are always a separate, explicitly confirmed step. -->
                                    <Border Grid.Row='3' Name='leftoverPanel' Style='{StaticResource InsetPanel}' Padding='12' Margin='0,10,0,0' Visibility='Collapsed'>
                                        <StackPanel>
                                            <TextBlock Name='txtLeftoverSummary' Text='' Style='{StaticResource SectionTitle}' Margin='0,0,0,6'/>
                                            <ScrollViewer Height='110' VerticalScrollBarVisibility='Auto'>
                                                <StackPanel Name='pnlLeftovers'/>
                                            </ScrollViewer>
                                        </StackPanel>
                                    </Border>

                                    <Border Grid.Row='4' Style='{StaticResource ActionDock}' Margin='0,10,0,0'>
                                        <Grid>
                                            <StackPanel VerticalAlignment='Center'>
                                                <TextBlock Text='Selected Programs' Style='{StaticResource FieldLabel}'/>
                                                <TextBlock Name='txtUninstallSelection' Text='0 selected' FontSize='{DynamicResource FontSubtitle}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}'/>
                                            </StackPanel>
                                            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                                <Button Name='btnScanLeftovers' Content='Scan Leftovers' Style='{StaticResource SecondaryBtn}' Padding='14,8' Margin='0,0,8,0'/>
                                                <Button Name='btnRemoveLeftovers' Content='Remove Listed Leftovers' Style='{StaticResource SecondaryBtn}' Padding='14,8' Margin='0,0,8,0' IsEnabled='False'/>
                                                <Button Name='btnUninstallRun' Content='Uninstall Selected' Style='{StaticResource PrimaryBtn}' Padding='18,8' FontSize='{DynamicResource FontCaption}' IsEnabled='False'/>
                                            </StackPanel>
                                        </Grid>
                                    </Border>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 8: CLEANUP HISTORY ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,12'>
                                        <StackPanel>
                                            <TextBlock Text='Cleanup History' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Name='txtHistoryTotals' Text='Every operation writes an auditable manifest.' Style='{StaticResource PageDescription}'/>
                                        </StackPanel>
                                        <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                            <Button Name='btnHistoryRefresh' Content='Refresh' Style='{StaticResource SecondaryBtn}' Padding='12,6' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                            <Button Name='btnHistoryExport' Content='Export CSV' Style='{StaticResource SecondaryBtn}' Padding='12,6' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                            <Button Name='btnHistoryOpenManifest' Content='Open Manifest' Style='{StaticResource SecondaryBtn}' Padding='12,6' FontSize='{DynamicResource FontCaption}' Margin='0,0,6,0'/>
                                            <Button Name='btnHistoryClear' Content='Delete Old Entries' Style='{StaticResource SecondaryBtn}' Padding='12,6' FontSize='{DynamicResource FontCaption}'/>
                                        </StackPanel>
                                    </Grid>

                                    <Grid Grid.Row='1' Margin='0,0,0,10'>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='Auto'/>
                                            <ColumnDefinition Width='Auto'/>
                                            <ColumnDefinition Width='*'/>
                                        </Grid.ColumnDefinitions>
                                        <ComboBox Name='cmbHistoryType' Grid.Column='0' Width='150' Height='26' Margin='0,0,8,0'/>
                                        <ComboBox Name='cmbHistoryRange' Grid.Column='1' Width='150' Height='26'/>
                                    </Grid>

                                    <Grid Grid.Row='2'>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='*'/>
                                            <ColumnDefinition Width='360'/>
                                        </Grid.ColumnDefinitions>
                                        <ScrollViewer Grid.Column='0' VerticalScrollBarVisibility='Auto' Margin='0,0,10,0'>
                                            <StackPanel Name='pnlHistoryList'/>
                                        </ScrollViewer>
                                        <Border Grid.Column='1' Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='6' Padding='12'>
                                            <ScrollViewer VerticalScrollBarVisibility='Auto'>
                                                <StackPanel Name='pnlHistoryDetail'/>
                                            </ScrollViewer>
                                        </Border>
                                    </Grid>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 9: RESTORE & UNDO ================= -->
                        <TabItem>
                            <Border Style='{StaticResource Card}' Padding='18'>
                                <Grid>
                                    <Grid.RowDefinitions>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='Auto'/>
                                        <RowDefinition Height='*'/>
                                    </Grid.RowDefinitions>

                                    <Grid Grid.Row='0' Margin='0,0,0,12'>
                                        <StackPanel>
                                            <TextBlock Text='Restore &amp; Undo' Style='{StaticResource PageTitle}'/>
                                            <TextBlock Text='Create a Windows restore point, revert applied debloat tweaks and restore parked startup entries.' Style='{StaticResource PageDescription}' MaxWidth='620' HorizontalAlignment='Left'/>
                                        </StackPanel>
                                        <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
                                            <Button Name='btnCreateRestorePoint' Content='Create Restore Point' Style='{StaticResource PrimaryBtn}' Padding='16,8' FontSize='{DynamicResource FontCaption}'/>
                                        </StackPanel>
                                    </Grid>

                                    <Border Grid.Row='1' Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='6' Padding='12' Margin='0,0,0,12'>
                                        <StackPanel>
                                            <TextBlock Name='txtRestoreStatus' Text='System Protection status is checked when you create a point.' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' TextWrapping='Wrap' Margin='0,0,0,8'/>
                                            <StackPanel Orientation='Horizontal'>
                                                <Button Name='btnRevertDebloatRun' Content='Revert Last Debloat Run' Style='{StaticResource SecondaryBtn}' Padding='12,6' FontSize='{DynamicResource FontCaption}' Margin='0,0,8,0'/>
                                                <Button Name='btnRestoreStartupAll' Content='Restore All Disabled Startup Apps' Style='{StaticResource SecondaryBtn}' Padding='12,6' FontSize='{DynamicResource FontCaption}'/>
                                            </StackPanel>
                                        </StackPanel>
                                    </Border>

                                    <Grid Grid.Row='2'>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='*'/>
                                            <ColumnDefinition Width='*'/>
                                        </Grid.ColumnDefinitions>
                                        <Border Grid.Column='0' Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='6' Padding='12' Margin='0,0,6,0'>
                                            <Grid>
                                                <Grid.RowDefinitions>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='*'/>
                                                </Grid.RowDefinitions>
                                                <TextBlock Grid.Row='0' Text='Restore Points' FontSize='{DynamicResource FontBody}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,8'/>
                                                <ScrollViewer Grid.Row='1' VerticalScrollBarVisibility='Auto'>
                                                    <StackPanel Name='pnlRestorePoints'/>
                                                </ScrollViewer>
                                            </Grid>
                                        </Border>
                                        <Border Grid.Column='1' Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='8' Padding='12' Margin='6,0,0,0'>
                                            <Grid>
                                                <Grid.RowDefinitions>
                                                    <RowDefinition Height='Auto'/>
                                                    <RowDefinition Height='*'/>
                                                </Grid.RowDefinitions>
                                                <TextBlock Grid.Row='0' Text='Applied Debloat Tweaks' FontSize='{DynamicResource FontBody}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,8'/>
                                                <ScrollViewer Grid.Row='1' VerticalScrollBarVisibility='Auto'>
                                                    <StackPanel Name='pnlAppliedTweaks'/>
                                                </ScrollViewer>
                                            </Grid>
                                        </Border>
                                    </Grid>
                                </Grid>
                            </Border>
                        </TabItem>

                        <!-- ================= TAB 9: SETTINGS & ABOUT (LAST) ================= -->
                        <TabItem>
                            <Grid>
                                <Grid.RowDefinitions>
                                    <RowDefinition Height='Auto'/>
                                    <RowDefinition Height='*'/>
                                </Grid.RowDefinitions>

                                <Grid Grid.Row='0' Margin='0,0,0,14'>
                                    <StackPanel>
                                        <TextBlock Text='Settings &amp; About' Style='{StaticResource PageTitle}'/>
                                        <TextBlock Text='Scheduled maintenance, appearance, safety guarantees and build information.' Style='{StaticResource PageDescription}'/>
                                    </StackPanel>
                                </Grid>

                                <Grid Grid.Row='1'>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width='*'/>
                                    <ColumnDefinition Width='*'/>
                                </Grid.ColumnDefinitions>

                                <!-- Left Card: Maintenance Automation -->
                                <Border Grid.Column='0' Style='{StaticResource Card}' Padding='20' Margin='0,0,8,0'>
                                    <StackPanel>
                                        <TextBlock Text='Automated Maintenance' Style='{StaticResource SectionTitle}' Margin='0,0,0,6'/>
                                        <TextBlock Text='Schedule silent background cleaning via Windows Task Scheduler. Cleans Recycle Bin, temp files, and caches automatically.' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' TextWrapping='Wrap' Margin='0,0,0,16'/>

                                        <Border Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='8' Padding='14' Margin='0,0,0,16'>
                                            <StackPanel>
                                                <CheckBox Name='chkAutoClean' Content='Run weekly auto-clean (Sundays at 12:00 PM)' Margin='0,0,0,8'/>
                                                <TextBlock Name='txtScheduleStatus' Text='Status: Checking schedule...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}'/>
                                            </StackPanel>
                                        </Border>

                                        <TextBlock Text='Quick Actions' FontSize='{DynamicResource FontBody}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,10'/>
                                        <Button Name='btnCreateShortcut' Content='Create Desktop Shortcut' Style='{StaticResource SecondaryBtn}' Padding='14,8' Margin='0,0,0,8' HorizontalAlignment='Stretch'/>
                                        <Button Name='btnTestSilentClean' Content='Run Silent Clean Now (Test Run)' Style='{StaticResource SecondaryBtn}' Padding='14,8' HorizontalAlignment='Stretch'/>

                                        <TextBlock Text='Appearance &amp; Preferences' FontSize='{DynamicResource FontBody}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,18,0,10'/>

                                        <Border Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='8' Padding='14'>
                                            <StackPanel>
                                                <Grid Margin='0,0,0,8'>
                                                    <TextBlock Text='Theme' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center'/>
                                                    <ComboBox Name='cmbTheme' Width='150' Height='24' HorizontalAlignment='Right'/>
                                                </Grid>
                                                <Grid Margin='0,0,0,10'>
                                                    <TextBlock Text='Accent colour' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center'/>
                                                    <ComboBox Name='cmbAccent' Width='150' Height='24' HorizontalAlignment='Right'/>
                                                </Grid>
                                                <CheckBox Name='chkDefaultDryRun' Content='Start with Dry Run (preview) enabled' FontSize='{DynamicResource FontCaption}' Margin='0,0,0,6'/>
                                                <CheckBox Name='chkRestorePoint' Content='Create a restore point before a live cleanup' FontSize='{DynamicResource FontCaption}' Margin='0,0,0,10'/>
                                                <Grid Margin='0,0,0,8'>
                                                    <TextBlock Text='History retention (days)' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' VerticalAlignment='Center'/>
                                                    <TextBox Name='txtRetentionDays' Width='90' HorizontalAlignment='Right' Background='{DynamicResource BrushCheckboxBg}' Foreground='{DynamicResource BrushTitleText}' BorderBrush='{DynamicResource BrushComboBorder}' BorderThickness='1' Padding='6,3'/>
                                                </Grid>
                                                <TextBlock Name='txtSettingsStatus' Text='' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextMuted}' TextWrapping='Wrap'/>
                                            </StackPanel>
                                        </Border>
                                    </StackPanel>
                                </Border>

                                <!-- Right Card: About & Hardware Telemetry -->
                                <Border Grid.Column='1' Style='{StaticResource Card}' Padding='20' Margin='8,0,0,0'>
                                    <StackPanel>
                                        <TextBlock Text='System Specifications' FontSize='{DynamicResource FontSubtitle}' FontWeight='SemiBold' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,6'/>
                                        <TextBlock Name='txtEditionLabel' Text='OmniClean Standalone Edition' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' Margin='0,0,0,14'/>

                                        <Border Background='{DynamicResource BrushInnerPanel}' BorderBrush='{DynamicResource BrushCardBorder}' BorderThickness='1' CornerRadius='8' Padding='14' Margin='0,0,0,16'>
                                            <StackPanel>
                                                <TextBlock Name='txtSysSpecOs' Text='OS: Windows' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTitleText}' Margin='0,0,0,4'/>
                                                <TextBlock Name='txtSysSpecCpu' Text='CPU: Detecting...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' Margin='0,0,0,4'/>
                                                <TextBlock Name='txtSysSpecRam' Text='RAM: Detecting...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}' Margin='0,0,0,4'/>
                                                <TextBlock Name='txtSysSpecGpu' Text='GPU: Detecting...' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushTextSecondary}'/>
                                            </StackPanel>
                                        </Border>

                                        <TextBlock Text='Safety Guarantees' Style='{StaticResource SectionTitle}' Margin='0,0,0,8'/>
                                        <TextBlock Text='• Never touches browser passwords, cookies, or active sessions.' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushSuccess}' Margin='0,0,0,4'/>
                                        <TextBlock Text='• Leaves personal documents and project files untouched.' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushSuccess}' Margin='0,0,0,4'/>
                                        <TextBlock Text='• Zero background resident processes when closed.' FontSize='{DynamicResource FontCaption}' Foreground='{DynamicResource BrushSuccess}' Margin='0,0,0,16'/>

                                        <Grid>
                                            <Grid.ColumnDefinitions>
                                                <ColumnDefinition Width='*'/>
                                                <ColumnDefinition Width='*'/>
                                            </Grid.ColumnDefinitions>
                                            <Button Name='btnCheckUpdates' Grid.Column='0' Content='Check for Updates' Style='{StaticResource SecondaryBtn}' Padding='10,8' Margin='0,0,4,0'/>
                                            <Button Name='btnOpenGitHub' Grid.Column='1' Content='GitHub Repository' Style='{StaticResource SecondaryBtn}' Padding='10,8' Margin='4,0,0,0'/>
                                        </Grid>
                                    </StackPanel>
                                </Border>
                                </Grid>
                            </Grid>
                        </TabItem>
                    </TabControl>
                    </Grid>
                </Border>
            </Grid>
        </Grid>
    </Border>
</Window>";

                if (args != null && Array.IndexOf(args, "--validate-xaml") >= 0) {
                    try {
                        XamlReader.Parse(xaml);
                        File.WriteAllText("xaml-validation.log", "OK: embedded XAML parsed successfully.\r\n");
                        Environment.Exit(0);
                    } catch (Exception vx) {
                        File.WriteAllText("xaml-validation.log", "XAML VALIDATION FAILED:\r\n" + vx.ToString());
                        Environment.Exit(1);
                    }
                }

                // Verifies that the shared cleanup taxonomy is embedded and
                // parses. CI runs this so a broken targets.json can never
                // ship inside the executable.
                if (args != null && Array.IndexOf(args, "--validate-taxonomy") >= 0) {
                    try {
                        List<CleanupGroup> groups = LoadTaxonomy();
                        int targetCount = 0;
                        foreach (CleanupGroup g in groups) targetCount += g.Targets.Count;
                        if (groups.Count == 0 || targetCount == 0) {
                            File.WriteAllText("taxonomy-validation.log",
                                "TAXONOMY VALIDATION FAILED: no groups were loaded.\r\n");
                            Environment.Exit(1);
                        }
                        File.WriteAllText("taxonomy-validation.log",
                            string.Format("OK: {0} groups, {1} cleanup targets embedded.\r\n", groups.Count, targetCount));
                        Environment.Exit(0);
                    } catch (Exception tx) {
                        File.WriteAllText("taxonomy-validation.log",
                            "TAXONOMY VALIDATION FAILED:\r\n" + tx.ToString());
                        Environment.Exit(1);
                    }
                }

                // Verifies that the shared debloat catalogue is embedded and
                // parses, and that the runtime files the debloater needs are
                // shipped next to the executable. CI runs this so a broken
                // debloat.json - or a missing regfiles\ directory - can never
                // ship inside the executable.
                if (args != null && Array.IndexOf(args, "--validate-debloat") >= 0) {
                    try {
                        string catalogue = LoadDebloatJson();
                        if (string.IsNullOrEmpty(catalogue)) {
                            File.WriteAllText("debloat-validation.log",
                                "DEBLOAT VALIDATION FAILED: the embedded catalogue is empty.\r\n");
                            Environment.Exit(1);
                        }

                        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                        string[] required = {
                            Path.Combine(baseDir, "debloat.ps1"),
                            Path.Combine(baseDir, "regfiles")
                        };
                        foreach (string path in required) {
                            if (!File.Exists(path) && !Directory.Exists(path)) {
                                File.WriteAllText("debloat-validation.log",
                                    "DEBLOAT VALIDATION FAILED: missing runtime file " + path + "\r\n");
                                Environment.Exit(1);
                            }
                        }

                        File.WriteAllText("debloat-validation.log",
                            string.Format("OK: debloat catalogue embedded ({0} bytes), debloat.ps1 and regfiles\\ present.\r\n",
                                catalogue.Length));
                        Environment.Exit(0);
                    } catch (Exception dx) {
                        File.WriteAllText("debloat-validation.log",
                            "DEBLOAT VALIDATION FAILED:\r\n" + dx.ToString());
                        Environment.Exit(1);
                    }
                }

                mainWindow = (Window)XamlReader.Parse(xaml);

                // Native Windows 11 DWM Chrome: Rounded corners, Dark Mode, and Acrylic Glass Backdrop
                mainWindow.Background = Brushes.Transparent;
                IntPtr hwnd = new WindowInteropHelper(mainWindow).EnsureHandle();
                int cornerPref = DWM_WINDOW_CORNER_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
                int useDark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                int backdropType = 3; // DWMSBT_TRANSIENTWINDOW (Windows 11 Acrylic frosted glass)
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
                MARGINS margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);

                // Titlebar and Window Controls
                titleBar = (Border)mainWindow.FindName("titleBar");
                btnMinimize = (Button)mainWindow.FindName("btnMinimize");
                btnMaximize = (Button)mainWindow.FindName("btnMaximize");
                btnClose = (Button)mainWindow.FindName("btnClose");
                txtHeaderUptimePill = (TextBlock)mainWindow.FindName("txtHeaderUptimePill");

                // Show the real version instead of a hard-coded one, so the
                // title bar can never drift away from CURRENT_VERSION.
                var txtTitleVersion = mainWindow.FindName("txtTitleVersion") as TextBlock;
                if (txtTitleVersion != null) txtTitleVersion.Text = CURRENT_VERSION;

                var txtEditionLabel = mainWindow.FindName("txtEditionLabel") as TextBlock;
                if (txtEditionLabel != null) txtEditionLabel.Text = "OmniClean " + CURRENT_VERSION + " Standalone Edition";

                titleBar.MouseLeftButtonDown += (s, e) => {
                    if (e.ClickCount == 2) {
                        mainWindow.WindowState = (mainWindow.WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
                    } else if (e.ButtonState == MouseButtonState.Pressed) {
                        mainWindow.DragMove();
                    }
                };
                btnMinimize.Click += (s, e) => mainWindow.WindowState = WindowState.Minimized;
                btnMaximize.Click += (s, e) => mainWindow.WindowState = (mainWindow.WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
                btnClose.Click += (s, e) => mainWindow.Close();

                // Navigation rows are generated from one table in
                // OmniClean.Keyboard.cs. The builder assigns the nav fields
                // and wires each Click, so nothing is looked up by name.
                BuildNavigation();

                mainTabControl = (TabControl)mainWindow.FindName("mainTabControl");


                // The progress strip, the theme layer and the settings store
                // all resolve their controls by name, so they must be wired
                // before any operation can start.
                InitProgressHub();
                InitKeyboard();
                InitAccessibility();
                InitSettingsUi();
                InitDashboardUi();
                InitHistoryUi();
                InitRestoreUi();
                InitUninstallUi();

                // Windows Debloater
                pnlDebloat = (StackPanel)mainWindow.FindName("pnlDebloat");
                debloatScrollViewer = (ScrollViewer)mainWindow.FindName("debloatScrollViewer");
                pnlDebloatProgressItems = (StackPanel)mainWindow.FindName("pnlDebloatProgressItems");
                debloatProgressPanel = (Border)mainWindow.FindName("debloatProgressPanel");
                debloatProgressBar = (ProgressBar)mainWindow.FindName("debloatProgressBar");
                txtDebloatProgressLabel = (TextBlock)mainWindow.FindName("txtDebloatProgressLabel");
                txtDebloatProgressCount = (TextBlock)mainWindow.FindName("txtDebloatProgressCount");
                txtDebloatProgressDetail = (TextBlock)mainWindow.FindName("txtDebloatProgressDetail");
                txtDebloatProgressSummary = (TextBlock)mainWindow.FindName("txtDebloatProgressSummary");
                txtDebloatSelection = (TextBlock)mainWindow.FindName("txtDebloatSelection");
                txtDebloatSummary = (TextBlock)mainWindow.FindName("txtDebloatSummary");
                btnDebloatRun = (Button)mainWindow.FindName("btnDebloatRun");
                btnDebloatSafe = (Button)mainWindow.FindName("btnDebloatSafe");
                btnDebloatAll = (Button)mainWindow.FindName("btnDebloatAll");
                btnDebloatNone = (Button)mainWindow.FindName("btnDebloatNone");
                chkDebloatDryRun = (CheckBox)mainWindow.FindName("chkDebloatDryRun");

                if (btnDebloatRun != null) btnDebloatRun.Click += (s, e) => StartDebloatAsync();
                if (btnDebloatSafe != null) btnDebloatSafe.Click += (s, e) => { SelectDebloatSafePreset(); UpdateDebloatSelection(); };
                if (btnDebloatAll != null) btnDebloatAll.Click += (s, e) => { SelectDebloatAll(); UpdateDebloatSelection(); };
                if (btnDebloatNone != null) btnDebloatNone.Click += (s, e) => { SelectDebloatNone(); UpdateDebloatSelection(); };
                if (chkDebloatDryRun != null) chkDebloatDryRun.Checked += (s, e) => UpdateDebloatSelection();
                if (chkDebloatDryRun != null) chkDebloatDryRun.Unchecked += (s, e) => UpdateDebloatSelection();

                // Sidebar Telemetry
                txtSidebarCpu = (TextBlock)mainWindow.FindName("txtSidebarCpu");
                txtSidebarRam = (TextBlock)mainWindow.FindName("txtSidebarRam");
                barSidebarRam = (ProgressBar)mainWindow.FindName("barSidebarRam");
                btnQuickFlushRam = (Button)mainWindow.FindName("btnQuickFlushRam");
                txtSidebarUptime = (TextBlock)mainWindow.FindName("txtSidebarUptime");
                btnQuickFlushRam.Click += (s, e) => OptimizeRam();

                // Update Banner
                bannerUpdate = (Border)mainWindow.FindName("bannerUpdate");
                txtUpdateNotice = (TextBlock)mainWindow.FindName("txtUpdateNotice");
                btnDownloadUpdate = (Button)mainWindow.FindName("btnDownloadUpdate");
                btnDownloadUpdate.Click += (s, e) => {
                    try { Process.Start(REPO_URL + "/releases"); } catch { }
                };

                // Tab 1 Bindings
                cmbDrive = (ComboBox)mainWindow.FindName("cmbDrive");
                diskProgress = (ProgressBar)mainWindow.FindName("diskProgress");
                txtDiskPercent = (TextBlock)mainWindow.FindName("txtDiskPercent");
                txtDiskRatio = (TextBlock)mainWindow.FindName("txtDiskRatio");
                txtStatFree = (TextBlock)mainWindow.FindName("txtStatFree");
                txtStatUsed = (TextBlock)mainWindow.FindName("txtStatUsed");
                txtStatTotal = (TextBlock)mainWindow.FindName("txtStatTotal");
                txtSelectedSize = (TextBlock)mainWindow.FindName("txtSelectedSize");
                btnClean = (Button)mainWindow.FindName("btnClean");
                btnRescan = (Button)mainWindow.FindName("btnRescan");
                btnOptimizeRam = (Button)mainWindow.FindName("btnOptimizeRam");
                btnSelectAll = (Button)mainWindow.FindName("btnSelectAll");
                btnSelectSafe = (Button)mainWindow.FindName("btnSelectSafe");
                btnClearAll = (Button)mainWindow.FindName("btnClearAll");
                chkDryRun = (CheckBox)mainWindow.FindName("chkDryRun");
                cleanProgressPanel = (Border)mainWindow.FindName("cleanProgressPanel");
                cleanProgressBar = (ProgressBar)mainWindow.FindName("cleanProgressBar");
                txtCleanProgressLabel = (TextBlock)mainWindow.FindName("txtCleanProgressLabel");
                txtCleanProgressCount = (TextBlock)mainWindow.FindName("txtCleanProgressCount");
                txtCleanProgressDetail = (TextBlock)mainWindow.FindName("txtCleanProgressDetail");
                txtCleanProgressSummary = (TextBlock)mainWindow.FindName("txtCleanProgressSummary");
                pnlCleanProgressItems = (StackPanel)mainWindow.FindName("pnlCleanProgressItems");
                pnlCategories = (StackPanel)mainWindow.FindName("pnlCategories");
                bannerSuccess = (Border)mainWindow.FindName("bannerSuccess");
                txtSuccessMsg = (TextBlock)mainWindow.FindName("txtSuccessMsg");

                cmbDrive.SelectionChanged += (s, e) => {
                    if (cmbDrive.SelectedItem != null) {
                        string sel = cmbDrive.SelectedItem.ToString();
                        if (sel.Length > 0) {
                            selectedDriveLetter = sel.Substring(0, 1).ToUpper();
                            UpdateDiskMetrics();
                            RunScanAsync();
                        }
                    }
                };
                btnRescan.Click += (s, e) => RunScanAsync();
                btnOptimizeRam.Click += (s, e) => OptimizeRam();
                btnSelectAll.Click += (s, e) => SetAllCheckboxes(true);
                btnSelectSafe.Click += (s, e) => SetSafeCheckboxes();
                btnClearAll.Click += (s, e) => SetAllCheckboxes(false);
                btnClean.Click += (s, e) => StartCleanAsync();

                // Tab 2 Bindings
                btnScanLargeFiles = (Button)mainWindow.FindName("btnScanLargeFiles");
                btnFilterAll100 = (Button)mainWindow.FindName("btnFilterAll100");
                btnFilter500MB = (Button)mainWindow.FindName("btnFilter500MB");
                btnFilter1GB = (Button)mainWindow.FindName("btnFilter1GB");
                pnlLargeFiles = (StackPanel)mainWindow.FindName("pnlLargeFiles");
                txtLargeFilesSummary = (TextBlock)mainWindow.FindName("txtLargeFilesSummary");
                btnStopLargeFiles = (Button)mainWindow.FindName("btnStopLargeFiles");

                btnScanLargeFiles.Click += (s, e) => ScanLargeFilesAsync();
                btnStopLargeFiles.Click += (s, e) => {
                    if (largeFilesCts != null) largeFilesCts.Cancel();
                    // The global strip's Cancel and this page button now trip
                    // the same hub token, so either one stops the walk.
                    HubCancel();
                    btnStopLargeFiles.IsEnabled = false;
                };
                btnFilterAll100.Click += (s, e) => ApplyLargeFileFilter(100 * 1024 * 1024);
                btnFilter500MB.Click += (s, e) => ApplyLargeFileFilter(500 * 1024 * 1024);
                btnFilter1GB.Click += (s, e) => ApplyLargeFileFilter(1024L * 1024 * 1024);

                // Tab 3 Bindings
                btnScanDuplicates = (Button)mainWindow.FindName("btnScanDuplicates");
                btnCleanAllDuplicates = (Button)mainWindow.FindName("btnCleanAllDuplicates");
                pnlDuplicates = (StackPanel)mainWindow.FindName("pnlDuplicates");
                txtDuplicatesSummary = (TextBlock)mainWindow.FindName("txtDuplicatesSummary");
                btnStopDuplicates = (Button)mainWindow.FindName("btnStopDuplicates");
                btnScanDuplicates.Click += (s, e) => ScanDuplicatesAsync();
                btnStopDuplicates.Click += (s, e) => {
                    if (duplicatesCts != null) duplicatesCts.Cancel();
                    HubCancel();
                    btnStopDuplicates.IsEnabled = false;
                };
                btnCleanAllDuplicates.Click += (s, e) => CleanAllDuplicatesAsync();

                // Tab 4 Bindings
                btnScanStartup = (Button)mainWindow.FindName("btnScanStartup");
                pnlStartupApps = (StackPanel)mainWindow.FindName("pnlStartupApps");
                txtStartupSummary = (TextBlock)mainWindow.FindName("txtStartupSummary");
                btnScanStartup.Click += (s, e) => ScanStartupAppsAsync();

                // Tab 5 Bindings
                chkAutoClean = (CheckBox)mainWindow.FindName("chkAutoClean");
                txtScheduleStatus = (TextBlock)mainWindow.FindName("txtScheduleStatus");
                btnCreateShortcut = (Button)mainWindow.FindName("btnCreateShortcut");
                btnTestSilentClean = (Button)mainWindow.FindName("btnTestSilentClean");
                btnCheckUpdates = (Button)mainWindow.FindName("btnCheckUpdates");
                btnOpenGitHub = (Button)mainWindow.FindName("btnOpenGitHub");
                txtSysSpecOs = (TextBlock)mainWindow.FindName("txtSysSpecOs");
                txtSysSpecCpu = (TextBlock)mainWindow.FindName("txtSysSpecCpu");
                txtSysSpecRam = (TextBlock)mainWindow.FindName("txtSysSpecRam");
                txtSysSpecGpu = (TextBlock)mainWindow.FindName("txtSysSpecGpu");

                chkAutoClean.Click += (s, e) => ToggleScheduler(chkAutoClean.IsChecked == true);
                btnCreateShortcut.Click += (s, e) => CreateDesktopShortcut();
                btnTestSilentClean.Click += (s, e) => {
                    Log("Running silent clean test run...");
                    Task.Run(new Action(() => {
                        PerformSilentCleanup();
                        mainWindow.Dispatcher.Invoke(new Action(() => {
                            Log("Silent clean test finished successfully.");
                            UpdateDiskMetrics();
                            RunScanAsync();
                        }));
                    }));
                };
                btnCheckUpdates.Click += (s, e) => CheckForUpdatesAsync(true);
                btnOpenGitHub.Click += (s, e) => {
                    try { Process.Start(REPO_URL); } catch { }
                };

                // Initialize System Info, Drives, Categories
                LoadSettings();
                ApplyTheme();
                PruneHistory();
                SwitchTab(appSettings.StartupPage >= 0 && appSettings.StartupPage <= TAB_SETTINGS
                    ? appSettings.StartupPage : TAB_DASHBOARD);
                PopulateDrives();
                InitCategoryDefinitions();
                DetectSystemHardware();
                CheckScheduledTask();
                CheckForUpdatesAsync(false);
                StartUptimeTimer();

                Log("OmniClean " + CURRENT_VERSION + " initialized.");
                Log(string.Format("Host OS: {0} ({1}-bit)", Environment.OSVersion, Environment.Is64BitOperatingSystem ? "64" : "32"));
                Log("Select cleanable targets and click 'Clean Selected Storage'.");

                UpdateDiskMetrics();
                RunScanAsync();
                UpdateFooter();

                app.Run(mainWindow);
            } catch (Exception ex) {
                MessageBox.Show("Fatal startup error:\r\n" + ex.ToString(), "OmniClean Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        static void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e) {
            try {
                WriteCrashLog(e.Exception);
                MessageBox.Show("An unexpected error occurred:\r\n" + e.Exception.Message + "\r\n\r\nDetails were written to the crash log.", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Error);
            } catch { }
            e.Handled = true;
        }

        static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e) {
            try {
                Exception ex = e.ExceptionObject as Exception;
                if (ex != null) WriteCrashLog(ex);
            } catch { }
        }

        static void WriteCrashLog(Exception ex) {
            try {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniClean", "logs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"),
                    "OmniClean " + CURRENT_VERSION + " crash\r\nTime: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n\r\n" + ex.ToString());
            } catch { }
        }

        static bool IsNewerVersion(string latestTag, string currentVersion) {
            string[] partsLatest = (latestTag ?? "").Trim().TrimStart('v', 'V').Split('.');
            string[] partsCurrent = (currentVersion ?? "").Trim().TrimStart('v', 'V').Split('.');
            for (int i = 0; i < 3; i++) {
                int lv = 0, cv = 0;
                int.TryParse(partsLatest.Length > i ? partsLatest[i] : "0", out lv);
                int.TryParse(partsCurrent.Length > i ? partsCurrent[i] : "0", out cv);
                if (lv != cv) return lv > cv;
            }
            return false;
        }

        static void BeginCleanManifest(bool isDryRun) {
            cleanDeletedCount = 0;
            cleanFailedCount = 0;
            cleanFreedMB = 0;
            try {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniClean", "logs");
                Directory.CreateDirectory(dir);
                lastCleanLogPath = Path.Combine(dir, "clean-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + (isDryRun ? "-preview" : "") + ".log");
                cleanManifest = new StreamWriter(lastCleanLogPath, false, Encoding.UTF8);
                cleanManifest.WriteLine("# OmniClean " + CURRENT_VERSION + " cleanup manifest");
                cleanManifest.WriteLine("# Mode: " + (isDryRun ? "PREVIEW (nothing deleted)" : "LIVE CLEAN"));
                cleanManifest.WriteLine("# Started: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                cleanManifest.Flush();
            } catch { cleanManifest = null; }
        }

        static void Manifest(string line) {
            try {
                if (cleanManifest != null) {
                    cleanManifest.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + line);
                    cleanManifest.Flush();
                }
            } catch { }
        }

        static void EndCleanManifest(string summaryLine) {
            try {
                if (cleanManifest != null) {
                    if (summaryLine != null) cleanManifest.WriteLine("# " + summaryLine);
                    cleanManifest.WriteLine("# Finished: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    cleanManifest.Dispose();
                }
            } catch { }
            cleanManifest = null;
        }

        static void SwitchTab(int index) {
            if (mainTabControl == null) return;
            mainTabControl.SelectedIndex = index;
            AnnouncePage(index);

            SetNavState(btnNavDashboard, barNavDashboard, index == TAB_DASHBOARD);
            SetNavState(btnNavCleaner, barNavCleaner, index == TAB_CLEANER);
            SetNavState(btnNavLargeFiles, barNavLargeFiles, index == TAB_LARGE_FILES);
            SetNavState(btnNavDuplicates, barNavDuplicates, index == TAB_DUPLICATES);
            SetNavState(btnNavStartup, barNavStartup, index == TAB_STARTUP);
            SetNavState(btnNavDebloat, barNavDebloat, index == TAB_DEBLOAT);
            SetNavState(btnNavSettings, barNavSettings, index == TAB_SETTINGS);
            SetNavState(btnNavUninstall, barNavUninstall, index == TAB_UNINSTALL);
            SetNavState(btnNavHistory, barNavHistory, index == TAB_HISTORY);
            SetNavState(btnNavRestore, barNavRestore, index == TAB_RESTORE);

            // Large Files and Duplicate Finder wait for the user to click Start Scan.
            if (index == TAB_STARTUP && startupApps.Count == 0) {
                ScanStartupAppsAsync();
            } else if (index == TAB_DEBLOAT && !debloatCatalogueLoaded) {
                LoadDebloatCatalogueAsync();
            } else if (index == TAB_DASHBOARD) {
                RefreshDashboard();
            } else if (index == TAB_HISTORY) {
                RefreshHistoryView();
            } else if (index == TAB_RESTORE) {
                RefreshRestoreView();
            } else if (index == TAB_UNINSTALL && installedApps.Count == 0) {
                ScanInstalledAppsAsync();
            }
        }

        static void SetNavState(Button btn, Border bar, bool isActive) {
            if (btn == null || bar == null) return;
            bar.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
            if (isActive) {
                btn.SetResourceReference(Button.BackgroundProperty, "BrushNavActive");
                btn.SetResourceReference(Button.BorderBrushProperty, "BrushCardBorder");
                btn.SetResourceReference(Button.ForegroundProperty, "BrushTitleText");
            } else {
                btn.Background = Brushes.Transparent;
                btn.BorderBrush = Brushes.Transparent;
                btn.SetResourceReference(Button.ForegroundProperty, "BrushTextSecondary");
            }
            bar.SetResourceReference(Border.BackgroundProperty, "BrushAccent");
            btn.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // The card brushes live in OmniClean.Theme.cs so code-built cards
        // follow the active theme exactly like the XAML ones do.

        static void StartUptimeTimer() {
            var timer = new System.Windows.Threading.DispatcherTimer();
            timer.Interval = TimeSpan.FromSeconds(5);
            timer.Tick += (s, e) => {
                try {
                    TimeSpan uptime = TimeSpan.FromMilliseconds(Environment.TickCount);
                    string upStr = string.Format("Uptime: {0}d {1}h {2}m", uptime.Days, uptime.Hours, uptime.Minutes);
                    string upShort = string.Format("{0}d {1}h {2}m", uptime.Days, uptime.Hours, uptime.Minutes);
                    txtSidebarUptime.Text = upStr;
                    RefreshRamMetrics();
                    if (txtHeaderUptimePill != null) {
                        txtHeaderUptimePill.Text = string.Format("CPU {0}%  ·  RAM {1}%  ·  Up {2}", latestCpuPct, latestRamPct, upShort);
                    }
                    if (txtDashUptime != null) txtDashUptime.Text = upShort;
                } catch { }
            };
            timer.Start();
        }

        static void RefreshRamMetrics() {
            try {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem)) {
                    double totalGB = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    double freeGB = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
                    double usedGB = totalGB - freeGB;
                    uint pct = mem.dwMemoryLoad;

                    if (barSidebarRam != null) barSidebarRam.Value = pct;
                    if (txtSidebarRam != null) txtSidebarRam.Text = string.Format("RAM: {0:F1} / {1:F1} GB ({2}%)", usedGB, totalGB, pct);
                }
            } catch { }
        }

        static void Log(string msg) {
            // The console may not exist yet (headless --silent-clean) and the
            // call may already be on the UI thread, where a Dispatcher.Invoke
            // would deadlock.
            if (txtConsole == null || mainWindow == null) return;
            if (mainWindow.Dispatcher.CheckAccess()) {
                AppendLogLine(msg);
                return;
            }
            mainWindow.Dispatcher.Invoke(new Action(() => {
                AppendLogLine(msg);
            }));
        }

        static void AppendLogLine(string msg) {
            if (txtConsole == null) return;
            string time = DateTime.Now.ToString("HH:mm:ss");
            txtConsole.AppendText(string.Format("[{0}] {1}\r\n", time, msg));
            txtConsole.ScrollToEnd();
        }

        static void ExportLog() {
            try {
                var sfd = new SaveFileDialog();
                sfd.FileName = string.Format("OmniClean_Log_{0:yyyyMMdd_HHmmss}.txt", DateTime.Now);
                sfd.Filter = "Text Documents (*.txt)|*.txt|All Files (*.*)|*.*";
                if (sfd.ShowDialog() == true) {
                    File.WriteAllText(sfd.FileName, txtConsole.Text);
                    Log("Activity log exported to " + sfd.FileName);
                }
            } catch (Exception ex) {
                Log("Failed to export log: " + ex.Message);
            }
        }

        static void DetectSystemHardware() {
            Task.Run(new Action(() => {
                string cpu = "Generic CPU";
                string gpu = "Standard Graphics Adapter";
                string ramGB = "16";
                string osName = string.Format("Windows ({0}-bit)", Environment.Is64BitOperatingSystem ? "64" : "32");

                try {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) {
                        if (key != null) {
                            object val = key.GetValue("ProcessorNameString");
                            if (val != null) cpu = val.ToString().Trim();
                        }
                    }
                } catch { }

                try {
                    MEMORYSTATUSEX memStatus = new MEMORYSTATUSEX();
                    if (GlobalMemoryStatusEx(memStatus)) {
                        double total = memStatus.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                        ramGB = string.Format("{0:F1}", total);
                    }
                } catch { }

                try {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000")) {
                        if (key != null) {
                            object val = key.GetValue("DriverDesc");
                            if (val != null) gpu = val.ToString().Trim();
                        }
                    }
                } catch { }

                try {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) {
                        if (key != null) {
                            object prod = key.GetValue("ProductName");
                            object build = key.GetValue("CurrentBuild");
                            if (prod != null) osName = string.Format("{0} (Build {1})", prod, build != null ? build.ToString() : "");
                        }
                    }
                } catch { }

                mainWindow.Dispatcher.Invoke(new Action(() => {
                    txtSidebarCpu.Text = "CPU: " + cpu;
                    RefreshRamMetrics();

                    txtSysSpecOs.Text = "OS: " + osName;
                    txtSysSpecCpu.Text = "Processor: " + cpu;
                    txtSysSpecRam.Text = "Physical Memory: " + ramGB + " GB";
                    txtSysSpecGpu.Text = "Graphics: " + gpu;
                }));
            }));
        }

        static void CheckForUpdatesAsync(bool userInitiated) {
            Task.Run(new Action(() => {
                try {
                    var req = (HttpWebRequest)WebRequest.Create(RELEASES_API);
                    req.UserAgent = "OmniClean";
                    req.Timeout = 5000;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var reader = new StreamReader(resp.GetResponseStream())) {
                        string json = reader.ReadToEnd();
                        var match = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                        if (match.Success) {
                            string latestTag = match.Groups[1].Value.Trim();
                            bool isNew = IsNewerVersion(latestTag, CURRENT_VERSION);

                            mainWindow.Dispatcher.Invoke(new Action(() => {
                                if (isNew) {
                                    bannerUpdate.Visibility = Visibility.Visible;
                                    txtUpdateNotice.Text = string.Format("Update Available: {0} (Current: {1})", latestTag, CURRENT_VERSION);
                                    if (userInitiated) {
                                        MessageBox.Show(mainWindow, string.Format("A new version ({0}) is available on GitHub!\r\nClick 'View Release' to download.", latestTag), "OmniClean Update", MessageBoxButton.OK, MessageBoxImage.Information);
                                    }
                                } else if (userInitiated) {
                                    MessageBox.Show(mainWindow, string.Format("You are running the latest version of OmniClean ({0}).", CURRENT_VERSION), "OmniClean Up to Date", MessageBoxButton.OK, MessageBoxImage.Information);
                                }
                            }));
                        }
                    }
                } catch {
                    if (userInitiated) {
                        mainWindow.Dispatcher.Invoke(new Action(() => {
                            MessageBox.Show(mainWindow, "Unable to check for updates at this time. Please check your internet connection.", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }));
                    }
                }
            }));
        }

        static void OptimizeRam() {
            Task.Run(new Action(() => {
                try {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    EmptyWorkingSet(Process.GetCurrentProcess().Handle);

                    int count = 0;
                    foreach (var proc in Process.GetProcesses()) {
                        try {
                            if (proc.Id != Process.GetCurrentProcess().Id) {
                                EmptyWorkingSet(proc.Handle);
                                count++;
                            }
                        } catch { }
                    }

                    mainWindow.Dispatcher.Invoke(new Action(() => {
                        Log(string.Format("RAM Optimizer: Working sets trimmed across {0} active processes.", count));
                        RefreshRamMetrics();
                    }));
                } catch (Exception ex) {
                    Log("RAM Optimizer error: " + ex.Message);
                }
            }));
        }

        static void PopulateDrives() {
            cmbDrive.Items.Clear();
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            string sysLetter = (sysRoot != null && sysRoot.Length > 0) ? sysRoot.Substring(0, 1).ToUpper() : "C";

            int selectedIndex = 0;
            int idx = 0;
            foreach (var d in DriveInfo.GetDrives()) {
                if (d.IsReady && d.DriveType == DriveType.Fixed) {
                    string letter = d.Name.Substring(0, 1).ToUpper();
                    string label = string.Format("{0}: ({1:F0} GB)", letter, d.TotalSize / (1024.0 * 1024.0 * 1024.0));
                    cmbDrive.Items.Add(label);
                    if (letter == sysLetter) {
                        selectedIndex = idx;
                        selectedDriveLetter = letter;
                    }
                    idx++;
                }
            }

            if (cmbDrive.Items.Count > 0) {
                cmbDrive.SelectedIndex = selectedIndex;
            }
        }

        static void InitCategoryDefinitions() {
            categories.Clear();
            pnlCategories.Children.Clear();

            // The category list comes from the shared taxonomy (targets.json)
            // so the native and web editions always offer the same targets.
            foreach (CleanupGroup group in LoadTaxonomy()) {
                foreach (CleanupTarget target in group.Targets) {
                    AddCategory(target.Id, target.Name, target.Desc, group.Id, IconColorForGroup(group.Id), target.Tier, target.OptIn);
                }
            }
        }

        // Each taxonomy group gets a distinct accent colour so the list is
        // readable at a glance.
        static string IconColorForGroup(string groupId) {
            switch (groupId) {
                case "system": return "#60CDFF";
                case "graphics": return "#6CCB5F";
                case "browsers": return "#C084FC";
                case "apps": return "#FCE100";
                case "dev": return "#FF99A4";
                case "media": return "#FDBA74";
                default: return "#60CDFF";
            }
        }

        // Vector icon for a taxonomy group. The group id doubles as the icon
        // name, so targets.json no longer has to carry an emoji.
        static string IconForGroup(string groupId) {
            return Icons.Has(groupId) ? groupId : "folder";
        }

        static void AddCategory(string id, string name, string desc, string groupId, string iconBgHex, string tier, bool optIn) {
            Border card = new Border();
            card.SetResourceReference(Border.BackgroundProperty, "BrushCard");
            card.SetResourceReference(Border.BorderBrushProperty, "BrushCardBorder");
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(14, 10, 14, 10);
            card.Margin = new Thickness(0, 0, 0, 6);
            card.CornerRadius = new CornerRadius(10);
            card.Cursor = Cursors.Hand;

            card.MouseEnter += (s, e) => {
                card.SetResourceReference(Border.BackgroundProperty, "BrushNavHover");
                card.SetResourceReference(Border.BorderBrushProperty, "BrushButtonBorder");
            };
            card.MouseLeave += (s, e) => {
                card.SetResourceReference(Border.BackgroundProperty, "BrushCard");
                card.SetResourceReference(Border.BorderBrushProperty, "BrushCardBorder");
            };

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition() { Width = GridLength.Auto });

            CheckBox chk = new CheckBox();
            chk.IsChecked = !optIn;
            chk.VerticalAlignment = VerticalAlignment.Center;
            chk.Margin = new Thickness(0, 0, 12, 0);
            chk.Checked += (s, e) => UpdateSelectedSize();
            chk.Unchecked += (s, e) => UpdateSelectedSize();
            Grid.SetColumn(chk, 0);
            grid.Children.Add(chk);

            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(0, 0, 10, 0);

            Grid titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border iconChip = new Border();
            iconChip.Width = 26;
            iconChip.Height = 26;
            iconChip.CornerRadius = new CornerRadius(6);
            iconChip.Margin = new Thickness(0, 0, 10, 0);
            iconChip.VerticalAlignment = VerticalAlignment.Center;
            iconChip.SetResourceReference(Border.BackgroundProperty, "BrushInnerPanel");
            iconChip.SetResourceReference(Border.BorderBrushProperty, "BrushCardBorder");
            iconChip.BorderThickness = new Thickness(1);

            System.Windows.Shapes.Path iconGlyph = Icons.Create(IconForGroup(groupId), ThemeBrush("BrushTextSecondary"));
            iconGlyph.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "BrushTextSecondary");
            iconGlyph.Width = 14;
            iconGlyph.Height = 14;
            iconChip.Child = iconGlyph;
            Grid.SetColumn(iconChip, 0);
            titleRow.Children.Add(iconChip);

            TextBlock title = new TextBlock();
            title.Text = name;
            title.FontWeight = FontWeights.SemiBold;
            title.FontSize = Tokens.FontBody;
            title.SetResourceReference(TextBlock.ForegroundProperty, "BrushTitleText");
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.ToolTip = name;
            Grid.SetColumn(title, 1);
            titleRow.Children.Add(title);

            string tierCode = string.IsNullOrEmpty(tier) ? (optIn ? "C" : "B") : tier;
            string tierText = tierCode == "A" ? "Safe" : (tierCode == "C" ? "Review" : "Cache");
            string tierBrushKey = tierCode == "A" ? "BrushSuccess" : (tierCode == "C" ? "BrushWarning" : "BrushTextSecondary");
            string tierBgKey = tierCode == "A" ? "BrushSuccessBg" : (tierCode == "C" ? "BrushWarningBg" : "BrushInnerPanel");

            Border tierBadge = new Border();
            tierBadge.SetResourceReference(Border.BackgroundProperty, tierBgKey);
            tierBadge.CornerRadius = new CornerRadius(4);
            tierBadge.Padding = new Thickness(6, 1, 6, 1);
            tierBadge.Margin = new Thickness(8, 0, 0, 0);
            tierBadge.VerticalAlignment = VerticalAlignment.Center;
            TextBlock txtTier = new TextBlock();
            txtTier.Text = tierText;
            txtTier.FontSize = Tokens.FontCaption;
            txtTier.FontWeight = FontWeights.SemiBold;
            txtTier.SetResourceReference(TextBlock.ForegroundProperty, tierBrushKey);
            tierBadge.Child = txtTier;
            Grid.SetColumn(tierBadge, 2);
            titleRow.Children.Add(tierBadge);

            TextBlock txtDesc = new TextBlock();
            txtDesc.Text = desc;
            txtDesc.FontSize = Tokens.FontCaption;
            txtDesc.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
            txtDesc.Margin = new Thickness(0, 2, 12, 0);
            txtDesc.TextTrimming = TextTrimming.CharacterEllipsis;
            txtDesc.ToolTip = desc;

            sp.Children.Add(titleRow);
            sp.Children.Add(txtDesc);
            Grid.SetColumn(sp, 1);
            grid.Children.Add(sp);

            Border badge = new Border();
            badge.SetResourceReference(Border.BackgroundProperty, "BrushInnerPanel");
            badge.SetResourceReference(Border.BorderBrushProperty, "BrushCardBorder");
            badge.BorderThickness = new Thickness(1);
            badge.Padding = new Thickness(10, 3, 10, 3);
            badge.CornerRadius = new CornerRadius(5);
            badge.VerticalAlignment = VerticalAlignment.Center;

            TextBlock txtBadge = new TextBlock();
            txtBadge.Text = "Scanning...";
            txtBadge.FontSize = Tokens.FontCaption;
            txtBadge.FontWeight = FontWeights.SemiBold;
            txtBadge.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextSecondary");
            badge.Child = txtBadge;

            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);

            card.Child = grid;
            pnlCategories.Children.Add(card);

            categories.Add(new CategoryItem {
                Id = id,
                Name = name,
                Description = desc,
                IconText = groupId,
                IconBgHex = iconBgHex,
                SizeMB = 0,
                IsInstalled = true,
                CheckBoxRef = chk,
                BadgeRef = txtBadge,
                CardRef = card
            });
        }

        static void SetAllCheckboxes(bool isChecked) {
            foreach (var c in categories) {
                if (c.IsInstalled) {
                    c.CheckBoxRef.IsChecked = isChecked;
                }
            }
            UpdateSelectedSize();
        }

        static void SetSafeCheckboxes() {
            foreach (var c in categories) {
                if (c.IsInstalled) {
                    c.CheckBoxRef.IsChecked = (c.Id != "empty_folders");
                }
            }
            UpdateSelectedSize();
        }

        static void UpdateSelectedSize() {
            double totalMB = 0;
            int count = 0;
            foreach (var c in categories) {
                if (c.CheckBoxRef.IsChecked == true && c.IsInstalled) {
                    totalMB += c.SizeMB;
                    count++;
                }
            }

            if (totalMB > 1024) {
                txtSelectedSize.Text = string.Format("{0:F2} GB", totalMB / 1024.0);
            } else {
                txtSelectedSize.Text = string.Format("{0:F1} MB", totalMB);
            }

            btnClean.IsEnabled = (count > 0) && !isScanning && !isCleaning;
        }

        static void UpdateDiskMetrics() {
            try {
                DriveInfo drive = new DriveInfo(selectedDriveLetter);
                if (!drive.IsReady) return;

                double totalGB = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGB = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double usedGB = totalGB - freeGB;

                // A zero-byte or unreadable volume would divide by zero and
                // produce NaN/Infinity in the UI.
                if (totalGB <= 0) return;
                double pctFree = (freeGB / totalGB) * 100.0;

                txtDiskPercent.Text = string.Format("{0:F1}% Free", pctFree);
                txtDiskRatio.Text = string.Format("{0:F1} GB Free / {1:F1} GB Total", freeGB, totalGB);
                txtStatFree.Text = string.Format("{0:F1} GB", freeGB);
                txtStatUsed.Text = string.Format("{0:F1} GB", usedGB);
                txtStatTotal.Text = string.Format("{0:F1} GB", totalGB);

                double usedPct = (usedGB / totalGB) * 100.0;
                diskProgress.Value = usedPct < 0 ? 0 : (usedPct > 100 ? 100 : usedPct);
            } catch { }
        }

        // Runs a schtasks query and reports whether the named task exists.
        static bool ScheduledTaskExists(string taskName) {
            try {
                Process p = new Process();
                p.StartInfo.FileName = "schtasks.exe";
                p.StartInfo.Arguments = "/query /tn \"" + taskName + "\"";
                p.StartInfo.CreateNoWindow = true;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.Start();
                p.WaitForExit();
                return p.ExitCode == 0;
            } catch { return false; }
        }

        static void CheckScheduledTask() {
            Task.Run(new Action(() => {
                // Both editions schedule a weekly maintenance job under their
                // own task name - either one means "a schedule is active".
                bool hasTask = ScheduledTaskExists(TASK_NAME) || ScheduledTaskExists(WEB_TASK_NAME);

                mainWindow.Dispatcher.Invoke(new Action(() => {
                    chkAutoClean.IsChecked = hasTask;
                    txtScheduleStatus.Text = hasTask ? "Status: Active (Every Sunday at 12:00 PM)" : "Status: Disabled";
                    txtScheduleStatus.Foreground = hasTask ? ThemeBrush("BrushSuccess") : ThemeBrush("BrushTextMuted");
                }));
            }));
        }

        static void ToggleScheduler(bool enable) {
            Task.Run(new Action(() => {
                try {
                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    Process p = new Process();
                    p.StartInfo.FileName = "schtasks.exe";
                    if (enable) {
                        string taskCmd = "\"" + exePath + "\" --silent-clean";
                        p.StartInfo.Arguments = string.Format("/create /tn \"{0}\" /tr \"{1}\" /sc weekly /d SUN /st 12:00 /f", TASK_NAME, taskCmd);
                    } else {
                        p.StartInfo.Arguments = string.Format("/delete /tn \"{0}\" /f", TASK_NAME);
                    }
                    p.StartInfo.CreateNoWindow = true;
                    p.StartInfo.UseShellExecute = false;
                    p.StartInfo.RedirectStandardOutput = true;
                    p.StartInfo.RedirectStandardError = true;
                    p.Start();
                    p.WaitForExit();

                    if (p.ExitCode != 0) {
                        // schtasks failed (no permission, task missing, ...).
                        // Report it instead of claiming success.
                        mainWindow.Dispatcher.Invoke(new Action(() => {
                            Log((enable ? "Failed to schedule" : "Failed to remove") + " the auto-clean task (schtasks exit code " + p.ExitCode + ").");
                        }));
                        return;
                    }

                    mainWindow.Dispatcher.Invoke(new Action(() => {
                        txtScheduleStatus.Text = enable ? "Status: Active (Every Sunday at 12:00 PM)" : "Status: Disabled";
                        txtScheduleStatus.Foreground = enable ? ThemeBrush("BrushSuccess") : ThemeBrush("BrushTextMuted");
                        Log(enable ? "Scheduled weekly auto-clean in Windows Task Scheduler." : "Removed auto-clean scheduled task.");
                    }));
                } catch (Exception ex) {
                    Log("Scheduler error: " + ex.Message);
                }
            }));
        }

        static void CreateDesktopShortcut() {
            try {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(shellType);
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string shortcutPath = Path.Combine(desktop, "OmniClean.lnk");
                string exePath = Process.GetCurrentProcess().MainModule.FileName;

                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = exePath;
                shortcut.WorkingDirectory = Path.GetDirectoryName(exePath);
                shortcut.Description = "OmniClean - Universal Windows Optimizer";
                shortcut.IconLocation = exePath + ",0";
                shortcut.Save();
                Log("Desktop shortcut created.");
                MessageBox.Show(mainWindow, "Desktop shortcut successfully created!", "OmniClean", MessageBoxButton.OK, MessageBoxImage.Information);
            } catch (Exception ex) {
                Log("Shortcut error: " + ex.Message);
            }
        }

        static void PerformSilentCleanup() {
            try {
                BeginCleanManifest(false);
                SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                Manifest("[RECYCLE-BIN] emptied by scheduled silent clean");
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                CleanFolder(Path.GetTempPath(), false);
                CleanFolder(Path.Combine(winDir, "Temp"), false);
                CleanBrowserCaches(false);
                CleanFolder(Path.Combine(winDir, @"SoftwareDistribution\Download"), false);

                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                CleanFolder(Path.Combine(localApp, "CrashDumps"), false);
                CleanFolder(Path.Combine(progData, @"Microsoft\Windows\WER\ReportQueue"), false);

                CleanFolder(Path.Combine(localApp, "npm-cache"), false);
                CleanFolder(Path.Combine(localApp, @"pip\cache"), false);

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                CleanFolder(Path.Combine(appData, @"discord\Cache"), false);

                string vscPath = Path.Combine(appData, "Code");
                if (Directory.Exists(vscPath)) {
                    CleanFolder(Path.Combine(vscPath, "CachedExtensionVSIXs"), false);
                    CleanFolder(Path.Combine(vscPath, @"Crashpad\reports"), false);
                }
            } catch (Exception ex) {
                Manifest("[ERROR] silent clean aborted -- " + ex.Message);
            } finally {
                EndCleanManifest("Scheduled silent clean finished: " + cleanDeletedCount + " items removed, " + cleanFailedCount + " failures.");
            }
        }
    }
}