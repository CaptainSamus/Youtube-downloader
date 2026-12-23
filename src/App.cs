using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;

[assembly: AssemblyTitle("YouTube Downloader")]
[assembly: AssemblyProduct("YouTube Downloader")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace YtDownloader
{
    public class HistoryItem
    {
        public string Title { get; set; }
        public string FilePath { get; set; }
        public DateTime When { get; set; }
        public string Note { get; set; }

        public string Detail
        {
            get
            {
                string head = string.IsNullOrEmpty(Note) ? "" : Note + "    ·    ";
                return head + When.ToString("MMM d, yyyy  h:mm tt") + "    ·    " + Path.GetDirectoryName(FilePath);
            }
        }
    }

    public class CompFileItem
    {
        public string FilePath { get; set; }
        public long SizeBytes { get; set; }
        public string FileName { get { return Path.GetFileName(FilePath); } }
        public string SizeText { get { return FormatBytes(SizeBytes); } }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
            return (mb / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.Run(new MainWindow());
        }
    }

    public class MainWindow : Window
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        readonly string appDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        readonly ObservableCollection<HistoryItem> history = new ObservableCollection<HistoryItem>();
        readonly ObservableCollection<CompFileItem> compFiles = new ObservableCollection<CompFileItem>();
        readonly ObservableCollection<HistoryItem> compHistory = new ObservableCollection<HistoryItem>();
        readonly ObservableCollection<CompFileItem> reencFiles = new ObservableCollection<CompFileItem>();
        readonly ObservableCollection<HistoryItem> reencHistory = new ObservableCollection<HistoryItem>();
        readonly ObservableCollection<HistoryItem> trimHistory = new ObservableCollection<HistoryItem>();

        string saveFolder;
        bool loading = true;

        const int MaxBatch = 100;

        // State of the running yt-dlp process
        Process proc;
        bool isUpdate, cancelled;
        int savedCount;
        string lastError, lastLine, mode;

        // The download queue (a single link is a queue of one)
        List<string> queue = new List<string>();
        readonly HashSet<int> doneItems = new HashSet<int>();
        readonly List<KeyValuePair<string, string>> failed = new List<KeyValuePair<string, string>>();
        int queueIndex, totalSaved;
        bool running, batchRun;

        // State of the video compressor
        Process compProc;
        bool compRunning, compCancelled;
        int compIndex, compDoneCount, compPass, compTotalPasses;
        double compDurationSec;
        string compTempPrefix, compCurrentOut, compGpuVendor, compLastErr;
        bool hasSvtAv1;
        readonly List<CompFileItem> compQueue = new List<CompFileItem>();
        readonly List<KeyValuePair<string, string>> compFailed = new List<KeyValuePair<string, string>>();

        // State of the video re-encoder
        Process reencProc;
        bool reencRunning, reencCancelled, reencTriedRemux;
        int reencIndex, reencDoneCount;
        double reencDurationSec;
        string reencCurrentOut, reencLastErr;
        readonly List<CompFileItem> reencQueue = new List<CompFileItem>();
        readonly List<KeyValuePair<string, string>> reencFailed = new List<KeyValuePair<string, string>>();

        // State of the video trimmer
        Process trimProc;
        bool trimRunning, trimCancelled, trimTriedFast, trimPlaying, trimPlayerReady;
        int trimPass, trimTotalPasses, trimDragMode; // trimDragMode: 0=none, 1=left, 2=right, 3=scrub
        double trimSourceDurSec, trimStartSec, trimEndSec, trimKeepDurSec, trimPlayheadSec;
        long trimSourceBytes;
        string trimSourcePath, trimCurrentOut, trimTempPrefix, trimLastErr;
        System.Windows.Threading.DispatcherTimer trimTimer;

        bool Busy { get { return running || proc != null || compRunning || compProc != null || reencRunning || reencProc != null || trimRunning || trimProc != null; } }

        FrameworkElement root, DownloaderView, CompressorView, ReencodeView, TrimView, SinglePanel, BatchPanel, StrengthPanel, TargetMbPanel, CompDropHint, ReencDropHint,
            TrimFileHint, TrimTargetPanel, TrimVideoClickArea;
        Grid TrimTrackGrid;
        System.Windows.Controls.Primitives.UniformGrid TrimFilmstrip;
        MediaElement TrimPlayer;
        TextBox UrlBox, BatchBox, TargetCustomBox, TrimTargetCustomBox;
        TextBlock UrlHint, UrlError, LinkLabel, BatchHint, BatchCount, QueueText,
            FolderText, NowTitle, PercentText, StatusText, EmptyText, VersionText,
            CompFilesLabel, CompError, CompQueueText, CompNowTitle, CompPercentText, CompStatusText, CompEmptyText, CompToolText,
            ReencFilesLabel, ReencError, ReencQueueText, ReencNowTitle, ReencPercentText, ReencStatusText, ReencEmptyText, ReencToolText,
            TrimFileText, TrimVideoPlaceholder, TrimError, TrimPreviewText, TrimNowTitle, TrimPercentText, TrimStatusText, TrimEmptyText, TrimToolText;
        Button MaxBtn, DownloadBtn, CancelBtn, UpdateBtn, ChangeFolderBtn, PasteBtn, BatchPasteBtn, BatchClearBtn,
            CompAddBtn, CompClearQueueBtn, CompressBtn, CompCancelBtn, CompClearHistBtn,
            ReencAddBtn, ReencClearQueueBtn, ReencodeBtn, ReencCancelBtn, ReencClearHistBtn,
            TrimBrowseBtn, TrimPlayBtn, TrimResetBtn, TrimBtn, TrimCancelBtn, TrimClearHistBtn;
        RadioButton NavDownloadTab, NavCompressTab, NavReencodeTab, NavTrimTab, QBest, QEdit, QAudio, SingleTab, BatchTab,
            CompH264, CompH265, CompAv1, CompTarget, StrLight, StrBalanced, StrStrong,
            Target10, Target25, Target50, Target100, ResOrig, Res1080, Res720, Res480,
            FmtMp4, FmtSame, FmtMkv, FmtMov, FmtWebm, FmtAvi,
            ReencRemux, ReencStable, ReencArchival, ReencFmtMp4, ReencFmtMkv, ReencFmtMov, ReencFmtAvi, ReencFmtWebm,
            TrimFastCopy, TrimAccurate, TrimTargetSize,
            TrimTarget10, TrimTarget25, TrimTarget50, TrimTarget100, TrimFmtSame, TrimFmtMp4, TrimFmtMkv, TrimFmtMov;
        CheckBox PlaylistChk, CompGpuChk, CompMuteChk, CompSameFolderChk, ReencGpuChk, ReencCfrChk, ReencSameFolderChk, TrimSameFolderChk;
        ProgressBar Bar, CompBar, ReencBar, TrimBar;
        Border ProgressPanel, FolderBox, CompDropZone, CompProgressPanel, ReencDropZone, ReencProgressPanel, TrimDropZone, TrimProgressPanel,
            TrimLeftDim, TrimRightDim, TrimSelectedBox, TrimPlayhead, TrimLeftHandle, TrimRightHandle;
        ListBox HistoryList, CompFileList, CompHistoryList, ReencFileList, ReencHistoryList, TrimHistoryList;

        string YtDlp { get { return Path.Combine(appDir, "yt-dlp.exe"); } }
        string SettingsFile { get { return Path.Combine(appDir, "settings.txt"); } }
        string HistoryFile { get { return Path.Combine(appDir, "history.txt"); } }
        string CompHistoryFile { get { return Path.Combine(appDir, "comp_history.txt"); } }
        string ReencHistoryFile { get { return Path.Combine(appDir, "reenc_history.txt"); } }
        string TrimHistoryFile { get { return Path.Combine(appDir, "trim_history.txt"); } }
        string BatchFile { get { return Path.Combine(appDir, "batch.txt"); } }

        public MainWindow()
        {
            Title = "YouTube Downloader";
            Width = 820;
            Height = Math.Min(880, SystemParameters.WorkArea.Height - 40);
            MinWidth = 660;
            MinHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x11, 0x15));
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x3A));
            BorderThickness = new Thickness(1);
            FontFamily = new FontFamily("Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 40,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                root = (FrameworkElement)XamlReader.Load(s);
            Content = root;

            DownloaderView = Find<FrameworkElement>("DownloaderView");
            CompressorView = Find<FrameworkElement>("CompressorView");
            ReencodeView = Find<FrameworkElement>("ReencodeView");
            TrimView = Find<FrameworkElement>("TrimView");
            NavDownloadTab = Find<RadioButton>("NavDownloadTab");
            NavCompressTab = Find<RadioButton>("NavCompressTab");
            NavReencodeTab = Find<RadioButton>("NavReencodeTab");
            NavTrimTab = Find<RadioButton>("NavTrimTab");

            UrlBox = Find<TextBox>("UrlBox");
            UrlHint = Find<TextBlock>("UrlHint");
            UrlError = Find<TextBlock>("UrlError");
            FolderText = Find<TextBlock>("FolderText");
            NowTitle = Find<TextBlock>("NowTitle");
            PercentText = Find<TextBlock>("PercentText");
            StatusText = Find<TextBlock>("StatusText");
            EmptyText = Find<TextBlock>("EmptyText");
            VersionText = Find<TextBlock>("VersionText");
            MaxBtn = Find<Button>("MaxBtn");
            DownloadBtn = Find<Button>("DownloadBtn");
            CancelBtn = Find<Button>("CancelBtn");
            UpdateBtn = Find<Button>("UpdateBtn");
            ChangeFolderBtn = Find<Button>("ChangeFolderBtn");
            QBest = Find<RadioButton>("QBest");
            QEdit = Find<RadioButton>("QEdit");
            QAudio = Find<RadioButton>("QAudio");
            PlaylistChk = Find<CheckBox>("PlaylistChk");
            Bar = Find<ProgressBar>("Bar");
            ProgressPanel = Find<Border>("ProgressPanel");
            FolderBox = Find<Border>("FolderBox");
            HistoryList = Find<ListBox>("HistoryList");
            SinglePanel = Find<FrameworkElement>("SinglePanel");
            BatchPanel = Find<FrameworkElement>("BatchPanel");
            BatchBox = Find<TextBox>("BatchBox");
            LinkLabel = Find<TextBlock>("LinkLabel");
            BatchHint = Find<TextBlock>("BatchHint");
            BatchCount = Find<TextBlock>("BatchCount");
            QueueText = Find<TextBlock>("QueueText");
            PasteBtn = Find<Button>("PasteBtn");
            BatchPasteBtn = Find<Button>("BatchPasteBtn");
            BatchClearBtn = Find<Button>("BatchClearBtn");
            SingleTab = Find<RadioButton>("SingleTab");
            BatchTab = Find<RadioButton>("BatchTab");

            CompFilesLabel = Find<TextBlock>("CompFilesLabel");
            CompError = Find<TextBlock>("CompError");
            CompQueueText = Find<TextBlock>("CompQueueText");
            CompNowTitle = Find<TextBlock>("CompNowTitle");
            CompPercentText = Find<TextBlock>("CompPercentText");
            CompStatusText = Find<TextBlock>("CompStatusText");
            CompEmptyText = Find<TextBlock>("CompEmptyText");
            CompToolText = Find<TextBlock>("CompToolText");
            CompAddBtn = Find<Button>("CompAddBtn");
            CompClearQueueBtn = Find<Button>("CompClearQueueBtn");
            CompressBtn = Find<Button>("CompressBtn");
            CompCancelBtn = Find<Button>("CompCancelBtn");
            CompClearHistBtn = Find<Button>("CompClearHistBtn");
            CompDropZone = Find<Border>("CompDropZone");
            CompDropHint = Find<FrameworkElement>("CompDropHint");
            CompFileList = Find<ListBox>("CompFileList");
            CompHistoryList = Find<ListBox>("CompHistoryList");
            CompProgressPanel = Find<Border>("CompProgressPanel");
            CompBar = Find<ProgressBar>("CompBar");
            StrengthPanel = Find<FrameworkElement>("StrengthPanel");
            TargetMbPanel = Find<FrameworkElement>("TargetMbPanel");
            TargetCustomBox = Find<TextBox>("TargetCustomBox");
            CompH264 = Find<RadioButton>("CompH264");
            CompH265 = Find<RadioButton>("CompH265");
            CompAv1 = Find<RadioButton>("CompAv1");
            CompTarget = Find<RadioButton>("CompTarget");
            StrLight = Find<RadioButton>("StrLight");
            StrBalanced = Find<RadioButton>("StrBalanced");
            StrStrong = Find<RadioButton>("StrStrong");
            Target10 = Find<RadioButton>("Target10");
            Target25 = Find<RadioButton>("Target25");
            Target50 = Find<RadioButton>("Target50");
            Target100 = Find<RadioButton>("Target100");
            ResOrig = Find<RadioButton>("ResOrig");
            Res1080 = Find<RadioButton>("Res1080");
            Res720 = Find<RadioButton>("Res720");
            Res480 = Find<RadioButton>("Res480");
            FmtMp4 = Find<RadioButton>("FmtMp4");
            FmtSame = Find<RadioButton>("FmtSame");
            FmtMkv = Find<RadioButton>("FmtMkv");
            FmtMov = Find<RadioButton>("FmtMov");
            FmtWebm = Find<RadioButton>("FmtWebm");
            FmtAvi = Find<RadioButton>("FmtAvi");
            CompGpuChk = Find<CheckBox>("CompGpuChk");
            CompMuteChk = Find<CheckBox>("CompMuteChk");
            CompSameFolderChk = Find<CheckBox>("CompSameFolderChk");

            ReencFilesLabel = Find<TextBlock>("ReencFilesLabel");
            ReencError = Find<TextBlock>("ReencError");
            ReencQueueText = Find<TextBlock>("ReencQueueText");
            ReencNowTitle = Find<TextBlock>("ReencNowTitle");
            ReencPercentText = Find<TextBlock>("ReencPercentText");
            ReencStatusText = Find<TextBlock>("ReencStatusText");
            ReencEmptyText = Find<TextBlock>("ReencEmptyText");
            ReencToolText = Find<TextBlock>("ReencToolText");
            ReencAddBtn = Find<Button>("ReencAddBtn");
            ReencClearQueueBtn = Find<Button>("ReencClearQueueBtn");
            ReencodeBtn = Find<Button>("ReencodeBtn");
            ReencCancelBtn = Find<Button>("ReencCancelBtn");
            ReencClearHistBtn = Find<Button>("ReencClearHistBtn");
            ReencDropZone = Find<Border>("ReencDropZone");
            ReencDropHint = Find<FrameworkElement>("ReencDropHint");
            ReencFileList = Find<ListBox>("ReencFileList");
            ReencHistoryList = Find<ListBox>("ReencHistoryList");
            ReencProgressPanel = Find<Border>("ReencProgressPanel");
            ReencBar = Find<ProgressBar>("ReencBar");
            ReencRemux = Find<RadioButton>("ReencRemux");
            ReencStable = Find<RadioButton>("ReencStable");
            ReencArchival = Find<RadioButton>("ReencArchival");
            ReencFmtMp4 = Find<RadioButton>("ReencFmtMp4");
            ReencFmtMkv = Find<RadioButton>("ReencFmtMkv");
            ReencFmtMov = Find<RadioButton>("ReencFmtMov");
            ReencFmtAvi = Find<RadioButton>("ReencFmtAvi");
            ReencFmtWebm = Find<RadioButton>("ReencFmtWebm");
            ReencGpuChk = Find<CheckBox>("ReencGpuChk");
            ReencCfrChk = Find<CheckBox>("ReencCfrChk");
            ReencSameFolderChk = Find<CheckBox>("ReencSameFolderChk");

            TrimDropZone = Find<Border>("TrimDropZone");
            TrimFileText = Find<TextBlock>("TrimFileText");
            TrimFileHint = Find<FrameworkElement>("TrimFileHint");
            TrimError = Find<TextBlock>("TrimError");
            TrimPreviewText = Find<TextBlock>("TrimPreviewText");
            TrimBrowseBtn = Find<Button>("TrimBrowseBtn");
            TrimVideoClickArea = Find<FrameworkElement>("TrimVideoClickArea");
            TrimPlayer = Find<MediaElement>("TrimPlayer");
            TrimVideoPlaceholder = Find<TextBlock>("TrimVideoPlaceholder");
            TrimTrackGrid = Find<Grid>("TrimTrackGrid");
            TrimFilmstrip = Find<System.Windows.Controls.Primitives.UniformGrid>("TrimFilmstrip");
            TrimLeftDim = Find<Border>("TrimLeftDim");
            TrimRightDim = Find<Border>("TrimRightDim");
            TrimSelectedBox = Find<Border>("TrimSelectedBox");
            TrimPlayhead = Find<Border>("TrimPlayhead");
            TrimLeftHandle = Find<Border>("TrimLeftHandle");
            TrimRightHandle = Find<Border>("TrimRightHandle");
            TrimPlayBtn = Find<Button>("TrimPlayBtn");
            TrimResetBtn = Find<Button>("TrimResetBtn");
            TrimFastCopy = Find<RadioButton>("TrimFastCopy");
            TrimAccurate = Find<RadioButton>("TrimAccurate");
            TrimTargetSize = Find<RadioButton>("TrimTargetSize");
            TrimTargetPanel = Find<FrameworkElement>("TrimTargetPanel");
            TrimTarget10 = Find<RadioButton>("TrimTarget10");
            TrimTarget25 = Find<RadioButton>("TrimTarget25");
            TrimTarget50 = Find<RadioButton>("TrimTarget50");
            TrimTarget100 = Find<RadioButton>("TrimTarget100");
            TrimTargetCustomBox = Find<TextBox>("TrimTargetCustomBox");
            TrimFmtSame = Find<RadioButton>("TrimFmtSame");
            TrimFmtMp4 = Find<RadioButton>("TrimFmtMp4");
            TrimFmtMkv = Find<RadioButton>("TrimFmtMkv");
            TrimFmtMov = Find<RadioButton>("TrimFmtMov");
            TrimSameFolderChk = Find<CheckBox>("TrimSameFolderChk");
            TrimBtn = Find<Button>("TrimBtn");
            TrimCancelBtn = Find<Button>("TrimCancelBtn");
            TrimProgressPanel = Find<Border>("TrimProgressPanel");
            TrimNowTitle = Find<TextBlock>("TrimNowTitle");
            TrimPercentText = Find<TextBlock>("TrimPercentText");
            TrimBar = Find<ProgressBar>("TrimBar");
            TrimStatusText = Find<TextBlock>("TrimStatusText");
            TrimHistoryList = Find<ListBox>("TrimHistoryList");
            TrimClearHistBtn = Find<Button>("TrimClearHistBtn");
            TrimEmptyText = Find<TextBlock>("TrimEmptyText");
            TrimToolText = Find<TextBlock>("TrimToolText");

            Find<Button>("MinBtn").Click += delegate { WindowState = WindowState.Minimized; };
            MaxBtn.Click += delegate { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; };
            Find<Button>("CloseBtn").Click += delegate { Close(); };
            StateChanged += delegate
            {
                bool max = WindowState == WindowState.Maximized;
                root.Margin = new Thickness(max ? 7 : 0);
                MaxBtn.Content = max ? "" : "";
            };

            NavDownloadTab.Checked += delegate { ApplyAppView(); };
            NavCompressTab.Checked += delegate { ApplyAppView(); };
            NavReencodeTab.Checked += delegate { ApplyAppView(); };
            NavTrimTab.Checked += delegate { ApplyAppView(); };

            UrlBox.TextChanged += delegate
            {
                UrlHint.Visibility = UrlBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                UrlError.Visibility = Visibility.Collapsed;
            };
            UrlBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) StartDownload(); };
            PasteBtn.Click += delegate { PasteLink(); };

            SingleTab.Checked += delegate { ApplyMode(); SaveSettings(); };
            BatchTab.Checked += delegate { ApplyMode(); SaveSettings(); };
            BatchBox.TextChanged += delegate { UpdateBatchCount(); UrlError.Visibility = Visibility.Collapsed; };
            BatchBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; StartDownload(); }
            };
            BatchPasteBtn.Click += delegate { PasteBatch(); };
            BatchClearBtn.Click += delegate { BatchBox.Clear(); BatchBox.Focus(); };

            ChangeFolderBtn.Click += delegate { ChooseFolder(); };
            FolderBox.MouseLeftButtonUp += delegate { if (!Busy) ChooseFolder(); };
            Find<Button>("OpenFolderBtn").Click += delegate { OpenFolder(saveFolder); };

            QBest.Checked += delegate { SaveSettings(); };
            QEdit.Checked += delegate { SaveSettings(); };
            QAudio.Checked += delegate { SaveSettings(); };
            PlaylistChk.Click += delegate { SaveSettings(); };

            DownloadBtn.Click += delegate { StartDownload(); };
            CancelBtn.Click += delegate { CancelRun(); };
            UpdateBtn.Click += delegate { StartUpdate(); };

            HistoryList.ItemsSource = history;
            HistoryList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnHistoryButton));
            Find<Button>("ClearBtn").Click += delegate { ClearHistory(); };

            // Compressor bindings
            CompFileList.ItemsSource = compFiles;
            CompFileList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnCompFileButton));
            CompAddBtn.Click += delegate { BrowseCompFiles(); };
            CompClearQueueBtn.Click += delegate
            {
                if (Busy) return;
                compFiles.Clear();
                UpdateCompQueueUi();
            };
            CompH264.Checked += delegate { UpdateCompMethodUi(); };
            CompH265.Checked += delegate { UpdateCompMethodUi(); };
            CompAv1.Checked += delegate { UpdateCompMethodUi(); };
            CompTarget.Checked += delegate { UpdateCompMethodUi(); };
            TargetCustomBox.TextChanged += delegate { CompError.Visibility = Visibility.Collapsed; };
            CompressBtn.Click += delegate { StartCompress(); };
            CompCancelBtn.Click += delegate { CancelCompress(); };
            CompHistoryList.ItemsSource = compHistory;
            CompHistoryList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnHistoryButton));
            CompClearHistBtn.Click += delegate { ClearCompHistory(); };

            // Re-encode bindings
            ReencFileList.ItemsSource = reencFiles;
            ReencFileList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnReencFileButton));
            ReencAddBtn.Click += delegate { BrowseReencFiles(); };
            ReencClearQueueBtn.Click += delegate
            {
                if (Busy) return;
                reencFiles.Clear();
                UpdateReencQueueUi();
            };
            ReencRemux.Checked += delegate { UpdateReencModeUi(); };
            ReencStable.Checked += delegate { UpdateReencModeUi(); };
            ReencArchival.Checked += delegate { UpdateReencModeUi(); };
            ReencodeBtn.Click += delegate { StartReencode(); };
            ReencCancelBtn.Click += delegate { CancelReencode(); };
            ReencHistoryList.ItemsSource = reencHistory;
            ReencHistoryList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnHistoryButton));
            ReencClearHistBtn.Click += delegate { ClearReencHistory(); };

            // Trim bindings
            TrimBrowseBtn.Click += delegate { BrowseTrimFile(); };
            TrimDropZone.MouseLeftButtonUp += delegate { if (!Busy) BrowseTrimFile(); };
            TrimVideoClickArea.MouseLeftButtonUp += delegate { ToggleTrimPlay(); };
            TrimPlayBtn.Click += delegate { ToggleTrimPlay(); };
            TrimResetBtn.Click += delegate { ResetTrimHandles(); };
            TrimFastCopy.Checked += delegate { UpdateTrimUi(); };
            TrimAccurate.Checked += delegate { UpdateTrimUi(); };
            TrimTargetSize.Checked += delegate { UpdateTrimUi(); };
            TrimTargetCustomBox.TextChanged += delegate { TrimError.Visibility = Visibility.Collapsed; };
            TrimBtn.Click += delegate { StartTrim(); };
            TrimCancelBtn.Click += delegate { CancelTrim(); };
            TrimHistoryList.ItemsSource = trimHistory;
            TrimHistoryList.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnHistoryButton));
            TrimClearHistBtn.Click += delegate { ClearTrimHistory(); };

            TrimPlayer.MediaOpened += delegate
            {
                trimPlayerReady = true;
                TrimVideoPlaceholder.Visibility = Visibility.Collapsed;
                TrimPlayBtn.IsEnabled = true;
                if (trimSourceDurSec <= 0 && TrimPlayer.NaturalDuration.HasTimeSpan)
                {
                    trimSourceDurSec = TrimPlayer.NaturalDuration.TimeSpan.TotalSeconds;
                    trimStartSec = 0;
                    trimEndSec = trimSourceDurSec;
                    UpdateTrimHandlesVisual();
                }
                TrimPlayer.Position = TimeSpan.FromSeconds(trimStartSec);
                TrimPlayer.Pause();
            };
            TrimPlayer.MediaFailed += delegate
            {
                trimPlayerReady = false;
                TrimPlayBtn.IsEnabled = false;
                TrimVideoPlaceholder.Text = "Preview unavailable for this codec — drag-trim & export still work";
                TrimVideoPlaceholder.Visibility = Visibility.Visible;
            };
            TrimPlayer.MediaEnded += delegate { PauseTrimPlayer(); SeekTrimPlayer(trimStartSec); };

            TrimLeftHandle.MouseLeftButtonDown += (s, e) => BeginTrimDrag(1, e);
            TrimRightHandle.MouseLeftButtonDown += (s, e) => BeginTrimDrag(2, e);
            TrimTrackGrid.MouseLeftButtonDown += (s, e) => BeginTrimDrag(3, e);
            TrimTrackGrid.MouseMove += OnTrimTrackMouseMove;
            TrimTrackGrid.MouseLeftButtonUp += EndTrimDrag;
            TrimTrackGrid.LostMouseCapture += (s, e) => { trimDragMode = 0; };
            TrimTrackGrid.SizeChanged += delegate { UpdateTrimHandlesVisual(); };

            trimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            trimTimer.Tick += OnTrimTimerTick;

            // Drag & drop: links in Downloader, video files in Compress / Re-encode
            AllowDrop = true;
            PreviewDragOver += (s, e) =>
            {
                if (!Busy && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    e.Effects = files != null && files.Any(IsVideoFile) ? DragDropEffects.Copy : DragDropEffects.None;
                }
                else if (!Busy && NavDownloadTab.IsChecked == true && e.Data.GetDataPresent(DataFormats.Text))
                {
                    e.Effects = DragDropEffects.Copy;
                }
                else
                {
                    e.Effects = DragDropEffects.None;
                }
                e.Handled = true;
            };
            PreviewDrop += (s, e) =>
            {
                if (!Busy && e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    if (files != null && files.Any(IsVideoFile))
                    {
                        if (NavTrimTab.IsChecked == true)
                        {
                            string first = files.FirstOrDefault(IsVideoFile);
                            if (first != null) LoadTrimFile(first);
                        }
                        else if (NavReencodeTab.IsChecked == true)
                        {
                            AddReencFiles(files.Where(IsVideoFile));
                        }
                        else
                        {
                            NavCompressTab.IsChecked = true;
                            AddCompFiles(files.Where(IsVideoFile));
                        }
                    }
                }
                else if (!Busy && NavDownloadTab.IsChecked == true && e.Data.GetDataPresent(DataFormats.Text))
                {
                    string text = ((string)e.Data.GetData(DataFormats.Text)).Trim();
                    if (BatchTab.IsChecked == true) AppendBatch(text);
                    else UrlBox.Text = text;
                }
                e.Handled = true;
            };

            Closing += OnClosing;
            Loaded += delegate { ActiveLinkBox.Focus(); RefreshToolInfo(); };

            LoadSettings();
            LoadHistory();
            LoadCompHistory();
            LoadReencHistory();
            LoadTrimHistory();
            UpdateCompQueueUi();
            UpdateCompMethodUi();
            UpdateReencQueueUi();
            UpdateReencModeUi();
            UpdateTrimUi();
            loading = false;
        }

        T Find<T>(string name) where T : class
        {
            return (T)root.FindName(name);
        }

        // ---------------------------------------------------------------- settings & history

        string Quality
        {
            get { return QAudio.IsChecked == true ? "audio" : QEdit.IsChecked == true ? "edit" : "best"; }
        }

        void LoadSettings()
        {
            saveFolder = Path.Combine(appDir, "Downloads");
            string quality = "best";
            bool playlist = false, batch = false;
            try
            {
                if (File.Exists(BatchFile)) BatchBox.Text = File.ReadAllText(BatchFile, Utf8);
                if (File.Exists(SettingsFile))
                {
                    foreach (var line in File.ReadAllLines(SettingsFile, Utf8))
                    {
                        int i = line.IndexOf('=');
                        if (i <= 0) continue;
                        string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                        if (k == "folder" && v.Length > 0) saveFolder = v;
                        else if (k == "quality") quality = v;
                        else if (k == "playlist") playlist = v == "1";
                        else if (k == "batch") batch = v == "1";
                    }
                }
            }
            catch { }

            (quality == "audio" ? QAudio : quality == "edit" ? QEdit : QBest).IsChecked = true;
            (batch ? BatchTab : SingleTab).IsChecked = true;
            PlaylistChk.IsChecked = playlist;
            ShowFolder();
            UpdateBatchCount();
            ApplyMode();
        }

        void SaveBatchText()
        {
            try { File.WriteAllText(BatchFile, BatchBox.Text, Utf8); }
            catch { }
        }

        void SaveSettings()
        {
            if (loading) return;
            try
            {
                File.WriteAllLines(SettingsFile, new[]
                {
                    "folder=" + saveFolder,
                    "quality=" + Quality,
                    "playlist=" + (PlaylistChk.IsChecked == true ? "1" : "0"),
                    "batch=" + (BatchTab.IsChecked == true ? "1" : "0")
                }, Utf8);
            }
            catch { }
        }

        void LoadHistory()
        {
            try
            {
                if (File.Exists(HistoryFile))
                {
                    foreach (var line in File.ReadAllLines(HistoryFile, Utf8))
                    {
                        var p = line.Split('\t');
                        if (p.Length < 3) continue;
                        DateTime when;
                        if (!DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when))
                            when = DateTime.Now;
                        history.Add(new HistoryItem { When = when, Title = p[1], FilePath = p[2] });
                    }
                }
            }
            catch { }
            UpdateEmptyState();
        }

        void SaveHistory()
        {
            try
            {
                File.WriteAllLines(HistoryFile, history.Take(300).Select(h =>
                    h.When.ToString("o") + "\t" + h.Title.Replace('\t', ' ') + "\t" + h.FilePath), Utf8);
            }
            catch { }
        }

        void AddHistory(string file)
        {
            foreach (var old in history.Where(h => string.Equals(h.FilePath, file, StringComparison.OrdinalIgnoreCase)).ToList())
                history.Remove(old);
            history.Insert(0, new HistoryItem
            {
                Title = Path.GetFileNameWithoutExtension(file),
                FilePath = file,
                When = DateTime.Now
            });
            SaveHistory();
            UpdateEmptyState();
            HistoryList.ScrollIntoView(history[0]);
        }

        void ClearHistory()
        {
            if (history.Count == 0) return;
            var r = MessageBox.Show(this, "Clear the list of recent downloads?\n\nYour downloaded files will NOT be deleted.",
                "Clear list", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            history.Clear();
            SaveHistory();
            UpdateEmptyState();
        }

        void UpdateEmptyState()
        {
            EmptyText.Visibility = history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnHistoryButton(object sender, RoutedEventArgs e)
        {
            var btn = e.OriginalSource as Button;
            if (btn == null) return;
            var item = btn.DataContext as HistoryItem;
            if (item == null) return;

            if ((string)btn.Tag == "play")
            {
                if (!File.Exists(item.FilePath))
                {
                    MessageBox.Show(this, "That file was moved or deleted:\n\n" + item.FilePath, "File not found",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                try { Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true }); }
                catch (Exception ex) { ShowError("Couldn't open the file.", ex.Message); }
            }
            else
            {
                if (File.Exists(item.FilePath))
                    Process.Start("explorer.exe", "/select,\"" + item.FilePath + "\"");
                else
                    OpenFolder(Path.GetDirectoryName(item.FilePath));
            }
        }

        // ---------------------------------------------------------------- folder & link helpers

        void ShowFolder()
        {
            FolderText.Text = saveFolder;
            FolderBox.ToolTip = saveFolder + "\n(click to change)";
        }

        void ChooseFolder()
        {
            string picked = FolderPicker.Pick(this, saveFolder);
            if (string.IsNullOrEmpty(picked)) return;
            saveFolder = picked;
            ShowFolder();
            SaveSettings();
        }

        void OpenFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                if (folder == saveFolder) Directory.CreateDirectory(folder);
                if (!Directory.Exists(folder))
                {
                    MessageBox.Show(this, "That folder no longer exists:\n\n" + folder, "Folder not found",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex) { ShowError("Couldn't open the folder.", ex.Message); }
        }

        void PasteLink()
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    UrlBox.Text = Clipboard.GetText().Trim();
                    UrlBox.CaretIndex = UrlBox.Text.Length;
                }
            }
            catch { }
            UrlBox.Focus();
        }

        // ---------------------------------------------------------------- single / batch mode

        Control ActiveLinkBox
        {
            get { return BatchTab.IsChecked == true ? (Control)BatchBox : UrlBox; }
        }

        void ApplyMode()
        {
            bool batch = BatchTab.IsChecked == true;
            SinglePanel.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
            BatchPanel.Visibility = batch ? Visibility.Visible : Visibility.Collapsed;
            LinkLabel.Text = batch ? "VIDEO LINKS (ONE PER LINE)" : "VIDEO OR PLAYLIST LINK";
            UrlError.Visibility = Visibility.Collapsed;
            UpdateDownloadLabel();
            if (IsLoaded) ActiveLinkBox.Focus();
        }

        static List<string> ParseLinks(string text, out int ignored)
        {
            var links = new List<string>();
            ignored = 0;
            foreach (var raw in text.Split(new[] { '\r', '\n', '\t', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim().Trim('"', '\'', '<', '>');
                if (t.Length == 0) continue;
                bool looksLikeLink = new[] { "http://", "https://", "www.", "youtu", "m.youtube" }
                    .Any(p => t.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (!looksLikeLink) ignored++;
                else if (!links.Contains(t)) links.Add(t);
            }
            return links;
        }

        void UpdateBatchCount()
        {
            BatchHint.Visibility = BatchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            int ignored;
            int n = ParseLinks(BatchBox.Text, out ignored).Count;
            if (n > MaxBatch)
            {
                BatchCount.Text = n + " / " + MaxBatch + " links  —  remove " + (n - MaxBatch) + " to stay under the limit";
                BatchCount.Foreground = (Brush)root.FindResource("Danger");
            }
            else
            {
                BatchCount.Text = n + " / " + MaxBatch + " links" + (ignored == 0 ? "" : "    ·    " + ignored
                    + (ignored == 1 ? " entry isn't a link and will be skipped" : " entries aren't links and will be skipped"));
                BatchCount.Foreground = (Brush)root.FindResource("Muted");
            }
            UpdateDownloadLabel();
        }

        void UpdateDownloadLabel()
        {
            if (Busy) return;
            int ignored;
            int n = BatchTab.IsChecked == true ? ParseLinks(BatchBox.Text, out ignored).Count : 1;
            DownloadBtn.Content = n > MaxBatch ? "Too many links (max " + MaxBatch + ")"
                : n > 1 ? "Download all " + n + " links" : "Download";
        }

        void AppendBatch(string text)
        {
            string current = BatchBox.Text.TrimEnd();
            BatchBox.Text = current.Length == 0 ? text : current + Environment.NewLine + text;
            BatchBox.CaretIndex = BatchBox.Text.Length;
            BatchBox.ScrollToEnd();
        }

        void PasteBatch()
        {
            try
            {
                if (Clipboard.ContainsText()) AppendBatch(Clipboard.GetText().Trim());
            }
            catch { }
            BatchBox.Focus();
        }

        void ShowUrlError(string message, Control box)
        {
            UrlError.Text = message;
            UrlError.Visibility = Visibility.Visible;
            box.Focus();
        }

        void ShowError(string title, string detail)
        {
            MessageBox.Show(this, title + "\n\n" + detail, "YouTube Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // ---------------------------------------------------------------- tool discovery

        static string FindExe(string name, IEnumerable<string> extraDirs)
        {
            var dirs = new List<string>(extraDirs);
            foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                dirs.AddRange((Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';'));

            foreach (var d in dirs)
            {
                if (string.IsNullOrWhiteSpace(d)) continue;
                try
                {
                    string p = Path.Combine(Environment.ExpandEnvironmentVariables(d.Trim().Trim('"')), name);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        static IEnumerable<string> WingetPackageDirs(string prefix, string sub)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(root)) return result;
                foreach (var d in Directory.GetDirectories(root, prefix + "*"))
                {
                    result.Add(d);
                    if (sub != null)
                        foreach (var inner in Directory.GetDirectories(d))
                            result.Add(Path.Combine(inner, sub));
                }
            }
            catch { }
            return result;
        }

        string FindDeno()
        {
            var extra = new List<string> { appDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".deno\bin") };
            extra.AddRange(WingetPackageDirs("DenoLand.Deno", null));
            return FindExe("deno.exe", extra);
        }

        string FindFfmpeg()
        {
            var extra = new List<string> { appDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links") };
            extra.AddRange(WingetPackageDirs("Gyan.FFmpeg", "bin"));
            return FindExe("ffmpeg.exe", extra);
        }

        string FindFfprobe()
        {
            var extra = new List<string> { appDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links") };
            extra.AddRange(WingetPackageDirs("Gyan.FFmpeg", "bin"));
            return FindExe("ffprobe.exe", extra);
        }

        static bool TestFfmpegEncoder(string ffmpeg, string encoder)
        {
            try
            {
                var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -loglevel error -f lavfi -i color=c=black:s=64x64:d=0.1 -vframes 1 -c:v " + encoder + " -f null -")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit(3000);
                    return p.HasExited && p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        void RefreshToolInfo()
        {
            new Thread(() =>
            {
                string version = "not found";
                try
                {
                    if (File.Exists(YtDlp))
                    {
                        var psi = new ProcessStartInfo(YtDlp, "--version")
                        {
                            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                        };
                        using (var p = Process.Start(psi))
                        {
                            version = p.StandardOutput.ReadToEnd().Trim();
                            p.WaitForExit();
                        }
                    }
                }
                catch { }

                string ffmpeg = FindFfmpeg();
                string ffprobe = FindFfprobe();
                string deno = FindDeno();
                bool svtAv1 = false;
                string gpuVendor = null;

                if (ffmpeg != null)
                {
                    try
                    {
                        var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -encoders")
                        {
                            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                        };
                        using (var p = Process.Start(psi))
                        {
                            string enc = p.StandardOutput.ReadToEnd();
                            p.WaitForExit();
                            svtAv1 = enc.Contains("libsvtav1");
                            if (enc.Contains("h264_nvenc") && TestFfmpegEncoder(ffmpeg, "h264_nvenc")) gpuVendor = "nvenc";
                            else if (enc.Contains("h264_qsv") && TestFfmpegEncoder(ffmpeg, "h264_qsv")) gpuVendor = "qsv";
                            else if (enc.Contains("h264_amf") && TestFfmpegEncoder(ffmpeg, "h264_amf")) gpuVendor = "amf";
                        }
                    }
                    catch { }
                }

                string text = "yt-dlp " + version
                    + "    ·    FFmpeg " + (ffmpeg != null ? "✓" : "missing")
                    + "    ·    Deno " + (deno != null ? "✓" : "missing");

                string gpuLabel = gpuVendor == "nvenc" ? "NVIDIA NVENC ✓"
                    : gpuVendor == "qsv" ? "Intel QSV ✓"
                    : gpuVendor == "amf" ? "AMD AMF ✓"
                    : "none detected";

                string compText = "FFmpeg " + (ffmpeg != null ? "✓" : "missing")
                    + "    ·    FFprobe " + (ffprobe != null ? "✓" : "missing")
                    + "    ·    SVT-AV1 " + (svtAv1 ? "✓" : "missing")
                    + "    ·    GPU: " + gpuLabel;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    VersionText.Text = text;
                    CompToolText.Text = compText;
                    ReencToolText.Text = compText;
                    TrimToolText.Text = compText;
                    hasSvtAv1 = svtAv1;
                    compGpuVendor = gpuVendor;
                    CompGpuChk.IsEnabled = !Busy && gpuVendor != null;
                    ReencGpuChk.IsEnabled = !Busy && gpuVendor != null && ReencRemux.IsChecked != true;
                    if (gpuVendor == null)
                    {
                        CompGpuChk.IsChecked = false;
                        ReencGpuChk.IsChecked = false;
                        CompGpuChk.ToolTip = "No supported hardware video encoder (NVENC / QSV / AMF) detected on this PC.";
                        ReencGpuChk.ToolTip = CompGpuChk.ToolTip;
                    }
                    else
                    {
                        CompGpuChk.ToolTip = "Uses " + gpuLabel.Replace(" ✓", "") + " for much faster compression.";
                        ReencGpuChk.ToolTip = "Uses " + gpuLabel.Replace(" ✓", "") + " for much faster re-encoding.";
                    }
                }));
            }) { IsBackground = true }.Start();
        }

        // ---------------------------------------------------------------- running yt-dlp

        static string Q(string s)
        {
            // Quote one command-line argument. A trailing backslash would escape the closing quote.
            if (s.EndsWith("\\")) s += ".";
            return "\"" + s.Replace("\"", "\\\"") + "\"";
        }

        void StartDownload()
        {
            if (Busy) return;

            bool batch = BatchTab.IsChecked == true;
            List<string> links;
            if (batch)
            {
                int ignored;
                links = ParseLinks(BatchBox.Text, out ignored);
                if (links.Count == 0) { ShowUrlError("Paste at least one link first.", BatchBox); return; }
                if (links.Count > MaxBatch)
                {
                    ShowUrlError("That's " + links.Count + " links. The limit is " + MaxBatch + ", so remove "
                        + (links.Count - MaxBatch) + " and try again.", BatchBox);
                    return;
                }
            }
            else
            {
                string url = UrlBox.Text.Trim();
                if (url.Length == 0) { ShowUrlError("Paste a video link first.", UrlBox); return; }
                links = new List<string> { url };
            }
            if (!File.Exists(YtDlp))
            {
                ShowError("yt-dlp.exe wasn't found.", "It needs to be in the same folder as this program:\n" + appDir);
                return;
            }
            try { Directory.CreateDirectory(saveFolder); }
            catch (Exception ex) { ShowError("Can't use the save folder.", ex.Message); return; }

            queue = links;
            queueIndex = 0;
            totalSaved = 0;
            doneItems.Clear();
            failed.Clear();
            batchRun = batch;
            mode = Quality;
            isUpdate = false;
            cancelled = false;
            running = true;
            StartNext();
        }

        void StartNext()
        {
            ResetProgress("Getting video info...", "Contacting YouTube...");
            QueueText.Visibility = batchRun ? Visibility.Visible : Visibility.Collapsed;
            QueueText.Text = "VIDEO " + (queueIndex + 1) + " OF " + queue.Count
                + (doneItems.Count > 0 ? "    ·    " + doneItems.Count + " DONE" : "")
                + (failed.Count > 0 ? "    ·    " + failed.Count + " FAILED" : "");
            if (!Run(BuildArgs(queue[queueIndex])))
            {
                running = false;
                SetBusy(false);
            }
        }

        string BuildArgs(string url)
        {
            var a = new List<string>
            {
                "--newline", "--no-colors", "--encoding", "utf-8",
                "--progress", "--no-simulate", "--progress-delta", "0.25",
                "--progress-template", Q("download:[PROG]%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s|%(info.vcodec)s"),
                "--print", Q("before_dl:[TITLE]%(title)s"),
                "--print", Q("after_move:[FILE]%(filepath)s"),
                "-P", Q(saveFolder),
                "-o", Q("%(playlist_index&{:03d} - |)s%(title)s.%(ext)s"),
                "--embed-metadata",
                PlaylistChk.IsChecked == true ? "--yes-playlist" : "--no-playlist"
            };

            string deno = FindDeno();
            if (deno != null) { a.Add("--js-runtimes"); a.Add(Q("deno:" + deno)); }
            string ffmpeg = FindFfmpeg();
            if (ffmpeg != null) { a.Add("--ffmpeg-location"); a.Add(Q(ffmpeg)); }

            if (mode == "audio")
            {
                a.AddRange(new[] { "-f", Q("ba/b"), "-x", "--audio-format", "mp3", "--audio-quality", "0" });
            }
            else if (mode == "edit")
            {
                a.AddRange(new[] { "-f", Q("bv*+ba/b"), "-S", Q("vcodec:h264,res,acodec:aac"), "--merge-output-format", "mp4" });
            }
            else
            {
                // Best video + best audio. Stays MP4 when the codecs allow it, otherwise MKV (e.g. 4K AV1/VP9 + Opus).
                a.AddRange(new[] { "-f", Q("bv*+ba/b"), "--merge-output-format", Q("mp4/mkv") });
            }
            a.Add("--");
            a.Add(Q(url));
            return string.Join(" ", a);
        }

        void StartUpdate()
        {
            if (Busy || !File.Exists(YtDlp)) return;
            isUpdate = true;
            cancelled = false;
            ResetProgress("Updating yt-dlp", "Checking for a newer version...");
            QueueText.Visibility = Visibility.Collapsed;
            Run("-U");
        }

        void ResetProgress(string title, string status)
        {
            savedCount = 0;
            lastError = null;
            lastLine = null;
            NowTitle.Text = title;
            PercentText.Text = "";
            Bar.Value = 0;
            Bar.Foreground = (Brush)root.FindResource("Accent");
            StatusText.Foreground = (Brush)root.FindResource("Muted");
            StatusText.Text = status;
            ProgressPanel.Visibility = Visibility.Visible;
        }

        void SetBusy(bool busy)
        {
            DownloadBtn.IsEnabled = !busy;
            if (busy)
                DownloadBtn.Content = isUpdate ? "Updating..."
                    : batchRun ? "Downloading " + (queueIndex + 1) + " of " + queue.Count + "..." : "Downloading...";
            else
                UpdateDownloadLabel();
            CancelBtn.Visibility = busy && !isUpdate ? Visibility.Visible : Visibility.Collapsed;
            UrlBox.IsEnabled = BatchBox.IsEnabled = !busy;
            PasteBtn.IsEnabled = BatchPasteBtn.IsEnabled = BatchClearBtn.IsEnabled = !busy;
            SingleTab.IsEnabled = BatchTab.IsEnabled = !busy;
            QBest.IsEnabled = QEdit.IsEnabled = QAudio.IsEnabled = PlaylistChk.IsEnabled = !busy;
            ChangeFolderBtn.IsEnabled = !busy;
            UpdateBtn.IsEnabled = !busy;
            NavDownloadTab.IsEnabled = NavCompressTab.IsEnabled = NavReencodeTab.IsEnabled = NavTrimTab.IsEnabled = !busy;
        }

        bool Run(string args)
        {
            var psi = new ProcessStartInfo(YtDlp, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
                WorkingDirectory = appDir
            };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

            var p = new Process { StartInfo = psi };
            DataReceivedEventHandler onData = (s, e) =>
            {
                string line = e.Data;
                if (line != null) Dispatcher.BeginInvoke(new Action(() => OnLine(line)));
            };
            p.OutputDataReceived += onData;
            p.ErrorDataReceived += onData;

            try { p.Start(); }
            catch (Exception ex) { ShowError("Couldn't start yt-dlp.", ex.Message); return false; }

            proc = p;
            SetBusy(true);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            new Thread(() =>
            {
                p.WaitForExit(); // also waits until all output has been read
                int code = p.ExitCode;
                Dispatcher.BeginInvoke(new Action(() => OnExit(code)));
            }) { IsBackground = true }.Start();
            return true;
        }

        void OnLine(string line)
        {
            if (line.StartsWith("[PROG]"))
            {
                var parts = line.Substring(6).Split('|');
                double pct;
                if (!double.TryParse(parts[0].Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out pct))
                    return;
                Bar.Value = pct;
                PercentText.Text = Math.Floor(pct) + "%";

                if (pct >= 100)
                {
                    StatusText.Text = mode == "audio" ? "Converting to MP3..." : "Finishing up (joining video and audio)...";
                    return;
                }
                string what = parts.Length > 3 && parts[3].Trim() == "none" ? "Downloading audio" : "Downloading video";
                var bits = new List<string> { what };
                if (parts.Length > 1 && !parts[1].Contains("Unknown") && !parts[1].Contains("N/A")) bits.Add(parts[1].Trim());
                if (parts.Length > 2 && !parts[2].Contains("Unknown") && !parts[2].Contains("N/A") && parts[2].Trim() != "NA") bits.Add(parts[2].Trim() + " left");
                StatusText.Text = string.Join("    ·    ", bits);
            }
            else if (line.StartsWith("[TITLE]"))
            {
                NowTitle.Text = line.Substring(7);
                Bar.Value = 0;
                PercentText.Text = "0%";
                StatusText.Text = "Starting download...";
            }
            else if (line.StartsWith("[FILE]"))
            {
                string file = line.Substring(6).Trim();
                if (file.Length > 0)
                {
                    savedCount++;
                    AddHistory(file);
                }
            }
            else if (line.StartsWith("ERROR:"))
            {
                lastError = line.Substring(6).Trim();
            }
            else if (line.Trim().Length > 0)
            {
                lastLine = line.Trim();
                if (isUpdate) StatusText.Text = lastLine;
            }
        }

        void OnExit(int code)
        {
            proc = null;

            if (isUpdate)
            {
                SetBusy(false);
                StatusText.Text = code == 0 ? (lastLine ?? "yt-dlp is up to date.") : "Update failed: " + (lastError ?? lastLine ?? "unknown error");
                Bar.Value = 100;
                PercentText.Text = "";
                RefreshToolInfo();
                return;
            }

            if (!cancelled)
            {
                if (code == 0 && savedCount > 0)
                {
                    doneItems.Add(queueIndex);
                    totalSaved += savedCount;
                }
                else
                {
                    failed.Add(new KeyValuePair<string, string>(queue[queueIndex],
                        FriendlyError(lastError ?? (code == 0 ? "Nothing was downloaded." : lastLine ?? "Unknown error."))));
                }
                queueIndex++;
                if (batchRun) ShowRemainingInBatchBox();
                if (queueIndex < queue.Count) { StartNext(); return; }
            }

            running = false;
            SetBusy(false);
            if (batchRun) ShowRemainingInBatchBox();
            ShowResult();
            ActiveLinkBox.Focus();
        }

        // Keeps only the links that haven't downloaded yet (or failed) in the batch box
        void ShowRemainingInBatchBox()
        {
            BatchBox.Text = string.Join(Environment.NewLine, queue.Where((u, i) => !doneItems.Contains(i)));
            SaveBatchText();
        }

        void ShowResult()
        {
            var green = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97));
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x4A));
            var danger = (Brush)root.FindResource("Danger");
            int ok = doneItems.Count;
            PercentText.Text = "";

            if (cancelled)
            {
                QueueText.Visibility = Visibility.Collapsed;
                NowTitle.Text = batchRun ? "Batch cancelled" : "Download cancelled";
                Bar.Value = 0;
                StatusText.Text = batchRun
                    ? ok + " of " + queue.Count + " finished before you cancelled. The rest are still in the list, so you can pick up where you left off."
                    : "Nothing more will be downloaded. You can start again any time.";
                return;
            }

            if (failed.Count == 0)
            {
                Bar.Value = 100;
                PercentText.Text = "100%";
                Bar.Foreground = StatusText.Foreground = green;
                if (batchRun)
                {
                    QueueText.Text = "BATCH COMPLETE";
                    NowTitle.Text = "All " + queue.Count + " links downloaded";
                }
                StatusText.Text = (totalSaved == 1 ? "Done! Saved to " : "Done! " + totalSaved + " files saved to ") + saveFolder;
                if (!batchRun) UrlBox.Clear();
                return;
            }

            if (!batchRun)
            {
                Bar.Value = 0;
                NowTitle.Text = "Download failed";
                StatusText.Foreground = danger;
                StatusText.Text = failed[0].Value;
                return;
            }

            Bar.Value = 100;
            Bar.Foreground = StatusText.Foreground = ok == 0 ? danger : amber;
            QueueText.Text = "BATCH FINISHED";
            NowTitle.Text = ok + " of " + queue.Count + " downloaded, " + failed.Count + " failed";
            var lines = failed.Take(2).Select(f => "• " + f.Key + "  —  " + f.Value).ToList();
            if (failed.Count > 2) lines.Add("...and " + (failed.Count - 2) + " more.");
            lines.Add("The failed links are still in the list above, so you can try them again.");
            StatusText.Text = string.Join("\n", lines);
        }

        static string FriendlyError(string err)
        {
            // Drop yt-dlp's "[youtube] abc123: " prefix
            err = System.Text.RegularExpressions.Regex.Replace(err, @"^\[[^\]]+\]\s+[^:\s]+:\s*", "");
            string e = err.ToLowerInvariant();
            if (e.Contains("unsupported url") || e.Contains("is not a valid url"))
                return "That doesn't look like a supported video link. (" + err + ")";
            if (e.Contains("private video"))
                return "That video is private, so it can't be downloaded.";
            if (e.Contains("sign in to confirm") || e.Contains("age-restricted") || e.Contains("confirm your age"))
                return "YouTube wants a sign-in for this video (age-restricted or a bot check). Try updating yt-dlp, or another video. (" + err + ")";
            if (e.Contains("http error 403") || e.Contains("unable to extract") || e.Contains("nsig"))
                return "YouTube blocked the request. Click \"Update yt-dlp\" at the bottom and try again. (" + err + ")";
            return err;
        }

        void CancelRun()
        {
            if (proc == null) return;
            cancelled = true;
            StatusText.Text = batchRun ? "Cancelling the rest of the batch..." : "Cancelling...";
            KillTree(proc);
        }

        static void KillTree(Process p)
        {
            try
            {
                // yt-dlp.exe starts a child process, so end the whole tree
                Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F")
                {
                    UseShellExecute = false, CreateNoWindow = true
                });
            }
            catch { }
        }

        // ---------------------------------------------------------------- video compressor

        static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".mov", ".webm", ".avi", ".m4v", ".wmv", ".flv", ".ts", ".mts", ".m2ts",
            ".mpg", ".mpeg", ".3gp", ".ogv", ".vob", ".asf", ".gif", ".apng", ".webp"
        };

        static bool IsVideoFile(string path)
        {
            try { return File.Exists(path) && VideoExtensions.Contains(Path.GetExtension(path)); }
            catch { return false; }
        }

        void ApplyAppView()
        {
            if (DownloaderView == null || CompressorView == null || ReencodeView == null || TrimView == null) return;
            bool comp = NavCompressTab.IsChecked == true;
            bool reenc = NavReencodeTab.IsChecked == true;
            bool trim = NavTrimTab.IsChecked == true;
            if (!trim) PauseTrimPlayer();
            DownloaderView.Visibility = (!comp && !reenc && !trim) ? Visibility.Visible : Visibility.Collapsed;
            CompressorView.Visibility = comp ? Visibility.Visible : Visibility.Collapsed;
            ReencodeView.Visibility = reenc ? Visibility.Visible : Visibility.Collapsed;
            TrimView.Visibility = trim ? Visibility.Visible : Visibility.Collapsed;
        }

        void UpdateCompMethodUi()
        {
            if (StrengthPanel == null || TargetMbPanel == null) return;
            bool target = CompTarget.IsChecked == true;
            StrengthPanel.Visibility = target ? Visibility.Collapsed : Visibility.Visible;
            TargetMbPanel.Visibility = target ? Visibility.Visible : Visibility.Collapsed;
            CompGpuChk.Visibility = target ? Visibility.Collapsed : Visibility.Visible;
            CompError.Visibility = Visibility.Collapsed;
        }

        void UpdateCompQueueUi()
        {
            int n = compFiles.Count;
            CompDropHint.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
            CompFilesLabel.Text = n == 0 ? "VIDEO FILES TO COMPRESS" : "VIDEO FILES TO COMPRESS (" + n + ")";
            CompClearQueueBtn.IsEnabled = !Busy && n > 0;
            CompError.Visibility = Visibility.Collapsed;
            if (!Busy)
                CompressBtn.Content = n > 1 ? "Compress all " + n + " videos" : "Compress";
        }

        void BrowseCompFiles()
        {
            if (Busy) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select video files to compress",
                Multiselect = true,
                Filter = "Video & animation files|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.m4v;*.wmv;*.flv;*.ts;*.mts;*.m2ts;*.mpg;*.mpeg;*.3gp;*.ogv;*.vob;*.asf;*.gif;*.apng;*.webp|All files|*.*"
            };
            if (dlg.ShowDialog(this) == true)
                AddCompFiles(dlg.FileNames);
        }

        void AddCompFiles(IEnumerable<string> paths)
        {
            foreach (var p in paths)
            {
                if (!File.Exists(p)) continue;
                if (compFiles.Any(f => string.Equals(f.FilePath, p, StringComparison.OrdinalIgnoreCase))) continue;
                long size = 0;
                try { size = new FileInfo(p).Length; }
                catch { }
                compFiles.Add(new CompFileItem { FilePath = p, SizeBytes = size });
            }
            UpdateCompQueueUi();
        }

        void OnCompFileButton(object sender, RoutedEventArgs e)
        {
            if (Busy) return;
            var btn = e.OriginalSource as Button;
            if (btn == null) return;
            var item = btn.DataContext as CompFileItem;
            if (item == null) return;
            compFiles.Remove(item);
            UpdateCompQueueUi();
        }

        void LoadCompHistory()
        {
            try
            {
                if (File.Exists(CompHistoryFile))
                {
                    foreach (var line in File.ReadAllLines(CompHistoryFile, Utf8))
                    {
                        var p = line.Split('\t');
                        if (p.Length < 3) continue;
                        DateTime when;
                        if (!DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when))
                            when = DateTime.Now;
                        compHistory.Add(new HistoryItem
                        {
                            When = when,
                            Title = p[1],
                            FilePath = p[2],
                            Note = p.Length >= 4 ? p[3] : null
                        });
                    }
                }
            }
            catch { }
            UpdateCompEmptyState();
        }

        void SaveCompHistory()
        {
            try
            {
                File.WriteAllLines(CompHistoryFile, compHistory.Take(300).Select(h =>
                    h.When.ToString("o") + "\t" + h.Title.Replace('\t', ' ') + "\t" + h.FilePath + "\t" + (h.Note ?? "")), Utf8);
            }
            catch { }
        }

        void AddCompHistory(string file, string note)
        {
            foreach (var old in compHistory.Where(h => string.Equals(h.FilePath, file, StringComparison.OrdinalIgnoreCase)).ToList())
                compHistory.Remove(old);
            compHistory.Insert(0, new HistoryItem
            {
                Title = Path.GetFileNameWithoutExtension(file),
                FilePath = file,
                When = DateTime.Now,
                Note = note
            });
            SaveCompHistory();
            UpdateCompEmptyState();
            CompHistoryList.ScrollIntoView(compHistory[0]);
        }

        void ClearCompHistory()
        {
            if (compHistory.Count == 0) return;
            var r = MessageBox.Show(this, "Clear the list of recent compressions?\n\nYour compressed files will NOT be deleted.",
                "Clear list", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            compHistory.Clear();
            SaveCompHistory();
            UpdateCompEmptyState();
        }

        void UpdateCompEmptyState()
        {
            CompEmptyText.Visibility = compHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        double GetTargetMb()
        {
            string custom = TargetCustomBox.Text.Trim();
            if (custom.Length > 0)
            {
                double val;
                if (double.TryParse(custom, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && val > 0)
                    return val;
                return -1;
            }
            if (Target10.IsChecked == true) return 10;
            if (Target50.IsChecked == true) return 50;
            if (Target100.IsChecked == true) return 100;
            return 25;
        }

        string GetOutputExtension(string inputPath)
        {
            if (FmtSame.IsChecked == true)
            {
                string ext = Path.GetExtension(inputPath);
                if (!string.IsNullOrEmpty(ext)) return ext.ToLowerInvariant();
            }
            if (FmtMkv.IsChecked == true) return ".mkv";
            if (FmtMov.IsChecked == true) return ".mov";
            if (FmtWebm.IsChecked == true) return ".webm";
            if (FmtAvi.IsChecked == true) return ".avi";
            return ".mp4";
        }

        string GetUniqueOutputPath(string inputPath)
        {
            string dir = CompSameFolderChk.IsChecked == true ? Path.GetDirectoryName(inputPath) : saveFolder;
            Directory.CreateDirectory(dir);
            string ext = GetOutputExtension(inputPath);
            string baseName = Path.GetFileNameWithoutExtension(inputPath) + " (compressed)";
            string candidate = Path.Combine(dir, baseName + ext);
            int n = 2;
            while (File.Exists(candidate))
            {
                candidate = Path.Combine(dir, baseName + " (" + n + ")" + ext);
                n++;
            }
            return candidate;
        }

        void SetCompBusy(bool busy)
        {
            CompressBtn.IsEnabled = !busy;
            if (busy)
                CompressBtn.Content = compQueue.Count > 1
                    ? "Compressing " + (compIndex + 1) + " of " + compQueue.Count + "..."
                    : "Compressing...";
            else
                UpdateCompQueueUi();

            CompCancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            CompAddBtn.IsEnabled = !busy;
            CompClearQueueBtn.IsEnabled = !busy && compFiles.Count > 0;
            CompH264.IsEnabled = CompH265.IsEnabled = CompAv1.IsEnabled = CompTarget.IsEnabled = !busy;
            StrLight.IsEnabled = StrBalanced.IsEnabled = StrStrong.IsEnabled = !busy;
            Target10.IsEnabled = Target25.IsEnabled = Target50.IsEnabled = Target100.IsEnabled = TargetCustomBox.IsEnabled = !busy;
            ResOrig.IsEnabled = Res1080.IsEnabled = Res720.IsEnabled = Res480.IsEnabled = !busy;
            FmtMp4.IsEnabled = FmtSame.IsEnabled = FmtMkv.IsEnabled = FmtMov.IsEnabled = FmtWebm.IsEnabled = FmtAvi.IsEnabled = !busy;
            CompGpuChk.IsEnabled = !busy && compGpuVendor != null;
            CompMuteChk.IsEnabled = CompSameFolderChk.IsEnabled = !busy;
            NavDownloadTab.IsEnabled = NavCompressTab.IsEnabled = NavReencodeTab.IsEnabled = NavTrimTab.IsEnabled = !busy;
        }

        void StartCompress()
        {
            if (Busy) return;
            CompError.Visibility = Visibility.Collapsed;

            if (compFiles.Count == 0)
            {
                CompError.Text = "Add at least one video file first.";
                CompError.Visibility = Visibility.Visible;
                return;
            }
            string ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                ShowError("FFmpeg wasn't found.", "Install FFmpeg (e.g. winget install Gyan.FFmpeg) or place ffmpeg.exe in:\n" + appDir);
                return;
            }
            if (CompTarget.IsChecked == true && GetTargetMb() <= 0)
            {
                CompError.Text = "Enter a valid target size in MB (for example: 15).";
                CompError.Visibility = Visibility.Visible;
                TargetCustomBox.Focus();
                return;
            }
            if (CompAv1.IsChecked == true && !hasSvtAv1)
            {
                ShowError("SVT-AV1 encoder not found.", "Your FFmpeg build doesn't include libsvtav1. Try H.265 (High Efficiency) instead.");
                return;
            }

            compQueue.Clear();
            compQueue.AddRange(compFiles);
            compFailed.Clear();
            compIndex = 0;
            compDoneCount = 0;
            compCancelled = false;
            compRunning = true;
            SetCompBusy(true);
            StartNextCompress();
        }

        void StartNextCompress()
        {
            var item = compQueue[compIndex];
            CompQueueText.Visibility = compQueue.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            CompQueueText.Text = "VIDEO " + (compIndex + 1) + " OF " + compQueue.Count
                + (compDoneCount > 0 ? "    ·    " + compDoneCount + " DONE" : "")
                + (compFailed.Count > 0 ? "    ·    " + compFailed.Count + " FAILED" : "");

            CompNowTitle.Text = item.FileName;
            CompPercentText.Text = "0%";
            CompBar.Value = 0;
            CompBar.Foreground = (Brush)root.FindResource("Accent");
            CompStatusText.Foreground = (Brush)root.FindResource("Muted");
            CompStatusText.Text = "Analyzing video...";
            CompProgressPanel.Visibility = Visibility.Visible;
            SetCompBusy(true);

            compPass = 1;
            compTotalPasses = CompTarget.IsChecked == true ? 2 : 1;
            compLastErr = null;
            compDurationSec = 0;

            string ffmpeg = FindFfmpeg();
            string ffprobe = FindFfprobe();
            bool isTarget = CompTarget.IsChecked == true;
            double targetMb = isTarget ? GetTargetMb() : 0;

            try { compCurrentOut = GetUniqueOutputPath(item.FilePath); }
            catch (Exception ex)
            {
                compFailed.Add(new KeyValuePair<string, string>(item.FileName, ex.Message));
                AdvanceCompQueue();
                return;
            }

            compTempPrefix = Path.Combine(Path.GetTempPath(), "ytdl_pass_" + Guid.NewGuid().ToString("N"));

            new Thread(() =>
            {
                double dur = ProbeDurationSeconds(ffprobe, ffmpeg, item.FilePath);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (compCancelled) { FinishCompRun(); return; }
                    compDurationSec = dur;
                    if (isTarget && dur <= 0.1)
                    {
                        compFailed.Add(new KeyValuePair<string, string>(item.FileName, "Couldn't read video duration for 2-pass target sizing."));
                        AdvanceCompQueue();
                        return;
                    }
                    LaunchCompPass(ffmpeg, item.FilePath, targetMb);
                }));
            }) { IsBackground = true }.Start();
        }

        static double ProbeDurationSeconds(string ffprobe, string ffmpeg, string filePath)
        {
            if (ffprobe != null)
            {
                try
                {
                    var psi = new ProcessStartInfo(ffprobe, "-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 " + Q(filePath))
                    {
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi))
                    {
                        string outStr = p.StandardOutput.ReadToEnd().Trim();
                        p.WaitForExit(10000);
                        double d;
                        if (double.TryParse(outStr, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d > 0)
                            return d;
                    }
                }
                catch { }
            }
            if (ffmpeg != null)
            {
                try
                {
                    var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -i " + Q(filePath))
                    {
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi))
                    {
                        string err = p.StandardError.ReadToEnd();
                        p.WaitForExit(10000);
                        var m = System.Text.RegularExpressions.Regex.Match(err, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                        if (m.Success)
                        {
                            return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600.0
                                + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60.0
                                + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                        }
                    }
                }
                catch { }
            }
            return 0;
        }

        string BuildScaleFilter()
        {
            if (Res1080.IsChecked == true) return "scale=-2:'min(ih,1080)'";
            if (Res720.IsChecked == true) return "scale=-2:'min(ih,720)'";
            if (Res480.IsChecked == true) return "scale=-2:'min(ih,480)'";
            return "scale=trunc(iw/2)*2:trunc(ih/2)*2";
        }

        static void AddAudioArgs(List<string> args, string outExt, bool mute, int kbps)
        {
            if (mute || outExt == ".gif" || outExt == ".apng")
            {
                args.Add("-an");
                return;
            }
            if (outExt == ".webm")
                args.AddRange(new[] { "-c:a", "libopus", "-b:a", kbps + "k" });
            else if (outExt == ".avi")
                args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", Math.Max(kbps, 160) + "k" });
            else if (outExt == ".wmv" || outExt == ".asf")
                args.AddRange(new[] { "-c:a", "wmav2", "-b:a", kbps + "k" });
            else if (outExt == ".mpg" || outExt == ".mpeg" || outExt == ".vob")
                args.AddRange(new[] { "-c:a", "mp2", "-b:a", Math.Max(kbps, 192) + "k" });
            else if (outExt == ".ogv")
                args.AddRange(new[] { "-c:a", "libvorbis", "-b:a", kbps + "k" });
            else
                args.AddRange(new[] { "-c:a", "aac", "-b:a", kbps + "k" });
        }

        void LaunchCompPass(string ffmpeg, string inputPath, double targetMb)
        {
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", Q(inputPath) };
            args.AddRange(new[] { "-vf", Q(BuildScaleFilter()) });

            bool mute = CompMuteChk.IsChecked == true;
            int strength = StrLight.IsChecked == true ? 0 : StrStrong.IsChecked == true ? 2 : 1;
            string outExt = (Path.GetExtension(compCurrentOut) ?? ".mp4").ToLowerInvariant();
            bool faststart = outExt == ".mp4" || outExt == ".mov" || outExt == ".m4v";

            if (outExt == ".gif")
            {
                args.AddRange(new[] { "-c:v", "gif", "-an", Q(compCurrentOut) });
                CompStatusText.Text = "Re-encoding to GIF...";
            }
            else if (outExt == ".wmv" || outExt == ".asf")
            {
                args.AddRange(new[] { "-c:v", "wmv2", "-q:v", strength == 0 ? "3" : strength == 2 ? "8" : "5" });
                AddAudioArgs(args, outExt, mute, 128);
                args.Add(Q(compCurrentOut));
                CompStatusText.Text = "Compressing as WMV...";
            }
            else if (outExt == ".mpg" || outExt == ".mpeg" || outExt == ".vob")
            {
                args.AddRange(new[] { "-c:v", "mpeg2video", "-q:v", strength == 0 ? "3" : strength == 2 ? "8" : "5" });
                AddAudioArgs(args, outExt, mute, 192);
                args.Add(Q(compCurrentOut));
                CompStatusText.Text = "Compressing as MPEG-2...";
            }
            else if (outExt == ".ogv")
            {
                args.AddRange(new[] { "-c:v", "libtheora", "-q:v", strength == 0 ? "8" : strength == 2 ? "4" : "6" });
                AddAudioArgs(args, outExt, mute, 128);
                args.Add(Q(compCurrentOut));
                CompStatusText.Text = "Compressing as OGV...";
            }
            else if (CompTarget.IsChecked == true)
            {
                int audioKbps = mute ? 0 : (targetMb <= 15 ? 96 : 128);
                double totalBits = targetMb * 8192.0 * 1024.0 * 0.96;
                int videoKbps = Math.Max(100, (int)((totalBits / compDurationSec - audioKbps * 1000.0) / 1000.0));

                if (outExt == ".webm")
                {
                    args.AddRange(new[] { "-c:v", "libvpx-vp9", "-b:v", videoKbps + "k", "-pass", compPass.ToString(CultureInfo.InvariantCulture), "-passlogfile", Q(compTempPrefix) });
                    if (compPass == 1)
                    {
                        args.AddRange(new[] { "-an", "-f", "webm", "NUL" });
                        CompStatusText.Text = "Pass 1 of 2 (analyzing VP9 bitrate)...";
                    }
                    else
                    {
                        AddAudioArgs(args, outExt, mute, audioKbps);
                        args.Add(Q(compCurrentOut));
                        CompStatusText.Text = "Pass 2 of 2 (encoding WebM to ~" + targetMb.ToString("0.#", CultureInfo.InvariantCulture) + " MB)...";
                    }
                }
                else
                {
                    args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-pix_fmt", "yuv420p", "-b:v", videoKbps + "k" });
                    args.AddRange(new[] { "-pass", compPass.ToString(CultureInfo.InvariantCulture), "-passlogfile", Q(compTempPrefix) });
                    if (compPass == 1)
                    {
                        args.AddRange(new[] { "-an", "-f", "mp4", "NUL" });
                        CompStatusText.Text = "Pass 1 of 2 (analyzing motion & bitrate)...";
                    }
                    else
                    {
                        AddAudioArgs(args, outExt, mute, audioKbps);
                        if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                        args.Add(Q(compCurrentOut));
                        CompStatusText.Text = "Pass 2 of 2 (encoding to ~" + targetMb.ToString("0.#", CultureInfo.InvariantCulture) + " MB)...";
                    }
                }
            }
            else if (outExt == ".webm")
            {
                if (CompAv1.IsChecked == true)
                {
                    int crf = strength == 0 ? 28 : strength == 2 ? 38 : 33;
                    args.AddRange(new[] { "-c:v", "libsvtav1", "-preset", "6", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p" });
                    CompStatusText.Text = "Compressing to WebM (SVT-AV1, CRF " + crf + ")...";
                }
                else
                {
                    int crf = strength == 0 ? 26 : strength == 2 ? 36 : 31;
                    args.AddRange(new[] { "-c:v", "libvpx-vp9", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-pix_fmt", "yuv420p" });
                    CompStatusText.Text = "Compressing to WebM (VP9, CRF " + crf + ")...";
                }
                AddAudioArgs(args, outExt, mute, 128);
                args.Add(Q(compCurrentOut));
            }
            else
            {
                bool useGpu = CompGpuChk.IsChecked == true && compGpuVendor != null;
                string codec = (outExt == ".avi" || outExt == ".flv" || outExt == ".3gp")
                    ? "h264"
                    : (CompAv1.IsChecked == true ? "av1" : CompH265.IsChecked == true ? "hevc" : "h264");

                if (useGpu)
                {
                    string enc = codec + "_" + compGpuVendor;
                    int cq = codec == "h264" ? (strength == 0 ? 20 : strength == 2 ? 29 : 24)
                        : codec == "hevc" ? (strength == 0 ? 22 : strength == 2 ? 31 : 26)
                        : (strength == 0 ? 26 : strength == 2 ? 36 : 31);

                    args.AddRange(new[] { "-c:v", enc });
                    if (compGpuVendor == "nvenc")
                        args.AddRange(new[] { "-preset", "p5", "-rc", "vbr", "-cq", cq.ToString(CultureInfo.InvariantCulture), "-b:v", "0" });
                    else if (compGpuVendor == "qsv")
                        args.AddRange(new[] { "-preset", "medium", "-global_quality", cq.ToString(CultureInfo.InvariantCulture) });
                    else
                        args.AddRange(new[] { "-quality", "balanced", "-rc", "cqp", "-qp_i", cq.ToString(CultureInfo.InvariantCulture), "-qp_p", cq.ToString(CultureInfo.InvariantCulture) });

                    if (codec == "hevc" && faststart) args.AddRange(new[] { "-tag:v", "hvc1" });
                    CompStatusText.Text = "Compressing with GPU (" + enc + ")...";
                }
                else if (codec == "av1")
                {
                    int crf = strength == 0 ? 28 : strength == 2 ? 38 : 33;
                    args.AddRange(new[] { "-c:v", "libsvtav1", "-preset", "6", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p" });
                    CompStatusText.Text = "Compressing with SVT-AV1 (CRF " + crf + ")...";
                }
                else if (codec == "hevc")
                {
                    int crf = strength == 0 ? 23 : strength == 2 ? 30 : 26;
                    args.AddRange(new[] { "-c:v", "libx265", "-preset", "medium", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p" });
                    if (faststart) args.AddRange(new[] { "-tag:v", "hvc1" });
                    CompStatusText.Text = "Compressing with H.265 (CRF " + crf + ")...";
                }
                else
                {
                    int crf = strength == 0 ? 20 : strength == 2 ? 28 : 23;
                    args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p" });
                    CompStatusText.Text = "Compressing with H.264 (CRF " + crf + ")...";
                }

                AddAudioArgs(args, outExt, mute, 128);
                if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                args.Add(Q(compCurrentOut));
            }

            args.AddRange(new[] { "-progress", "pipe:1", "-nostats" });

            var psi = new ProcessStartInfo(ffmpeg, string.Join(" ", args))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };

            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null) Dispatcher.BeginInvoke(new Action(() => OnCompProgressLine(e.Data)));
            };
            p.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    Dispatcher.BeginInvoke(new Action(() => compLastErr = e.Data.Trim()));
            };

            try { p.Start(); }
            catch (Exception ex)
            {
                compFailed.Add(new KeyValuePair<string, string>(compQueue[compIndex].FileName, ex.Message));
                AdvanceCompQueue();
                return;
            }

            compProc = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            new Thread(() =>
            {
                p.WaitForExit();
                int code = p.ExitCode;
                Dispatcher.BeginInvoke(new Action(() => OnCompExit(code)));
            }) { IsBackground = true }.Start();
        }

        void OnCompProgressLine(string line)
        {
            if (line.StartsWith("out_time_us=") && compDurationSec > 0)
            {
                long us;
                if (long.TryParse(line.Substring(12).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out us))
                {
                    double rawPct = Math.Min(100.0, Math.Max(0.0, (us / 1000000.0) / compDurationSec * 100.0));
                    double totalPct = compTotalPasses == 2
                        ? (compPass == 1 ? rawPct * 0.5 : 50.0 + rawPct * 0.5)
                        : rawPct;
                    CompBar.Value = totalPct;
                    CompPercentText.Text = Math.Floor(totalPct) + "%";
                }
            }
            else if (line.StartsWith("speed="))
            {
                string spd = line.Substring(6).Trim();
                if (spd.Length > 0 && spd != "N/A")
                {
                    string prefix = compTotalPasses == 2 ? "Pass " + compPass + " of 2" : "Compressing";
                    CompStatusText.Text = prefix + "    ·    Speed " + spd;
                }
            }
        }

        void CleanupTempPassFiles()
        {
            if (string.IsNullOrEmpty(compTempPrefix)) return;
            try
            {
                string dir = Path.GetDirectoryName(compTempPrefix);
                string name = Path.GetFileName(compTempPrefix);
                foreach (var f in Directory.GetFiles(dir, name + "*"))
                    File.Delete(f);
            }
            catch { }
        }

        void OnCompExit(int code)
        {
            compProc = null;

            if (compCancelled)
            {
                CleanupTempPassFiles();
                try { if (File.Exists(compCurrentOut)) File.Delete(compCurrentOut); }
                catch { }
                FinishCompRun();
                return;
            }

            if (code == 0 && compPass < compTotalPasses)
            {
                compPass++;
                LaunchCompPass(FindFfmpeg(), compQueue[compIndex].FilePath, GetTargetMb());
                return;
            }

            CleanupTempPassFiles();

            var item = compQueue[compIndex];
            if (code == 0 && File.Exists(compCurrentOut))
            {
                long outSize = 0;
                try { outSize = new FileInfo(compCurrentOut).Length; }
                catch { }
                string note;
                if (item.SizeBytes > 0 && outSize > 0)
                {
                    int pct = (int)Math.Round((1.0 - (double)outSize / item.SizeBytes) * 100.0);
                    string diff = pct >= 0 ? pct + "% smaller" : Math.Abs(pct) + "% larger";
                    note = CompFileItem.FormatBytes(item.SizeBytes) + " → " + CompFileItem.FormatBytes(outSize) + " (" + diff + ")";
                }
                else
                {
                    note = CompFileItem.FormatBytes(outSize);
                }
                compDoneCount++;
                AddCompHistory(compCurrentOut, note);
            }
            else
            {
                try { if (File.Exists(compCurrentOut)) File.Delete(compCurrentOut); }
                catch { }
                compFailed.Add(new KeyValuePair<string, string>(item.FileName, compLastErr ?? "FFmpeg exited with code " + code));
            }

            AdvanceCompQueue();
        }

        void AdvanceCompQueue()
        {
            compIndex++;
            if (compIndex < compQueue.Count && !compCancelled)
            {
                StartNextCompress();
                return;
            }
            FinishCompRun();
        }

        void FinishCompRun()
        {
            compRunning = false;
            SetCompBusy(false);

            var green = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97));
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x4A));
            var danger = (Brush)root.FindResource("Danger");
            CompPercentText.Text = "";

            if (compCancelled)
            {
                CompQueueText.Visibility = Visibility.Collapsed;
                CompNowTitle.Text = "Compression cancelled";
                CompBar.Value = 0;
                CompStatusText.Text = compDoneCount > 0
                    ? compDoneCount + " of " + compQueue.Count + " finished before you cancelled."
                    : "Cancelled. No partial files were kept.";
                return;
            }

            if (compFailed.Count == 0)
            {
                CompBar.Value = 100;
                CompPercentText.Text = "100%";
                CompBar.Foreground = CompStatusText.Foreground = green;
                if (compQueue.Count > 1)
                {
                    CompQueueText.Text = "BATCH COMPLETE";
                    CompNowTitle.Text = "All " + compQueue.Count + " videos compressed";
                    CompStatusText.Text = "Done! Check Recent Compressions below to play or open them.";
                }
                else if (compHistory.Count > 0)
                {
                    CompStatusText.Text = "Done! " + compHistory[0].Note;
                }
                compFiles.Clear();
                UpdateCompQueueUi();
                return;
            }

            CompBar.Value = compDoneCount == 0 ? 0 : 100;
            CompBar.Foreground = CompStatusText.Foreground = compDoneCount == 0 ? danger : amber;
            CompNowTitle.Text = compDoneCount == 0 ? "Compression failed" : compDoneCount + " compressed, " + compFailed.Count + " failed";
            CompStatusText.Text = string.Join("\n", compFailed.Take(2).Select(f => "• " + f.Key + "  —  " + f.Value));
        }

        void CancelCompress()
        {
            if (compProc == null) return;
            compCancelled = true;
            CompStatusText.Text = "Cancelling...";
            KillTree(compProc);
        }

        // ---------------------------------------------------------------- video re-encoder

        void UpdateReencModeUi()
        {
            if (ReencGpuChk == null || ReencCfrChk == null) return;
            bool remux = ReencRemux.IsChecked == true;
            ReencGpuChk.IsEnabled = !Busy && !remux && compGpuVendor != null;
            ReencCfrChk.IsEnabled = !Busy && !remux;
            ReencError.Visibility = Visibility.Collapsed;
        }

        void UpdateReencQueueUi()
        {
            int n = reencFiles.Count;
            ReencDropHint.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
            ReencFilesLabel.Text = n == 0 ? "VIDEO FILES TO RE-ENCODE" : "VIDEO FILES TO RE-ENCODE (" + n + ")";
            ReencClearQueueBtn.IsEnabled = !Busy && n > 0;
            ReencError.Visibility = Visibility.Collapsed;
            if (!Busy)
                ReencodeBtn.Content = n > 1 ? "Re-encode all " + n + " videos" : "Re-encode";
        }

        void BrowseReencFiles()
        {
            if (Busy) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select video files to re-encode",
                Multiselect = true,
                Filter = "Video & animation files|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.m4v;*.wmv;*.flv;*.ts;*.mts;*.m2ts;*.mpg;*.mpeg;*.3gp;*.ogv;*.vob;*.asf;*.gif;*.apng;*.webp|All files|*.*"
            };
            if (dlg.ShowDialog(this) == true)
                AddReencFiles(dlg.FileNames);
        }

        void AddReencFiles(IEnumerable<string> paths)
        {
            foreach (var p in paths)
            {
                if (!File.Exists(p)) continue;
                if (reencFiles.Any(f => string.Equals(f.FilePath, p, StringComparison.OrdinalIgnoreCase))) continue;
                long size = 0;
                try { size = new FileInfo(p).Length; }
                catch { }
                reencFiles.Add(new CompFileItem { FilePath = p, SizeBytes = size });
            }
            UpdateReencQueueUi();
        }

        void OnReencFileButton(object sender, RoutedEventArgs e)
        {
            if (Busy) return;
            var btn = e.OriginalSource as Button;
            if (btn == null) return;
            var item = btn.DataContext as CompFileItem;
            if (item == null) return;
            reencFiles.Remove(item);
            UpdateReencQueueUi();
        }

        void LoadReencHistory()
        {
            try
            {
                if (File.Exists(ReencHistoryFile))
                {
                    foreach (var line in File.ReadAllLines(ReencHistoryFile, Utf8))
                    {
                        var p = line.Split('\t');
                        if (p.Length < 3) continue;
                        DateTime when;
                        if (!DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when))
                            when = DateTime.Now;
                        reencHistory.Add(new HistoryItem
                        {
                            When = when,
                            Title = p[1],
                            FilePath = p[2],
                            Note = p.Length >= 4 ? p[3] : null
                        });
                    }
                }
            }
            catch { }
            UpdateReencEmptyState();
        }

        void SaveReencHistory()
        {
            try
            {
                File.WriteAllLines(ReencHistoryFile, reencHistory.Take(300).Select(h =>
                    h.When.ToString("o") + "\t" + h.Title.Replace('\t', ' ') + "\t" + h.FilePath + "\t" + (h.Note ?? "")), Utf8);
            }
            catch { }
        }

        void AddReencHistory(string file, string note)
        {
            foreach (var old in reencHistory.Where(h => string.Equals(h.FilePath, file, StringComparison.OrdinalIgnoreCase)).ToList())
                reencHistory.Remove(old);
            reencHistory.Insert(0, new HistoryItem
            {
                Title = Path.GetFileNameWithoutExtension(file),
                FilePath = file,
                When = DateTime.Now,
                Note = note
            });
            SaveReencHistory();
            UpdateReencEmptyState();
            ReencHistoryList.ScrollIntoView(reencHistory[0]);
        }

        void ClearReencHistory()
        {
            if (reencHistory.Count == 0) return;
            var r = MessageBox.Show(this, "Clear the list of recent re-encodes?\n\nYour re-encoded files will NOT be deleted.",
                "Clear list", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            reencHistory.Clear();
            SaveReencHistory();
            UpdateReencEmptyState();
        }

        void UpdateReencEmptyState()
        {
            ReencEmptyText.Visibility = reencHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        string GetReencOutputExt()
        {
            if (ReencFmtMkv.IsChecked == true) return ".mkv";
            if (ReencFmtMov.IsChecked == true) return ".mov";
            if (ReencFmtAvi.IsChecked == true) return ".avi";
            if (ReencFmtWebm.IsChecked == true) return ".webm";
            return ".mp4";
        }

        string GetUniqueReencPath(string inputPath)
        {
            string dir = ReencSameFolderChk.IsChecked == true ? Path.GetDirectoryName(inputPath) : saveFolder;
            Directory.CreateDirectory(dir);
            string ext = GetReencOutputExt();
            string baseName = Path.GetFileNameWithoutExtension(inputPath) + " (reencoded)";
            string candidate = Path.Combine(dir, baseName + ext);
            int n = 2;
            while (File.Exists(candidate))
            {
                candidate = Path.Combine(dir, baseName + " (" + n + ")" + ext);
                n++;
            }
            return candidate;
        }

        void SetReencBusy(bool busy)
        {
            ReencodeBtn.IsEnabled = !busy;
            if (busy)
                ReencodeBtn.Content = reencQueue.Count > 1
                    ? "Re-encoding " + (reencIndex + 1) + " of " + reencQueue.Count + "..."
                    : "Re-encoding...";
            else
                UpdateReencQueueUi();

            ReencCancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            ReencAddBtn.IsEnabled = !busy;
            ReencClearQueueBtn.IsEnabled = !busy && reencFiles.Count > 0;
            ReencRemux.IsEnabled = ReencStable.IsEnabled = ReencArchival.IsEnabled = !busy;
            ReencFmtMp4.IsEnabled = ReencFmtMkv.IsEnabled = ReencFmtMov.IsEnabled = ReencFmtAvi.IsEnabled = ReencFmtWebm.IsEnabled = !busy;
            ReencSameFolderChk.IsEnabled = !busy;
            ReencGpuChk.IsEnabled = !busy && ReencRemux.IsChecked != true && compGpuVendor != null;
            ReencCfrChk.IsEnabled = !busy && ReencRemux.IsChecked != true;
            NavDownloadTab.IsEnabled = NavCompressTab.IsEnabled = NavReencodeTab.IsEnabled = NavTrimTab.IsEnabled = !busy;
        }

        void StartReencode()
        {
            if (Busy) return;
            ReencError.Visibility = Visibility.Collapsed;

            if (reencFiles.Count == 0)
            {
                ReencError.Text = "Add at least one video file first.";
                ReencError.Visibility = Visibility.Visible;
                return;
            }
            string ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                ShowError("FFmpeg wasn't found.", "Install FFmpeg (e.g. winget install Gyan.FFmpeg) or place ffmpeg.exe in:\n" + appDir);
                return;
            }

            reencQueue.Clear();
            reencQueue.AddRange(reencFiles);
            reencFailed.Clear();
            reencIndex = 0;
            reencDoneCount = 0;
            reencCancelled = false;
            reencRunning = true;
            SetReencBusy(true);
            StartNextReencode();
        }

        void StartNextReencode()
        {
            var item = reencQueue[reencIndex];
            ReencQueueText.Visibility = reencQueue.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ReencQueueText.Text = "VIDEO " + (reencIndex + 1) + " OF " + reencQueue.Count
                + (reencDoneCount > 0 ? "    ·    " + reencDoneCount + " DONE" : "")
                + (reencFailed.Count > 0 ? "    ·    " + reencFailed.Count + " FAILED" : "");

            ReencNowTitle.Text = item.FileName;
            ReencPercentText.Text = "0%";
            ReencBar.Value = 0;
            ReencBar.Foreground = (Brush)root.FindResource("Accent");
            ReencStatusText.Foreground = (Brush)root.FindResource("Muted");
            ReencStatusText.Text = "Analyzing video...";
            ReencProgressPanel.Visibility = Visibility.Visible;
            SetReencBusy(true);

            reencLastErr = null;
            reencDurationSec = 0;
            reencTriedRemux = ReencRemux.IsChecked == true;

            string ffmpeg = FindFfmpeg();
            string ffprobe = FindFfprobe();

            try { reencCurrentOut = GetUniqueReencPath(item.FilePath); }
            catch (Exception ex)
            {
                reencFailed.Add(new KeyValuePair<string, string>(item.FileName, ex.Message));
                AdvanceReencQueue();
                return;
            }

            new Thread(() =>
            {
                double dur = ProbeDurationSeconds(ffprobe, ffmpeg, item.FilePath);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (reencCancelled) { FinishReencRun(); return; }
                    reencDurationSec = dur;
                    LaunchReencode(ffmpeg, item.FilePath, reencTriedRemux);
                }));
            }) { IsBackground = true }.Start();
        }

        void LaunchReencode(string ffmpeg, string inputPath, bool tryRemux)
        {
            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", Q(inputPath) };
            string outExt = (Path.GetExtension(reencCurrentOut) ?? ".mp4").ToLowerInvariant();
            bool faststart = outExt == ".mp4" || outExt == ".mov";

            if (tryRemux)
            {
                args.AddRange(new[] { "-c", "copy" });
                if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                args.Add(Q(reencCurrentOut));
                ReencStatusText.Text = "Fast remuxing (lossless container swap)...";
            }
            else
            {
                args.AddRange(new[] { "-vf", Q("scale=trunc(iw/2)*2:trunc(ih/2)*2") });
                if (ReencCfrChk.IsChecked == true)
                    args.AddRange(new[] { "-vsync", "cfr" });

                if (outExt == ".webm")
                {
                    args.AddRange(new[] { "-c:v", "libvpx-vp9", "-crf", "18", "-b:v", "0", "-pix_fmt", "yuv420p" });
                    AddAudioArgs(args, outExt, false, 192);
                    args.Add(Q(reencCurrentOut));
                    ReencStatusText.Text = "Re-encoding to WebM (VP9 high quality)...";
                }
                else
                {
                    bool useGpu = ReencGpuChk.IsChecked == true && compGpuVendor != null;
                    bool archival = ReencArchival.IsChecked == true && outExt != ".avi";
                    string codec = archival ? "hevc" : "h264";

                    if (useGpu)
                    {
                        string enc = codec + "_" + compGpuVendor;
                        int cq = archival ? 18 : 16;
                        args.AddRange(new[] { "-c:v", enc });
                        if (compGpuVendor == "nvenc")
                            args.AddRange(new[] { "-preset", "p5", "-rc", "vbr", "-cq", cq.ToString(CultureInfo.InvariantCulture), "-b:v", "0" });
                        else if (compGpuVendor == "qsv")
                            args.AddRange(new[] { "-preset", "medium", "-global_quality", cq.ToString(CultureInfo.InvariantCulture) });
                        else
                            args.AddRange(new[] { "-quality", "quality", "-rc", "cqp", "-qp_i", cq.ToString(CultureInfo.InvariantCulture), "-qp_p", cq.ToString(CultureInfo.InvariantCulture) });
                        if (codec == "hevc" && faststart) args.AddRange(new[] { "-tag:v", "hvc1" });
                        ReencStatusText.Text = "Re-encoding with GPU (" + enc + ", near-lossless)...";
                    }
                    else if (archival)
                    {
                        args.AddRange(new[] { "-c:v", "libx265", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p" });
                        if (faststart) args.AddRange(new[] { "-tag:v", "hvc1" });
                        ReencStatusText.Text = "Re-encoding to H.265 (CRF 18, archival)...";
                    }
                    else
                    {
                        args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "16", "-pix_fmt", "yuv420p" });
                        ReencStatusText.Text = "Re-encoding to stable " + outExt.TrimStart('.').ToUpperInvariant() + " (H.264, CRF 16)...";
                    }

                    AddAudioArgs(args, outExt, false, 192);
                    if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                    args.Add(Q(reencCurrentOut));
                }
            }

            args.AddRange(new[] { "-progress", "pipe:1", "-nostats" });

            var psi = new ProcessStartInfo(ffmpeg, string.Join(" ", args))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };

            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null) Dispatcher.BeginInvoke(new Action(() => OnReencProgressLine(e.Data)));
            };
            p.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    Dispatcher.BeginInvoke(new Action(() => reencLastErr = e.Data.Trim()));
            };

            try { p.Start(); }
            catch (Exception ex)
            {
                reencFailed.Add(new KeyValuePair<string, string>(reencQueue[reencIndex].FileName, ex.Message));
                AdvanceReencQueue();
                return;
            }

            reencProc = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            new Thread(() =>
            {
                p.WaitForExit();
                int code = p.ExitCode;
                Dispatcher.BeginInvoke(new Action(() => OnReencExit(code, tryRemux)));
            }) { IsBackground = true }.Start();
        }

        void OnReencProgressLine(string line)
        {
            if (line.StartsWith("out_time_us=") && reencDurationSec > 0)
            {
                long us;
                if (long.TryParse(line.Substring(12).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out us))
                {
                    double pct = Math.Min(100.0, Math.Max(0.0, (us / 1000000.0) / reencDurationSec * 100.0));
                    ReencBar.Value = pct;
                    ReencPercentText.Text = Math.Floor(pct) + "%";
                }
            }
            else if (line.StartsWith("speed="))
            {
                string spd = line.Substring(6).Trim();
                if (spd.Length > 0 && spd != "N/A")
                    ReencStatusText.Text = (reencTriedRemux ? "Remuxing" : "Re-encoding") + "    ·    Speed " + spd;
            }
        }

        void OnReencExit(int code, bool wasRemux)
        {
            reencProc = null;

            if (reencCancelled)
            {
                try { if (File.Exists(reencCurrentOut)) File.Delete(reencCurrentOut); }
                catch { }
                FinishReencRun();
                return;
            }

            // If lossless remux failed (e.g., AVI/WEBM codecs aren't allowed in MP4), automatically fall back to clean H.264 re-encode
            if (code != 0 && wasRemux)
            {
                try { if (File.Exists(reencCurrentOut)) File.Delete(reencCurrentOut); }
                catch { }
                reencTriedRemux = false;
                reencLastErr = null;
                ReencBar.Value = 0;
                ReencPercentText.Text = "0%";
                ReencStatusText.Text = "Codecs need conversion for this container — switching to stable re-encode...";
                LaunchReencode(FindFfmpeg(), reencQueue[reencIndex].FilePath, false);
                return;
            }

            var item = reencQueue[reencIndex];
            if (code == 0 && File.Exists(reencCurrentOut))
            {
                long outSize = 0;
                try { outSize = new FileInfo(reencCurrentOut).Length; }
                catch { }
                string inExt = (Path.GetExtension(item.FilePath) ?? "").TrimStart('.').ToUpperInvariant();
                string outExt = (Path.GetExtension(reencCurrentOut) ?? "").TrimStart('.').ToUpperInvariant();
                string note = inExt + " → " + outExt + "    ·    " + CompFileItem.FormatBytes(outSize);
                reencDoneCount++;
                AddReencHistory(reencCurrentOut, note);
            }
            else
            {
                try { if (File.Exists(reencCurrentOut)) File.Delete(reencCurrentOut); }
                catch { }
                reencFailed.Add(new KeyValuePair<string, string>(item.FileName, reencLastErr ?? "FFmpeg exited with code " + code));
            }

            AdvanceReencQueue();
        }

        void AdvanceReencQueue()
        {
            reencIndex++;
            if (reencIndex < reencQueue.Count && !reencCancelled)
            {
                StartNextReencode();
                return;
            }
            FinishReencRun();
        }

        void FinishReencRun()
        {
            reencRunning = false;
            SetReencBusy(false);

            var green = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97));
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x4A));
            var danger = (Brush)root.FindResource("Danger");
            ReencPercentText.Text = "";

            if (reencCancelled)
            {
                ReencQueueText.Visibility = Visibility.Collapsed;
                ReencNowTitle.Text = "Re-encode cancelled";
                ReencBar.Value = 0;
                ReencStatusText.Text = reencDoneCount > 0
                    ? reencDoneCount + " of " + reencQueue.Count + " finished before you cancelled."
                    : "Cancelled. No partial files were kept.";
                return;
            }

            if (reencFailed.Count == 0)
            {
                ReencBar.Value = 100;
                ReencPercentText.Text = "100%";
                ReencBar.Foreground = ReencStatusText.Foreground = green;
                if (reencQueue.Count > 1)
                {
                    ReencQueueText.Text = "BATCH COMPLETE";
                    ReencNowTitle.Text = "All " + reencQueue.Count + " videos re-encoded";
                    ReencStatusText.Text = "Done! Check Recent Re-encodes below to play or open them.";
                }
                else if (reencHistory.Count > 0)
                {
                    ReencStatusText.Text = "Done! " + reencHistory[0].Note;
                }
                reencFiles.Clear();
                UpdateReencQueueUi();
                return;
            }

            ReencBar.Value = reencDoneCount == 0 ? 0 : 100;
            ReencBar.Foreground = ReencStatusText.Foreground = reencDoneCount == 0 ? danger : amber;
            ReencNowTitle.Text = reencDoneCount == 0 ? "Re-encode failed" : reencDoneCount + " re-encoded, " + reencFailed.Count + " failed";
            ReencStatusText.Text = string.Join("\n", reencFailed.Take(2).Select(f => "• " + f.Key + "  —  " + f.Value));
        }

        void CancelReencode()
        {
            if (reencProc == null) return;
            reencCancelled = true;
            ReencStatusText.Text = "Cancelling...";
            KillTree(reencProc);
        }

        // ---------------------------------------------------------------- video trimmer

        static string FormatTime(double sec)
        {
            if (sec < 0) sec = 0;
            int total = (int)Math.Floor(sec);
            double frac = sec - total;
            int h = total / 3600;
            int m = (total % 3600) / 60;
            double s = (total % 60) + frac;
            if (h > 0)
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00.0}", h, m, s);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00.0}", m, s);
        }

        void UpdateTrimUi()
        {
            if (TrimTargetPanel == null) return;
            TrimTargetPanel.Visibility = TrimTargetSize.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            TrimError.Visibility = Visibility.Collapsed;
        }

        void ResetTrimHandles()
        {
            if (trimSourceDurSec <= 0) return;
            PauseTrimPlayer();
            trimStartSec = 0;
            trimEndSec = trimSourceDurSec;
            trimPlayheadSec = 0;
            SeekTrimPlayer(0);
            UpdateTrimHandlesVisual();
        }

        void UpdateTrimHandlesVisual()
        {
            if (TrimTrackGrid == null || TrimLeftHandle == null) return;
            double w = TrimTrackGrid.ActualWidth;
            double handleW = 16;
            double usable = w - handleW * 2;

            if (trimSourceDurSec <= 0 || usable <= 10)
            {
                TrimLeftHandle.Margin = new Thickness(0);
                TrimRightHandle.Margin = new Thickness(Math.Max(handleW, w - handleW), 0, 0, 0);
                TrimLeftDim.Width = 0;
                TrimRightDim.Width = 0;
                TrimSelectedBox.Margin = new Thickness(handleW, 0, 0, 0);
                TrimSelectedBox.Width = Math.Max(0, usable);
                TrimPlayhead.Visibility = Visibility.Collapsed;
                if (string.IsNullOrEmpty(trimSourcePath))
                    TrimPreviewText.Text = "Drag the yellow handles to trim start & end";
                return;
            }

            double leftFrac = Math.Max(0, Math.Min(1, trimStartSec / trimSourceDurSec));
            double rightFrac = Math.Max(0, Math.Min(1, trimEndSec / trimSourceDurSec));

            double leftX = leftFrac * usable;
            double rightX = handleW + rightFrac * usable;

            TrimLeftHandle.Margin = new Thickness(leftX, 0, 0, 0);
            TrimRightHandle.Margin = new Thickness(rightX, 0, 0, 0);

            TrimLeftDim.Width = Math.Max(0, leftX);
            TrimRightDim.Width = Math.Max(0, w - (rightX + handleW));

            TrimSelectedBox.Margin = new Thickness(leftX + handleW, 0, 0, 0);
            TrimSelectedBox.Width = Math.Max(0, rightX - (leftX + handleW));

            double playFrac = Math.Max(0, Math.Min(1, trimPlayheadSec / trimSourceDurSec));
            double playX = handleW + playFrac * usable;
            TrimPlayhead.Margin = new Thickness(playX, 2, 0, 2);
            TrimPlayhead.Visibility = Visibility.Visible;

            double kept = Math.Max(0, trimEndSec - trimStartSec);
            TrimPreviewText.Text = "Start: " + FormatTime(trimStartSec) + "    ·    End: " + FormatTime(trimEndSec) + "    ·    Kept: " + FormatTime(kept);
        }

        void BeginTrimDrag(int mode, MouseButtonEventArgs e)
        {
            if (Busy || trimSourceDurSec <= 0) return;
            trimDragMode = mode;
            PauseTrimPlayer();
            TrimTrackGrid.CaptureMouse();
            ApplyTrimDragPoint(e.GetPosition(TrimTrackGrid).X);
            e.Handled = true;
        }

        void OnTrimTrackMouseMove(object sender, MouseEventArgs e)
        {
            if (trimDragMode == 0 || trimSourceDurSec <= 0) return;
            ApplyTrimDragPoint(e.GetPosition(TrimTrackGrid).X);
        }

        void EndTrimDrag(object sender, MouseButtonEventArgs e)
        {
            if (trimDragMode == 0) return;
            trimDragMode = 0;
            if (TrimTrackGrid.IsMouseCaptured) TrimTrackGrid.ReleaseMouseCapture();
        }

        void ApplyTrimDragPoint(double x)
        {
            double w = TrimTrackGrid.ActualWidth;
            double handleW = 16;
            double usable = w - handleW * 2;
            if (usable <= 10 || trimSourceDurSec <= 0) return;

            double minGap = Math.Min(0.25, trimSourceDurSec * 0.05);

            if (trimDragMode == 1)
            {
                double frac = Math.Max(0, Math.Min(1, x / usable));
                trimStartSec = Math.Min(frac * trimSourceDurSec, trimEndSec - minGap);
                trimStartSec = Math.Max(0, trimStartSec);
                trimPlayheadSec = trimStartSec;
                SeekTrimPlayer(trimStartSec);
            }
            else if (trimDragMode == 2)
            {
                double frac = Math.Max(0, Math.Min(1, (x - handleW) / usable));
                trimEndSec = Math.Max(frac * trimSourceDurSec, trimStartSec + minGap);
                trimEndSec = Math.Min(trimSourceDurSec, trimEndSec);
                trimPlayheadSec = trimEndSec;
                SeekTrimPlayer(trimEndSec);
            }
            else if (trimDragMode == 3)
            {
                double frac = Math.Max(0, Math.Min(1, (x - handleW) / usable));
                trimPlayheadSec = frac * trimSourceDurSec;
                SeekTrimPlayer(trimPlayheadSec);
            }
            UpdateTrimHandlesVisual();
        }

        void SeekTrimPlayer(double sec)
        {
            if (!trimPlayerReady) return;
            try { TrimPlayer.Position = TimeSpan.FromSeconds(Math.Max(0, sec)); }
            catch { }
        }

        void ToggleTrimPlay()
        {
            if (!trimPlayerReady || trimSourceDurSec <= 0) return;
            if (trimPlaying)
            {
                PauseTrimPlayer();
            }
            else
            {
                if (trimPlayheadSec < trimStartSec || trimPlayheadSec >= trimEndSec - 0.05)
                {
                    trimPlayheadSec = trimStartSec;
                    SeekTrimPlayer(trimStartSec);
                }
                trimPlaying = true;
                TrimPlayBtn.Content = "❚❚ Pause";
                TrimPlayer.Play();
                trimTimer.Start();
            }
        }

        void PauseTrimPlayer()
        {
            trimPlaying = false;
            if (trimTimer != null) trimTimer.Stop();
            if (TrimPlayBtn != null) TrimPlayBtn.Content = "▶ Play";
            if (trimPlayerReady)
            {
                try { TrimPlayer.Pause(); }
                catch { }
            }
        }

        void OnTrimTimerTick(object sender, EventArgs e)
        {
            if (!trimPlaying || !trimPlayerReady) return;
            double pos = TrimPlayer.Position.TotalSeconds;
            trimPlayheadSec = pos;
            if (pos >= trimEndSec)
            {
                PauseTrimPlayer();
                trimPlayheadSec = trimStartSec;
                SeekTrimPlayer(trimStartSec);
            }
            UpdateTrimHandlesVisual();
        }

        void BrowseTrimFile()
        {
            if (Busy) return;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select a video file to trim",
                Multiselect = false,
                Filter = "Video & animation files|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.m4v;*.wmv;*.flv;*.ts;*.mts;*.m2ts;*.mpg;*.mpeg;*.3gp;*.ogv;*.vob;*.asf;*.gif;*.apng;*.webp|All files|*.*"
            };
            if (dlg.ShowDialog(this) == true)
                LoadTrimFile(dlg.FileName);
        }

        void LoadTrimFile(string path)
        {
            if (!File.Exists(path)) return;
            PauseTrimPlayer();
            trimPlayerReady = false;
            trimSourcePath = path;
            trimSourceDurSec = 0;
            trimStartSec = 0;
            trimEndSec = 0;
            trimPlayheadSec = 0;
            trimSourceBytes = 0;
            try { trimSourceBytes = new FileInfo(path).Length; }
            catch { }

            TrimFileText.Text = Path.GetFileName(path);
            TrimFileHint.Visibility = Visibility.Collapsed;
            TrimError.Visibility = Visibility.Collapsed;
            TrimPlayBtn.IsEnabled = false;
            TrimFilmstrip.Children.Clear();
            TrimVideoPlaceholder.Text = "Loading preview...";
            TrimVideoPlaceholder.Visibility = Visibility.Visible;
            TrimPreviewText.Text = "Reading video...";

            try
            {
                TrimPlayer.Source = new Uri(path);
                TrimPlayer.Play();
                TrimPlayer.Pause();
            }
            catch { }

            string ffmpeg = FindFfmpeg();
            string ffprobe = FindFfprobe();
            new Thread(() =>
            {
                double dur = ProbeDurationSeconds(ffprobe, ffmpeg, path);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!string.Equals(trimSourcePath, path, StringComparison.OrdinalIgnoreCase)) return;
                    if (dur > 0)
                    {
                        trimSourceDurSec = dur;
                        trimStartSec = 0;
                        trimEndSec = dur;
                        UpdateTrimHandlesVisual();
                        GenerateTrimFilmstrip(ffmpeg, path, dur);
                    }
                    else
                    {
                        TrimPreviewText.Text = "Couldn't read duration (is FFmpeg/FFprobe installed?)";
                    }
                }));
            }) { IsBackground = true }.Start();
        }

        void GenerateTrimFilmstrip(string ffmpeg, string videoPath, double dur)
        {
            if (ffmpeg == null || dur <= 0) return;
            new Thread(() =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "ytdl_thumbs_" + Guid.NewGuid().ToString("N"));
                var bitmaps = new List<System.Windows.Media.Imaging.BitmapImage>();
                try
                {
                    Directory.CreateDirectory(tempDir);
                    double fps = 8.0 / dur;
                    string fpsStr = fps.ToString("0.######", CultureInfo.InvariantCulture);
                    string outPattern = Path.Combine(tempDir, "t_%d.jpg");
                    var psi = new ProcessStartInfo(ffmpeg, "-y -hide_banner -loglevel error -i " + Q(videoPath)
                        + " -vf " + Q("fps=" + fpsStr + ",scale=-1:48") + " -frames:v 8 " + Q(outPattern))
                    {
                        UseShellExecute = false, CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi))
                        p.WaitForExit(15000);

                    for (int i = 1; i <= 8; i++)
                    {
                        string f = Path.Combine(tempDir, "t_" + i + ".jpg");
                        if (!File.Exists(f)) continue;
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(f);
                        bmp.EndInit();
                        bmp.Freeze();
                        bitmaps.Add(bmp);
                    }
                }
                catch { }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
                    catch { }
                }

                if (bitmaps.Count == 0) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!string.Equals(trimSourcePath, videoPath, StringComparison.OrdinalIgnoreCase)) return;
                    TrimFilmstrip.Children.Clear();
                    foreach (var bmp in bitmaps)
                    {
                        TrimFilmstrip.Children.Add(new System.Windows.Controls.Image
                        {
                            Source = bmp,
                            Stretch = Stretch.UniformToFill
                        });
                    }
                }));
            }) { IsBackground = true }.Start();
        }

        void LoadTrimHistory()
        {
            try
            {
                if (File.Exists(TrimHistoryFile))
                {
                    foreach (var line in File.ReadAllLines(TrimHistoryFile, Utf8))
                    {
                        var p = line.Split('\t');
                        if (p.Length < 3) continue;
                        DateTime when;
                        if (!DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when))
                            when = DateTime.Now;
                        trimHistory.Add(new HistoryItem
                        {
                            When = when,
                            Title = p[1],
                            FilePath = p[2],
                            Note = p.Length >= 4 ? p[3] : null
                        });
                    }
                }
            }
            catch { }
            UpdateTrimEmptyState();
        }

        void SaveTrimHistory()
        {
            try
            {
                File.WriteAllLines(TrimHistoryFile, trimHistory.Take(300).Select(h =>
                    h.When.ToString("o") + "\t" + h.Title.Replace('\t', ' ') + "\t" + h.FilePath + "\t" + (h.Note ?? "")), Utf8);
            }
            catch { }
        }

        void AddTrimHistory(string file, string note)
        {
            foreach (var old in trimHistory.Where(h => string.Equals(h.FilePath, file, StringComparison.OrdinalIgnoreCase)).ToList())
                trimHistory.Remove(old);
            trimHistory.Insert(0, new HistoryItem
            {
                Title = Path.GetFileNameWithoutExtension(file),
                FilePath = file,
                When = DateTime.Now,
                Note = note
            });
            SaveTrimHistory();
            UpdateTrimEmptyState();
            TrimHistoryList.ScrollIntoView(trimHistory[0]);
        }

        void ClearTrimHistory()
        {
            if (trimHistory.Count == 0) return;
            var r = MessageBox.Show(this, "Clear the list of recent trims?\n\nYour trimmed files will NOT be deleted.",
                "Clear list", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            trimHistory.Clear();
            SaveTrimHistory();
            UpdateTrimEmptyState();
        }

        void UpdateTrimEmptyState()
        {
            TrimEmptyText.Visibility = trimHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        double GetTrimTargetMb()
        {
            string custom = TrimTargetCustomBox.Text.Trim();
            if (custom.Length > 0)
            {
                double val;
                if (double.TryParse(custom, NumberStyles.Float, CultureInfo.InvariantCulture, out val) && val > 0)
                    return val;
                return -1;
            }
            if (TrimTarget10.IsChecked == true) return 10;
            if (TrimTarget50.IsChecked == true) return 50;
            if (TrimTarget100.IsChecked == true) return 100;
            return 25;
        }

        string GetTrimOutputExt(string inputPath)
        {
            if (TrimFmtSame.IsChecked == true)
            {
                string ext = Path.GetExtension(inputPath);
                if (!string.IsNullOrEmpty(ext)) return ext.ToLowerInvariant();
            }
            if (TrimFmtMkv.IsChecked == true) return ".mkv";
            if (TrimFmtMov.IsChecked == true) return ".mov";
            return ".mp4";
        }

        string GetUniqueTrimPath(string inputPath)
        {
            string dir = TrimSameFolderChk.IsChecked == true ? Path.GetDirectoryName(inputPath) : saveFolder;
            Directory.CreateDirectory(dir);
            string ext = GetTrimOutputExt(inputPath);
            string baseName = Path.GetFileNameWithoutExtension(inputPath) + " (trimmed)";
            string candidate = Path.Combine(dir, baseName + ext);
            int n = 2;
            while (File.Exists(candidate))
            {
                candidate = Path.Combine(dir, baseName + " (" + n + ")" + ext);
                n++;
            }
            return candidate;
        }

        void SetTrimBusy(bool busy)
        {
            TrimBtn.IsEnabled = !busy;
            TrimBtn.Content = busy ? "Trimming..." : "Trim Video";
            TrimCancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            TrimBrowseBtn.IsEnabled = !busy;
            TrimPlayBtn.IsEnabled = !busy && trimPlayerReady;
            TrimResetBtn.IsEnabled = !busy;
            TrimFastCopy.IsEnabled = TrimAccurate.IsEnabled = TrimTargetSize.IsEnabled = !busy;
            TrimTarget10.IsEnabled = TrimTarget25.IsEnabled = TrimTarget50.IsEnabled = TrimTarget100.IsEnabled = TrimTargetCustomBox.IsEnabled = !busy;
            TrimFmtSame.IsEnabled = TrimFmtMp4.IsEnabled = TrimFmtMkv.IsEnabled = TrimFmtMov.IsEnabled = !busy;
            TrimSameFolderChk.IsEnabled = !busy;
            NavDownloadTab.IsEnabled = NavCompressTab.IsEnabled = NavReencodeTab.IsEnabled = NavTrimTab.IsEnabled = !busy;
        }

        void StartTrim()
        {
            if (Busy) return;
            TrimError.Visibility = Visibility.Collapsed;
            PauseTrimPlayer();

            string ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                ShowError("FFmpeg wasn't found.", "Install FFmpeg (e.g. winget install Gyan.FFmpeg) or place ffmpeg.exe in:\n" + appDir);
                return;
            }

            if (string.IsNullOrEmpty(trimSourcePath) || trimSourceDurSec <= 0)
            {
                TrimError.Text = "Choose a video first.";
                TrimError.Visibility = Visibility.Visible;
                return;
            }
            if (trimEndSec - trimStartSec <= 0.1)
            {
                TrimError.Text = "Nothing left to keep — move the yellow handles further apart.";
                TrimError.Visibility = Visibility.Visible;
                return;
            }

            if (TrimTargetSize.IsChecked == true && GetTrimTargetMb() <= 0)
            {
                TrimError.Text = "Enter a valid target size in MB (for example: 25).";
                TrimError.Visibility = Visibility.Visible;
                TrimTargetCustomBox.Focus();
                return;
            }

            try { trimCurrentOut = GetUniqueTrimPath(trimSourcePath); }
            catch (Exception ex) { ShowError("Can't create output path.", ex.Message); return; }

            trimKeepDurSec = trimEndSec - trimStartSec;
            trimPass = 1;
            trimTotalPasses = TrimTargetSize.IsChecked == true ? 2 : 1;
            trimTriedFast = TrimFastCopy.IsChecked == true;
            trimLastErr = null;
            trimCancelled = false;
            trimRunning = true;
            trimTempPrefix = Path.Combine(Path.GetTempPath(), "ytdl_trim_" + Guid.NewGuid().ToString("N"));

            TrimNowTitle.Text = Path.GetFileName(trimSourcePath);
            TrimPercentText.Text = "0%";
            TrimBar.Value = 0;
            TrimBar.Foreground = (Brush)root.FindResource("Accent");
            TrimStatusText.Foreground = (Brush)root.FindResource("Muted");
            TrimProgressPanel.Visibility = Visibility.Visible;
            SetTrimBusy(true);

            LaunchTrimPass(ffmpeg, trimTriedFast);
        }

        void LaunchTrimPass(string ffmpeg, bool fastCopy)
        {
            string ssStr = trimStartSec.ToString("0.###", CultureInfo.InvariantCulture);
            string durStr = trimKeepDurSec.ToString("0.###", CultureInfo.InvariantCulture);
            string outExt = (Path.GetExtension(trimCurrentOut) ?? ".mp4").ToLowerInvariant();
            bool faststart = outExt == ".mp4" || outExt == ".mov";

            var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-ss", ssStr, "-i", Q(trimSourcePath), "-t", durStr };

            if (fastCopy)
            {
                args.AddRange(new[] { "-c", "copy", "-avoid_negative_ts", "make_zero" });
                if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                args.Add(Q(trimCurrentOut));
                TrimStatusText.Text = "Fast trimming (lossless)...";
            }
            else if (TrimTargetSize.IsChecked == true)
            {
                double targetMb = GetTrimTargetMb();
                int audioKbps = targetMb <= 15 ? 96 : 128;
                double totalBits = targetMb * 8192.0 * 1024.0 * 0.96;
                int videoKbps = Math.Max(100, (int)((totalBits / trimKeepDurSec - audioKbps * 1000.0) / 1000.0));

                args.AddRange(new[] { "-vf", Q("scale=trunc(iw/2)*2:trunc(ih/2)*2") });
                args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-pix_fmt", "yuv420p", "-b:v", videoKbps + "k" });
                args.AddRange(new[] { "-pass", trimPass.ToString(CultureInfo.InvariantCulture), "-passlogfile", Q(trimTempPrefix) });
                if (trimPass == 1)
                {
                    args.AddRange(new[] { "-an", "-f", "mp4", "NUL" });
                    TrimStatusText.Text = "Pass 1 of 2 (analyzing trimmed clip)...";
                }
                else
                {
                    AddAudioArgs(args, outExt, false, audioKbps);
                    if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                    args.Add(Q(trimCurrentOut));
                    TrimStatusText.Text = "Pass 2 of 2 (encoding trimmed clip to ~" + targetMb.ToString("0.#", CultureInfo.InvariantCulture) + " MB)...";
                }
            }
            else
            {
                args.AddRange(new[] { "-vf", Q("scale=trunc(iw/2)*2:trunc(ih/2)*2") });
                args.AddRange(new[] { "-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p" });
                AddAudioArgs(args, outExt, false, 192);
                if (faststart) args.AddRange(new[] { "-movflags", "+faststart" });
                args.Add(Q(trimCurrentOut));
                TrimStatusText.Text = "Trimming & encoding (frame-accurate H.264)...";
            }

            args.AddRange(new[] { "-progress", "pipe:1", "-nostats" });

            var psi = new ProcessStartInfo(ffmpeg, string.Join(" ", args))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };

            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null) Dispatcher.BeginInvoke(new Action(() => OnTrimProgressLine(e.Data)));
            };
            p.ErrorDataReceived += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    Dispatcher.BeginInvoke(new Action(() => trimLastErr = e.Data.Trim()));
            };

            try { p.Start(); }
            catch (Exception ex)
            {
                trimRunning = false;
                SetTrimBusy(false);
                ShowError("Couldn't start FFmpeg.", ex.Message);
                return;
            }

            trimProc = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            new Thread(() =>
            {
                p.WaitForExit();
                int code = p.ExitCode;
                Dispatcher.BeginInvoke(new Action(() => OnTrimExit(code, fastCopy)));
            }) { IsBackground = true }.Start();
        }

        void OnTrimProgressLine(string line)
        {
            if (line.StartsWith("out_time_us=") && trimKeepDurSec > 0)
            {
                long us;
                if (long.TryParse(line.Substring(12).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out us))
                {
                    double rawPct = Math.Min(100.0, Math.Max(0.0, (us / 1000000.0) / trimKeepDurSec * 100.0));
                    double totalPct = trimTotalPasses == 2
                        ? (trimPass == 1 ? rawPct * 0.5 : 50.0 + rawPct * 0.5)
                        : rawPct;
                    TrimBar.Value = totalPct;
                    TrimPercentText.Text = Math.Floor(totalPct) + "%";
                }
            }
            else if (line.StartsWith("speed="))
            {
                string spd = line.Substring(6).Trim();
                if (spd.Length > 0 && spd != "N/A")
                {
                    string prefix = trimTotalPasses == 2 ? "Pass " + trimPass + " of 2" : (trimTriedFast ? "Fast trimming" : "Trimming");
                    TrimStatusText.Text = prefix + "    ·    Speed " + spd;
                }
            }
        }

        void CleanupTrimPassFiles()
        {
            if (string.IsNullOrEmpty(trimTempPrefix)) return;
            try
            {
                string dir = Path.GetDirectoryName(trimTempPrefix);
                string name = Path.GetFileName(trimTempPrefix);
                foreach (var f in Directory.GetFiles(dir, name + "*"))
                    File.Delete(f);
            }
            catch { }
        }

        void OnTrimExit(int code, bool wasFastCopy)
        {
            trimProc = null;

            if (trimCancelled)
            {
                CleanupTrimPassFiles();
                try { if (File.Exists(trimCurrentOut)) File.Delete(trimCurrentOut); }
                catch { }
                trimRunning = false;
                SetTrimBusy(false);
                TrimPercentText.Text = "";
                TrimNowTitle.Text = "Trim cancelled";
                TrimBar.Value = 0;
                TrimStatusText.Text = "Cancelled. No partial file was kept.";
                return;
            }

            if (code != 0 && wasFastCopy)
            {
                try { if (File.Exists(trimCurrentOut)) File.Delete(trimCurrentOut); }
                catch { }
                trimTriedFast = false;
                trimLastErr = null;
                TrimBar.Value = 0;
                TrimPercentText.Text = "0%";
                TrimStatusText.Text = "Fast copy not supported for this container — switching to frame-accurate encode...";
                LaunchTrimPass(FindFfmpeg(), false);
                return;
            }

            if (code == 0 && trimPass < trimTotalPasses)
            {
                trimPass++;
                LaunchTrimPass(FindFfmpeg(), false);
                return;
            }

            CleanupTrimPassFiles();
            trimRunning = false;
            SetTrimBusy(false);

            var green = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97));
            var danger = (Brush)root.FindResource("Danger");

            if (code == 0 && File.Exists(trimCurrentOut))
            {
                long outSize = 0;
                try { outSize = new FileInfo(trimCurrentOut).Length; }
                catch { }
                string note = FormatTime(trimKeepDurSec) + "    ·    " + CompFileItem.FormatBytes(outSize);
                AddTrimHistory(trimCurrentOut, note);
                TrimBar.Value = 100;
                TrimPercentText.Text = "100%";
                TrimBar.Foreground = TrimStatusText.Foreground = green;
                TrimStatusText.Text = "Done! Saved " + Path.GetFileName(trimCurrentOut) + " (" + note + ")";
            }
            else
            {
                try { if (File.Exists(trimCurrentOut)) File.Delete(trimCurrentOut); }
                catch { }
                TrimBar.Value = 0;
                TrimPercentText.Text = "";
                TrimBar.Foreground = TrimStatusText.Foreground = danger;
                TrimNowTitle.Text = "Trim failed";
                TrimStatusText.Text = trimLastErr ?? "FFmpeg exited with code " + code;
            }
        }

        void CancelTrim()
        {
            if (trimProc == null) return;
            trimCancelled = true;
            TrimStatusText.Text = "Cancelling...";
            KillTree(trimProc);
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveBatchText();
            if (!Busy) return;
            string what = (trimRunning || trimProc != null) ? "A video trim is still running."
                : (reencRunning || reencProc != null) ? "A video re-encode is still running."
                : (compRunning || compProc != null) ? "A video compression is still running."
                : "A download is still running.";
            var r = MessageBox.Show(this, what + " Stop it and close?", "YouTube Downloader",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            cancelled = true;
            compCancelled = true;
            reencCancelled = true;
            trimCancelled = true;
            if (proc != null) KillTree(proc);
            if (compProc != null) KillTree(compProc);
            if (reencProc != null) KillTree(reencProc);
            if (trimProc != null) KillTree(trimProc);
            CleanupTempPassFiles();
            CleanupTrimPassFiles();
        }
    }

    // Modern Windows "Select folder" dialog (falls back to the classic one if unavailable)
    static class FolderPicker
    {
        public static string Pick(Window owner, string initial)
        {
            try { return PickModern(owner, initial); }
            catch
            {
                using (var d = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = initial, ShowNewFolderButton = true })
                    return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? d.SelectedPath : null;
            }
        }

        static string PickModern(Window owner, string initial)
        {
            var dlg = (IFileOpenDialog)new FileOpenDialogCoClass();
            try
            {
                uint opts;
                dlg.GetOptions(out opts);
                dlg.SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM);
                dlg.SetTitle("Choose where to save downloads");
                if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial))
                {
                    IShellItem folder;
                    if (SHCreateItemFromParsingName(initial, IntPtr.Zero, typeof(IShellItem).GUID, out folder) == 0)
                        dlg.SetFolder(folder);
                }

                int hr = dlg.Show(new WindowInteropHelper(owner).Handle);
                if (hr == ERROR_CANCELLED) return null;
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);

                IShellItem result;
                dlg.GetResult(out result);
                string path;
                result.GetDisplayName(SIGDN_FILESYSPATH, out path);
                return path;
            }
            finally { Marshal.ReleaseComObject(dlg); }
        }

        const uint FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, SIGDN_FILESYSPATH = 0x80058000;
        const int ERROR_CANCELLED = unchecked((int)0x800704C7);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem ppv);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogCoClass { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid,
                [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        }
    }
}
