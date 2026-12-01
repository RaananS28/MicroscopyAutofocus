using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

class Capture {
    public string Stack, File;
    public int Z, W, H;
}

class LiveResult {
    public List<Dictionary<string,string>> Scores, Times;
}

class FocusWindow : Form {
    readonly string home = AppDomain.CurrentDomain.BaseDirectory;
    readonly Dictionary<string,List<Capture>> stacks =
        new Dictionary<string,List<Capture>>();
    readonly Dictionary<string,Dictionary<string,string>> scores =
        new Dictionary<string,Dictionary<string,string>>();
    readonly Dictionary<string,Dictionary<string,string>> times =
        new Dictionary<string,Dictionary<string,string>>();
    readonly HashSet<string> live = new HashSet<string>();

    readonly ComboBox choose = new ComboBox();
    readonly Button previous = new Button();
    readonly Button next = new Button();
    readonly Button run = new Button();
    readonly CheckBox edges = new CheckBox();
    readonly Label summary = new Label();
    readonly Label decision = new Label();
    readonly ToolStripStatusLabel status = new ToolStripStatusLabel();

    readonly PictureBox[] pictures = new PictureBox[3];
    readonly Panel[] frames = new Panel[3];
    readonly Label[] captions = new Label[3];
    readonly Chart curve = new Chart();
    readonly DataGridView metrics = new DataGridView();

    string policy;
    bool busy;
    static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    static string Key(string stack, int z) {
        return stack + "|" + z.ToString(CI);
    }

    static ulong Number(string s) {
        return ulong.Parse(s, CI);
    }

    static double Median(IEnumerable<double> values) {
        double[] a = values.OrderBy(x => x).ToArray();
        if (a.Length == 0) throw new Exception("Missing timing data.");
        return a.Length % 2 == 1
            ? a[a.Length / 2]
            : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }

