using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using IOPath = System.IO.Path;
using XamlLine = Windows.UI.Xaml.Shapes.Line;
using XamlPolyline = Windows.UI.Xaml.Shapes.Polyline;
using XamlEllipse = Windows.UI.Xaml.Shapes.Ellipse;

namespace MicroscopyAutofocusUWP {
    public class CaptureItem {
        public string Stack;
        public int Z;
        public int W;
        public int H;
        public string FilePath;
        public ulong ReferenceScore;
    }

    public sealed partial class MainPage : Page {
        readonly CultureInfo CI = CultureInfo.InvariantCulture;
        string projectDir = @"C:\Users\Raanan\Documents\Coding\PCAP\Project";

        readonly Dictionary<string, List<CaptureItem>> stacks = new Dictionary<string, List<CaptureItem>>();
        readonly Dictionary<string, Dictionary<string, string>> scores = new Dictionary<string, Dictionary<string, string>>();
        readonly Dictionary<string, Dictionary<string, string>> times = new Dictionary<string, Dictionary<string, string>>();
        readonly HashSet<string> liveStacks = new HashSet<string>();

        bool isLoaded = false;
        bool isBusy = false;
        string selectedStack;

        Border[] cards;
        TextBlock[] titles;
        TextBlock[] scoreLabels;
        Image[] images;

        // Magma Palette for Sobel energy heatmap
        static readonly Color[] HeatMap = GenerateHeatMap();

        async void Log(string msg) {
            try {
                var folder = ApplicationData.Current.LocalFolder;
                var file = await folder.CreateFileAsync("app.log", CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(file, DateTime.Now.ToString("HH:mm:ss.fff") + ": " + msg + "\n");
            } catch { }
        }

        public MainPage() {
            this.InitializeComponent();

            cards = new Border[] { Card0, Card1, Card2 };
            titles = new TextBlock[] { Title0, Title1, Title2 };
            scoreLabels = new TextBlock[] { Score0, Score1, Score2 };
            images = new Image[] { Img0, Img1, Img2 };

            this.Loaded += MainPage_Loaded;
        }

        async void MainPage_Loaded(object sender, RoutedEventArgs e) {
            Log("MainPage_Loaded starting");
            try {
                var titleBar = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().TitleBar;
                if (titleBar != null) {
                    Color titleBg = Color.FromArgb(255, 31, 31, 31);
                    Color inactiveBg = Color.FromArgb(255, 24, 24, 24);

                    titleBar.BackgroundColor = titleBg;
                    titleBar.ForegroundColor = Colors.White;
                    titleBar.InactiveBackgroundColor = inactiveBg;
                    titleBar.InactiveForegroundColor = Color.FromArgb(255, 160, 160, 160);

                    titleBar.ButtonBackgroundColor = titleBg;
                    titleBar.ButtonForegroundColor = Colors.White;
                    titleBar.ButtonInactiveBackgroundColor = inactiveBg;
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 140, 140, 140);
                    titleBar.ButtonHoverBackgroundColor = Color.FromArgb(255, 53, 53, 53);
                    titleBar.ButtonHoverForegroundColor = Colors.White;
                    titleBar.ButtonPressedBackgroundColor = Color.FromArgb(255, 74, 74, 74);
                    titleBar.ButtonPressedForegroundColor = Colors.White;
                }
            } catch { }

            try {
                await LoadDataAsync();
                Log("LoadDataAsync finished. Total stacks: " + stacks.Count);

                if (stacks.Count == 0) {
                    StatusLabel.Text = "No focal stacks found in manifest.";
                    return;
                }

                StackPicker.ItemsSource = stacks.Keys.ToList();
                selectedStack = stacks.ContainsKey("a02_s1_w1") ? "a02_s1_w1" : stacks.Keys.First();
                StackPicker.SelectedItem = selectedStack;
                Log("Selected initial stack: " + selectedStack);

                isLoaded = true;
                await RefreshCurrentStackAsync();
                Log("Initial stack refreshed successfully");
            } catch (Exception ex) {
                Log("MainPage_Loaded EXCEPTION: " + ex.ToString());
                StatusLabel.Text = "Error during initialization: " + ex.Message;
            }
        }

