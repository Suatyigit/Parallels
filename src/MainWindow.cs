using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ParallelsApp
{
    public sealed class MainWindow : Window
    {
        private readonly DownloadEngine _engine;
        private readonly LocalBridgeServer _bridge;
        private string _defaultSaveDir;

        private StackPanel _listPanel;
        private Border _emptyStateCard;
        private TextBlock _totalSpeedText;
        private TextBlock _activeSummaryText;
        private TextBlock _bridgeStatusText;
        private Border _headerModePill;
        private TextBlock _headerModeText;
        private Button _channelToggleBtn;
        private TextBox _speedLimitBox;
        private ComboBox _speedUnitCombo;
        private TextBlock _speedLimitBadge;

        private readonly Dictionary<string, DownloadRowControls> _rowMap = new Dictionary<string, DownloadRowControls>();
        private readonly Queue<CapturePayload> _pendingCaptures = new Queue<CapturePayload>();
        private bool _confirmDialogOpen;

        private sealed class DownloadRowControls
        {
            public Border RootCard;
            public TextBlock FileNameText;
            public TextBlock StatusBadgeText;
            public Border StatusBadgeBorder;
            public TextBlock SourceTargetText;
            public ProgressBar MainProgressBar;
            public Grid SegmentGrid;
            public List<ProgressBar> SegmentBars = new List<ProgressBar>();
            public TextBlock MetricsText;
            public Button PauseResumeBtn;
            public Button CancelBtn;
            public Button OpenFileBtn;
            public Button OpenFolderBtn;
            public Button RemoveBtn;
        }

        public MainWindow(string[] startupArgs)
        {
            _defaultSaveDir = KnownFolders.GetWindowsDownloadsPath();
            _engine = new DownloadEngine();
            _engine.MaxConcurrentFiles = DownloadEngine.DefaultMaxConcurrentFiles;
            _engine.SegmentsPerFile = DownloadEngine.StandardSegmentsPerFile;

            _bridge = new LocalBridgeServer(LocalBridgeServer.DefaultPort);

            Title = "Parallels — Hızlı Paralel İndirme Yöneticisi";
            Width = 980;
            Height = 650;
            MinWidth = 820;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BrushFromHex("#0B1120");
            Foreground = BrushFromHex("#F8FAFC");
            FontFamily = new FontFamily("Segoe UI");

            BuildMainLayout();
            UpdateChannelModeVisuals();

            _engine.ItemUpdated += OnEngineItemUpdated;
            _bridge.CaptureReceived += OnBridgeCaptureReceived;
            _bridge.FocusRequested += OnBridgeFocusRequested;

            bool bridgeStarted = _bridge.Start();
            UpdateBridgeIndicator(bridgeStarted);

            DispatcherTimer uiTimer = new DispatcherTimer();
            uiTimer.Interval = TimeSpan.FromMilliseconds(350);
            uiTimer.Tick += delegate(object s, EventArgs e) { RefreshSummaryHeader(); };
            uiTimer.Start();

            Loaded += delegate(object s, RoutedEventArgs e)
            {
                if (startupArgs != null && startupArgs.Length > 0 && !string.IsNullOrWhiteSpace(startupArgs[0]))
                {
                    Uri argUri;
                    if (Uri.TryCreate(startupArgs[0].Trim(), UriKind.Absolute, out argUri) &&
                        (argUri.Scheme == "http" || argUri.Scheme == "https"))
                    {
                        CapturePayload cp = new CapturePayload();
                        cp.url = argUri.AbsoluteUri;
                        EnqueueConfirmation(cp);
                    }
                }
            };

            Closing += OnWindowClosing;
        }

        private void BuildMainLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 1. Top Header
            Border headerBorder = new Border();
            headerBorder.Background = BrushFromHex("#111827");
            headerBorder.BorderBrush = BrushFromHex("#1E293B");
            headerBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            headerBorder.Padding = new Thickness(22, 16, 22, 16);

            Grid headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleStack = new StackPanel();
            StackPanel titleLine = new StackPanel { Orientation = Orientation.Horizontal };

            TextBlock brand = new TextBlock();
            brand.Text = "PARALLELS";
            brand.FontSize = 21;
            brand.FontWeight = FontWeights.Bold;
            brand.Foreground = BrushFromHex("#60A5FA");
            titleLine.Children.Add(brand);

            _headerModePill = new Border();
            _headerModePill.Background = BrushFromHex("#1E3A8A");
            _headerModePill.CornerRadius = new CornerRadius(6);
            _headerModePill.Padding = new Thickness(9, 3, 9, 3);
            _headerModePill.Margin = new Thickness(10, 0, 0, 0);
            _headerModePill.VerticalAlignment = VerticalAlignment.Center;
            _headerModePill.Cursor = System.Windows.Input.Cursors.Hand;
            _headerModePill.ToolTip = "8 Parça ve 16 Parça arasında geçiş yapmak için tıklayın";
            _headerModePill.MouseLeftButtonUp += delegate(object s, System.Windows.Input.MouseButtonEventArgs e)
            {
                ToggleChannelMode();
            };

            _headerModeText = new TextBlock();
            _headerModeText.FontSize = 11.5;
            _headerModeText.FontWeight = FontWeights.SemiBold;
            _headerModeText.Foreground = BrushFromHex("#BFDBFE");
            _headerModePill.Child = _headerModeText;
            titleLine.Children.Add(_headerModePill);

            titleStack.Children.Add(titleLine);

            TextBlock subtitle = new TextBlock();
            subtitle.Text = "Dinamik Parça Bölme • Tek Tıkla 8 / 16 Kanal Geçişi • Kaynak Doğrulama Kalkanı";
            subtitle.FontSize = 12;
            subtitle.Foreground = BrushFromHex("#94A3B8");
            subtitle.Margin = new Thickness(0, 3, 0, 0);
            titleStack.Children.Add(subtitle);

            Grid.SetColumn(titleStack, 0);
            headerGrid.Children.Add(titleStack);

            StackPanel rightStats = new StackPanel();
            rightStats.HorizontalAlignment = HorizontalAlignment.Right;
            rightStats.VerticalAlignment = VerticalAlignment.Center;

            _totalSpeedText = new TextBlock();
            _totalSpeedText.Text = "Toplam Hız: 0 KB/sn";
            _totalSpeedText.FontSize = 15;
            _totalSpeedText.FontWeight = FontWeights.Bold;
            _totalSpeedText.Foreground = BrushFromHex("#38BDF8");
            _totalSpeedText.HorizontalAlignment = HorizontalAlignment.Right;
            rightStats.Children.Add(_totalSpeedText);

            _bridgeStatusText = new TextBlock();
            _bridgeStatusText.FontSize = 11.5;
            _bridgeStatusText.Margin = new Thickness(0, 3, 0, 0);
            _bridgeStatusText.HorizontalAlignment = HorizontalAlignment.Right;
            rightStats.Children.Add(_bridgeStatusText);

            Grid.SetColumn(rightStats, 1);
            headerGrid.Children.Add(rightStats);
            headerBorder.Child = headerGrid;

            Grid.SetRow(headerBorder, 0);
            root.Children.Add(headerBorder);

            // 2. Action, Channel Toggle & Speed Limit Toolbar
            Border toolBorder = new Border();
            toolBorder.Background = BrushFromHex("#0F172A");
            toolBorder.BorderBrush = BrushFromHex("#1E293B");
            toolBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            toolBorder.Padding = new Thickness(22, 11, 22, 11);

            Grid toolGrid = new Grid();
            toolGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel leftBtns = new StackPanel { Orientation = Orientation.Horizontal };

            Button addBtn = CreateActionButton("+ Yeni İndirme", "#2563EB", "#FFFFFF");
            addBtn.FontWeight = FontWeights.SemiBold;
            addBtn.Click += OnManualAddClick;
            leftBtns.Children.Add(addBtn);

            // One-Click 8 <-> 16 Channel Toggle Button
            _channelToggleBtn = CreateActionButton("Mod: 8 Parça ⇄ 16 Parça", "#1E3A8A", "#BFDBFE");
            _channelToggleBtn.FontWeight = FontWeights.SemiBold;
            _channelToggleBtn.Margin = new Thickness(8, 0, 0, 0);
            _channelToggleBtn.ToolTip = "Tek tıkla 8 Parça (Standart) ve 16 Parça (Dinamik Turbo) arasında geçiş yapın";
            _channelToggleBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                ToggleChannelMode();
            };
            leftBtns.Children.Add(_channelToggleBtn);

            Button openDownloadsBtn = CreateActionButton("İndirilenler Klasörü", "#1E293B", "#E2E8F0");
            openDownloadsBtn.Margin = new Thickness(8, 0, 0, 0);
            openDownloadsBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                OpenDirectoryInExplorer(_defaultSaveDir);
            };
            leftBtns.Children.Add(openDownloadsBtn);

            Button clearDoneBtn = CreateActionButton("Temizle", "#1E293B", "#CBD5E1");
            clearDoneBtn.Margin = new Thickness(8, 0, 0, 0);
            clearDoneBtn.ToolTip = "Tamamlanan indirmeleri listeden temizle";
            clearDoneBtn.Click += OnClearCompletedClick;
            leftBtns.Children.Add(clearDoneBtn);

            Grid.SetColumn(leftBtns, 0);
            toolGrid.Children.Add(leftBtns);

            // Speed Limit Controls (Default: Unlimited)
            StackPanel speedPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _speedLimitBadge = new TextBlock();
            _speedLimitBadge.Text = "Hız Sınırı: Sınırsız";
            _speedLimitBadge.FontSize = 12;
            _speedLimitBadge.FontWeight = FontWeights.SemiBold;
            _speedLimitBadge.Foreground = BrushFromHex("#4ADE80");
            _speedLimitBadge.VerticalAlignment = VerticalAlignment.Center;
            _speedLimitBadge.Margin = new Thickness(0, 0, 8, 0);
            speedPanel.Children.Add(_speedLimitBadge);

            _speedLimitBox = new TextBox();
            _speedLimitBox.Width = 58;
            _speedLimitBox.Height = 28;
            _speedLimitBox.Text = "";
            _speedLimitBox.ToolTip = "Sayı girin (0 veya boş = Sınırsız)";
            _speedLimitBox.Background = BrushFromHex("#1E293B");
            _speedLimitBox.Foreground = BrushFromHex("#F8FAFC");
            _speedLimitBox.CaretBrush = Brushes.White;
            _speedLimitBox.BorderBrush = BrushFromHex("#334155");
            _speedLimitBox.VerticalContentAlignment = VerticalAlignment.Center;
            _speedLimitBox.Padding = new Thickness(6, 2, 6, 2);
            speedPanel.Children.Add(_speedLimitBox);

            _speedUnitCombo = new ComboBox();
            _speedUnitCombo.Width = 72;
            _speedUnitCombo.Height = 28;
            _speedUnitCombo.Margin = new Thickness(5, 0, 0, 0);
            _speedUnitCombo.Items.Add("MB/sn");
            _speedUnitCombo.Items.Add("KB/sn");
            _speedUnitCombo.SelectedIndex = 0;
            _speedUnitCombo.VerticalContentAlignment = VerticalAlignment.Center;
            speedPanel.Children.Add(_speedUnitCombo);

            Button applySpeedBtn = CreateSmallButton("Uygula", "#334155", "#F8FAFC");
            applySpeedBtn.Margin = new Thickness(6, 0, 0, 0);
            applySpeedBtn.Click += OnApplySpeedLimitClick;
            speedPanel.Children.Add(applySpeedBtn);

            Button unlimitedBtn = CreateSmallButton("Sınırsız", "#1E293B", "#94A3B8");
            unlimitedBtn.Margin = new Thickness(5, 0, 0, 0);
            unlimitedBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                _speedLimitBox.Text = "";
                _engine.Limiter.LimitBytesPerSecond = 0;
                _speedLimitBadge.Text = "Hız Sınırı: Sınırsız";
                _speedLimitBadge.Foreground = BrushFromHex("#4ADE80");
            };
            speedPanel.Children.Add(unlimitedBtn);

            Grid.SetColumn(speedPanel, 2);
            toolGrid.Children.Add(speedPanel);
            toolBorder.Child = toolGrid;

            Grid.SetRow(toolBorder, 1);
            root.Children.Add(toolBorder);

            // 3. Scrollable Download List
            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.Padding = new Thickness(22, 16, 22, 16);

            _listPanel = new StackPanel();
            _emptyStateCard = BuildEmptyStateCard();
            _listPanel.Children.Add(_emptyStateCard);

            scroll.Content = _listPanel;
            Grid.SetRow(scroll, 2);
            root.Children.Add(scroll);

            // 4. Footer Status Bar
            Border footer = new Border();
            footer.Background = BrushFromHex("#111827");
            footer.BorderBrush = BrushFromHex("#1E293B");
            footer.BorderThickness = new Thickness(0, 1, 0, 0);
            footer.Padding = new Thickness(22, 8, 22, 8);

            Grid footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _activeSummaryText = new TextBlock();
            _activeSummaryText.Text = "Hazır • Varsayılan Kayıt Yeri: " + _defaultSaveDir;
            _activeSummaryText.FontSize = 11.5;
            _activeSummaryText.Foreground = BrushFromHex("#94A3B8");
            Grid.SetColumn(_activeSummaryText, 0);
            footerGrid.Children.Add(_activeSummaryText);

            TextBlock integrityNote = new TextBlock();
            integrityNote.Text = "Dinamik Parça Bölme ve Bütünlük Kontrolü: Aktif";
            integrityNote.FontSize = 11.5;
            integrityNote.Foreground = BrushFromHex("#64748B");
            Grid.SetColumn(integrityNote, 1);
            footerGrid.Children.Add(integrityNote);

            footer.Child = footerGrid;
            Grid.SetRow(footer, 3);
            root.Children.Add(footer);

            Content = root;
        }

        private void ToggleChannelMode()
        {
            if (_engine.SegmentsPerFile == DownloadEngine.StandardSegmentsPerFile)
            {
                _engine.SegmentsPerFile = DownloadEngine.TurboSegmentsPerFile;
            }
            else
            {
                _engine.SegmentsPerFile = DownloadEngine.StandardSegmentsPerFile;
            }
            UpdateChannelModeVisuals();
        }

        private void UpdateChannelModeVisuals()
        {
            bool isTurbo = (_engine.SegmentsPerFile >= DownloadEngine.TurboSegmentsPerFile);
            if (isTurbo)
            {
                _channelToggleBtn.Content = "Mod: 16 Parça Turbo  (8'e Geç)";
                _channelToggleBtn.Background = BrushFromHex("#065F46");
                _channelToggleBtn.Foreground = BrushFromHex("#A7F3D0");
                _channelToggleBtn.BorderBrush = BrushFromHex("#10B981");

                _headerModePill.Background = BrushFromHex("#065F46");
                _headerModeText.Foreground = BrushFromHex("#A7F3D0");
                _headerModeText.Text = "16 Parça Turbo × 4 Eşzamanlı Dosya";
            }
            else
            {
                _channelToggleBtn.Content = "Mod: 8 Parça  (16'ya Geç)";
                _channelToggleBtn.Background = BrushFromHex("#1E3A8A");
                _channelToggleBtn.Foreground = BrushFromHex("#BFDBFE");
                _channelToggleBtn.BorderBrush = BrushFromHex("#3B82F6");

                _headerModePill.Background = BrushFromHex("#1E3A8A");
                _headerModeText.Foreground = BrushFromHex("#BFDBFE");
                _headerModeText.Text = "8 Parça Standart × 4 Eşzamanlı Dosya";
            }
        }

        private Border BuildEmptyStateCard()
        {
            Border card = new Border();
            card.Background = BrushFromHex("#111827");
            card.BorderBrush = BrushFromHex("#1E293B");
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(10);
            card.Padding = new Thickness(28, 36, 28, 36);
            card.Margin = new Thickness(0, 12, 0, 0);

            StackPanel sp = new StackPanel();
            sp.HorizontalAlignment = HorizontalAlignment.Center;

            TextBlock title = new TextBlock();
            title.Text = "İndirme Kuyruğu Hazır";
            title.FontSize = 17;
            title.FontWeight = FontWeights.SemiBold;
            title.Foreground = BrushFromHex("#E2E8F0");
            title.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(title);

            TextBlock desc = new TextBlock();
            desc.Text = "Google Chrome üzerinden bir dosya indirmeye başladığınızda Parallels adresi otomatik yakalar.\nÜstteki 'Mod: 8 Parça / 16 Parça Turbo' düğmesi ile tek tıkla kanal sayısını anında değiştirebilirsiniz.";
            desc.FontSize = 13;
            desc.Foreground = BrushFromHex("#94A3B8");
            desc.TextAlignment = TextAlignment.Center;
            desc.TextWrapping = TextWrapping.Wrap;
            desc.Margin = new Thickness(0, 8, 0, 0);
            sp.Children.Add(desc);

            card.Child = sp;
            return card;
        }

        private void UpdateBridgeIndicator(bool active)
        {
            if (active)
            {
                _bridgeStatusText.Text = "● Chrome Eklenti Köprüsü Aktif (Port " + LocalBridgeServer.DefaultPort + ")";
                _bridgeStatusText.Foreground = BrushFromHex("#4ADE80");
            }
            else
            {
                _bridgeStatusText.Text = "● Chrome Köprüsü Başlatılamadı (Port " + LocalBridgeServer.DefaultPort + " kullanımda)";
                _bridgeStatusText.Foreground = BrushFromHex("#F87171");
            }
        }

        private void OnBridgeFocusRequested()
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                BringWindowToFront();
            }));
        }

        private void OnBridgeCaptureReceived(CapturePayload payload)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                EnqueueConfirmation(payload);
            }));
        }

        private void EnqueueConfirmation(CapturePayload payload)
        {
            _pendingCaptures.Enqueue(payload);
            ProcessNextConfirmation();
        }

        private void ProcessNextConfirmation()
        {
            if (_confirmDialogOpen || _pendingCaptures.Count == 0)
            {
                return;
            }

            _confirmDialogOpen = true;
            try
            {
                while (_pendingCaptures.Count > 0)
                {
                    CapturePayload next = _pendingCaptures.Dequeue();
                    BringWindowToFront();

                    ConfirmDialog dlg = new ConfirmDialog(this, next, _defaultSaveDir, _engine.SegmentsPerFile);
                    bool? confirmed = dlg.ShowDialog();
                    if (confirmed == true)
                    {
                        _defaultSaveDir = dlg.ConfirmedSaveDirectory;
                        _engine.EnqueueDownload(
                            dlg.ConfirmedUrl,
                            dlg.ConfirmedFinalUrl,
                            next.referrer,
                            next.tabUrl,
                            next.userAgent,
                            dlg.ConfirmedSaveDirectory,
                            dlg.ConfirmedFileName,
                            dlg.ConfirmedTotalBytes,
                            dlg.ConfirmedSupportsRanges);
                    }
                }
            }
            finally
            {
                _confirmDialogOpen = false;
            }
        }

        private void OnManualAddClick(object sender, RoutedEventArgs e)
        {
            CapturePayload payload = new CapturePayload();
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = (Clipboard.GetText() ?? "").Trim();
                    Uri clipUri;
                    if (Uri.TryCreate(clip, UriKind.Absolute, out clipUri) &&
                        (string.Equals(clipUri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(clipUri.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
                    {
                        payload.url = clip;
                    }
                }
            }
            catch
            {
            }

            EnqueueConfirmation(payload);
        }

        private void OnApplySpeedLimitClick(object sender, RoutedEventArgs e)
        {
            string raw = (_speedLimitBox.Text ?? "").Trim().Replace(',', '.');
            if (string.IsNullOrEmpty(raw))
            {
                _engine.Limiter.LimitBytesPerSecond = 0;
                _speedLimitBadge.Text = "Hız Sınırı: Sınırsız";
                _speedLimitBadge.Foreground = BrushFromHex("#4ADE80");
                return;
            }

            double val;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val) || val <= 0)
            {
                _engine.Limiter.LimitBytesPerSecond = 0;
                _speedLimitBox.Text = "";
                _speedLimitBadge.Text = "Hız Sınırı: Sınırsız";
                _speedLimitBadge.Foreground = BrushFromHex("#4ADE80");
                return;
            }

            bool isMb = (_speedUnitCombo.SelectedIndex == 0);
            long bytesPerSec = (long)(val * (isMb ? (1024.0 * 1024.0) : 1024.0));
            _engine.Limiter.LimitBytesPerSecond = bytesPerSec;
            _speedLimitBadge.Text = "Hız Sınırı: " + FormatUtils.FormatSpeed(bytesPerSec);
            _speedLimitBadge.Foreground = BrushFromHex("#FBBF24");
        }

        private void OnClearCompletedClick(object sender, RoutedEventArgs e)
        {
            List<DownloadItem> snap = _engine.GetSnapshot();
            for (int i = 0; i < snap.Count; i++)
            {
                DownloadItem item = snap[i];
                if (item.Status == DownloadStatus.Completed || item.Status == DownloadStatus.Canceled)
                {
                    RemoveRowVisual(item.Id);
                    _engine.Cancel(item.Id, true);
                }
            }
            UpdateEmptyStateVisibility();
        }

        private void OnEngineItemUpdated(DownloadItem item)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                UpdateOrInsertRow(item);
                RefreshSummaryHeader();
            }));
        }

        private void UpdateOrInsertRow(DownloadItem item)
        {
            if (item.Status == DownloadStatus.Canceled && !_engine.GetSnapshot().Contains(item))
            {
                RemoveRowVisual(item.Id);
                UpdateEmptyStateVisibility();
                return;
            }

            DownloadRowControls row;
            if (!_rowMap.TryGetValue(item.Id, out row))
            {
                row = CreateRowVisual(item);
                _rowMap[item.Id] = row;
                _listPanel.Children.Insert(0, row.RootCard);
            }

            BindRowData(row, item);
            UpdateEmptyStateVisibility();
        }

        private void RemoveRowVisual(string id)
        {
            DownloadRowControls row;
            if (_rowMap.TryGetValue(id, out row))
            {
                _listPanel.Children.Remove(row.RootCard);
                _rowMap.Remove(id);
            }
        }

        private void UpdateEmptyStateVisibility()
        {
            _emptyStateCard.Visibility = (_rowMap.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
        }

        private DownloadRowControls CreateRowVisual(DownloadItem item)
        {
            DownloadRowControls rc = new DownloadRowControls();

            Border card = new Border();
            card.Background = BrushFromHex("#111827");
            card.BorderBrush = BrushFromHex("#1F2937");
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(10);
            card.Padding = new Thickness(16, 13, 16, 13);
            card.Margin = new Thickness(0, 0, 0, 10);
            rc.RootCard = card;

            StackPanel stack = new StackPanel();

            Grid topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            rc.FileNameText = new TextBlock();
            rc.FileNameText.FontSize = 14.5;
            rc.FileNameText.FontWeight = FontWeights.SemiBold;
            rc.FileNameText.Foreground = BrushFromHex("#F8FAFC");
            rc.FileNameText.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(rc.FileNameText, 0);
            topRow.Children.Add(rc.FileNameText);

            rc.StatusBadgeBorder = new Border();
            rc.StatusBadgeBorder.CornerRadius = new CornerRadius(5);
            rc.StatusBadgeBorder.Padding = new Thickness(8, 2, 8, 2);
            rc.StatusBadgeBorder.Margin = new Thickness(10, 0, 0, 0);
            rc.StatusBadgeText = new TextBlock();
            rc.StatusBadgeText.FontSize = 11.5;
            rc.StatusBadgeText.FontWeight = FontWeights.SemiBold;
            rc.StatusBadgeBorder.Child = rc.StatusBadgeText;
            Grid.SetColumn(rc.StatusBadgeBorder, 1);
            topRow.Children.Add(rc.StatusBadgeBorder);

            stack.Children.Add(topRow);

            rc.SourceTargetText = new TextBlock();
            rc.SourceTargetText.FontSize = 11.5;
            rc.SourceTargetText.Foreground = BrushFromHex("#94A3B8");
            rc.SourceTargetText.Margin = new Thickness(0, 3, 0, 8);
            rc.SourceTargetText.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(rc.SourceTargetText);

            rc.MainProgressBar = new ProgressBar();
            rc.MainProgressBar.Height = 9;
            rc.MainProgressBar.Minimum = 0;
            rc.MainProgressBar.Maximum = 100;
            rc.MainProgressBar.Background = BrushFromHex("#1E293B");
            rc.MainProgressBar.Foreground = BrushFromHex("#3B82F6");
            rc.MainProgressBar.BorderThickness = new Thickness(0);
            stack.Children.Add(rc.MainProgressBar);

            rc.SegmentGrid = new Grid();
            rc.SegmentGrid.Margin = new Thickness(0, 4, 0, 8);
            stack.Children.Add(rc.SegmentGrid);

            Grid bottomRow = new Grid();
            bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            rc.MetricsText = new TextBlock();
            rc.MetricsText.FontSize = 12;
            rc.MetricsText.Foreground = BrushFromHex("#CBD5E1");
            rc.MetricsText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(rc.MetricsText, 0);
            bottomRow.Children.Add(rc.MetricsText);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal };

            string itemId = item.Id;

            rc.PauseResumeBtn = CreateSmallButton("Duraklat", "#334155", "#F8FAFC");
            rc.PauseResumeBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                HandlePauseOrResume(itemId);
            };
            actions.Children.Add(rc.PauseResumeBtn);

            rc.CancelBtn = CreateSmallButton("İptal", "#7F1D1D", "#FECACA");
            rc.CancelBtn.Margin = new Thickness(6, 0, 0, 0);
            rc.CancelBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                _engine.Cancel(itemId, true);
                RemoveRowVisual(itemId);
                UpdateEmptyStateVisibility();
            };
            actions.Children.Add(rc.CancelBtn);

            rc.OpenFileBtn = CreateSmallButton("Dosyayı Aç", "#1D4ED8", "#FFFFFF");
            rc.OpenFileBtn.Margin = new Thickness(6, 0, 0, 0);
            rc.OpenFileBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                OpenCompletedFile(itemId, false);
            };
            actions.Children.Add(rc.OpenFileBtn);

            rc.OpenFolderBtn = CreateSmallButton("Klasörde Göster", "#334155", "#E2E8F0");
            rc.OpenFolderBtn.Margin = new Thickness(6, 0, 0, 0);
            rc.OpenFolderBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                OpenCompletedFile(itemId, true);
            };
            actions.Children.Add(rc.OpenFolderBtn);

            rc.RemoveBtn = CreateSmallButton("Kaldır", "#1E293B", "#94A3B8");
            rc.RemoveBtn.Margin = new Thickness(6, 0, 0, 0);
            rc.RemoveBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                _engine.Cancel(itemId, true);
                RemoveRowVisual(itemId);
                UpdateEmptyStateVisibility();
            };
            actions.Children.Add(rc.RemoveBtn);

            Grid.SetColumn(actions, 1);
            bottomRow.Children.Add(actions);

            stack.Children.Add(bottomRow);
            card.Child = stack;

            return rc;
        }

        private void BindRowData(DownloadRowControls rc, DownloadItem item)
        {
            rc.FileNameText.Text = item.FileName;

            string srcLabel = string.IsNullOrEmpty(item.SourceHost) ? "Doğrudan" : item.SourceHost;
            string dstLabel = string.IsNullOrEmpty(item.TargetHost) ? FormatUtils.ExtractHost(item.Url) : item.TargetHost;
            rc.SourceTargetText.Text = "Kaynak: " + srcLabel + "   →   Sunucu: " + dstLabel + "   •   Kayıt: " + item.SaveDirectory;

            rc.MainProgressBar.Value = item.ProgressPercent;

            List<SegmentInfo> segSnap = item.GetSegmentsSnapshot();
            segSnap.Sort(delegate(SegmentInfo a, SegmentInfo b) { return a.Start.CompareTo(b.Start); });

            int displayBarCount = segSnap.Count > 1 ? Math.Min(segSnap.Count, 24) : 0;
            if (rc.SegmentBars.Count != displayBarCount)
            {
                rc.SegmentGrid.Children.Clear();
                rc.SegmentGrid.ColumnDefinitions.Clear();
                rc.SegmentBars.Clear();

                for (int i = 0; i < displayBarCount; i++)
                {
                    rc.SegmentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    ProgressBar sb = new ProgressBar();
                    sb.Height = 4;
                    sb.Minimum = 0;
                    sb.Maximum = 100;
                    sb.Background = BrushFromHex("#1E293B");
                    sb.Foreground = BrushFromHex("#38BDF8");
                    sb.BorderThickness = new Thickness(0);
                    sb.Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0);
                    Grid.SetColumn(sb, i);
                    rc.SegmentGrid.Children.Add(sb);
                    rc.SegmentBars.Add(sb);
                }
            }

            for (int i = 0; i < displayBarCount && i < segSnap.Count; i++)
            {
                rc.SegmentBars[i].Value = segSnap[i].ProgressRatio * 100.0;
            }
            rc.SegmentGrid.Visibility = displayBarCount > 1 ? Visibility.Visible : Visibility.Collapsed;

            long dl = item.DownloadedBytes;
            string sizePart = item.TotalBytes > 0
                ? string.Format("{0} / {1} (%{2:0.0})", FormatUtils.FormatBytes(dl), FormatUtils.FormatBytes(item.TotalBytes), item.ProgressPercent)
                : FormatUtils.FormatBytes(dl);

            switch (item.Status)
            {
                case DownloadStatus.Queued:
                    SetBadge(rc, "Sırada (" + item.SegmentCount + " Parça)", "#1E293B", "#CBD5E1");
                    rc.MetricsText.Text = sizePart + "   •   Sıra bekleniyor";
                    rc.MainProgressBar.Foreground = BrushFromHex("#64748B");
                    break;

                case DownloadStatus.Probing:
                    SetBadge(rc, "Sunucuya Bağlanıyor", "#1E3A8A", "#BFDBFE");
                    rc.MetricsText.Text = "Sunucu ve parça yapısı hazırlanıyor...";
                    rc.MainProgressBar.Foreground = BrushFromHex("#3B82F6");
                    break;

                case DownloadStatus.Downloading:
                    int shownChannels = item.ActiveChannelCount > 0 ? item.ActiveChannelCount : item.SegmentCount;
                    string chText = shownChannels > 1 ? (shownChannels + " Aktif Kanal") : "Tek Kanal";
                    bool turboBadge = shownChannels > 8;
                    SetBadge(
                        rc,
                        "İndiriliyor • " + chText,
                        turboBadge ? "#065F46" : "#1E3A8A",
                        turboBadge ? "#A7F3D0" : "#93C5FD");
                    rc.MetricsText.Text = string.Format("{0}   •   Hız: {1}   •   Kalan: {2}",
                        sizePart,
                        FormatUtils.FormatSpeed(item.SpeedBytesPerSec),
                        FormatUtils.FormatEta(item.EtaSeconds));
                    rc.MainProgressBar.Foreground = BrushFromHex(turboBadge ? "#10B981" : "#3B82F6");
                    break;

                case DownloadStatus.Paused:
                    SetBadge(rc, "Duraklatıldı", "#422006", "#FDE68A");
                    rc.MetricsText.Text = sizePart + "   •   Kaldığı yerden devam etmeye hazır";
                    rc.MainProgressBar.Foreground = BrushFromHex("#F59E0B");
                    break;

                case DownloadStatus.Verifying:
                    SetBadge(rc, "Dosya Doğrulanıyor", "#312E81", "#C7D2FE");
                    rc.MetricsText.Text = "Parça boyutları ve dosya bütünlüğü kontrol ediliyor...";
                    rc.MainProgressBar.Foreground = BrushFromHex("#818CF8");
                    break;

                case DownloadStatus.Completed:
                    SetBadge(rc, "✓ Tamamlandı", "#052E16", "#86EFAC");
                    rc.MainProgressBar.Value = 100;
                    rc.MainProgressBar.Foreground = BrushFromHex("#22C55E");
                    rc.MetricsText.Text = FormatUtils.FormatBytes(item.TotalBytes > 0 ? item.TotalBytes : dl) + "   •   Bütünlük doğrulandı";
                    break;

                case DownloadStatus.Failed:
                    SetBadge(rc, "Hata Oluştu", "#450A0A", "#FCA5A5");
                    rc.MainProgressBar.Foreground = BrushFromHex("#EF4444");
                    rc.MetricsText.Text = "Hata: " + (string.IsNullOrEmpty(item.ErrorMessage) ? "Bağlantı kesildi" : item.ErrorMessage);
                    break;

                case DownloadStatus.Canceled:
                    SetBadge(rc, "İptal Edildi", "#1E293B", "#94A3B8");
                    rc.MetricsText.Text = "İndirme iptal edildi.";
                    break;
            }

            bool isActive = (item.Status == DownloadStatus.Downloading || item.Status == DownloadStatus.Probing || item.Status == DownloadStatus.Queued);
            bool isResumable = (item.Status == DownloadStatus.Paused || item.Status == DownloadStatus.Failed);
            bool isDone = (item.Status == DownloadStatus.Completed);

            rc.PauseResumeBtn.Visibility = (isActive || isResumable) ? Visibility.Visible : Visibility.Collapsed;
            rc.PauseResumeBtn.Content = isResumable ? "Devam Et" : "Duraklat";

            rc.CancelBtn.Visibility = (isActive || isResumable) ? Visibility.Visible : Visibility.Collapsed;
            rc.OpenFileBtn.Visibility = isDone ? Visibility.Visible : Visibility.Collapsed;
            rc.OpenFolderBtn.Visibility = isDone ? Visibility.Visible : Visibility.Collapsed;
            rc.RemoveBtn.Visibility = isDone ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetBadge(DownloadRowControls rc, string text, string bgHex, string fgHex)
        {
            rc.StatusBadgeText.Text = text;
            rc.StatusBadgeBorder.Background = BrushFromHex(bgHex);
            rc.StatusBadgeText.Foreground = BrushFromHex(fgHex);
        }

        private void HandlePauseOrResume(string id)
        {
            List<DownloadItem> snap = _engine.GetSnapshot();
            for (int i = 0; i < snap.Count; i++)
            {
                if (snap[i].Id == id)
                {
                    DownloadStatus st = snap[i].Status;
                    if (st == DownloadStatus.Paused || st == DownloadStatus.Failed)
                    {
                        _engine.Resume(id);
                    }
                    else
                    {
                        _engine.Pause(id);
                    }
                    break;
                }
            }
        }

        private void OpenCompletedFile(string id, bool revealInFolder)
        {
            List<DownloadItem> snap = _engine.GetSnapshot();
            for (int i = 0; i < snap.Count; i++)
            {
                if (snap[i].Id == id)
                {
                    string path = snap[i].TargetFilePath;
                    if (!File.Exists(path))
                    {
                        MessageBox.Show(this, "Dosya bulunamadı:\n" + path, "Parallels", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    try
                    {
                        if (revealInFolder)
                        {
                            Process.Start("explorer.exe", "/select,\"" + path + "\"");
                        }
                        else
                        {
                            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, "Dosya açılamadı:\n" + ex.Message, "Parallels", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    break;
                }
            }
        }

        private static void OpenDirectoryInExplorer(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch
            {
            }
        }

        private void RefreshSummaryHeader()
        {
            List<DownloadItem> snap = _engine.GetSnapshot();
            double totalSpeed = 0;
            int activeCount = 0;
            int completedCount = 0;

            for (int i = 0; i < snap.Count; i++)
            {
                DownloadItem it = snap[i];
                if (it.Status == DownloadStatus.Downloading || it.Status == DownloadStatus.Probing)
                {
                    activeCount++;
                    totalSpeed += it.SpeedBytesPerSec;
                }
                else if (it.Status == DownloadStatus.Completed)
                {
                    completedCount++;
                }
            }

            _totalSpeedText.Text = "Toplam Hız: " + FormatUtils.FormatSpeed(totalSpeed);
            _activeSummaryText.Text = string.Format(
                "Aktif Mod: {0} Parça   •   Aktif Dosya: {1}   •   Tamamlanan: {2}   •   Kayıt Yeri: {3}",
                _engine.SegmentsPerFile,
                activeCount,
                completedCount,
                _defaultSaveDir);
        }

        private void BringWindowToFront()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Show();
            Topmost = true;
            Activate();
            Topmost = false;
            Focus();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            List<DownloadItem> snap = _engine.GetSnapshot();
            bool hasActive = false;
            for (int i = 0; i < snap.Count; i++)
            {
                if (snap[i].Status == DownloadStatus.Downloading || snap[i].Status == DownloadStatus.Probing)
                {
                    hasActive = true;
                    break;
                }
            }

            if (hasActive)
            {
                MessageBoxResult res = MessageBox.Show(
                    this,
                    "Devam eden indirmeler var. Çıkarsanız indirmeler güvenli şekilde duraklatılır.\nÇıkmak istiyor musunuz?",
                    "Parallels",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            _engine.PauseAllForShutdown();
            _bridge.Dispose();
        }

        private static Button CreateActionButton(string text, string bgHex, string fgHex)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.Height = 32;
            btn.Padding = new Thickness(13, 0, 13, 0);
            btn.Background = BrushFromHex(bgHex);
            btn.Foreground = BrushFromHex(fgHex);
            btn.BorderBrush = BrushFromHex("#334155");
            btn.BorderThickness = new Thickness(1);
            btn.FontSize = 12.5;
            btn.Cursor = System.Windows.Input.Cursors.Hand;
            return btn;
        }

        private static Button CreateSmallButton(string text, string bgHex, string fgHex)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.Height = 27;
            btn.Padding = new Thickness(10, 0, 10, 0);
            btn.Background = BrushFromHex(bgHex);
            btn.Foreground = BrushFromHex(fgHex);
            btn.BorderBrush = BrushFromHex("#475569");
            btn.BorderThickness = new Thickness(1);
            btn.FontSize = 11.5;
            btn.Cursor = System.Windows.Input.Cursors.Hand;
            return btn;
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