    static string[] Fields(string line, char separator) {
        var result = new List<string>();
        var field = new System.Text.StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++) {
            char c = line[i];
            if (c == '"') {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') {
                    field.Append('"');
                    i++;
                } else quoted = !quoted;
            } else if (c == separator && !quoted) {
                result.Add(field.ToString());
                field.Clear();
            } else field.Append(c);
        }

        result.Add(field.ToString());
        return result.ToArray();
    }

    static List<Dictionary<string,string>> Read(string path, char separator) {
        using (var reader = new StreamReader(path)) {
            string first = reader.ReadLine();
            if (first == null) throw new Exception("Empty file: " + path);

            string[] headers = Fields(first, separator);
            var result = new List<Dictionary<string,string>>();
            string line;

            while ((line = reader.ReadLine()) != null) {
                if (line.Length == 0) continue;
                string[] fields = Fields(line, separator);

                if (fields.Length != headers.Length)
                    throw new Exception("Malformed row in " + path);

                var row = new Dictionary<string,string>();
                for (int i = 0; i < headers.Length; i++)
                    row[headers[i]] = fields[i];

                result.Add(row);
            }
            return result;
        }
    }

    void Store(LiveResult result) {
        foreach (var r in result.Scores) {
            if (r["valid"] != "1" ||
                Number(r["cpu_score"]) != Number(r["python_score"]) ||
                Number(r["cpu_score"]) != Number(r["naive_score"]) ||
                Number(r["cpu_score"]) != Number(r["tiled_score"]))
                throw new Exception("Numerical validation failed: " + r["stack"]);
        }

        foreach (var r in result.Scores)
            scores[Key(r["stack"], int.Parse(r["z"], CI))] = r;

        foreach (var r in result.Times)
            times[Key(r["stack"], int.Parse(r["z"], CI))
                + "|" + r["method"]] = r;
    }

    public FocusWindow() {
        Text = "Microscopy Autofocus - CPU / CUDA";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1180, 760);
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;

        string output = Path.Combine(home, "outputs", "autofocus");
        string info = File.ReadAllText(Path.Combine(output, "run_info.txt"));

        if (!info.Contains("STATUS=PASS"))
            throw new Exception("The saved benchmark has not passed validation.");

        policy = info.Contains("BORDER_POLICY=replicate")
            ? "Replicated boundaries"
            : "Interior-only baseline";

        foreach (var r in Read(
            Path.Combine(home, "prepared", "manifest.tsv"), '\t')) {

            string id = r["stack"];
            if (!stacks.ContainsKey(id))
                stacks[id] = new List<Capture>();

            stacks[id].Add(new Capture {
                Stack = id,
                Z = int.Parse(r["z"], CI),
                W = int.Parse(r["width"], CI),
                H = int.Parse(r["height"], CI),
                File = Path.GetFullPath(Path.Combine(
                    home, "prepared", r["raw_file"]))
            });
        }

        if (stacks.Count == 0) throw new Exception("No focal stacks found.");

        foreach (var list in stacks.Values) {
            list.Sort((a, b) => a.Z.CompareTo(b.Z));

            if (list.Count != 3 ||
                list.Any(c => c.W < 3 || c.H < 3 ||
                    (long)c.W * c.H > 100000000L) ||
                list.Any(c => c.W != list[0].W || c.H != list[0].H) ||
                list.Select(c => c.Z).Distinct().Count() != 3)
                throw new Exception(
                    "This viewer expects three matching captures per stack.");
        }

        Store(new LiveResult {
            Scores = Read(Path.Combine(output, "scores.csv"), ','),
            Times = Read(Path.Combine(output, "timings.csv"), ',')
        });

        foreach (var c in stacks.Values.SelectMany(x => x)) {
            if (!scores.ContainsKey(Key(c.Stack, c.Z)))
                throw new Exception(
                    "Manifest and scores do not match. Rerun the benchmark.");

            foreach (string m in new[] { "cpu", "naive", "tiled" })
                if (!times.ContainsKey(Key(c.Stack, c.Z) + "|" + m))
                    throw new Exception("Missing timing: " + c.Stack);
        }

        var layout = new TableLayoutPanel {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12)
        };

        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 68));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        var toolbar = new FlowLayoutPanel {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(0, 0, 0, 8),
            WrapContents = true
        };

        previous.Text = "< Previous";
        next.Text = "Next >";
        run.Text = "Run analysis";

        foreach (Button b in new[] { previous, next, run }) {
            b.AutoSize = true;
            b.FlatStyle = FlatStyle.System;
            b.Padding = new Padding(7, 3, 7, 3);
        }

        choose.DropDownStyle = ComboBoxStyle.DropDownList;
        choose.Width = 190;
        choose.Items.AddRange(
            stacks.Keys.OrderBy(x => x).Cast<object>().ToArray());

        edges.Text = "Sobel energy view";
        edges.AutoSize = true;
        edges.Padding = new Padding(8, 5, 8, 0);

        toolbar.Controls.AddRange(new Control[] {
            previous, choose, next, edges, run
        });
        layout.Controls.Add(toolbar, 0, 0);

        var images = new TableLayoutPanel {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1
        };

        for (int i = 0; i < 3; i++) {
            images.ColumnStyles.Add(
                new ColumnStyle(SizeType.Percent, 100F / 3));

            frames[i] = new Panel {
                Dock = DockStyle.Fill,
                Padding = new Padding(2),
                Margin = new Padding(5),
                BackColor = SystemColors.ControlDark
            };

            var card = new TableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = SystemColors.Control
            };

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            captions[i] = new Label {
                Dock = DockStyle.Fill,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(5, 8, 5, 8)
            };

            pictures[i] = new PictureBox {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Black,
                Margin = new Padding(0)
            };

            card.Controls.Add(captions[i], 0, 0);
            card.Controls.Add(pictures[i], 0, 1);
            frames[i].Controls.Add(card);
            images.Controls.Add(frames[i], i, 0);
        }

        layout.Controls.Add(images, 0, 1);

        var lower = new TableLayoutPanel {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(0, 8, 0, 0)
        };

        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));

        var focusBox = new GroupBox {
            Text = "Focus scores",
            Dock = DockStyle.Fill
        };

        curve.Dock = DockStyle.Fill;
        curve.BackColor = SystemColors.Control;

        var area = new ChartArea("focus");
        area.BackColor = SystemColors.Control;
        area.AxisX.Title = "Depth index z";
        area.AxisY.Title = "Score / maximum";
        area.AxisX.LabelStyle.Font = Font;
        area.AxisY.LabelStyle.Font = Font;
        area.AxisX.TitleFont = Font;
        area.AxisY.TitleFont = Font;
        area.AxisX.MajorGrid.Enabled = false;
        area.AxisY.MajorGrid.LineColor = Color.LightGray;
        area.AxisY.Minimum = 0;
        area.AxisY.Maximum = 1.1;
        curve.ChartAreas.Add(area);

        curve.Series.Add(new Series("Focus") {
            ChartType = SeriesChartType.Line,
            BorderWidth = 2,
            Color = Color.SteelBlue,
            MarkerStyle = MarkerStyle.Circle,
            MarkerSize = 7
        });

        focusBox.Controls.Add(curve);
        lower.Controls.Add(focusBox, 0, 0);

        var timingBox = new GroupBox {
            Text = "Processing times - this stack",
            Dock = DockStyle.Fill
        };

        metrics.Dock = DockStyle.Fill;
        metrics.ReadOnly = true;
        metrics.AllowUserToAddRows = false;
        metrics.AllowUserToDeleteRows = false;
        metrics.AllowUserToResizeRows = false;
        metrics.RowHeadersVisible = false;
        metrics.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        metrics.BackgroundColor = SystemColors.Window;
        metrics.BorderStyle = BorderStyle.None;
        metrics.DefaultCellStyle.Font = Font;
        metrics.ColumnHeadersDefaultCellStyle.Font = Font;
        metrics.RowTemplate.Height = 30;
        metrics.Columns.Add("method", "Implementation");
        metrics.Columns.Add("compute", "Sobel + sum");
        metrics.Columns.Add("total", "With transfers");
        metrics.Columns.Add("speed", "Total speedup");

        timingBox.Controls.Add(metrics);
        lower.Controls.Add(timingBox, 1, 0);
        layout.Controls.Add(lower, 0, 2);

        var footer = new TableLayoutPanel {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2
        };

        decision.AutoSize = true;
        decision.Dock = DockStyle.Fill;
        decision.Padding = new Padding(4, 8, 4, 2);
        summary.AutoSize = true;
        summary.Dock = DockStyle.Fill;
        summary.Padding = new Padding(4, 2, 4, 8);
        footer.Controls.Add(decision, 0, 0);
        footer.Controls.Add(summary, 0, 1);
        layout.Controls.Add(footer, 0, 3);

        var strip = new StatusStrip();
        status.Spring = true;
        status.TextAlign = ContentAlignment.MiddleLeft;
        strip.Items.Add(status);
        Controls.Add(strip);
        strip.Dock = DockStyle.Bottom;

        previous.Click += delegate { Move(-1); };
        next.Click += delegate { Move(1); };
        choose.SelectedIndexChanged += delegate { ShowStack(); };
        edges.CheckedChanged += delegate { ShowStack(); };
        run.Click += RunLive;

        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (busy) {
                e.Cancel = true;
                MessageBox.Show(this, "Please wait for analysis to finish.");
            }
        };

        FormClosed += delegate {
            foreach (var p in pictures)
                if (p.Image != null) p.Image.Dispose();
        };

        Shown += delegate {
            var screen = Screen.FromControl(this).WorkingArea;
            if (Width > screen.Width) Width = screen.Width;
            if (Height > screen.Height) Height = screen.Height;
        };

        summary.Text = stacks.Count.ToString(CI)
            + " specimen views | "
            + stacks.Values.Sum(x => x.Count).ToString(CI)
            + " captures | " + policy;

        status.Text = "Saved benchmark loaded. "
            + "Display contrast only; original intensities preserved.";

        choose.SelectedItem = stacks.ContainsKey("a02_s1_w1")
            ? "a02_s1_w1" : choose.Items[0];
    }

    void Move(int direction) {
        choose.SelectedIndex =
            (choose.SelectedIndex + direction + choose.Items.Count)
            % choose.Items.Count;
    }

    static ushort[] Load(Capture c) {
        byte[] bytes = File.ReadAllBytes(c.File);
        if (bytes.LongLength != (long)c.W * c.H * 2)
            throw new Exception("Invalid raw image: " + c.File);

        ushort[] data = new ushort[c.W * c.H];
        Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
        return data;
    }

    static double[] Energy(ushort[] a, int w, int h, bool replicate) {
        double[] result = new double[a.Length];

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++) {
            if (!replicate &&
                (x == 0 || y == 0 || x == w - 1 || y == h - 1))
                continue;

            int l = Math.Max(0, x - 1);
            int r = Math.Min(w - 1, x + 1);
            int t = Math.Max(0, y - 1);
            int b = Math.Min(h - 1, y + 1);

            long gx = -(long)a[t*w+l] + a[t*w+r]
                - 2L*a[y*w+l] + 2L*a[y*w+r]
                - a[b*w+l] + a[b*w+r];

            long gy = -(long)a[t*w+l] - 2L*a[t*w+x]
                - a[t*w+r] + a[b*w+l]
                + 2L*a[b*w+x] + a[b*w+r];

            result[y*w+x] = Math.Log(1.0 + gx*gx + gy*gy);
        }
        return result;
    }


    static readonly Color[] HeatMap = MakeHeatMap();

    static Color[] MakeHeatMap() {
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
            Color first = Color.FromArgb(
                (stops[a] >> 16) & 255,
                (stops[a] >> 8) & 255,
                stops[a] & 255);
            Color second = Color.FromArgb(
                (stops[a+1] >> 16) & 255,
                (stops[a+1] >> 8) & 255,
                stops[a+1] & 255);
            colours[i] = Color.FromArgb(
                (int)(first.R + (second.R-first.R)*fraction),
                (int)(first.G + (second.G-first.G)*fraction),
                (int)(first.B + (second.B-first.B)*fraction));
        }
        return colours;
    }

    static Bitmap Preview(double[] data, int w, int h, double maximum, bool heat) {
        Bitmap image = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        BitmapData bits = image.LockBits(
            new Rectangle(0, 0, w, h),
            ImageLockMode.WriteOnly,
            PixelFormat.Format24bppRgb
        );

        try {
            byte[] buffer = new byte[bits.Stride * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) {
                byte value = (byte)Math.Max(0, Math.Min(
                    255, data[y*w+x] * 255 / Math.Max(1, maximum)));
                int i = y * bits.Stride + x * 3;
                
                if (heat) {
                    Color colour = HeatMap[value];
                    buffer[i] = colour.B;
                    buffer[i+1] = colour.G;
                    buffer[i+2] = colour.R;
                } else {
                    buffer[i] = buffer[i+1] = buffer[i+2] = value;
                }

            }
            Marshal.Copy(buffer, 0, bits.Scan0, buffer.Length);
        } finally {
            image.UnlockBits(bits);
        }
        return image;
    }

    void ShowStack() {
        if (choose.SelectedItem == null) return;

        try {
            string id = choose.SelectedItem.ToString();
            List<Capture> group = stacks[id];
            ulong[] values = group.Select(
                c => Number(scores[Key(id, c.Z)]["naive_score"])
            ).ToArray();

            int best = 0;
            for (int i = 1; i < 3; i++)
                if (values[i] > values[best]) best = i;

            ushort[][] originals = group.Select(c => Load(c)).ToArray();
            double[][] display = new double[3][];
            double maximum = 1;

            if (edges.Checked) {
                for (int i = 0; i < 3; i++) {
                    display[i] = Energy(
                        originals[i], group[i].W, group[i].H,
                        policy == "Replicated boundaries");
                    maximum = Math.Max(maximum, display[i].Max());
                }
            } else {
                long[] histogram = new long[65536];
                long count = 0;

                foreach (var data in originals)
                foreach (ushort v in data) {
                    histogram[v]++;
                    count++;
                }

                long cumulative = 0;
                long target = (long)Math.Ceiling(count * .998);

                for (int v = 0; v < histogram.Length; v++) {
                    cumulative += histogram[v];
                    if (cumulative >= target) {
                        maximum = Math.Max(1, v);
                        break;
                    }
                }

                for (int i = 0; i < 3; i++)
                    display[i] = originals[i].Select(
                        v => (double)v).ToArray();
            }

            for (int i = 0; i < 3; i++) {
                Image previousImage = pictures[i].Image;
                pictures[i].Image = Preview(
                    display[i], group[i].W, group[i].H, maximum, edges.Checked);
                if (previousImage != null) previousImage.Dispose();

                captions[i].Text =
                    "Depth " + group[i].Z.ToString(CI)
                    + (i == best ? "  -  SELECTED" : "")
                    + Environment.NewLine
                    + "Focus score: " + values[i].ToString("N0", CI);

                captions[i].ForeColor = i == best
                    ? Color.DarkGreen : SystemColors.ControlText;
                frames[i].BackColor = i == best
                    ? Color.SeaGreen : SystemColors.ControlDark;
            }

            Series series = curve.Series[0];
            series.Points.Clear();

            for (int i = 0; i < 3; i++) {
                int n = series.Points.AddXY(
                    group[i].Z,
                    values[best] == 0 ? 0 : (double)values[i] / values[best]);
                if (i == best) series.Points[n].Color = Color.SeaGreen;
            }

            curve.ChartAreas[0].AxisX.Minimum = group[0].Z;
            curve.ChartAreas[0].AxisX.Maximum = group[2].Z;
            curve.ChartAreas[0].AxisX.Interval = group[1].Z - group[0].Z;

            string[] methods = { "cpu", "naive", "tiled" };
            string[] labels = { "Sequential CPU", "Naive CUDA", "Tiled CUDA" };

            double cpuTotal = Median(group.Select(
                c => double.Parse(
                    times[Key(id, c.Z) + "|cpu"]["total_ms"], CI)));

            metrics.Rows.Clear();

            for (int i = 0; i < 3; i++) {
                string method = methods[i];
                double compute = Median(group.Select(
                    c => double.Parse(
                        times[Key(id, c.Z) + "|" + method]["compute_ms"], CI)));
                double total = Median(group.Select(
                    c => double.Parse(
                        times[Key(id, c.Z) + "|" + method]["total_ms"], CI)));

                metrics.Rows.Add(
                    labels[i],
                    compute.ToString("F3", CI) + " ms",
                    total.ToString("F3", CI) + " ms",
                    i == 0 ? "Baseline"
                        : (cpuTotal / total).ToString("F2", CI) + "x"
                );
            }

            metrics.ClearSelection();

            decision.Text =
                "Selected depth: " + group[best].Z.ToString(CI)
                + "   |   Exact CPU / NumPy / CUDA scores: PASS"
                + "   |   " + (live.Contains(id) ? "Live rerun" : "Saved benchmark")
                + (best != 1 ? "   |   At sampled search limit" : "");

            status.Text = edges.Checked
                ? "Sobel energy is recalculated in C# for display only. "
                    + "Timings and focus selection come from your executable."
                : "Original captures. Shared display contrast; scoring "
                    + "intensities unchanged. File loading and allocation excluded.";
        } catch (Exception error) {
            MessageBox.Show(
                this, error.Message, "Cannot display stack",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    async void RunLive(object sender, EventArgs e) {
        string id = choose.SelectedItem.ToString();
        busy = true;
        previous.Enabled = next.Enabled = choose.Enabled =
            run.Enabled = edges.Enabled = false;
        status.Text = "Running your Kernel.exe on " + id + "...";

        try {
            LiveResult result = await Task.Run(delegate {
                return Execute(id);
            });
            Store(result);
            live.Add(id);
            ShowStack();
        } catch (Exception error) {
            MessageBox.Show(
                this, error.Message, "Analysis failed",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            status.Text = "Analysis failed. Saved benchmark retained.";
        } finally {
            busy = false;
            previous.Enabled = next.Enabled = choose.Enabled =
                run.Enabled = edges.Enabled = true;
        }
    }

    LiveResult Execute(string id) {
        string work = Path.Combine(
            Path.GetTempPath(),
            "MicroscopyAutofocus_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);

        try {
            string manifest = Path.Combine(work, "manifest.tsv");

            using (var writer = new StreamWriter(
                manifest, false, new System.Text.UTF8Encoding(false))) {

                writer.WriteLine(
                    "stack\tz\twidth\theight\traw_file\treference_score");

                foreach (Capture c in stacks[id]) {
                    writer.WriteLine(string.Join("\t", new[] {
                        id, c.Z.ToString(CI), c.W.ToString(CI),
                        c.H.ToString(CI), c.File,
                        scores[Key(id, c.Z)]["python_score"]
                    }));
                }
            }

            var start = new ProcessStartInfo(
                Path.Combine(home, "Kernel.exe"),
                "--autofocus \"" + manifest + "\" 20") {

                WorkingDirectory = work,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var process = Process.Start(start)) {
                Task<string> stdout =
                    process.StandardOutput.ReadToEndAsync();
                Task<string> stderr =
                    process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(120000)) {
                    process.Kill();
                    process.WaitForExit();
                    throw new Exception("Analysis timed out.");
                }

                string log = stdout.Result;
                string error = stderr.Result;

                if (process.ExitCode != 0)
                    throw new Exception(error.Length > 0 ? error : log);
            }

            string output = Path.Combine(work, "outputs", "autofocus");
            string info = File.ReadAllText(
                Path.Combine(output, "run_info.txt"));

            if (!info.Contains("STATUS=PASS") ||
                (policy == "Replicated boundaries") !=
                    info.Contains("BORDER_POLICY=replicate"))
                throw new Exception(
                    "Live run failed validation or used a different "
                    + "boundary policy. Rebuild and rerun the full benchmark.");

            return new LiveResult {
                Scores = Read(Path.Combine(output, "scores.csv"), ','),
                Times = Read(Path.Combine(output, "timings.csv"), ',')
            };
        } finally {
            try {
                Directory.Delete(work, true);
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }
}

static class Program {
    [STAThread]
    static void Main() {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try {
            Application.Run(new FocusWindow());
        } catch (Exception error) {
            MessageBox.Show(
                error.Message + Environment.NewLine
                + "Keep this EXE in your Project folder beside "
                + "Kernel.exe, prepared and outputs.",
                "Microscopy Autofocus",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
