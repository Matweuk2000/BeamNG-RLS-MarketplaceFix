// ============================================================================
//  Fixes mods that don't appear in RLS
//  Adds  "Population": 3000  in vehicles/*/info_*.json of each mod zip
//
//  Made by me, Matheo91100
//
//  ** if you're not happy, fuck you **
//
// ============================================================================

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Forms;

namespace BeamNGPopulationPatcher
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.Run(new MAINWINDOW());
        }
    }

    // ------------------------------------------------------------------

    class Options
    {
        public string ModsFolder;
        public int Population;
        public bool Recursive, Overwrite, Backup, DryRun;
    }

    class ProgressInfo
    {
        public string Log, Status;
        public Color Color;
        public ProgressInfo(string log, Color color, string status) { Log = log; Color = color; Status = status; }
    }

    class Totals { public int Zips, ZipsModified, FilesFound, FilesModified, Errors; }

    class zip_result
    {
        public int Found, Modified, Unchanged, Invalid;
        public string Error;
        public List<string> Warnings = new List<string>();
    }

    enum PatchStatus { Added, Updated, Unchanged, Invalid }

    class PatchResult { public PatchStatus Status; public string Text; }

    // ------------------------------------------------------------

    // i don't want to parse the json, because im like that, so i will scan it
    static class JsonPatcher
    {
        public static PatchResult Patch(string text, string population, bool overwrite)
        {
            PatchResult res = new PatchResult();
            res.Text = text;
            res.Status = PatchStatus.Invalid;

            int n = text.Length;
            int start = text.StartsWith("\u00EF\u00BB\u00BF", StringComparison.Ordinal) ? 3 : 0;
            int root = SkipWsAndComments(text, start);
            if (root >= n || text[root] != '{') return res;

            int depth = 0, i = root;
            bool closed = false;
            while (i < n)
            {
                char c = text[i];
                if (c == '"')
                {
                    int end = SkipString(text, i);
                    if (depth == 1)
                    {
                        int colon = SkipWsAndComments(text, end);
                        if (colon < n && text[colon] == ':' && end - i - 2 == 10 &&
                            string.CompareOrdinal(text, i + 1, "Population", 0, 10) == 0)
                        {
                            // field already exists, do nothing man
                            int vs = SkipWsAndComments(text, colon + 1);
                            int ve = ValueEnd(text, vs);
                            if (ve < 0) return res;
                            if (overwrite && text.Substring(vs, ve - vs) != population)
                            {
                                res.Text = text.Substring(0, vs) + population + text.Substring(ve);
                                res.Status = PatchStatus.Updated;
                            }
                            else res.Status = PatchStatus.Unchanged;
                            return res;
                        }
                    }
                    i = end;
                }
                else if (c == '/' && i + 1 < n && (text[i + 1] == '/' || text[i + 1] == '*')) i = SkipWsAndComments(text, i);
                else if (c == '{' || c == '[') { depth++; i++; }
                else if (c == '}' || c == ']') { depth--; i++; if (depth <= 0) { closed = true; break; } }
                else i++;
            }
            if (!closed) return res;

            // field is not present, we add it at the start because i want to
            int p = root + 1;
            int next = SkipWsAndComments(text, p);
            bool empty = next < n && text[next] == '}';
            string pair = "\"Population\": " + population;

            int q = p;
            while (q < n && (text[q] == ' ' || text[q] == '\t')) q++;

            string ins;
            if (q < n && (text[q] == '\r' || text[q] == '\n'))
            {
                string nl = (text[q] == '\r' && q + 1 < n && text[q + 1] == '\n') ? "\r\n" : text[q].ToString();
                int r = q + nl.Length, s = r;
                while (s < n && (text[s] == ' ' || text[s] == '\t')) s++;
                ins = nl + text.Substring(r, s - r) + pair + (empty ? "" : ",");
            }
            else
            {
                ins = pair + (empty ? "" : ", ");
            }

            res.Text = text.Insert(p, ins);
            res.Status = PatchStatus.Added;
            return res;
        }

        static int SkipWsAndComments(string t, int i)
        {
            int n = t.Length;
            while (i < n)
            {
                char c = t[i];
                if (char.IsWhiteSpace(c)) i++;
                else if (c == '/' && i + 1 < n && t[i + 1] == '/')
                {
                    i += 2;
                    while (i < n && t[i] != '\n' && t[i] != '\r') i++;
                }
                else if (c == '/' && i + 1 < n && t[i + 1] == '*')
                {
                    int e = t.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = e < 0 ? n : e + 2;
                }
                else break;
            }
            return i;
        }

        // t[i] == '"' ; returns the index after the closing bracket, obviously
        static int SkipString(string t, int i)
        {
            int n = t.Length;
            i++;
            while (i < n)
            {
                char c = t[i];
                if (c == '\\') i += 2;
                else if (c == '"') return i + 1;
                else i++;
            }
            return n;
        }

        static int ValueEnd(string t, int vs)
        {
            int n = t.Length;
            if (vs >= n) return -1;
            char c = t[vs];
            if (c == '"') return SkipString(t, vs);
            if (c == '{' || c == '[' || c == ',' || c == '}') return -1;
            int j = vs;
            while (j < n)
            {
                c = t[j];
                if (c == ',' || c == '}' || c == ']' || c == '/' || char.IsWhiteSpace(c)) break;
                j++;
            }
            return j;
        }
    }

    // ------------------------------------------------------------

    static class ZipPatcher
    {
        static readonly Encoding Latin1 = Encoding.GetEncoding("iso-8859-1");

        public static bool IsTarget(string fullName)
        {
            string[] p = fullName.Replace('\\', '/').TrimStart('/').Split('/');
            return p.Length == 3
                && p[0].Equals("vehicles", StringComparison.OrdinalIgnoreCase)
                && p[1].Length > 0
                && p[2].StartsWith("info_", StringComparison.OrdinalIgnoreCase)
                && p[2].EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        public static zip_result Process(string zipPath, Options opt)
        {
            zip_result o = new zip_result();
            string pop = opt.Population.ToString(CultureInfo.InvariantCulture);
            Dictionary<string, byte[]> pending = new Dictionary<string, byte[]>();

            try
            {
                // we check
                using (ZipArchive za = ZipFile.OpenRead(zipPath))
                {
                    foreach (ZipArchiveEntry e in za.Entries)
                    {
                        if (!IsTarget(e.FullName)) continue;
                        o.Found++;
                        if (e.Length > 5 * 1024 * 1024)
                        {
                            o.Invalid++;
                            o.Warnings.Add("file too big : " + e.FullName);
                            continue;
                        }

                        byte[] data;
                        using (Stream s = e.Open())
                        using (MemoryStream ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            data = ms.ToArray();
                        }

                        PatchResult r = JsonPatcher.Patch(Latin1.GetString(data), pop, opt.Overwrite);
                        if (r.Status == PatchStatus.Invalid)
                        {
                            o.Invalid++;
                            o.Warnings.Add("failed to read json : " + e.FullName);
                        }
                        else if (r.Status == PatchStatus.Unchanged) o.Unchanged++;
                        else
                        {
                            o.Modified++;
                            pending[e.FullName] = Latin1.GetBytes(r.Text);
                        }
                    }
                }

                if (o.Modified == 0 || opt.DryRun) return o;

                // backup orignal zip, if the user wants to, of course
                if (opt.Backup) Backup(zipPath, opt.ModsFolder);

                string tmp = zipPath + ".patching";
                try
                {
                    File.Copy(zipPath, tmp, true);
                    using (FileStream fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite))
                    using (ZipArchive za = new ZipArchive(fs, ZipArchiveMode.Update))
                    {
                        foreach (KeyValuePair<string, byte[]> kv in pending)
                        {
                            ZipArchiveEntry e = za.GetEntry(kv.Key);
                            if (e == null) throw new InvalidDataException("entry not founds : " + kv.Key);
                            using (Stream s = e.Open())
                            {
                                s.SetLength(0);
                                s.Write(kv.Value, 0, kv.Value.Length);
                            }
                        }
                    }

                    // check
                    using (ZipArchive chk = ZipFile.OpenRead(tmp))
                    {
                        foreach (string name in pending.Keys)
                        {
                            ZipArchiveEntry e = chk.GetEntry(name);
                            if (e == null) throw new InvalidDataException("check failed : " + name);
                            using (StreamReader sr = new StreamReader(e.Open(), Latin1))
                            {
                                if (sr.ReadToEnd().IndexOf("\"Population\"", StringComparison.Ordinal) < 0)
                                    throw new InvalidDataException("check failed : " + name);
                            }
                        }
                    }

                    File.Replace(tmp, zipPath, null);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            catch (Exception ex)
            {
                o.Error = ex.Message;
            }
            return o;
        }

        static void Backup(string zipPath, string modsRoot)
        {
            DirectoryInfo di = new DirectoryInfo(modsRoot);
            string baseDir = di.Parent != null ? di.Parent.FullName : di.FullName;
            string root = Path.Combine(baseDir, "mods_backup_population");
            string dest = Path.Combine(root, MAINWINDOW.Relative(modsRoot, zipPath));
            if (File.Exists(dest)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(zipPath, dest, false);
        }
    }

    // ------------------------------------------------------------------ da user interface

    class MAINWINDOW : Form
    {
        TextBox txtFolder;
        Button btnBrowse, btnStart, btnCancel;
        NumericUpDown numPop;
        CheckBox chkRecursive, chkOverwrite, chkBackup, chkDryRun;
        ProgressBar progress;
        Label lblStatus;
        RichTextBox rtbLog;
        BackgroundWorker worker;
        Totals totals;

        public MAINWINDOW()
        {
            Text = "BeamNG RLS Marketplace fixxx , fucking made by Matheo91100";
            ClientSize = new Size(752, 524);
            MinimumSize = new Size(640, 460);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9F);
            BackColor = SystemColors.Window;

            Controls.Add(MakeLabel("Mods folder :", 12, 14));

            txtFolder = new TextBox();
            txtFolder.SetBounds(12, 36, 620, 23);
            txtFolder.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(txtFolder);

            btnBrowse = new Button();
            btnBrowse.Text = "Browse";
            btnBrowse.FlatStyle = FlatStyle.System;
            btnBrowse.SetBounds(640, 34, 100, 27);
            btnBrowse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnBrowse.Click += OnBrowse;
            Controls.Add(btnBrowse);

            Controls.Add(MakeLabel("'Population' value to set :", 12, 76));
            numPop = new NumericUpDown();
            numPop.SetBounds(160, 72, 90, 23);
            numPop.Minimum = 0;
            numPop.Maximum = 10000000;
            numPop.Value = 3000;
            Controls.Add(numPop);

            chkRecursive = MakeCheck("include subfolders (ex : mods\\repo)", 12, 104, true);
            chkOverwrite = MakeCheck("Replace value if field laready exists", 12, 128, false);
            chkBackup = MakeCheck("backup origial zip mods (folder mods_backup_population, next to mods folder)", 12, 152, true);
            chkDryRun = MakeCheck("Simulation", 12, 176, false);

            btnStart = new Button();
            btnStart.Text = "START";
            btnStart.SetBounds(12, 208, 150, 30);
            btnStart.FlatStyle = FlatStyle.System;
            btnStart.Click += OnStart;
            Controls.Add(btnStart);

            btnCancel = new Button();
            btnCancel.Text = "Cancel";
            btnCancel.SetBounds(170, 208, 100, 30);
            btnCancel.FlatStyle = FlatStyle.System;
            btnCancel.Enabled = false;
            btnCancel.Click += delegate { worker.CancelAsync(); btnCancel.Enabled = false; };
            Controls.Add(btnCancel);

            progress = new ProgressBar();
            progress.SetBounds(12, 248, 728, 20);
            progress.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(progress);

            lblStatus = MakeLabel("", 12, 272);
            lblStatus.AutoSize = false;
            lblStatus.Width = 728;
            lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(lblStatus);

            rtbLog = new RichTextBox();
            rtbLog.SetBounds(12, 294, 728, 218);
            rtbLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            rtbLog.ReadOnly = true;
            rtbLog.BackColor = Color.White;
            rtbLog.Font = new Font("Consolas", 9F);
            rtbLog.WordWrap = false;
            Controls.Add(rtbLog);

            worker = new BackgroundWorker();
            worker.WorkerReportsProgress = true;
            worker.WorkerSupportsCancellation = true;
            worker.DoWork += Worker_DoWork;
            worker.ProgressChanged += Worker_ProgressChanged;
            worker.RunWorkerCompleted += Worker_Completed;

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string fullpath = Path.Combine(local, @"BeamNG\BeamNG.drive\current\mods");
            if (Directory.Exists(fullpath)) { txtFolder.Text = fullpath; }
        }

        Label MakeLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.AutoSize = true;
            return l;
        }

        CheckBox MakeCheck(string text, int x, int y, bool on)
        {
            CheckBox c = new CheckBox();
            c.Text = text;
            c.Location = new Point(x, y);
            c.AutoSize = true;
            c.Checked = on;
            Controls.Add(c);
            return c;
        }

        public static string Relative(string root, string path)
        {
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return path.Substring(root.Length).TrimStart('\\', '/');
            return Path.GetFileName(path);
        }

        void AppendLog(string text, Color color)
        {
            rtbLog.SelectionStart = rtbLog.TextLength;
            rtbLog.SelectionLength = 0;
            rtbLog.SelectionColor = color;
            rtbLog.AppendText(text + Environment.NewLine);
            rtbLog.SelectionColor = rtbLog.ForeColor;
            rtbLog.ScrollToCaret();
        }

        void SetRunning(bool running)
        {
            btnStart.Enabled = !running;
            btnCancel.Enabled = running;
            btnBrowse.Enabled = !running;
            txtFolder.Enabled = !running;
            numPop.Enabled = !running;
            chkRecursive.Enabled = chkOverwrite.Enabled = chkBackup.Enabled = chkDryRun.Enabled = !running;
        }

        void OnBrowse(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Please select mods folder";
                dlg.ShowNewFolderButton = false;
                if (Directory.Exists(txtFolder.Text)) dlg.SelectedPath = txtFolder.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) txtFolder.Text = dlg.SelectedPath;
            }
        }

        void OnStart(object sender, EventArgs e)
        {
            string folder = txtFolder.Text.Trim().Trim('"');
            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                MessageBox.Show(this, "Please select a valid mods folder", "Cannot find folder",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!chkDryRun.Checked)
            {
                string msg = "Files will be modified now.\n\n" +
                             "Close the game if it is running!";
                if (!chkBackup.Checked) msg += "\n\nWARNING: no backups will be created!!";
                msg += "\n\nContinue ?";
                if (MessageBox.Show(this, msg, "Confirmation", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
            }

            string root = Path.GetFullPath(folder);
            if (root.Length > 3) root = root.TrimEnd('\\', '/');

            Options opt = new Options();
            opt.ModsFolder = root;
            opt.Population = (int)numPop.Value;
            opt.Recursive = chkRecursive.Checked;
            opt.Overwrite = chkOverwrite.Checked;
            opt.Backup = chkBackup.Checked;
            opt.DryRun = chkDryRun.Checked;

            rtbLog.Clear();
            progress.Value = 0;
            lblStatus.Text = "";
            totals = new Totals();
            SetRunning(true);
            worker.RunWorkerAsync(opt);
        }

        // ----

        void Worker_DoWork(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker w = (BackgroundWorker)sender;
            Options opt = (Options)e.Argument;

            List<string> zips = new List<string>();
            SearchOption so = opt.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (string f in Directory.GetFiles(opt.ModsFolder, "*.zip", so))
                if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) zips.Add(f);
            zips.Sort(StringComparer.OrdinalIgnoreCase);

            totals.Zips = zips.Count;
            w.ReportProgress(0, new ProgressInfo(
                (opt.DryRun ? "[SIMULATION] " : "") + zips.Count + " mods to check.", Color.Black, null));

            for (int i = 0; i < zips.Count; i++)
            {
                if (w.CancellationPending) { e.Cancel = true; return; }

                string zip = zips[i];
                string rel = Relative(opt.ModsFolder, zip);
                int pct = (int)((long)i * 100 / zips.Count);
                w.ReportProgress(pct, new ProgressInfo(null, Color.Black, (i + 1) + "/" + zips.Count + " : " + rel));

                zip_result o = ZipPatcher.Process(zip, opt);

                if (o.Error != null)
                {
                    totals.Errors++;
                    w.ReportProgress(pct, new ProgressInfo("[ERR] " + rel + " : " + o.Error, Color.Firebrick, null));
                    continue;
                }

                totals.FilesFound += o.Found;
                if (o.Modified > 0)
                {
                    totals.ZipsModified++;
                    totals.FilesModified += o.Modified;
                    w.ReportProgress(pct, new ProgressInfo(
                        (opt.DryRun ? "[SIMU] " : "[OK]   ") + rel + " : " + o.Modified + "/" + o.Found +
                        (opt.DryRun ? " mods to patch" : " mod patched"),
                        Color.DarkGreen, null));
                }
                else if (o.Found > 0)
                {
                    w.ReportProgress(pct, new ProgressInfo("[=]    " + rel + " : OK (" + o.Found + " config(s))", Color.Gray, null));
                }

                foreach (string warn in o.Warnings)
                    w.ReportProgress(pct, new ProgressInfo("       ! " + rel + " : " + warn, Color.DarkOrange, null));
            }
            w.ReportProgress(100, new ProgressInfo(null, Color.Black, null));
        }

        void Worker_ProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            progress.Value = Math.Max(0, Math.Min(100, e.ProgressPercentage));
            ProgressInfo pi = e.UserState as ProgressInfo;
            if (pi == null) return;
            if (pi.Status != null) lblStatus.Text = pi.Status;
            if (pi.Log != null) AppendLog(pi.Log, pi.Color);
        }

        void Worker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            SetRunning(false);
            lblStatus.Text = "";
            AppendLog("", Color.Black);

            if (e.Error != null)
            {
                AppendLog("Error : " + e.Error.Message, Color.Firebrick);
                return;
            }
            if (e.Cancelled) AppendLog("Cancelled.", Color.DarkOrange);

            progress.Value = e.Cancelled ? progress.Value : 100;
            AppendLog("OK! : " + totals.Zips + " mod(s) checked, " + totals.ZipsModified + " zip " +
                      (chkDryRun.Checked ? "to patch" : "patched") + ", " +
                      totals.FilesModified + " file(s) info_*.json " +
                      (chkDryRun.Checked ? "to patch" : "patched") + " (/ " + totals.FilesFound + " found), " +
                      totals.Errors + " error(s).", Color.Black);
            if (chkDryRun.Checked) AppendLog("Simulation : no mods patched", Color.Black);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // ye man, don't try to close it while it's working!
            if (worker != null && worker.IsBusy)
            {
                MessageBox.Show(this, "Please wait the end of the task.",
                    "Working...", MessageBoxButtons.OK, MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }
    }
}