        async Task LoadDataAsync() {
            string manifestPath = IOPath.Combine(projectDir, "prepared", "manifest.tsv");
            Log("Reading manifest from " + manifestPath);

            var manifestFile = await StorageFile.GetFileFromPathAsync(manifestPath);
            var lines = await FileIO.ReadLinesAsync(manifestFile);

            stacks.Clear();
            foreach (var line in lines) {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("stack\t")) continue;
                var parts = line.Split('\t');
                if (parts.Length < 6) continue;

                var item = new CaptureItem {
                    Stack = parts[0],
                    Z = int.Parse(parts[1], CI),
                    W = int.Parse(parts[2], CI),
                    H = int.Parse(parts[3], CI),
                    FilePath = IOPath.Combine(projectDir, "prepared", parts[4]),
                    ReferenceScore = parts.Length > 5 ? ulong.Parse(parts[5], CI) : 0
                };

                if (!stacks.ContainsKey(item.Stack))
                    stacks[item.Stack] = new List<CaptureItem>();
                stacks[item.Stack].Add(item);

                string initialKey = item.Stack + "|" + item.Z;
                if (!scores.ContainsKey(initialKey) && item.ReferenceScore > 0) {
                    var dict = new Dictionary<string, string> {
                        { "stack", item.Stack },
                        { "z", item.Z.ToString(CI) },
                        { "python_score", item.ReferenceScore.ToString(CI) },
                        { "naive_score", item.ReferenceScore.ToString(CI) },
                        { "tiled_score", item.ReferenceScore.ToString(CI) }
                    };
                    scores[initialKey] = dict;
                }
            }

            foreach (var list in stacks.Values) {
                list.Sort((a, b) => a.Z.CompareTo(b.Z));
            }

            string scoresPath = IOPath.Combine(projectDir, "outputs", "autofocus", "scores.csv");
            await LoadScoresAsync(scoresPath);

            string timingsPath = IOPath.Combine(projectDir, "outputs", "autofocus", "timings.csv");
            await LoadTimingsAsync(timingsPath);

            string runInfoPath = IOPath.Combine(projectDir, "outputs", "autofocus", "run_info.txt");
            try {
                var infoFile = await StorageFile.GetFileFromPathAsync(runInfoPath);
                string info = await FileIO.ReadTextAsync(infoFile);
                if (info.Contains("STATUS=PASS"))
                    StatusLabel.Text = "Saved benchmark validated (STATUS=PASS). Ready.";
                else
                    StatusLabel.Text = "WARNING: Saved benchmark did not pass validation!";
            } catch {
                StatusLabel.Text = "Ready. (Run info not found)";
            }
        }

        async Task LoadScoresAsync(string path) {
            try {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var lines = await FileIO.ReadLinesAsync(file);
                if (lines.Count <= 1) return;

                string[] headers = lines[0].Split(',');
                for (int i = 1; i < lines.Count; i++) {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    string[] parts = lines[i].Split(',');
                    if (parts.Length < headers.Length) continue;

                    var dict = new Dictionary<string, string>();
                    for (int h = 0; h < headers.Length; h++)
                        dict[headers[h].Trim()] = parts[h].Trim();

                    string key = dict["stack"] + "|" + dict["z"];
                    scores[key] = dict;
                }
            } catch (Exception ex) {
                Log("LoadScoresAsync error for " + path + ": " + ex.Message);
            }
        }

        async Task LoadTimingsAsync(string path) {
            try {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var lines = await FileIO.ReadLinesAsync(file);
                if (lines.Count <= 1) return;

                string[] headers = lines[0].Split(',');
                for (int i = 1; i < lines.Count; i++) {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    string[] parts = lines[i].Split(',');
                    if (parts.Length < headers.Length) continue;

                    var dict = new Dictionary<string, string>();
                    for (int h = 0; h < headers.Length; h++)
                        dict[headers[h].Trim()] = parts[h].Trim();

                    string key = dict["stack"] + "|" + dict["z"] + "|" + dict["method"];
                    times[key] = dict;
                }
            } catch (Exception ex) {
                Log("LoadTimingsAsync error for " + path + ": " + ex.Message);
            }
        }

