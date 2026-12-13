using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ParallelsApp
{
    public sealed class ConfirmDialog : Window
    {
        private readonly CapturePayload _payload;
        private readonly int _selectedChannelCount;
        private TextBox _urlBox;
        private Button _probeBtn;
        private TextBox _fileNameBox;
        private TextBox _folderBox;
        private TextBlock _sizeModeText;
        private TextBlock _sourceHostText;
        private TextBlock _targetHostText;
        private Border _guardBanner;
        private TextBlock _guardTitleText;
        private TextBlock _guardDescText;
        private Button _startBtn;

        private ProbeResult _latestProbe;
        private int _probeVersion;

        public string ConfirmedUrl { get; private set; }
        public string ConfirmedFinalUrl { get; private set; }
        public string ConfirmedFileName { get; private set; }
        public string ConfirmedSaveDirectory { get; private set; }
        public long ConfirmedTotalBytes { get; private set; }
        public bool ConfirmedSupportsRanges { get; private set; }

        public ConfirmDialog(Window owner, CapturePayload payload, string defaultSaveDir, int selectedChannelCount)
        {
            _payload = payload ?? new CapturePayload();
            _selectedChannelCount = selectedChannelCount < 1 ? 8 : selectedChannelCount;
            ConfirmedTotalBytes = _payload.fileSize > 0 ? _payload.fileSize : -1;
            ConfirmedSupportsRanges = false;
            ConfirmedSaveDirectory = defaultSaveDir;

            Title = "Parallels — Ana İndirme Onayı";
            Width = 590;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = owner != null && owner.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            if (owner != null && owner.IsVisible)
            {
                Owner = owner;
            }
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            Background = BrushFromHex("#0F172A");
            Foreground = BrushFromHex("#F8FAFC");
            FontFamily = new FontFamily("Segoe UI");

            BuildLayout(defaultSaveDir);

            Loaded += delegate(object s, RoutedEventArgs e)
            {
                Activate();
                if (!string.IsNullOrWhiteSpace(_urlBox.Text))
                {
                    StartProbeAsync(_urlBox.Text.Trim());
                }
                else
                {
                    _urlBox.Focus();
                }
            };
        }

        private void BuildLayout(string defaultSaveDir)
        {
            Border outer = new Border();
            outer.Padding = new Thickness(22);
            outer.Background = BrushFromHex("#0F172A");

            StackPanel root = new StackPanel();

            // Header
            TextBlock header = new TextBlock();
            header.Text = "Yeni İndirme Onayı";
            header.FontSize = 19;
            header.FontWeight = FontWeights.SemiBold;
            header.Foreground = BrushFromHex("#F8FAFC");
            root.Children.Add(header);

            TextBlock sub = new TextBlock();
            sub.Text = "İndirme başlamadan önce dosya kaynağını ve hedef sunucuyu doğrulayın. Başladıktan sonra kesintisiz tamamlanır.";
            sub.FontSize = 12.5;
            sub.Foreground = BrushFromHex("#94A3B8");
            sub.TextWrapping = TextWrapping.Wrap;
            sub.Margin = new Thickness(0, 4, 0, 14);
            root.Children.Add(sub);

            // URL Row
            root.Children.Add(CreateFieldLabel("İndirme Adresi (URL)"));
            Grid urlGrid = new Grid();
            urlGrid.Margin = new Thickness(0, 4, 0, 12);
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _urlBox = CreateStyledTextBox(_payload.url ?? "");
            Grid.SetColumn(_urlBox, 0);
            urlGrid.Children.Add(_urlBox);

            _probeBtn = CreateSecondaryButton("Doğrula");
            _probeBtn.Margin = new Thickness(8, 0, 0, 0);
            _probeBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                if (!string.IsNullOrWhiteSpace(_urlBox.Text))
                {
                    StartProbeAsync(_urlBox.Text.Trim());
                }
            };
            Grid.SetColumn(_probeBtn, 1);
            urlGrid.Children.Add(_probeBtn);
            root.Children.Add(urlGrid);

            // Guard / Domain Check Banner
            _guardBanner = new Border();
            _guardBanner.CornerRadius = new CornerRadius(8);
            _guardBanner.Padding = new Thickness(12, 10, 12, 10);
            _guardBanner.Margin = new Thickness(0, 0, 0, 12);
            _guardBanner.BorderThickness = new Thickness(1);
            _guardBanner.Background = BrushFromHex("#1E293B");
            _guardBanner.BorderBrush = BrushFromHex("#334155");

            StackPanel guardStack = new StackPanel();
            _guardTitleText = new TextBlock();
            _guardTitleText.FontSize = 13.5;
            _guardTitleText.FontWeight = FontWeights.SemiBold;
            _guardTitleText.Foreground = BrushFromHex("#E2E8F0");
            _guardTitleText.Text = "Sunucu kontrolü bekleniyor...";
            guardStack.Children.Add(_guardTitleText);

            _guardDescText = new TextBlock();
            _guardDescText.FontSize = 12;
            _guardDescText.Foreground = BrushFromHex("#CBD5E1");
            _guardDescText.TextWrapping = TextWrapping.Wrap;
            _guardDescText.Margin = new Thickness(0, 3, 0, 0);
            _guardDescText.Text = "İndirme adresini girip Doğrula düğmesine basın.";
            guardStack.Children.Add(_guardDescText);

            _guardBanner.Child = guardStack;
            root.Children.Add(_guardBanner);

            // Source vs Target Details Box
            Border infoCard = new Border();
            infoCard.Background = BrushFromHex("#1E293B");
            infoCard.BorderBrush = BrushFromHex("#334155");
            infoCard.BorderThickness = new Thickness(1);
            infoCard.CornerRadius = new CornerRadius(8);
            infoCard.Padding = new Thickness(12, 10, 12, 10);
            infoCard.Margin = new Thickness(0, 0, 0, 12);

            Grid infoGrid = new Grid();
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AddInfoRow(infoGrid, 0, "Bulunduğunuz Site:", out _sourceHostText, "Doğrudan Bağlantı");
            AddInfoRow(infoGrid, 1, "İndirme Sunucusu:", out _targetHostText, "-");
            AddInfoRow(infoGrid, 2, "Boyut ve Mod:", out _sizeModeText, "Hesaplanıyor...");

            infoCard.Child = infoGrid;
            root.Children.Add(infoCard);

            // FileName Row
            root.Children.Add(CreateFieldLabel("Kaydedilecek Dosya Adı"));
            string initialName = !string.IsNullOrWhiteSpace(_payload.filename)
                ? FormatUtils.SanitizeFileName(_payload.filename)
                : (!string.IsNullOrWhiteSpace(_payload.url) ? DownloadEngine.ExtractFileNameFromUrl(_payload.url) : "");
            _fileNameBox = CreateStyledTextBox(initialName);
            _fileNameBox.Margin = new Thickness(0, 4, 0, 12);
            root.Children.Add(_fileNameBox);

            // Folder Row
            root.Children.Add(CreateFieldLabel("Kayıt Klasörü"));
            Grid folderGrid = new Grid();
            folderGrid.Margin = new Thickness(0, 4, 0, 18);
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _folderBox = CreateStyledTextBox(defaultSaveDir);
            Grid.SetColumn(_folderBox, 0);
            folderGrid.Children.Add(_folderBox);

            Button browseBtn = CreateSecondaryButton("Klasör Seç...");
            browseBtn.Margin = new Thickness(8, 0, 0, 0);
            browseBtn.Click += OnBrowseFolderClick;
            Grid.SetColumn(browseBtn, 1);
            folderGrid.Children.Add(browseBtn);
            root.Children.Add(folderGrid);

            // Bottom Action Buttons
            StackPanel btnRow = new StackPanel();
            btnRow.Orientation = Orientation.Horizontal;
            btnRow.HorizontalAlignment = HorizontalAlignment.Right;

            Button cancelBtn = CreateSecondaryButton("İptal");
            cancelBtn.Width = 110;
            cancelBtn.IsCancel = true;
            cancelBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                DialogResult = false;
                Close();
            };
            btnRow.Children.Add(cancelBtn);

            _startBtn = new Button();
            _startBtn.Content = "İndirmeyi Başlat";
            _startBtn.Width = 165;
            _startBtn.Height = 36;
            _startBtn.Margin = new Thickness(10, 0, 0, 0);
            _startBtn.Background = BrushFromHex("#2563EB");
            _startBtn.Foreground = Brushes.White;
            _startBtn.BorderThickness = new Thickness(0);
            _startBtn.FontWeight = FontWeights.SemiBold;
            _startBtn.FontSize = 13.5;
            _startBtn.Cursor = System.Windows.Input.Cursors.Hand;
            _startBtn.IsDefault = true;
            _startBtn.Click += OnStartClick;
            btnRow.Children.Add(_startBtn);

            root.Children.Add(btnRow);
            outer.Child = root;
            Content = outer;

            UpdateGuardDisplay(null);
        }

        private async void StartProbeAsync(string rawUrl)
        {
            Uri parsed;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out parsed) ||
                (!string.Equals(parsed.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
            {
                _guardBanner.Background = BrushFromHex("#450A0A");
                _guardBanner.BorderBrush = BrushFromHex("#DC2626");
                _guardTitleText.Foreground = BrushFromHex("#FCA5A5");
                _guardTitleText.Text = "Geçersiz Adres";
                _guardDescText.Text = "Lütfen http:// veya https:// ile başlayan geçerli bir indirme adresi girin.";
                return;
            }

            int myVersion = ++_probeVersion;
            _probeBtn.IsEnabled = false;
            _sizeModeText.Text = "Sunucu sorgulanıyor...";
            _guardTitleText.Text = "Kaynak ve sunucu doğrulanıyor...";
            _guardDescText.Text = "Yönlendirmeler ve paralel parça desteği kontrol ediliyor.";

            ProbeResult pr = await DownloadEngine.ProbeUrlAsync(rawUrl, _payload.referrer, _payload.userAgent);
            if (myVersion != _probeVersion) return;

            _probeBtn.IsEnabled = true;
            _latestProbe = pr;

            if (pr.ProbeSucceeded)
            {
                if (!string.IsNullOrWhiteSpace(pr.SuggestedFileName) &&
                    (string.IsNullOrWhiteSpace(_payload.filename) || string.IsNullOrWhiteSpace(_fileNameBox.Text)))
                {
                    _fileNameBox.Text = pr.SuggestedFileName;
                }
                else if (string.IsNullOrWhiteSpace(_fileNameBox.Text))
                {
                    _fileNameBox.Text = pr.SuggestedFileName;
                }

                long sizeToShow = pr.TotalBytes > 0 ? pr.TotalBytes : _payload.fileSize;
                string sizeLabel = sizeToShow > 0 ? FormatUtils.FormatBytes(sizeToShow) : "Boyut bilinmiyor";
                string modeLabel = (pr.SupportsRanges && sizeToShow >= 524288)
                    ? string.Format("{0} Paralel Parça ({1})", _selectedChannelCount, _selectedChannelCount >= 16 ? "Turbo Mod" : "Standart Mod")
                    : "Tek Akış Modu (Standart)";
                _sizeModeText.Text = sizeLabel + "  •  " + modeLabel;
            }
            else
            {
                long fallbackSize = _payload.fileSize;
                _sizeModeText.Text = fallbackSize > 0
                    ? (FormatUtils.FormatBytes(fallbackSize) + "  •  Otomatik Mod")
                    : "İndirme başladığında belirlenecek";
                if (string.IsNullOrWhiteSpace(_fileNameBox.Text))
                {
                    _fileNameBox.Text = DownloadEngine.ExtractFileNameFromUrl(rawUrl);
                }
            }

            UpdateGuardDisplay(pr);
        }

        private void UpdateGuardDisplay(ProbeResult pr)
        {
            string currentUrl = (_urlBox.Text ?? "").Trim();
            string finalUrl = (pr != null && !string.IsNullOrEmpty(pr.FinalUrl))
                ? pr.FinalUrl
                : (!string.IsNullOrEmpty(_payload.finalUrl) ? _payload.finalUrl : currentUrl);

            string contentType = pr != null ? pr.ContentType : (_payload.mime ?? "");
            string currentFileName = _fileNameBox.Text;

            GuardCheckResult check = DomainGuard.Analyze(
                _payload.tabUrl,
                _payload.referrer,
                currentUrl,
                finalUrl,
                contentType,
                currentFileName);

            _sourceHostText.Text = check.SourceHost;
            _targetHostText.Text = check.TargetHost;

            if (check.Level == GuardLevel.Safe)
            {
                _guardBanner.Background = BrushFromHex("#052E16");
                _guardBanner.BorderBrush = BrushFromHex("#16A34A");
                _guardTitleText.Foreground = BrushFromHex("#86EFAC");
                _guardDescText.Foreground = BrushFromHex("#DCFCE7");
                _guardTitleText.Text = "✓ " + check.Title;
                _guardDescText.Text = check.Message;
                _targetHostText.Foreground = BrushFromHex("#86EFAC");
            }
            else if (check.Level == GuardLevel.Notice)
            {
                _guardBanner.Background = BrushFromHex("#1E3A8A");
                _guardBanner.BorderBrush = BrushFromHex("#3B82F6");
                _guardTitleText.Foreground = BrushFromHex("#93C5FD");
                _guardDescText.Foreground = BrushFromHex("#DBEAFE");
                _guardTitleText.Text = "ℹ " + check.Title;
                _guardDescText.Text = check.Message;
                _targetHostText.Foreground = BrushFromHex("#93C5FD");
            }
            else
            {
                _guardBanner.Background = BrushFromHex("#450A0A");
                _guardBanner.BorderBrush = BrushFromHex("#EF4444");
                _guardTitleText.Foreground = BrushFromHex("#FCA5A5");
                _guardDescText.Foreground = BrushFromHex("#FEE2E2");
                _guardTitleText.Text = "⚠ " + check.Title;
                _guardDescText.Text = check.Message;
                _targetHostText.Foreground = BrushFromHex("#FCA5A5");
            }
        }

        private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "İndirilen dosyanın kaydedileceği klasörü seçin:";
                if (!string.IsNullOrWhiteSpace(_folderBox.Text) && Directory.Exists(_folderBox.Text))
                {
                    dlg.SelectedPath = _folderBox.Text;
                }
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _folderBox.Text = dlg.SelectedPath;
                }
            }
        }

        private void OnStartClick(object sender, RoutedEventArgs e)
        {
            string rawUrl = (_urlBox.Text ?? "").Trim();
            Uri parsed;
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out parsed) ||
                (!string.Equals(parsed.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "Lütfen geçerli bir http veya https indirme adresi girin.", "Parallels", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string folder = (_folderBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(folder))
            {
                folder = KnownFolders.GetWindowsDownloadsPath();
            }

            string fileName = FormatUtils.SanitizeFileName(_fileNameBox.Text);
            if (string.IsNullOrEmpty(fileName))
            {
                fileName = DownloadEngine.ExtractFileNameFromUrl(rawUrl);
            }

            ConfirmedUrl = rawUrl;
            ConfirmedFinalUrl = (_latestProbe != null && !string.IsNullOrEmpty(_latestProbe.FinalUrl))
                ? _latestProbe.FinalUrl
                : (!string.IsNullOrEmpty(_payload.finalUrl) ? _payload.finalUrl : rawUrl);
            ConfirmedFileName = fileName;
            ConfirmedSaveDirectory = folder;
            ConfirmedTotalBytes = (_latestProbe != null && _latestProbe.TotalBytes > 0)
                ? _latestProbe.TotalBytes
                : _payload.fileSize;
            ConfirmedSupportsRanges = (_latestProbe != null && _latestProbe.SupportsRanges);

            DialogResult = true;
            Close();
        }

        private static void AddInfoRow(Grid grid, int row, string label, out TextBlock valueBlock, string initialValue)
        {
            TextBlock lbl = new TextBlock();
            lbl.Text = label;
            lbl.FontSize = 12;
            lbl.Foreground = BrushFromHex("#94A3B8");
            lbl.Margin = new Thickness(0, row == 0 ? 0 : 5, 8, 0);
            Grid.SetRow(lbl, row);
            Grid.SetColumn(lbl, 0);
            grid.Children.Add(lbl);

            valueBlock = new TextBlock();
            valueBlock.Text = initialValue;
            valueBlock.FontSize = 12.5;
            valueBlock.FontWeight = FontWeights.SemiBold;
            valueBlock.Foreground = BrushFromHex("#F1F5F9");
            valueBlock.TextTrimming = TextTrimming.CharacterEllipsis;
            valueBlock.Margin = new Thickness(0, row == 0 ? 0 : 5, 0, 0);
            Grid.SetRow(valueBlock, row);
            Grid.SetColumn(valueBlock, 1);
            grid.Children.Add(valueBlock);
        }

        private static TextBlock CreateFieldLabel(string text)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 12;
            tb.FontWeight = FontWeights.SemiBold;
            tb.Foreground = BrushFromHex("#CBD5E1");
            return tb;
        }

        private static TextBox CreateStyledTextBox(string initial)
        {
            TextBox box = new TextBox();
            box.Text = initial ?? "";
            box.Height = 32;
            box.Padding = new Thickness(8, 5, 8, 5);
            box.FontSize = 12.5;
            box.Background = BrushFromHex("#1E293B");
            box.Foreground = BrushFromHex("#F8FAFC");
            box.CaretBrush = Brushes.White;
            box.BorderBrush = BrushFromHex("#475569");
            box.BorderThickness = new Thickness(1);
            box.VerticalContentAlignment = VerticalAlignment.Center;
            return box;
        }

        private static Button CreateSecondaryButton(string text)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.Height = 32;
            btn.Padding = new Thickness(14, 0, 14, 0);
            btn.Background = BrushFromHex("#334155");
            btn.Foreground = BrushFromHex("#F1F5F9");
            btn.BorderBrush = BrushFromHex("#475569");
            btn.BorderThickness = new Thickness(1);
            btn.FontSize = 12.5;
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
