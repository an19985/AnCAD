using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AnCad.Commands;
using AnCad.Controls;
using AnCad.Dialogs;
using AnCad.Geo;
using AnCad.Licensing;
using AnCad.Mcp;
using AnCad.Model;
using AnCad.Services;
using Microsoft.Win32;

namespace AnCad;

public partial class MainWindow : Window
{
    sealed class DocTab
    {
        public CadDocument Doc;
        public CadCanvas Canvas;
    }

    readonly List<DocTab> _tabs = new();
    readonly List<Entity> _clipboard = new();
    DocTab _active;
    LicenseInfo _license;
#if ENABLE_MCP
    LocalBridgeServer _mcpBridge;
#endif
    bool _syncingLayerCombo;

    CadDocument Doc => _active?.Doc;
    CadCanvas Canvas => _active?.Canvas;

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += (_, _) => BtnMax.Content = WindowState == WindowState.Maximized ? "❐" : "▢";

        var (lastProv, lastK0) = SettingsService.LoadLastProvince();
        var doc = new CadDocument();
        var p = Provinces.Find(lastProv);
        if (p != null) doc.Crs = CrsDef.Vn2000(Math.Abs(lastK0 - 0.9996) < 1e-5 ? Geodesy.Zone6Cm(p.CentralMeridian) : p.CentralMeridian, lastK0, p.Name);

        CreateTab(doc);
        RefreshLicenseState();
        RebuildRecentMenu();

#if ENABLE_MCP
        TbAppNameInfo.Text = "Phần mềm: AnCAD (Bản AI & MCP)";
        _mcpBridge = new LocalBridgeServer(Dispatcher, () => Doc, () => Canvas, Log, OpenDxfFile);
        _mcpBridge.Start();
        Closed += (_, _) => _mcpBridge?.Dispose();

        var chat = new AiChatPanel
        {
            ExecuteToolAsync = (toolName, args) => Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var res = _mcpBridge.ExecuteTool(toolName, args);
                    return System.Text.Json.JsonSerializer.Serialize(new { ok = true, result = res });
                }
                catch (Exception ex)
                {
                    return System.Text.Json.JsonSerializer.Serialize(new { ok = false, error = ex.Message });
                }
            }).Task
        };
        chat.CloseRequested += () => AiChatHost.Visibility = Visibility.Collapsed;
        AiChatHost.Content = chat;
        AiChatHost.Visibility = Visibility.Visible;
#else
        TbAppNameInfo.Text = "Phần mềm: AnCAD (Bản Tiêu chuẩn)";
        TabAiMcp.Visibility = Visibility.Collapsed;
        PanelAiMcp.Visibility = Visibility.Collapsed;
        MenuItemMcp.Visibility = Visibility.Collapsed;
        AiChatHost.Visibility = Visibility.Collapsed;
