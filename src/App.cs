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
[assembly: AssemblyVersion("1.0.0.0")]

namespace YtDownloader
{
    public class HistoryItem
    {
        public string Title { get; set; }
        public string FilePath { get; set; }
        public DateTime When { get; set; }

        public string Detail
        {
            get { return When.ToString("MMM d, yyyy  h:mm tt") + "    ·    " + Path.GetDirectoryName(FilePath); }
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

        bool Busy { get { return running || proc != null; } }

        FrameworkElement root, SinglePanel, BatchPanel;
        TextBox UrlBox, BatchBox;
        TextBlock UrlHint, UrlError, LinkLabel, BatchHint, BatchCount, QueueText,
            FolderText, NowTitle, PercentText, StatusText, EmptyText, VersionText;
        Button MaxBtn, DownloadBtn, CancelBtn, UpdateBtn, ChangeFolderBtn, PasteBtn, BatchPasteBtn, BatchClearBtn;
        RadioButton QBest, QEdit, QAudio, SingleTab, BatchTab;
        CheckBox PlaylistChk;
        ProgressBar Bar;
        Border ProgressPanel, FolderBox;
        ListBox HistoryList;

        string YtDlp { get { return Path.Combine(appDir, "yt-dlp.exe"); } }
        string SettingsFile { get { return Path.Combine(appDir, "settings.txt"); } }
        string HistoryFile { get { return Path.Combine(appDir, "history.txt"); } }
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

            Find<Button>("MinBtn").Click += delegate { WindowState = WindowState.Minimized; };
            MaxBtn.Click += delegate { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; };
            Find<Button>("CloseBtn").Click += delegate { Close(); };
            StateChanged += delegate
            {
                bool max = WindowState == WindowState.Maximized;
                root.Margin = new Thickness(max ? 7 : 0);
                MaxBtn.Content = max ? "" : "";
            };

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

            // Let people drag a link from the browser onto the window
            AllowDrop = true;
            PreviewDragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.Text) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            PreviewDrop += (s, e) =>
            {
                if (!Busy && e.Data.GetDataPresent(DataFormats.Text))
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
                string text = "yt-dlp " + version
                    + "    ·    FFmpeg " + (FindFfmpeg() != null ? "✓" : "missing")
                    + "    ·    Deno " + (FindDeno() != null ? "✓" : "missing");
                Dispatcher.BeginInvoke(new Action(() => VersionText.Text = text));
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

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveBatchText();
            if (!Busy) return;
            var r = MessageBox.Show(this, "A download is still running. Stop it and close?", "YouTube Downloader",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            cancelled = true;
            if (proc != null) KillTree(proc);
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