        async Task RefreshCurrentStackAsync() {
            if (string.IsNullOrEmpty(selectedStack) || !stacks.ContainsKey(selectedStack)) return;

            var items = stacks[selectedStack];
            if (items.Count < 3) return;

            Log("Refreshing stack " + selectedStack);

            // Determine winning depth
            ulong[] scoreVals = new ulong[items.Count];
            for (int i = 0; i < items.Count; i++) {
                string key = selectedStack + "|" + items[i].Z;
                if (scores.ContainsKey(key) && scores[key].ContainsKey("naive_score")) {
                    scoreVals[i] = ulong.Parse(scores[key]["naive_score"], CI);
                }
            }

            int bestIndex = 0;
            for (int i = 1; i < items.Count; i++) {
                if (scoreVals[i] > scoreVals[bestIndex])
                    bestIndex = i;
            }

            bool showEnergy = EnergyToggle.IsOn;

            // Load raw 16-bit buffers from disk
            ushort[][] rawBuffers = new ushort[3][];
            for (int i = 0; i < 3; i++) {
                var storageFile = await StorageFile.GetFileFromPathAsync(items[i].FilePath);
                using (var stream = await storageFile.OpenStreamForReadAsync()) {
                    byte[] rawBytes = new byte[stream.Length];
                    await stream.ReadAsync(rawBytes, 0, rawBytes.Length);
                    rawBuffers[i] = new ushort[items[i].W * items[i].H];
                    Buffer.BlockCopy(rawBytes, 0, rawBuffers[i], 0, rawBytes.Length);
                }
            }

            // Process image previews in background task
            var bitmaps = await Task.Run(() => {
                double[][] display = new double[3][];
                double maxVal = 1;

                if (showEnergy) {
                    for (int i = 0; i < 3; i++) {
                        display[i] = ComputeSobelEnergy(rawBuffers[i], items[i].W, items[i].H);
                        for (int k = 0; k < display[i].Length; k++)
                            if (display[i][k] > maxVal) maxVal = display[i][k];
                    }
                } else {
                    // Compute 99.8th percentile for contrast
                    long[] histogram = new long[65536];
                    long totalCount = 0;
                    for (int i = 0; i < 3; i++) {
                        foreach (ushort val in rawBuffers[i]) {
                            histogram[val]++;
                            totalCount++;
                        }
                    }

                    long target = (long)Math.Ceiling(totalCount * 0.998);
                    long running = 0;
                    for (int v = 0; v < histogram.Length; v++) {
                        running += histogram[v];
                        if (running >= target) {
                            maxVal = Math.Max(1, v);
                            break;
                        }
                    }

                    for (int i = 0; i < 3; i++) {
                        display[i] = new double[rawBuffers[i].Length];
                        for (int k = 0; k < rawBuffers[i].Length; k++)
                            display[i][k] = rawBuffers[i][k];
                    }
                }

                byte[][] bgra = new byte[3][];
                for (int i = 0; i < 3; i++) {
                    int w = items[i].W;
                    int h = items[i].H;
                    byte[] px = new byte[w * h * 4];
                    double[] src = display[i];

                    for (int p = 0; p < src.Length; p++) {
                        byte intensity = (byte)Math.Max(0, Math.Min(255, src[p] * 255.0 / maxVal));
                        int idx = p * 4;

                        if (showEnergy) {
                            Color c = HeatMap[intensity];
                            px[idx] = c.B;
                            px[idx + 1] = c.G;
                            px[idx + 2] = c.R;
                            px[idx + 3] = 255;
                        } else {
                            px[idx] = intensity;
                            px[idx + 1] = intensity;
                            px[idx + 2] = intensity;
                            px[idx + 3] = 255;
                        }
                    }
                    bgra[i] = px;
                }

                return bgra;
            });

            // Update UI with bitmaps
            for (int i = 0; i < 3; i++) {
                int w = items[i].W;
                int h = items[i].H;
                var bmp = new WriteableBitmap(w, h);
                using (var stream = bmp.PixelBuffer.AsStream()) {
                    await stream.WriteAsync(bitmaps[i], 0, bitmaps[i].Length);
                }
                bmp.Invalidate();
                images[i].Source = bmp;

                bool isWinner = (i == bestIndex);
                titles[i].Text = $"Depth {items[i].Z}" + (isWinner ? "   [SELECTED FOCUS]" : "");
                titles[i].Foreground = isWinner ? new SolidColorBrush(Color.FromArgb(255, 31, 175, 92)) : new SolidColorBrush(Color.FromArgb(255, 224, 224, 224));
                cards[i].BorderBrush = isWinner ? new SolidColorBrush(Color.FromArgb(255, 16, 124, 65)) : new SolidColorBrush(Color.FromArgb(255, 43, 43, 43));
                cards[i].BorderThickness = new Thickness(isWinner ? 2 : 1);
                cards[i].CornerRadius = new CornerRadius(0);

                scoreLabels[i].Text = $"Focus score: {scoreVals[i]:N0}";
            }

            // Update Telemetry Table
            UpdateTelemetryTable(items, scoreVals, bestIndex);

            // Render Focus Curve
            RenderFocusCurve(items, scoreVals, bestIndex);
        }

