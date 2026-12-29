using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;
using ScreenSnap.Windows;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class WindowSmokeTests
{
    private static readonly object StaLock = new();
    private static System.Windows.Threading.Dispatcher? _staDispatcher;

    private static void RunOnSta(Action action)
    {
        lock (StaLock)
        {
            if (_staDispatcher is null)
            {
                using var ready = new ManualResetEventSlim(false);
                var thread = new Thread(() =>
                {
                    var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    EnsureMergedDictionaries(app);
                    _staDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                })
                {
                    IsBackground = true
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait();
            }

            Exception? captured = null;
            _staDispatcher!.Invoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });

            if (captured is not null)
                throw new Xunit.Sdk.XunitException($"STA WPF smoke test threw: {captured}");
        }
    }

    private static void EnsureMergedDictionaries(Application app)
    {
        if (app.Resources.MergedDictionaries.Count > 0) return;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Dark.xaml")
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ScreenSnap;component/Themes/Styles.xaml")
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ScreenSnap;component/Themes/Icons.xaml")
        });
    }

    private static BitmapSource CreateTestBitmap(int width = 240, int height = 160)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = y * stride + x * 4;
                pixels[idx] = (byte)(180 + x * 40 / width);
                pixels[idx + 1] = (byte)(190 + y * 30 / height);
                pixels[idx + 2] = (byte)(210);
                pixels[idx + 3] = 255;
            }
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    private static void ShowMeasureAndClose(Window window)
    {
        window.Left = -10000;
        window.Top = -10000;
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();
        window.Close();
    }

    [Fact]
    public void DarkAndLightThemes_HaveExactKeyParity_AndValidStyleSetters()
    {
        RunOnSta(() =>
        {
            var darkDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/ScreenSnap;component/Themes/Colors.Dark.xaml")
            };
            var darkKeys = darkDict.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(x => x).ToList();
            Assert.NotEmpty(darkKeys);

            foreach (ThemeDescriptor desc in ThemeService.ConcreteThemes)
            {
                var dict = new ResourceDictionary { Source = desc.ResourceUri };
                var keys = dict.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(x => x).ToList();
                Assert.True(
                    darkKeys.SequenceEqual(keys),
                    $"Theme '{desc.Theme}' ({desc.DisplayName}) does not have exact key parity with Colors.Dark.xaml.");
            }

            var stylesDict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/ScreenSnap;component/Themes/Styles.xaml")
            };
            foreach (var key in stylesDict.Keys)
            {
                if (stylesDict[key] is Style style)
                {
                    ValidateSetters(style.Setters, key.ToString() ?? "Style");
                    foreach (var trigger in style.Triggers)
                    {
                        if (trigger is Trigger t) ValidateSetters(t.Setters, key.ToString() ?? "Trigger");
                    }
                    foreach (var setter in style.Setters)
                    {
                        if (setter is Setter s && s.Property.Name == "Template" && s.Value is System.Windows.Controls.ControlTemplate tpl)
                        {
                            foreach (var tplTrigger in tpl.Triggers)
                            {
                                if (tplTrigger is Trigger tt) ValidateSetters(tt.Setters, $"{key}.Template.Trigger");
                            }
                        }
                    }
                }
            }
        });
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void AllWindows_AndStyles_InstantiateRenderAndCloseInBothThemes(AppTheme theme)
    {
        RunOnSta(() =>
        {
            ThemeService.ApplyTheme(theme);
            var settings = new AppSettings { Theme = theme };
            var bmp = CreateTestBitmap();
            var captured = new CapturedScreen(bmp, new RECT(0, 0, bmp.PixelWidth, bmp.PixelHeight));
            var windows = new List<WindowInfo>();

            string[] buttonStyles = { "DarkButton", "AccentButton", "SuccessButton", "IconButton", "OverlayActionButton" };
            foreach (string key in buttonStyles)
            {
                var btn = new System.Windows.Controls.Button
                {
                    Content = key,
                    Style = (Style)Application.Current.FindResource(key)
                };
                ValidateControl(btn);
            }

            ValidateStyle<System.Windows.Controls.RadioButton>("ToolToggleButton");
            ValidateStyle<System.Windows.Controls.RadioButton>("PillRadioButton");
            ValidateStyle<System.Windows.Controls.Primitives.ToggleButton>("DarkToggleButton");
            ValidateStyle<System.Windows.Controls.TextBox>("DarkTextBox");
            ValidateStyle<System.Windows.Controls.ComboBox>("DarkComboBox");
            ValidateStyle<System.Windows.Controls.ComboBoxItem>("DarkComboBoxItem");
            ValidateStyle<System.Windows.Controls.Slider>("DarkSlider");
            ValidateStyle<System.Windows.Controls.ContextMenu>("DarkContextMenu");
            ValidateStyle<System.Windows.Controls.MenuItem>("DarkMenuItem");
            ValidateControl(new System.Windows.Controls.CheckBox { Content = "Check" });
            ValidateControl(new System.Windows.Controls.ToolTip { Content = "Tip" });
            ValidateControl(new System.Windows.Controls.Primitives.ScrollBar());

            // Check live switch works from Light -> Dark and Dark -> Light without restart
            ThemeService.ApplyTheme(AppTheme.Light);
            Assert.False(ThemeService.IsDark);
            ThemeService.ApplyTheme(AppTheme.Dark);
            Assert.True(ThemeService.IsDark);
            ThemeService.ApplyTheme(theme);

            ShowMeasureAndClose(new ToastNotificationWindow("Test", "Smoke message", ToastKind.Success));
            ShowMeasureAndClose(new PinWindow(bmp, settings, _ => { }, (_, _, _, _) => { }));
            ShowMeasureAndClose(new SettingsWindow(settings));
            ShowMeasureAndClose(new EditorWindow(bmp, settings, _ => { }, (_, _, _, _) => { }));
            ShowMeasureAndClose(new CaptureOverlayWindow(captured, windows, CaptureMode.Region, settings));
            ShowMeasureAndClose(new CaptureOverlayWindow(captured, windows, CaptureMode.WindowPicker, settings));
            ShowMeasureAndClose(new CaptureOverlayWindow(captured, windows, CaptureMode.Scrolling, settings));
            ShowMeasureAndClose(new CountdownWindow(3, "Снимок области") { AutoPosition = false });
            ShowMeasureAndClose(new ScrollingCaptureControlWindow { AutoPosition = false });
            ShowMeasureAndClose(new OcrResultWindow(new[] { "Тест" }, "ru-RU", false));

            foreach (AppTheme t in new[] { AppTheme.Frappe, AppTheme.Nord, AppTheme.Everforest, AppTheme.RosePineDawn })
            {
                ThemeService.ApplyTheme(t);
                Assert.Equal(t, ThemeService.ActiveConcreteTheme);
                Assert.NotEqual(Colors.Transparent, ThemeService.GetAccentColor());
            }
            ThemeService.ApplyTheme(theme);

            string tempHistoryDir = Path.Combine(Path.GetTempPath(), "ScreenSnapSmokeHist_" + Guid.NewGuid().ToString("N"));
            try
            {
                var emptyHistory = new ScreenshotHistoryService(tempHistoryDir);
                ShowMeasureAndClose(new HistoryWindow(emptyHistory, settings, _ => { }, _ => { }, (_, _, _, _) => { }));

                emptyHistory.AddEntry(bmp, maxItems: 30);
                ShowMeasureAndClose(new HistoryWindow(emptyHistory, settings, _ => { }, _ => { }, (_, _, _, _) => { }));

                var trayEmpty = new TrayPopupWindow(
                    settings,
                    new ScreenshotHistoryService(Path.Combine(tempHistoryDir, "empty_tray")),
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { })
                {
                    AutoPositionNearCursor = false
                };
                ShowMeasureAndClose(trayEmpty);

                var trayPopulated = new TrayPopupWindow(
                    settings,
                    emptyHistory,
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { })
                {
                    AutoPositionNearCursor = false
                };
                ShowMeasureAndClose(trayPopulated);

                var sampleUpdate = new ReleaseUpdateInfo(
                    new Version(1, 2, 0, 0),
                    "v1.2.0",
                    "• Улучшено автообновление\n• Исправлены ошибки",
                    "https://github.com/artemii258/ScreenSnap/releases/tag/v1.2.0",
                    "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe",
                    "ScreenSnap-Setup.exe",
                    2535441,
                    ExpectedSha256: null,
                    Sha256FileUrl: null);
                ShowMeasureAndClose(new UpdateDialogWindow(sampleUpdate, new UpdateService(), _ => { }));
            }
            finally
            {
                if (Directory.Exists(tempHistoryDir))
                    Directory.Delete(tempHistoryDir, recursive: true);
            }
        });
    }

    [Fact]
    public void TrayPopupWindow_ShowsUpToThreeRecentThumbnails_HandlesActions_AndKeepsOpenOnThemeToggle()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapTrayPopup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnSta(() =>
            {
                var settings = new AppSettings { Theme = AppTheme.Dark };
                var historyService = new ScreenshotHistoryService(Path.Combine(tempDir, "history"));

                // Empty history hides RecentSection
                var emptyWin = new TrayPopupWindow(
                    settings,
                    historyService,
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { })
                {
                    AutoPositionNearCursor = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                emptyWin.Show();
                emptyWin.UpdateLayout();
                var emptyRecentSection = (FrameworkElement)emptyWin.FindName("RecentSection")!;
                Assert.Equal(Visibility.Collapsed, emptyRecentSection.Visibility);
                emptyWin.Close();

                // Add 4 entries -> RecentSection shows at most 3 thumbnails
                for (int i = 0; i < 4; i++)
                {
                    historyService.AddEntry(CreateTestBitmap(240 + i * 20, 140), maxItems: 30);
                }

                int themeToggleCount = 0;
                CaptureMode? capturedMode = null;
                bool wasClosed = false;

                var win = new TrayPopupWindow(
                    settings,
                    historyService,
                    onCaptureRequested: mode => capturedMode = mode,
                    onHistoryRequested: () => { },
                    onOpenFolderRequested: () => { },
                    onToggleTheme: () => themeToggleCount++,
                    onSettingsRequested: () => { },
                    onExitRequested: () => { },
                    onEditRequested: _ => { },
                    onNotify: (_, _, _, _) => { })
                {
                    AutoPositionNearCursor = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                win.Closed += (_, _) => wasClosed = true;
                win.Show();
                win.UpdateLayout();

                var recentSection = (FrameworkElement)win.FindName("RecentSection")!;
                var recentGrid = (System.Windows.Controls.Primitives.UniformGrid)win.FindName("RecentThumbnailsGrid")!;
                var themeBtn = (System.Windows.Controls.Button)win.FindName("ThemeToggleButton")!;
                var regionBtn = (System.Windows.Controls.Button)win.FindName("RegionCaptureButton")!;

                Assert.Equal(Visibility.Visible, recentSection.Visibility);
                Assert.Equal(3, recentGrid.Children.Count);

                // Theme toggle keeps popup open
                themeBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(1, themeToggleCount);
                Assert.False(wasClosed);

                // Capture button closes popup and invokes callback
                regionBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(CaptureMode.Region, capturedMode);
                Assert.True(wasClosed);

                // Escape closes popup
                bool escClosed = false;
                var escWin = new TrayPopupWindow(
                    settings,
                    historyService,
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { })
                {
                    AutoPositionNearCursor = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                escWin.Closed += (_, _) => escClosed = true;
                escWin.Show();
                escWin.UpdateLayout();
                var keySource = PresentationSource.FromVisual(escWin)!;
                escWin.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    keySource,
                    0,
                    System.Windows.Input.Key.Escape)
                {
                    RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent
                });
                Assert.True(escClosed);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HistoryWindow_DisplaysEmptyDisabledAndPopulatedStates_AndRefreshesLive()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapHistWin_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnSta(() =>
            {
                var historyService = new ScreenshotHistoryService(Path.Combine(tempDir, "history"));
                var disabledSettings = new AppSettings { EnableHistory = false, HistoryMaxItems = 30 };

                var win = new HistoryWindow(historyService, disabledSettings, _ => { }, _ => { }, (_, _, _, _) => { });
                win.Left = -10000;
                win.Top = -10000;
                win.ShowActivated = false;
                win.Show();
                win.UpdateLayout();

                var emptyPanel = (FrameworkElement)win.FindName("EmptyStatePanel")!;
                var disabledBanner = (FrameworkElement)win.FindName("DisabledBanner")!;
                var clearBtn = (System.Windows.Controls.Button)win.FindName("ClearHistoryButton")!;
                var itemsCtrl = (System.Windows.Controls.ItemsControl)win.FindName("CardsItemsControl")!;

                Assert.Equal(Visibility.Visible, emptyPanel.Visibility);
                Assert.Equal(Visibility.Visible, disabledBanner.Visibility);
                Assert.False(clearBtn.IsEnabled);
                Assert.Empty(itemsCtrl.Items);

                // Adding entries while window is open refreshes UI automatically
                string savedFile = Path.Combine(tempDir, "saved_shot.png");
                File.WriteAllBytes(savedFile, new byte[] { 1, 2, 3 });
                historyService.AddEntry(CreateTestBitmap(320, 180), maxItems: 30, savedFilePath: savedFile);
                historyService.AddEntry(CreateTestBitmap(200, 120), maxItems: 30, savedFilePath: null);
                win.UpdateLayout();

                Assert.Equal(Visibility.Collapsed, emptyPanel.Visibility);
                Assert.True(clearBtn.IsEnabled);
                Assert.Equal(2, itemsCtrl.Items.Count);

                win.Close();

                // Adding after close must not throw or touch closed window
                historyService.AddEntry(CreateTestBitmap(100, 80), maxItems: 30);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsWindow_LoadsHistoryControls_AndDetectsHistoryHotkeyConflicts()
    {
        RunOnSta(() =>
        {
            var settings = new AppSettings
            {
                EnableHistory = false,
                HistoryMaxItems = 50,
                HistoryHotkey = new HotkeyBinding(System.Windows.Input.Key.H, ctrl: true, shift: true)
            };

            var win = new SettingsWindow(settings);
            try
            {
                var historyHotkeyBox = (ScreenSnap.Controls.HotkeyBox)win.FindName("HistoryHotkeyBox")!;
                var enableHistoryCheck = (System.Windows.Controls.CheckBox)win.FindName("EnableHistoryCheck")!;
                var historyLimitCombo = (System.Windows.Controls.ComboBox)win.FindName("HistoryLimitCombo")!;
                var saveButton = (System.Windows.Controls.Button)win.FindName("SaveButton")!;
                var conflictText = (System.Windows.Controls.TextBlock)win.FindName("ConflictWarningText")!;

                Assert.NotNull(historyHotkeyBox);
                Assert.NotNull(enableHistoryCheck);
                Assert.NotNull(historyLimitCombo);
                Assert.Equal(settings.HistoryHotkey, historyHotkeyBox.Binding);
                Assert.False(enableHistoryCheck.IsChecked == true);
                Assert.True(saveButton.IsEnabled);

                var autoUpdateCheck = (System.Windows.Controls.CheckBox)win.FindName("AutoCheckUpdatesCheck")!;
                var autoInstallCheck = (System.Windows.Controls.CheckBox)win.FindName("AutoInstallUpdatesCheck")!;
                var updateStatusText = (System.Windows.Controls.TextBlock)win.FindName("UpdateStatusText")!;
                var versionText = (System.Windows.Controls.TextBlock)win.FindName("VersionText")!;
                var checkUpdatesBtn = (System.Windows.Controls.Button)win.FindName("CheckUpdatesButton")!;
                Assert.NotNull(autoUpdateCheck);
                Assert.NotNull(autoInstallCheck);
                Assert.NotNull(updateStatusText);
                Assert.NotNull(versionText);
                Assert.NotNull(checkUpdatesBtn);
                Assert.True(autoUpdateCheck.IsChecked == true);
                Assert.True(autoInstallCheck.IsChecked == true);
                Assert.StartsWith("v", versionText.Text);
                win.SetUpdateStatus("Установлена последняя версия v1.0.4 · проверено в 12:00.");
                Assert.Contains("12:00", updateStatusText.Text);

                // Assign same binding as WindowPicker (Ctrl + Shift + W) -> must detect conflict and disable Save
                historyHotkeyBox.Binding = new HotkeyBinding(System.Windows.Input.Key.W, ctrl: true, shift: true);
                Assert.Equal(Visibility.Visible, conflictText.Visibility);
                Assert.False(saveButton.IsEnabled);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void EditorWindow_QuickSave_RecordsIntoHistoryOnce_AndClosesWindow()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapEdHist_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnSta(() =>
            {
                string saveDir = Path.Combine(tempDir, "saves");
                string histDir = Path.Combine(tempDir, "history");
                var settings = new AppSettings
                {
                    SaveDirectory = saveDir,
                    EnableHistory = true,
                    HistoryMaxItems = 30,
                    CopyToClipboardAfterSave = false
                };
                var historyService = new ScreenshotHistoryService(histDir);

                int exportedCalls = 0;
                bool wasClosed = false;
                var editor = new EditorWindow(
                    CreateTestBitmap(180, 120),
                    settings,
                    onPinRequested: _ => { },
                    onNotify: (_, _, _, _) => { },
                    onExported: (img, savedPath) =>
                    {
                        exportedCalls++;
                        historyService.RecordIfEnabled(img, settings, savedPath);
                    });

                editor.Closed += (_, _) => wasClosed = true;
                editor.Left = -10000;
                editor.Top = -10000;
                editor.ShowActivated = false;
                editor.Show();
                editor.UpdateLayout();

                var quickSaveBtn = (System.Windows.Controls.Button)editor.FindName("QuickSaveButton")!;
                quickSaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!wasClosed && DateTime.UtcNow < deadline)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    if (!wasClosed)
                        System.Threading.Thread.Sleep(10);
                }

                Assert.Equal(1, exportedCalls);
                Assert.True(wasClosed);

                var entries = historyService.GetEntries();
                Assert.Single(entries);
                Assert.Equal(180, entries[0].PixelWidth);
                Assert.Equal(120, entries[0].PixelHeight);
                Assert.True(entries[0].HasExistingSavedFile);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RegionCapture_DefaultsToOpeningEditorImmediately_AndOverlayHasNoPixelLoupe()
    {
        var settings = new AppSettings();
        Assert.Equal(AfterCaptureAction.OpenEditor, settings.AfterRegionCapture);

        RunOnSta(() =>
        {
            var bmp = CreateTestBitmap(320, 200);
            var captured = new CapturedScreen(bmp, new RECT(0, 0, 320, 200));
            var overlay = new CaptureOverlayWindow(captured, Array.Empty<WindowInfo>(), CaptureMode.Region, settings);
            try
            {
                Assert.Null(overlay.FindName("LoupePanel"));
            }
            finally
            {
                overlay.Close();
            }
        });
    }

    [Fact]
    public void CaptureOverlayWindow_DragSelection_SurvivesSpuriousLostMouseCapture_AndCompletesSelection()
    {
        RunOnSta(() =>
        {
            var settings = new AppSettings { AfterRegionCapture = AfterCaptureAction.OpenEditor };
            var bmp = CreateTestBitmap(320, 200);
            var captured = new CapturedScreen(bmp, new RECT(0, 0, 320, 200));

            // 1. Mid-drag LostMouseCapture while left button is still held must preserve active selection
            var overlay = new CaptureOverlayWindow(captured, Array.Empty<WindowInfo>(), CaptureMode.Region, settings)
            {
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                Width = 320,
                Height = 200
            };
            OverlayResult? completedResult = null;
            overlay.Completed += (_, res) => completedResult = res;
            try
            {
                overlay.Show();
                overlay.UpdateLayout();

                overlay.BeginSelectionDragForTest(new Point(30, 25));
                overlay.UpdateSelectionDragForTest(new Point(180, 125));
                Assert.True(overlay.IsDrawing);
                Assert.Equal(150, overlay.CurrentSelectionCanvasRect.Width, precision: 1);
                Assert.Equal(100, overlay.CurrentSelectionCanvasRect.Height, precision: 1);

                overlay.HandleLostMouseCapture(isLeftButtonStillPressed: true);
                Assert.True(overlay.IsDrawing);
                Assert.Equal(150, overlay.CurrentSelectionCanvasRect.Width, precision: 1);
                Assert.Equal(100, overlay.CurrentSelectionCanvasRect.Height, precision: 1);
                Assert.Null(completedResult);

                // 2. LostMouseCapture when button was released completes the valid drag instead of wiping it
                var canvas = (System.Windows.Controls.Canvas)overlay.FindName("OverlayCanvas")!;
                Int32Rect expectedPx = CoordinateMapper.CanvasRectToPixelRect(
                    overlay.CurrentSelectionCanvasRect,
                    canvas.ActualWidth,
                    canvas.ActualHeight,
                    320,
                    200);

                overlay.HandleLostMouseCapture(isLeftButtonStillPressed: false);
                Assert.NotNull(completedResult);
                Assert.Equal(OverlayAction.Edit, completedResult!.Action);
                Assert.NotNull(completedResult.Image);
                Assert.Equal(expectedPx.Width, completedResult.Image!.PixelWidth);
                Assert.Equal(expectedPx.Height, completedResult.Image!.PixelHeight);
            }
            finally
            {
                if (overlay.IsVisible)
                    overlay.Close();
            }

            // 3. LostMouseCapture after tiny < 4px click resets cleanly without completing
            var tinyOverlay = new CaptureOverlayWindow(captured, Array.Empty<WindowInfo>(), CaptureMode.Region, settings)
            {
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                Width = 320,
                Height = 200
            };
            OverlayResult? tinyResult = null;
            tinyOverlay.Completed += (_, res) => tinyResult = res;
            try
            {
                tinyOverlay.Show();
                tinyOverlay.UpdateLayout();

                tinyOverlay.BeginSelectionDragForTest(new Point(30, 25));
                tinyOverlay.UpdateSelectionDragForTest(new Point(31, 26));
                tinyOverlay.HandleLostMouseCapture(isLeftButtonStillPressed: false);

                Assert.False(tinyOverlay.IsDrawing);
                Assert.True(tinyOverlay.CurrentSelectionCanvasRect.IsEmpty);
                Assert.Null(tinyResult);
            }
            finally
            {
                if (tinyOverlay.IsVisible)
                    tinyOverlay.Close();
            }
        });
    }

    [Fact]
    public void TrayPopupWindow_WhenUpdateAvailable_ShowsUpdateBannerAndInvokesCallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapTrayUpdate_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            RunOnSta(() =>
            {
                var settings = new AppSettings { Theme = AppTheme.Dark };
                var historyService = new ScreenshotHistoryService(Path.Combine(tempDir, "history"));

                // Without pending update -> banner is collapsed
                var noUpdateWin = new TrayPopupWindow(
                    settings,
                    historyService,
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { })
                {
                    AutoPositionNearCursor = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                noUpdateWin.Show();
                noUpdateWin.UpdateLayout();
                var hiddenBanner = (System.Windows.Controls.Button)noUpdateWin.FindName("UpdateBannerButton")!;
                Assert.Equal(Visibility.Collapsed, hiddenBanner.Visibility);
                noUpdateWin.Close();

                // With pending update -> banner is visible, shows version, closes popup and invokes callback
                var update = new ReleaseUpdateInfo(
                    new Version(1, 2, 0, 0),
                    "v1.2.0",
                    "notes",
                    "https://github.com/artemii258/ScreenSnap/releases/tag/v1.2.0",
                    "https://github.com/artemii258/ScreenSnap/releases/download/v1.2.0/ScreenSnap-Setup.exe",
                    "ScreenSnap-Setup.exe",
                    2581234,
                    ExpectedSha256: null,
                    Sha256FileUrl: null);

                ReleaseUpdateInfo? clickedUpdate = null;
                bool closed = false;
                var updateWin = new TrayPopupWindow(
                    settings,
                    historyService,
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { },
                    availableUpdate: update,
                    onUpdateRequested: info => clickedUpdate = info)
                {
                    AutoPositionNearCursor = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                updateWin.Closed += (_, _) => closed = true;
                updateWin.Show();
                updateWin.UpdateLayout();

                var bannerBtn = (System.Windows.Controls.Button)updateWin.FindName("UpdateBannerButton")!;
                var bannerText = (System.Windows.Controls.TextBlock)updateWin.FindName("UpdateBannerText")!;
                Assert.Equal(Visibility.Visible, bannerBtn.Visibility);
                Assert.Contains("v1.2.0", bannerText.Text);

                bannerBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Same(update, clickedUpdate);
                Assert.True(closed);

                // Ready-to-install banner shows "готово" / "Установить сейчас →"
                var readyWin = new TrayPopupWindow(
                    settings,
                    historyService,
                    _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, (_, _, _, _) => { },
                    availableUpdate: update,
                    onUpdateRequested: _ => { },
                    isUpdateReady: true)
                {
                    AutoPositionNearCursor = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                readyWin.Show();
                readyWin.UpdateLayout();
                var readyText = (System.Windows.Controls.TextBlock)readyWin.FindName("UpdateBannerText")!;
                var readyAction = (System.Windows.Controls.TextBlock)readyWin.FindName("UpdateBannerActionText")!;
                Assert.Contains("готово", readyText.Text);
                Assert.Contains("Установить сейчас", readyAction.Text);
                readyWin.Close();
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void UpdateToastWindow_RendersInBothThemes_AndInvokesAllThreeCallbacks(AppTheme theme)
    {
        RunOnSta(() =>
        {
            ThemeService.ApplyTheme(theme);
            var update = new ReleaseUpdateInfo(
                new Version(1, 0, 4, 0),
                "v1.0.4",
                "• Быстрый таймаут и резервный канал\n• Тихая установка без UAC\n• Третья строка не должна мешать",
                "https://github.com/artemii258/ScreenSnap/releases/tag/v1.0.4",
                "https://github.com/artemii258/ScreenSnap/releases/download/v1.0.4/ScreenSnap-Setup.exe",
                "ScreenSnap-Setup.exe",
                2600000,
                ExpectedSha256: null,
                Sha256FileUrl: null);

            foreach (var (buttonName, expectedAction) in new[]
            {
                ("SnoozeButton", UpdateToastAction.Snooze),
                ("InstallOnExitButton", UpdateToastAction.InstallOnExit),
                ("UpdateNowButton", UpdateToastAction.UpdateNow)
            })
            {
                UpdateToastAction? received = null;
                var toast = new UpdateToastWindow(update, isReady: true, action => received = action)
                {
                    AutoPosition = false,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false
                };
                toast.Show();
                toast.UpdateLayout();

                var statusText = (System.Windows.Controls.TextBlock)toast.FindName("StatusText")!;
                Assert.Contains("Готово к тихой установке", statusText.Text);

                var btn = (System.Windows.Controls.Button)toast.FindName(buttonName)!;
                btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(expectedAction, received);
            }
        });
    }

    [Fact]
    public void CaptureOverlayWindow_HidesModeSwitcherDuringDrag_AndRestoresOnCancel()
    {
        RunOnSta(() =>
        {
            var settings = new AppSettings { AfterRegionCapture = AfterCaptureAction.OpenEditor };
            var bmp = CreateTestBitmap(320, 200);
            var captured = new CapturedScreen(bmp, new RECT(0, 0, 320, 200));
            var overlay = new CaptureOverlayWindow(captured, Array.Empty<WindowInfo>(), CaptureMode.Region, settings)
            {
                ShowActivated = false,
                Left = -10000,
                Top = -10000,
                Width = 320,
                Height = 200
            };
            try
            {
                overlay.Show();
                overlay.UpdateLayout();

                var switcher = (FrameworkElement)overlay.FindName("ModeSwitcherPanel")!;
                Assert.Equal(Visibility.Visible, switcher.Visibility);

                overlay.BeginSelectionDragForTest(new Point(30, 25));
                Assert.Equal(Visibility.Collapsed, switcher.Visibility);

                overlay.UpdateSelectionDragForTest(new Point(31, 26));
                overlay.HandleLostMouseCapture(isLeftButtonStillPressed: false);
                Assert.Equal(Visibility.Visible, switcher.Visibility);
            }
            finally
            {
                if (overlay.IsVisible)
                    overlay.Close();
            }
        });
    }

    [Fact]
    public void WindowEnumerator_ExcludesShellTrayAndSystemClasses()
    {
        Assert.True(WindowEnumerator.IsExcludedWindowClass("Shell_TrayWnd"));
        Assert.True(WindowEnumerator.IsExcludedWindowClass("Shell_SecondaryTrayWnd"));
        Assert.True(WindowEnumerator.IsExcludedWindowClass("NotifyIconOverflowWindow"));
        Assert.True(WindowEnumerator.IsExcludedWindowClass("TopLevelWindowForOverflowXamlIsland"));
        Assert.False(WindowEnumerator.IsExcludedWindowClass("Notepad"));
    }

    [Fact]
    public void EditorWindow_SmallScreenshot_CopyButtonFitsInsideWindowBounds()
    {
        RunOnSta(() =>
        {
            var settings = new AppSettings { Theme = AppTheme.Light };
            var bmp = CreateTestBitmap(485, 176);
            var editor = new EditorWindow(bmp, settings, _ => { }, (_, _, _, _) => { })
            {
                ShowActivated = false,
                Left = -10000,
                Top = -10000
            };
            try
            {
                editor.Show();
                editor.UpdateLayout();

                var copyBtn = (System.Windows.Controls.Button)editor.FindName("CopyButton")!;
                Assert.NotNull(copyBtn);
                double copyRight = copyBtn.TransformToAncestor(editor).Transform(new Point(copyBtn.ActualWidth, 0)).X;
                Assert.True(
                    copyRight <= editor.ActualWidth - 4,
                    $"CopyButton right edge ({copyRight:0.#}) overflows EditorWindow ActualWidth ({editor.ActualWidth:0.#}).");

                // Also verify compact 1024x768 CI screen width (MinWidth = 880)
                editor.Width = 880;
                editor.UpdateLayout();
                double compactCopyRight = copyBtn.TransformToAncestor(editor).Transform(new Point(copyBtn.ActualWidth, 0)).X;
                Assert.True(
                    compactCopyRight <= editor.ActualWidth - 4,
                    $"CopyButton right edge ({compactCopyRight:0.#}) overflows compact EditorWindow ActualWidth ({editor.ActualWidth:0.#}).");
            }
            finally
            {
                editor.Close();
            }
        });
    }

    [Fact]
    public void EndToEnd_CaptureRenderAnnotationsAndSavePngJpegBmp()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapE2E_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var captureService = new ScreenCaptureService();
            CapturedScreen screen = captureService.CaptureCurrentMonitor();
            Assert.True(screen.Image.PixelWidth > 0);
            Assert.True(screen.Image.PixelHeight > 0);
            Assert.True(screen.Image.IsFrozen);

            var enumerator = new WindowEnumerator();
            IReadOnlyList<WindowInfo> visibleWindows = enumerator.GetVisibleWindows();
            Assert.NotNull(visibleWindows);

            var baseBmp = CreateTestBitmap(240, 160);
            var annotations = new List<AnnotationItem>
            {
                new ArrowAnnotation { Start = new Point(10, 10), End = new Point(18, 10), StrokeThickness = 3.5, Color = Colors.Red },
                new ArrowAnnotation { Start = new Point(20, 30), End = new Point(120, 90), StrokeThickness = 4.0, Color = Colors.Red },
                new RectangleAnnotation { Bounds = new Rect(10, 50, 80, 50), IsFilled = true, Color = Color.FromRgb(34, 197, 94) },
                new EllipseAnnotation { Bounds = new Rect(110, 20, 60, 40), IsFilled = false, Color = Colors.Cyan, StrokeThickness = 3 },
                new FreehandAnnotation { Points = new List<Point> { new(10, 120), new(50, 140), new(90, 125) }, Color = Colors.Yellow, StrokeThickness = 3 },
                new TextAnnotation { Position = new Point(120, 100), Text = "OK", FontSize = 20, HasBackground = true, Color = Color.FromRgb(56, 189, 248) },
                new BlurAnnotation { Bounds = new Rect(150, 40, 60, 40), Mode = BlurMode.Pixelate, Strength = 8 },
                new StepNumberAnnotation { Center = new Point(200, 120), Number = 1, Radius = 16, Color = Colors.Orange }
            };

            BitmapSource composite = ImageExportService.RenderComposite(baseBmp, annotations);
            Assert.Equal(240, composite.PixelWidth);
            Assert.Equal(160, composite.PixelHeight);

            Color rectColor = ScreenCaptureService.GetPixelColor(composite, 50, 75);
            Assert.Equal(34, rectColor.R);
            Assert.Equal(197, rectColor.G);
            Assert.Equal(94, rectColor.B);

            string pngPath = Path.Combine(tempDir, "out.png");
            string jpgPath = Path.Combine(tempDir, "out.jpg");
            string bmpPath = Path.Combine(tempDir, "out.bmp");
            ImageExportService.SaveToFile(composite, pngPath, SaveImageFormat.Png);
            ImageExportService.SaveToFile(composite, jpgPath, SaveImageFormat.Jpeg, 92);
            ImageExportService.SaveToFile(composite, bmpPath, SaveImageFormat.Bmp);
            Assert.True(new FileInfo(pngPath).Length > 100);
            Assert.True(new FileInfo(jpgPath).Length > 100);
            Assert.True(new FileInfo(bmpPath).Length > 100);

            // Verify JPEG flattens transparent pixels onto white instead of black
            byte[] transparentPixels = new byte[4 * 4 * 4];
            var transparentBmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, transparentPixels, 16);
            transparentBmp.Freeze();
            string transJpgPath = Path.Combine(tempDir, "trans.jpg");
            ImageExportService.SaveToFile(transparentBmp, transJpgPath, SaveImageFormat.Jpeg, 95);
            using var fs = File.OpenRead(transJpgPath);
            var decoder = new JpegBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Color flattened = ScreenCaptureService.GetPixelColor(decoder.Frames[0], 2, 2);
            Assert.InRange(flattened.R, (byte)250, (byte)255);
            Assert.InRange(flattened.G, (byte)250, (byte)255);
            Assert.InRange(flattened.B, (byte)250, (byte)255);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void ValidateStyle<T>(string key) where T : FrameworkElement, new()
    {
        var ctrl = new T { Style = (Style)Application.Current.FindResource(key) };
        ValidateControl(ctrl);
    }

    private static void ValidateControl(FrameworkElement ctrl)
    {
        ctrl.ApplyTemplate();
        ctrl.Measure(new Size(200, 50));
        ctrl.Arrange(new Rect(0, 0, 200, 50));
        ctrl.UpdateLayout();
    }

    private static void ValidateSetters(SetterBaseCollection setters, string ownerName)
    {
        foreach (SetterBase sb in setters)
        {
            if (sb is Setter s && s.Property is not null && s.Value is not null)
            {
                if (s.Value is DynamicResourceExtension or System.Windows.Data.BindingBase)
                    continue;
                Assert.True(
                    s.Property.IsValidValue(s.Value),
                    $"Invalid setter value in '{ownerName}': Property '{s.Property.Name}' (expects {s.Property.PropertyType.Name}) got {s.Value.GetType().Name} ('{s.Value}').");
            }
        }
    }
}