#endif

        Log($"Chào mừng đến với AnCAD v1.3.4! {_license.Message}");
        Loaded += (_, _) => _ = CheckForUpdatesSilentlyAsync();
    }

    async Task CheckForUpdatesSilentlyAsync()
    {
        try
        {
            await Task.Delay(2500);
#if ENABLE_MCP
            const bool isStandard = false;
#else
            const bool isStandard = true;
#endif
            string src = DriveUpdaterService.LoadSavedSource(isStandard);
            var mf = await DriveUpdaterService.FetchManifestAsync(src, isStandard);
            if (!DriveUpdaterService.IsNewerVersion(mf.Version)) return;

            var ask = MessageBox.Show(this,
                $"Đã có bản cập nhật mới AnCAD v{mf.Version} (Ngày {mf.ReleaseDate})!\n\n{mf.Notes}\n\nBạn có muốn tải và tự động cập nhật ngay bây giờ không?",
                "Có bản cập nhật mới", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (ask == MessageBoxResult.Yes)
            {
                var dlg = new OnlineUpdateDialog(isStandard, () => OnApplyUpdateZip(null, null), mf, autoDownload: true) { Owner = this };
                dlg.ShowDialog();
            }
        }
        catch { /* Bỏ qua im lặng nếu không có mạng */ }
    }

    // ==================== Bản quyền ====================
    void RefreshLicenseState()
    {
        _license = LicenseEngine.CheckCurrentLicense();
        UpdateTitle();
    }

    void UpdateTitle()
    {
        if (Doc == null) return;
        string suffix = _license?.Status switch
        {
            LicenseStatus.Valid => _license.ExpiryDate.HasValue
                ? $"[{_license.Plan} - đến {_license.ExpiryDate.Value:dd/MM/yyyy}]"
                : $"[{_license.Plan} - Vĩnh viễn]",
            LicenseStatus.Trial => $"[Dùng thử - còn {_license.TrialDaysLeft} ngày]",
            _ => "[Chưa kích hoạt]"
        };
        TbWindowTitle.Text = $"AnCAD {suffix} - {Doc.Title}";
    }

    bool EnsureLicensed()
    {
        RefreshLicenseState();
        if (_license.CanUseFullFeatures) return true;
        var res = MessageBox.Show(this,
            _license.Message + "\n\nBạn có muốn mở hộp thoại Đăng ký bản quyền ngay bây giờ không?",
            "Yêu cầu bản quyền AnCAD", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (res == MessageBoxResult.Yes) OnOpenLicense(null, null);
        return _license.CanUseFullFeatures;
    }

    void OnOpenLicense(object sender, RoutedEventArgs e)
    {
        var dlg = new LicenseDialog { Owner = this };
        dlg.ShowDialog();
        RefreshLicenseState();
    }

    // ==================== Quản lý Tab bản vẽ ====================
    void CreateTab(CadDocument doc)
    {
        var canvas = new CadCanvas(doc)
        {
            AskFields = (title, labels, defs) => InputFieldsDialog.Ask(this, title, labels, defs)
        };
        canvas.PromptChanged += p => { if (Canvas == canvas) TbPrompt.Text = p; };
        canvas.Message += m => { if (Canvas == canvas) Log(m); };
        canvas.CursorMoved += pt =>
        {
            if (Canvas == canvas)
                TbCoords.Text = $"X(N): {pt.Y.ToString("0.000", CultureInfo.InvariantCulture)}   Y(E): {pt.X.ToString("0.000", CultureInfo.InvariantCulture)}";
        };
        canvas.SelectionChanged += () => { if (Canvas == canvas) UpdateStatus(); };
        doc.Changed += () => { if (Doc == doc) { RefreshTabStrip(); UpdateStatus(); SyncLayerCombo(); } };

        var tab = new DocTab { Doc = doc, Canvas = canvas };
        _tabs.Add(tab);
        ActivateTab(tab);
    }

    void ActivateTab(DocTab tab)
    {
        _active = tab;
        CanvasHost.Children.Clear();
        CanvasHost.Children.Add(tab.Canvas);

        TgGrid.IsChecked = tab.Canvas.GridOn;
        TgSnap.IsChecked = tab.Canvas.SnapOn;
        TgOrtho.IsChecked = tab.Canvas.OrthoOn;
        TbPrompt.Text = tab.Canvas.ActiveCommand == null ? "Lệnh:" : TbPrompt.Text;

        RefreshTabStrip();
        SyncLayerCombo();
        UpdateStatus();
        UpdateTitle();
    }

    void CloseTab(DocTab tab)
    {
        if (tab.Doc.Modified)
        {
            var r = MessageBox.Show(this, $"Bản vẽ \"{tab.Doc.Name}\" đã thay đổi. Lưu trước khi đóng?",
                "Lưu bản vẽ", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            if (r == MessageBoxResult.Yes && !SaveDocument(tab.Doc, false)) return;
        }
        int idx = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (_tabs.Count == 0) CreateTab(new CadDocument());
        else ActivateTab(_tabs[Math.Min(idx, _tabs.Count - 1)]);
    }

    void RefreshTabStrip()
    {
        DocTabStrip.Children.Clear();
        foreach (var tab in _tabs)
        {
            bool active = tab == _active;
            var bd = new Border
            {
                Background = active ? new SolidColorBrush(Color.FromRgb(0x36, 0x45, 0x61)) : new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x3A)),
                BorderBrush = active ? new SolidColorBrush(Color.FromRgb(0x52, 0x8B, 0xFF)) : new SolidColorBrush(Color.FromRgb(0x3C, 0x43, 0x52)),
                BorderThickness = new Thickness(1, active ? 2 : 1, 1, 0),
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                Margin = new Thickness(0, 0, 3, 0),
                Padding = new Thickness(10, 2, 6, 2),
                Cursor = Cursors.Hand
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var tb = new TextBlock
            {
                Text = tab.Doc.Title,
                Foreground = active ? new SolidColorBrush(Color.FromRgb(0x7E, 0xB6, 0xFF)) : new SolidColorBrush(Color.FromRgb(0xB8, 0xC0, 0xCE)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var close = new Button
            {
                Content = "×",
                Style = (Style)FindResource("RibbonBtn"),
                Padding = new Thickness(3, 0, 3, 0),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            var captured = tab;
            close.Click += (s, e) => { e.Handled = true; CloseTab(captured); };
            bd.MouseLeftButtonDown += (_, _) => ActivateTab(captured);
            sp.Children.Add(tb);
            sp.Children.Add(close);
            bd.Child = sp;
            DocTabStrip.Children.Add(bd);
        }
        UpdateTitle();
    }

    void SyncLayerCombo()
    {
        if (Doc == null) return;
        _syncingLayerCombo = true;
        CbLayers.ItemsSource = null;
        CbLayers.ItemsSource = Doc.Layers;
        CbLayers.SelectedItem = Doc.CurrentLayer;
        _syncingLayerCombo = false;
    }

    void UpdateStatus()
    {
        if (Doc == null || Canvas == null) return;
        TbCrsStatus.Text = Doc.Crs.ToString();
        TbSelectionInfo.Text = Canvas.Selection.Count > 0
            ? $"Đang chọn: {Canvas.Selection.Count} / {Doc.Entities.Count} đối tượng"
            : $"Đối tượng: {Doc.Entities.Count}";
    }

    void Log(string msg)
    {
        if (!string.IsNullOrEmpty(TbCmdLog.Text)) TbCmdLog.Text += "\n";
        TbCmdLog.Text += msg;
        CmdScroll.ScrollToEnd();
    }

    void RebuildRecentMenu()
    {
        MenuRecent.Items.Clear();
        var recent = SettingsService.LoadRecent();
        if (recent.Count == 0)
        {
            MenuRecent.Items.Add(new MenuItem { Header = "(Chưa có tệp gần đây)", IsEnabled = false });
            return;
        }
        foreach (var path in recent)
        {
            var mi = new MenuItem { Header = Path.GetFileName(path), ToolTip = path };
            string p = path;
            mi.Click += (_, _) => OpenDxfFile(p);
            MenuRecent.Items.Add(mi);
        }
    }

    // ==================== Sự kiện cửa sổ & Ribbon ====================
    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void OnClose(object sender, RoutedEventArgs e) => Close();

    void OnFileMenuClick(object sender, RoutedEventArgs e)
    {
        RebuildRecentMenu();
        FileMenu.PlacementTarget = BtnFileMenu;
        FileMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FileMenu.IsOpen = true;
    }

    void OnRibbonTabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelHome == null || PanelCoord == null || PanelAiMcp == null || PanelInfo == null) return;
        PanelHome.Visibility = TabHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelCoord.Visibility = TabCoord.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelAiMcp.Visibility = TabAiMcp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelInfo.Visibility = TabInfo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnCmdClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string cmdName)
        {
            var cmd = CommandRegistry.Create(cmdName);
            if (cmd != null) Canvas.StartCommand(cmd);
        }
    }

    void OnCmdInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || e.Key == Key.Space)
        {
            string input = TbCmdInput.Text.Trim();
            TbCmdInput.Clear();
            if (input.Equals("HELP", StringComparison.OrdinalIgnoreCase))
                Log(CommandRegistry.HelpText);
            else if (input.Equals("ZE", StringComparison.OrdinalIgnoreCase) || input.Equals("Z", StringComparison.OrdinalIgnoreCase))
                Canvas.ZoomExtents();
            else if (input.Equals("PURGE", StringComparison.OrdinalIgnoreCase))
                OnPurgeLayers(null, null);
            else if (input.Equals("PR", StringComparison.OrdinalIgnoreCase) || input.Equals("PROPERTIES", StringComparison.OrdinalIgnoreCase))
                OnOpenProperties(null, null);
            else if (input.Equals("FIND", StringComparison.OrdinalIgnoreCase))
                OnOpenFindText(null, null);
            else
                Canvas.SubmitInput(input);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            TbCmdInput.Clear();
            Canvas.CancelCommand();
            e.Handled = true;
        }
    }

    void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { TbCmdInput.Clear(); Canvas?.CancelCommand(); e.Handled = true; return; }
        if (e.Key == Key.F3) { TgSnap.IsChecked = !TgSnap.IsChecked; OnToggleSnap(null, null); e.Handled = true; return; }
        if (e.Key == Key.F7) { TgGrid.IsChecked = !TgGrid.IsChecked; OnToggleGrid(null, null); e.Handled = true; return; }
        if (e.Key == Key.F8) { TgOrtho.IsChecked = !TgOrtho.IsChecked; OnToggleOrtho(null, null); e.Handled = true; return; }
        if (e.Key == Key.F10) { TgPolar.IsChecked = !TgPolar.IsChecked; OnTogglePolar(null, null); e.Handled = true; return; }

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.N) { OnNewDoc(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.O) { OnOpenDxf(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.S) { OnSaveDxf(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Z) { OnUndo(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Y) { OnRedo(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.F) { OnOpenFindText(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.D1) { OnOpenProperties(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.C && !TbCmdInput.IsFocused) { OnClipboardCopy(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.V && !TbCmdInput.IsFocused) { OnClipboardPaste(null, null); e.Handled = true; return; }
        if (ctrl && e.Key == Key.A && !TbCmdInput.IsFocused) { Canvas?.SelectAll(); e.Handled = true; return; }

        bool typingInInput = Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox;
        if (typingInInput && !TbCmdInput.IsFocused) return;

        if (e.Key == Key.Delete && !typingInInput && Canvas?.Selection.Count > 0)
        {
            Canvas.StartCommand(new EraseCommand());
            e.Handled = true;
            return;
        }

        if (!typingInInput && !ctrl && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            if ((e.Key >= Key.A && e.Key <= Key.Z) || (e.Key >= Key.D0 && e.Key <= Key.D9) || e.Key == Key.OemComma || e.Key == Key.OemPeriod || e.Key == Key.OemMinus)
                TbCmdInput.Focus();
            else if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                Canvas?.SubmitInput("");
                e.Handled = true;
            }
        }
    }

    // ==================== Bộ nhớ tạm & Dọn lớp ====================
    void OnClipboardCopy(object sender, RoutedEventArgs e)
    {
        if (Canvas == null || Canvas.Selection.Count == 0) { Log("Chưa chọn đối tượng để sao chép."); return; }
        _clipboard.Clear();
        foreach (var ent in Canvas.Selection) _clipboard.Add(ent.Clone());
        Log($"Đã sao chép {_clipboard.Count} đối tượng vào bộ nhớ tạm.");
    }

    void OnClipboardPaste(object sender, RoutedEventArgs e)
    {
        if (Doc == null || _clipboard.Count == 0) { Log("Bộ nhớ tạm trống."); return; }
        Doc.BeginChange();
        var pasted = new List<Entity>();
        var offset = new Vector(5, 5);
        foreach (var ent in _clipboard)
        {
            var c = ent.Clone();
            c.Move(offset);
            Doc.EnsureLayer(c.Layer);
            Doc.Entities.Add(c);
            pasted.Add(c);
        }
        Doc.EndChange();
        Canvas.SetSelection(pasted);
        Log($"Đã dán {pasted.Count} đối tượng.");
    }

    void OnPurgeLayers(object sender, RoutedEventArgs e)
    {
        if (Doc == null) return;
        var used = new HashSet<string>(Doc.Entities.Select(x => x.Layer), StringComparer.OrdinalIgnoreCase);
        used.Add("0");
        used.Add(Doc.CurrentLayer?.Name ?? "0");
        var unused = Doc.Layers.Where(l => !used.Contains(l.Name)).ToList();
        if (unused.Count == 0) { Log("Không có lớp trống nào để dọn."); return; }
        Doc.BeginChange();
        foreach (var l in unused) Doc.Layers.Remove(l);
        Doc.EndChange();
        Log($"Đã dọn {unused.Count} lớp trống.");
    }

    void OnExportSelectedCoords(object sender, RoutedEventArgs e)
    {
        if (!EnsureLicensed()) return;
        var src = Canvas.Selection.Count > 0 ? Canvas.Selection.ToList() : Doc.Entities.ToList();
        var rows = new List<PointRow>();
        int idx = 1;
        foreach (var ent in src)
        {
            if (ent is PointEnt pt)
            {
                var (lat, lon) = Geodesy.ToWgs84(Doc.Crs, pt.Position.X, pt.Position.Y);
                rows.Add(new PointRow { Name = $"P{idx++}", SrcX = pt.Position.Y, SrcY = pt.Position.X, DstX = lat, DstY = lon, DstLatDms = Geodesy.FormatDMS(lat), DstLonDms = Geodesy.FormatDMS(lon) });
            }
            else if (ent is PolylineEnt pl)
            {
                foreach (var q in pl.Points)
                {
                    var (lat, lon) = Geodesy.ToWgs84(Doc.Crs, q.X, q.Y);
                    rows.Add(new PointRow { Name = $"V{idx++}", SrcX = q.Y, SrcY = q.X, DstX = lat, DstY = lon, DstLatDms = Geodesy.FormatDMS(lat), DstLonDms = Geodesy.FormatDMS(lon) });
                }
            }
        }
        if (rows.Count == 0)
        {
            MessageBox.Show(this, "Không tìm thấy điểm hoặc đa tuyến nào để xuất bảng tọa độ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var sfd = new SaveFileDialog { Title = "Xuất bảng tọa độ Excel", Filter = "Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv", FileName = "BangToaDo.xlsx" };
        if (sfd.ShowDialog(this) != true) return;
        ExcelService.SavePoints(sfd.FileName, rows, Doc.Crs.ToString(), "WGS84 (B, L)");
        Log($"Đã xuất {rows.Count} đỉnh tọa độ ra {sfd.FileName}");
        MessageBox.Show(this, $"Đã xuất {rows.Count} tọa độ thành công:\n{sfd.FileName}", "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ==================== Tệp DWG / DXF ====================
    void OnNewDoc(object sender, RoutedEventArgs e) => CreateTab(new CadDocument());

    void OnOpenDxf(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Mở bản vẽ CAD (DWG / DXF mọi phiên bản)",
            Filter = "Tệp bản vẽ CAD (*.dwg;*.dxf)|*.dwg;*.dxf|AutoCAD DWG (*.dwg)|*.dwg|AutoCAD DXF (*.dxf)|*.dxf|Tất cả tệp (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) == true) OpenDxfFile(ofd.FileName);
    }

    async void OpenDxfFile(string fileName)
    {
        try
        {
            TbLoading.Text = $"Đang mở {Path.GetFileName(fileName)}...";
            LoadingOverlay.Visibility = Visibility.Visible;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            var doc = await Task.Run(() => CadFileService.Load(fileName));
            sw.Stop();

            CreateTab(doc);
            Canvas.ZoomExtents();
            SettingsService.AddRecent(fileName);
            RebuildRecentMenu();
            string fmt = doc.OriginalIsDwg ? "DWG" : "DXF";
            Log($"Đã mở {Path.GetFileName(fileName)} [{fmt} • {CadFileService.VersionLabel(doc.OriginalVersion)}] — {doc.Entities.Count:N0} đối tượng, {doc.Layers.Count} lớp ({sw.ElapsedMilliseconds} ms).");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Không thể mở tệp bản vẽ:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    bool SaveDocument(CadDocument doc, bool saveAs)
    {
        string path = doc.FilePath;
        ACadSharp.ACadVersion? overrideVer = null;

        if (saveAs || string.IsNullOrEmpty(path))
        {
            var dlg = new SaveAsVersionDialog(doc) { Owner = this };
            if (dlg.ShowDialog() != true) return false;
            path = dlg.SelectedPath;
            overrideVer = dlg.SelectedVersion;
        }
        try
        {
            CadFileService.Save(doc, path, overrideVer);
            SettingsService.AddRecent(path);
            RebuildRecentMenu();
            RefreshTabStrip();
            string fmt = doc.OriginalIsDwg ? "DWG" : "DXF";
            Log($"Đã lưu: {path} [{fmt} • {CadFileService.VersionLabel(doc.OriginalVersion)}]");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi khi lưu tệp CAD:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    void OnSaveDxf(object sender, RoutedEventArgs e) => SaveDocument(Doc, false);
    void OnSaveAsDxf(object sender, RoutedEventArgs e) => SaveDocument(Doc, true);
    void OnUndo(object sender, RoutedEventArgs e) { Doc?.Undo(); Log("Hoàn tác."); }
    void OnRedo(object sender, RoutedEventArgs e) { Doc?.Redo(); Log("Làm lại."); }

    // ==================== Chuyển tọa độ & KML/Excel ====================
    void OnExportKml(object sender, RoutedEventArgs e)
    {
        if (!EnsureLicensed()) return;
        var dlg = new ExportKmlDialog(Doc) { Owner = this };
        dlg.ShowDialog();
        if (!string.IsNullOrEmpty(Doc.Crs.ProvinceName)) SettingsService.SaveLastProvince(Doc.Crs.ProvinceName, Doc.Crs.K0);
        UpdateStatus();
    }

    void OnImportKml(object sender, RoutedEventArgs e)
    {
        if (!EnsureLicensed()) return;
        var dlg = new ImportKmlDialog(Doc) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            Canvas.ZoomExtents();
            UpdateStatus();
            SyncLayerCombo();
            if (!string.IsNullOrEmpty(Doc.Crs.ProvinceName)) SettingsService.SaveLastProvince(Doc.Crs.ProvinceName, Doc.Crs.K0);
            Log($"Đã nhập {dlg.ImportedCount} đối tượng từ KML/KMZ/GPX ({Doc.Crs}).");
        }
    }

    void OnConvertDrawing(object sender, RoutedEventArgs e)
    {
        if (!EnsureLicensed()) return;
        var dlg = new ConvertDrawingDialog(Doc, Canvas.Selection) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            Canvas.ZoomExtents();
            UpdateStatus();
            Log($"Đã chuyển tọa độ bản vẽ sang {Doc.Crs}.");
        }
    }

    void OnConvertPoints(object sender, RoutedEventArgs e)
    {
        if (!EnsureLicensed()) return;
        var dlg = new ConvertPointsDialog(Doc) { Owner = this };
        dlg.ShowDialog();
        if (dlg.PlottedToDrawing)
        {
            Canvas.ZoomExtents();
            SyncLayerCombo();
            UpdateStatus();
        }
    }

    void OnShiftXy(object sender, RoutedEventArgs e)
    {
        var dlg = new ShiftXyDialog(Doc, Canvas.Selection) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            Canvas.ZoomExtents();
            Log("Đã dịch tọa độ X, Y.");
        }
    }

    // ==================== Lớp, Màu, Khung nhìn & OSNAP ====================
    void OnOpenLayers(object sender, RoutedEventArgs e)
    {
        var dlg = new LayerManagerDialog(Doc) { Owner = this };
        dlg.ShowDialog();
        SyncLayerCombo();
        Canvas.InvalidateVisual();
    }

    void OnLayerComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLayerCombo || Doc == null || CbLayers.SelectedItem is not Layer l) return;
        Doc.CurrentLayer = l;
        if (Canvas.Selection.Count > 0)
        {
            Doc.BeginChange();
            foreach (var ent in Canvas.Selection) ent.Layer = l.Name;
            Doc.EndChange();
        }
    }

    void OnToggleLayerVisible(object sender, RoutedEventArgs e)
    {
        if (Doc?.CurrentLayer == null) return;
        Doc.CurrentLayer.Visible = !Doc.CurrentLayer.Visible;
        Doc.NotifyChanged();
    }

    void OnToggleLayerLock(object sender, RoutedEventArgs e)
    {
        if (Doc?.CurrentLayer == null) return;
        Doc.CurrentLayer.Locked = !Doc.CurrentLayer.Locked;
        Doc.NotifyChanged();
    }

    void OnColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Doc == null || CbColor.SelectedItem is not ComboBoxItem item) return;
        string tag = item.Tag as string;
        Color? col = string.IsNullOrEmpty(tag) ? null : (Color)ColorConverter.ConvertFromString(tag);
        Doc.CurrentColor = col;
        if (Canvas != null && Canvas.Selection.Count > 0)
        {
            Doc.BeginChange();
            foreach (var ent in Canvas.Selection) ent.Color = col;
            Doc.EndChange();
        }
    }

    void OnZoomExtents(object sender, RoutedEventArgs e) => Canvas?.ZoomExtents();
    void OnToggleGrid(object sender, RoutedEventArgs e) { if (Canvas != null) { Canvas.GridOn = TgGrid.IsChecked == true; Canvas.InvalidateVisual(); } }
    void OnToggleSnap(object sender, RoutedEventArgs e) { if (Canvas != null) Canvas.SnapOn = TgSnap.IsChecked == true; }
    void OnToggleOrtho(object sender, RoutedEventArgs e) { if (Canvas != null) Canvas.OrthoOn = TgOrtho.IsChecked == true; }
    void OnTogglePolar(object sender, RoutedEventArgs e) { if (Canvas != null) Canvas.PolarOn = TgPolar.IsChecked == true; }

    void OnOsnapMenuClick(object sender, RoutedEventArgs e)
    {
        OsnapMenu.PlacementTarget = BtnOsnapMenu;
        OsnapMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        OsnapMenu.IsOpen = true;
    }

    void OnOsnapItemChanged(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        OsnapFlags f = OsnapFlags.None;
        if (MiSnapEnd.IsChecked) f |= OsnapFlags.End;
        if (MiSnapMid.IsChecked) f |= OsnapFlags.Mid;
        if (MiSnapCen.IsChecked) f |= OsnapFlags.Center;
        if (MiSnapQuad.IsChecked) f |= OsnapFlags.Quadrant;
        if (MiSnapInt.IsChecked) f |= OsnapFlags.Intersection;
        if (MiSnapPerp.IsChecked) f |= OsnapFlags.Perpendicular;
        if (MiSnapNode.IsChecked) f |= OsnapFlags.Node;
        if (MiSnapIns.IsChecked) f |= OsnapFlags.Insert;
        if (MiSnapNear.IsChecked) f |= OsnapFlags.Nearest;
        Canvas.Osnap = f;
    }

    void OnShowHelp(object sender, RoutedEventArgs e) => Log(CommandRegistry.HelpText);

    // ==================== AI & MCP, Cập nhật .zip, Plugins, Fonts, Properties, Find ====================
    void OnToggleAiChat(object sender, RoutedEventArgs e)
    {
#if ENABLE_MCP
        AiChatHost.Visibility = AiChatHost.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
#endif
    }

    void OnOpenMcpConfig(object sender, RoutedEventArgs e)
    {
#if ENABLE_MCP
        var dlg = new McpConfigDialog(_mcpBridge?.IsRunning == true) { Owner = this };
        dlg.ShowDialog();
#endif
    }

    void OnToggleMcpBridge(object sender, RoutedEventArgs e)
    {
#if ENABLE_MCP
        if (_mcpBridge == null) return;
        if (_mcpBridge.IsRunning)
        {
            _mcpBridge.Stop();
            BtnToggleMcp.Content = "○ Cầu nối MCP: Đã tắt";
            Log("[MCP Bridge] Đã dừng cầu nối AI.");
        }
        else if (_mcpBridge.Start())
        {
            BtnToggleMcp.Content = $"● Cầu nối MCP: Đang bật ({_mcpBridge.Port})";
            Log($"[MCP Bridge] Đang chạy tại http://127.0.0.1:{_mcpBridge.Port}/");
        }
#endif
    }

    void OnRunAiPlugins(object sender, RoutedEventArgs e)
    {
#if ENABLE_MCP
        var tools = PluginUpdateService.LoadTools();
        if (tools.Count == 0)
        {
            MessageBox.Show(this,
                $"Chưa có công cụ bổ sung nào trong thư mục:\n{PluginUpdateService.PluginsDir}\n\n" +
                "Khi kết nối Claude / Codex / Gemini qua MCP, AI có thể gọi công cụ `ancad_add_custom_tool` để tự viết bổ sung công cụ mới vào thư mục này.",
                "Công cụ AI bổ sung (Plugins)", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string list = string.Join("\n", tools.Select((t, i) => $"{i + 1}. {t.Name} — {t.Description} ({t.Author})"));
        var ask = InputFieldsDialog.Ask(this, "Chạy công cụ AI bổ sung (Plugins)",
            new[] { $"Danh sách:\n{list}\n\nNhập tên công cụ cần chạy:" }, new[] { tools[0].Name });
        if (ask == null || string.IsNullOrWhiteSpace(ask[0])) return;
        try
        {
            string json = System.Text.Json.JsonSerializer.Serialize(new { name = ask[0].Trim() });
            using var jd = System.Text.Json.JsonDocument.Parse(json);
            _mcpBridge.ExecuteTool("run_custom_tool", jd.RootElement);
            Log($"Đã chạy plugin AI: {ask[0].Trim()}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi chạy plugin:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
#endif
    }

    void OnExportUpdateZip(object sender, RoutedEventArgs e)
    {
        try
        {
            string stdZip = PluginUpdateService.CreateUpdateZip(null, null, "standard");
#if ENABLE_MCP
            string mcpZip = PluginUpdateService.CreateUpdateZip(null, null, "ai_mcp");
            Log($"Đã xuất 2 gói cập nhật:\n• Bản không MCP: {stdZip}\n• Bản có MCP: {mcpZip}");
            MessageBox.Show(this,
                $"Đã xuất đồng thời 2 gói cập nhật riêng biệt ra máy tính:\n\n" +
                $"1) Bản Standard (KHÔNG có MCP):\n{stdZip}\n\n" +
                $"2) Bản AI & MCP (CÓ MCP):\n{mcpZip}",
                "Xuất bản cập nhật thành công", MessageBoxButton.OK, MessageBoxImage.Information);
#else
            Log($"Đã xuất gói cập nhật Standard (không MCP): {stdZip}");
            MessageBox.Show(this, $"Đã xuất gói cập nhật bản Standard (không MCP):\n{stdZip}", "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
#endif
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi xuất gói cập nhật:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void OnCheckDriveUpdate(object sender, RoutedEventArgs e)
    {
#if ENABLE_MCP
        const bool isStandard = false;
#else
        const bool isStandard = true;
#endif
        var dlg = new OnlineUpdateDialog(isStandard, () => OnApplyUpdateZip(null, null)) { Owner = this };
        dlg.ShowDialog();
    }

    void OnApplyUpdateZip(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Chọn gói cập nhật AnCAD (.zip)",
            Filter = "Gói cập nhật AnCAD (*.zip)|*.zip"
        };
        if (ofd.ShowDialog(this) != true) return;

        string summary = UpdaterService.ReadZipSummary(ofd.FileName);
#if ENABLE_MCP
        const bool isStandard = false;
        string editionNote = "Bản AI & MCP";
#else
        const bool isStandard = true;
        string editionNote = "Bản Standard (tự động lọc bỏ hoàn toàn mọi thành phần MCP)";
#endif
        var confirm = MessageBox.Show(this,
            $"Xác nhận áp dụng gói cập nhật cho {editionNote}?\n\n{summary}\nTệp: {ofd.FileName}",
            "Cập nhật phần mềm AnCAD", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var res = UpdaterService.ApplyUpdateZip(ofd.FileName, isStandard);
            MessageBox.Show(this, res.Message, res.Success ? "Cập nhật thành công" : "Thông báo",
                MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            if (res.Success && res.RequiresRestart)
            {
                Application.Current.Shutdown();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi khi áp dụng gói cập nhật:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void OnOpenFontsFolder(object sender, RoutedEventArgs e)
    {
        VnFontHelper.ReloadLocalFonts();
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", VnFontHelper.LocalFontsDir) { UseShellExecute = true });
        }
        catch { }
        Log($"Thư mục Fonts: {VnFontHelper.LocalFontsDir} (chép thêm tệp .ttf / .otf / .shx vào đây rồi mở lại bản vẽ).");
    }

    void OnOpenProperties(object sender, RoutedEventArgs e)
    {
        if (Canvas == null || Canvas.Selection.Count == 0)
        {
            MessageBox.Show(this, "Vui lòng chọn ít nhất một đối tượng trước khi mở Thuộc tính (Ctrl+1).", "Thuộc tính", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new PropertiesDialog(Doc, Canvas.Selection.ToList()) { Owner = this };
        dlg.ShowDialog();
    }

    void OnOpenFindText(object sender, RoutedEventArgs e)
    {
        if (Canvas == null) return;
        var dlg = new FindTextDialog(Canvas) { Owner = this };
        dlg.ShowDialog();
    }
}