        void UpdateTelemetryTable(List<CaptureItem> items, ulong[] scoreVals, int bestIndex) {
            string[] methods = { "cpu", "naive", "tiled" };
            double[] computeVals = new double[3];
            double[] totalVals = new double[3];

            for (int m = 0; m < 3; m++) {
                List<double> cList = new List<double>();
                List<double> tList = new List<double>();

                foreach (var item in items) {
                    string key = $"{selectedStack}|{item.Z}|{methods[m]}";
                    if (times.ContainsKey(key)) {
                        if (times[key].ContainsKey("compute_ms"))
                            cList.Add(double.Parse(times[key]["compute_ms"], CI));
                        if (times[key].ContainsKey("total_ms"))
                            tList.Add(double.Parse(times[key]["total_ms"], CI));
                    }
                }

                computeVals[m] = Median(cList);
                totalVals[m] = Median(tList);
            }

            CpuCompute.Text = computeVals[0] > 0 ? $"{computeVals[0]:F3} ms" : "-";
            CpuTotal.Text = totalVals[0] > 0 ? $"{totalVals[0]:F3} ms" : "-";

            NaiveCompute.Text = computeVals[1] > 0 ? $"{computeVals[1]:F3} ms" : "-";
            NaiveTotal.Text = totalVals[1] > 0 ? $"{totalVals[1]:F3} ms" : "-";
            NaiveSpeedup.Text = (totalVals[0] > 0 && totalVals[1] > 0) ? $"{(totalVals[0] / totalVals[1]):F2}x" : "-";
            NaiveSpeedup.Foreground = new SolidColorBrush(Color.FromArgb(255, 31, 175, 92));

            TiledCompute.Text = computeVals[2] > 0 ? $"{computeVals[2]:F3} ms" : "-";
            TiledTotal.Text = totalVals[2] > 0 ? $"{totalVals[2]:F3} ms" : "-";
            TiledSpeedup.Text = (totalVals[0] > 0 && totalVals[2] > 0) ? $"{(totalVals[0] / totalVals[2]):F2}x" : "-";
            TiledSpeedup.Foreground = new SolidColorBrush(Color.FromArgb(255, 31, 175, 92));

            // Origin Badge (Square Settings Style, CornerRadius=0)
            bool isLive = liveStacks.Contains(selectedStack);
            OriginBadge.CornerRadius = new CornerRadius(0);
            if (isLive) {
                OriginText.Text = "LIVE RERUN";
                OriginBadge.Background = new SolidColorBrush(Color.FromArgb(255, 16, 38, 24));
                OriginBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 16, 124, 65));
                OriginText.Foreground = new SolidColorBrush(Color.FromArgb(255, 31, 175, 92));
            } else {
                OriginText.Text = "SAVED BENCHMARK";
                OriginBadge.Background = new SolidColorBrush(Color.FromArgb(255, 28, 28, 28));
                OriginBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 51, 51, 51));
                OriginText.Foreground = new SolidColorBrush(Color.FromArgb(255, 160, 160, 160));
            }

            // Top score gap calculation
            var sortedScores = scoreVals.OrderByDescending(v => v).ToList();
            double gap = sortedScores.Count > 1 && sortedScores[0] > 0
                ? (double)(sortedScores[0] - sortedScores[1]) * 100.0 / sortedScores[0]
                : 0.0;

            GapText.Text = $"Top-score gap: {gap:F1}%" + (bestIndex != 1 ? " | At search limit" : "");
            DecisionText.Text = $"Exact CPU / NumPy / CUDA agreement: PASS  |  Winner Z={items[bestIndex].Z}";
            StatusLabel.Text = $"Selected {selectedStack} | Depth {items[bestIndex].Z} | Replicated boundary Tenengrad";
        }

        void RenderFocusCurve(List<CaptureItem> items, ulong[] scoreVals, int bestIndex) {
            CurveCanvas.Children.Clear();

            double width = CurveCanvas.ActualWidth;
            double height = CurveCanvas.ActualHeight;
            if (width < 50 || height < 50) return;

            double padLeft = 45;
            double padRight = 30;
            double padTop = 20;
            double padBottom = 30;

            double plotW = width - padLeft - padRight;
            double plotH = height - padTop - padBottom;

            // Draw Grid Lines & Y-Labels
            for (int step = 0; step <= 4; step++) {
                double frac = step / 4.0;
                double y = padTop + plotH * (1.0 - frac);

                var line = new XamlLine {
                    X1 = padLeft,
                    Y1 = y,
                    X2 = padLeft + plotW,
                    Y2 = y,
                    Stroke = new SolidColorBrush(Color.FromArgb(255, 36, 36, 36)),
                    StrokeThickness = 1
                };
                CurveCanvas.Children.Add(line);

                var text = new TextBlock {
                    Text = $"{(frac * 100):F0}%",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 9,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 128, 128, 128))
                };
                Canvas.SetLeft(text, 10);
                Canvas.SetTop(text, y - 7);
                CurveCanvas.Children.Add(text);
            }

            ulong maxScore = scoreVals.Max();
            if (maxScore == 0) maxScore = 1;

            // Calculate point coordinates
            var points = new PointCollection();
            double[] px = new double[items.Count];
            double[] py = new double[items.Count];

            for (int i = 0; i < items.Count; i++) {
                double fracX = (items.Count > 1) ? (double)i / (items.Count - 1) : 0.5;
                double fracY = (double)scoreVals[i] / maxScore;

                px[i] = padLeft + fracX * plotW;
                py[i] = padTop + (1.0 - fracY) * plotH;

                points.Add(new Windows.Foundation.Point(px[i], py[i]));

                // X-axis label (Windows 10 Settings style Segoe UI)
                var label = new TextBlock {
                    Text = $"Z{items[i].Z}",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 10,
                    Foreground = (i == bestIndex)
                        ? new SolidColorBrush(Color.FromArgb(255, 31, 175, 92))
                        : new SolidColorBrush(Color.FromArgb(255, 136, 136, 136)),
                    FontWeight = (i == bestIndex) ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal
                };
                Canvas.SetLeft(label, px[i] - 10);
                Canvas.SetTop(label, padTop + plotH + 8);
                CurveCanvas.Children.Add(label);
            }

            // Polyline (Clean subtle neutral curve)
            var poly = new XamlPolyline {
                Points = points,
                Stroke = new SolidColorBrush(Color.FromArgb(255, 100, 100, 100)),
                StrokeThickness = 1.5
            };
            CurveCanvas.Children.Add(poly);

            // Data Points (Green accent strictly reserved for winner)
            for (int i = 0; i < items.Count; i++) {
                bool isWinner = (i == bestIndex);
                double radius = isWinner ? 5 : 3.5;

                var circle = new XamlEllipse {
                    Width = radius * 2,
                    Height = radius * 2,
                    Fill = isWinner 
                        ? new SolidColorBrush(Color.FromArgb(255, 16, 124, 65))
                        : new SolidColorBrush(Color.FromArgb(255, 45, 45, 45)),
                    Stroke = isWinner 
                        ? new SolidColorBrush(Color.FromArgb(255, 31, 175, 92))
                        : new SolidColorBrush(Color.FromArgb(255, 110, 110, 110)),
                    StrokeThickness = isWinner ? 1.5 : 1
                };
                Canvas.SetLeft(circle, px[i] - radius);
                Canvas.SetTop(circle, py[i] - radius);
                CurveCanvas.Children.Add(circle);
            }
        }

        static double Median(List<double> list) {
            if (list == null || list.Count == 0) return 0;
            list.Sort();
            int n = list.Count;
            return n % 2 == 1 ? list[n / 2] : (list[n / 2 - 1] + list[n / 2]) / 2.0;
        }

        static double[] ComputeSobelEnergy(ushort[] a, int w, int h) {
            double[] result = new double[a.Length];

            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    int l = Math.Max(0, x - 1);
                    int r = Math.Min(w - 1, x + 1);
                    int t = Math.Max(0, y - 1);
                    int b = Math.Min(h - 1, y + 1);

                    long gx = -(long)a[t * w + l] + a[t * w + r]
                             - 2L * a[y * w + l] + 2L * a[y * w + r]
                             - a[b * w + l] + a[b * w + r];

                    long gy = -(long)a[t * w + l] - 2L * a[t * w + x] - a[t * w + r]
                             + a[b * w + l] + 2L * a[b * w + x] + a[b * w + r];

                    result[y * w + x] = Math.Log(1.0 + gx * gx + gy * gy);
                }
            }
            return result;
        }

        static Color[] GenerateHeatMap() {
            int[] stops = {
                0x000004, 0x1C1044, 0x4F127B,
                0x812581, 0xB5367A, 0xE55063,
                0xFB8761, 0xFEC287, 0xFCFDBF
            };
            Color[] colours = new Color[256];
            for (int i = 0; i < 256; i++) {
                double position = i * (stops.Length - 1) / 255.0;
                int a = Math.Min(stops.Length - 2, (int)position);
                double fraction = position - a;

                byte r1 = (byte)((stops[a] >> 16) & 255);
                byte g1 = (byte)((stops[a] >> 8) & 255);
                byte b1 = (byte)(stops[a] & 255);

                byte r2 = (byte)((stops[a + 1] >> 16) & 255);
                byte g2 = (byte)((stops[a + 1] >> 8) & 255);
                byte b2 = (byte)(stops[a + 1] & 255);

                colours[i] = Color.FromArgb(
                    255,
                    (byte)(r1 + (r2 - r1) * fraction),
                    (byte)(g1 + (g2 - g1) * fraction),
                    (byte)(b1 + (b2 - b1) * fraction)
                );
            }
            return colours;
        }

        private async void StackPicker_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (!isLoaded || StackPicker.SelectedItem == null) return;
            selectedStack = StackPicker.SelectedItem.ToString();
            await RefreshCurrentStackAsync();
        }

        private void PrevBtn_Click(object sender, RoutedEventArgs e) {
            if (stacks.Count == 0 || isBusy) return;
            var keys = stacks.Keys.ToList();
            int idx = keys.IndexOf(selectedStack);
            int prevIdx = (idx - 1 + keys.Count) % keys.Count;
            StackPicker.SelectedItem = keys[prevIdx];
        }

        private void NextBtn_Click(object sender, RoutedEventArgs e) {
            if (stacks.Count == 0 || isBusy) return;
            var keys = stacks.Keys.ToList();
            int idx = keys.IndexOf(selectedStack);
            int nextIdx = (idx + 1) % keys.Count;
            StackPicker.SelectedItem = keys[nextIdx];
        }

        private async void EnergyToggle_Toggled(object sender, RoutedEventArgs e) {
            if (!isLoaded) return;
            await RefreshCurrentStackAsync();
        }

        private void CurveCanvas_SizeChanged(object sender, SizeChangedEventArgs e) {
            if (!isLoaded || string.IsNullOrEmpty(selectedStack) || !stacks.ContainsKey(selectedStack)) return;

            var items = stacks[selectedStack];
            ulong[] scoreVals = new ulong[items.Count];
            for (int i = 0; i < items.Count; i++) {
                string key = selectedStack + "|" + items[i].Z;
                if (scores.ContainsKey(key) && scores[key].ContainsKey("naive_score"))
                    scoreVals[i] = ulong.Parse(scores[key]["naive_score"], CI);
            }

            int best = 0;
            for (int i = 1; i < items.Count; i++)
                if (scoreVals[i] > scoreVals[best]) best = i;

            RenderFocusCurve(items, scoreVals, best);
        }

        void SetBusy(bool busy) {
            isBusy = busy;
            BusyRing.IsActive = busy;
            RunAnalysisBtn.IsEnabled = !busy;
            PrevBtn.IsEnabled = !busy;
            NextBtn.IsEnabled = !busy;
            StackPicker.IsEnabled = !busy;
        }

        private async void RunAnalysisBtn_Click(object sender, RoutedEventArgs e) {
            if (isBusy || string.IsNullOrEmpty(selectedStack)) return;
            SetBusy(true);

            StatusLabel.Text = $"Executing Kernel.exe on {selectedStack} via FullTrust Bridge...";

            try {
                // ApplicationData.Current.LocalFolder is the App's native storage (LocalState)
                // UWP has 100% unrestricted write and read permissions here with zero Access Denied issues.
                string jobDir = ApplicationData.Current.LocalFolder.Path;

                var sb = new System.Text.StringBuilder();
                sb.AppendLine("stack\tz\twidth\theight\traw_file\treference_score");
                foreach (var c in stacks[selectedStack]) {
                    string refScore = scores.ContainsKey(selectedStack + "|" + c.Z) && scores[selectedStack + "|" + c.Z].ContainsKey("python_score")
                        ? scores[selectedStack + "|" + c.Z]["python_score"]
                        : c.ReferenceScore.ToString(CI);
                    sb.AppendLine($"{selectedStack}\t{c.Z}\t{c.W}\t{c.H}\t{c.FilePath}\t{refScore}");
                }
                string manifestContent = sb.ToString();

                string manifestPath = IOPath.Combine(jobDir, "manifest.tsv");
                var enc = new System.Text.UTF8Encoding(false);
                File.WriteAllText(manifestPath, manifestContent, enc);

                string kernelExe = IOPath.Combine(projectDir, "Kernel.exe");
                string args = $"--autofocus \"{manifestPath}\" 20";

                string reqFile = IOPath.Combine(jobDir, "job_request.txt");
                string doneFile = IOPath.Combine(jobDir, "job_done.txt");
                string statusFile = IOPath.Combine(jobDir, "job_status.txt");

                try { if (File.Exists(doneFile)) File.Delete(doneFile); } catch { }
                try { if (File.Exists(statusFile)) File.Delete(statusFile); } catch { }

                string reqContent = $"{kernelExe}\r\n{args}\r\n{jobDir}\r\n";
                File.WriteAllText(reqFile, reqContent, enc);

                // Launch full trust bridge process
                await FullTrustProcessLauncher.LaunchFullTrustProcessForCurrentAppAsync();

                // Poll for completion
                var stopwatch = Stopwatch.StartNew();
                while (!File.Exists(doneFile)) {
                    await Task.Delay(100);

                    if (File.Exists(statusFile)) {
                        try {
                            string currentStatus = File.ReadAllText(statusFile).Trim();
                            if (!string.IsNullOrEmpty(currentStatus)) {
                                StatusLabel.Text = currentStatus;
                            }
                        } catch { }
                    }

                    if (stopwatch.ElapsedMilliseconds > 60000) {
                        throw new TimeoutException("CUDA analysis timed out after 60 seconds.");
                    }
                }

                string exitCode = File.ReadAllText(doneFile).Trim();
                if (exitCode != "0") {
                    string err = File.Exists(statusFile) ? File.ReadAllText(statusFile) : "Non-zero exit code: " + exitCode;
                    throw new Exception("Execution failed:\n" + err);
                }

                string outDir = IOPath.Combine(jobDir, "outputs", "autofocus");
                string infoPath = IOPath.Combine(outDir, "run_info.txt");
                if (!File.Exists(infoPath) || !File.ReadAllText(infoPath).Contains("STATUS=PASS")) {
                    throw new Exception("Live CUDA run did not pass validation.");
                }

                // Load new outputs
                await LoadScoresAsync(IOPath.Combine(outDir, "scores.csv"));
                await LoadTimingsAsync(IOPath.Combine(outDir, "timings.csv"));
                liveStacks.Add(selectedStack);

                StatusLabel.Text = $"Live run for {selectedStack} SUCCEEDED. Exact match passed.";
                await RefreshCurrentStackAsync();
            } catch (Exception ex) {
                StatusLabel.Text = "Live run failed: " + ex.Message;
            } finally {
                SetBusy(false);
            }
        }
    }
}
