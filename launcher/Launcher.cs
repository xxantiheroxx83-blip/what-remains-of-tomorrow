// The launcher of What Remains of Tomorrow, adapted from the Grand Theft Doggo launcher: one small program that fetches the game from GitHub, keeps it up to date and starts it.
// Built by build_launcher.ps1 with the C# compiler that comes with Windows (C# 5, .NET Framework 4.x), so players need to install nothing.
//
// How updates work: manifest.json on the newest release lists every file as a row of pieces. A piece is known by its SHA-256 and lives at a place in a pack
// (a release file). Pieces already on this computer, in the old version of the game, are copied; only the rest is downloaded. Every piece is checked.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("What Remains of Tomorrow Launcher")]
[assembly: AssemblyProduct("What Remains of Tomorrow")]
[assembly: AssemblyVersion("0.1.0.0")]

class Piece { public string Hash; public int Size, Packed; public int Pack; public long At; }
class Entry { public string Path; public long Size; public int[] Pieces; }
class Manifest {
    public string Version, Exe, Notes; public string[] Packs; public Piece[] Pieces; public Entry[] Files; public string LauncherHash, LauncherUrl;

    public static Manifest Read(string text) {
        var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; var d = (Dictionary<string, object>)js.DeserializeObject(text); var m = new Manifest();
        if (Convert.ToInt32(d["format"]) != 1) throw new Exception("This version of the game needs a newer launcher. Please download it again.");
        m.Version = (string)d["version"]; m.Exe = Safe((string)d["exe"]); m.Notes = d.ContainsKey("notes") ? (string)d["notes"] : "";
        m.Packs = ((object[])d["packs"]).Cast<string>().ToArray();
        m.Pieces = ((object[])d["pieces"]).Cast<object[]>().Select(p => new Piece { Hash = (string)p[0], Size = Convert.ToInt32(p[1]), Pack = Convert.ToInt32(p[2]), At = Convert.ToInt64(p[3]), Packed = Convert.ToInt32(p[4]) }).ToArray();
        m.Files = ((object[])d["files"]).Cast<Dictionary<string, object>>().Select(f => new Entry { Path = Safe((string)f["path"]), Size = Convert.ToInt64(f["size"]), Pieces = ((object[])f["pieces"]).Select(x => Convert.ToInt32(x)).ToArray() }).ToArray();
        if (d.ContainsKey("launcher")) { var l = (Dictionary<string, object>)d["launcher"]; m.LauncherHash = (string)l["hash"]; m.LauncherUrl = (string)l["url"]; }
        return m;
    }
    // Nothing outside the game's own folder can be named
    static string Safe(string p) {
        p = p.Replace('\\', '/'); if (p.Length == 0 || p.StartsWith("/") || p.Contains(":") || p.Split('/').Any(x => x == ".." || x == "." || x == "")) throw new Exception("The list of files is damaged."); return p;
    }
}

class Stopped : Exception { }

/// Everything without a window, so that it can also be run by a test
class Updater {
    public readonly string Home, Game, Base; public volatile bool Stop; public Action<string, double> Tell = (s, p) => { }; public long Fetched, Reused;
    public Updater(string home, string address) { Home = home; Game = Path.Combine(home, "game"); Base = address.TrimEnd('/'); }
    string Kept { get { return Path.Combine(Home, "installed.json"); } }
    string Parts { get { return Path.Combine(Home, "parts"); } }

    public Manifest Installed() { try { var m = File.Exists(Kept) ? Manifest.Read(File.ReadAllText(Kept)) : null; return m != null && File.Exists(Local(m.Exe)) ? m : null; } catch { return null; } }
    public string Local(string p) { return Path.Combine(Game, p.Replace('/', '\\')); }
    public string LatestText;
    public Manifest Latest() { LatestText = Encoding.UTF8.GetString(Get(Base + "/releases/latest/download/manifest.json", 0, -1, 4)); return Manifest.Read(LatestText); }

    static HttpWebRequest Ask(string url) {
        var u = new Uri(url); if (u.Scheme != "https" && !u.IsLoopback) throw new Exception("Refused an address that is not secure.");
        var q = (HttpWebRequest)WebRequest.Create(u); q.UserAgent = "Tomorrow-Launcher"; q.Timeout = 20000; q.ReadWriteTimeout = 30000; q.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore); return q;
    }

    /// Connections sometimes go quiet halfway without ending. One that sends nothing for some seconds is dropped, and a new one goes on from the byte it had reached.
    byte[] Get(string url, long from, long length, int tries) {
        var m = new MemoryStream(length > 0 ? (int)length : 1 << 16); var b = new byte[1 << 16];
        for (int n = 1; ; n++) {
            long before = m.Length; bool quiet = false;
            try {
                if (Stop) throw new Stopped(); if (length <= 0) m.SetLength(0);
                var q = Ask(url); if (length > 0) q.AddRange(from + m.Length, from + length - 1);
                int limit = n <= 3 ? 4000 : Math.Min(30000, 5000 * (n - 1)), last = Environment.TickCount;
                using (new System.Threading.Timer(_ => { if (Stop || unchecked(Environment.TickCount - last) > limit) { quiet = true; q.Abort(); } }, null, 500, 500))
                using (var r = (HttpWebResponse)q.GetResponse()) using (var s = r.GetResponseStream()) {
                    if (length > 0 && r.StatusCode != HttpStatusCode.PartialContent) throw new Exception("The server did not send the part that was asked for.");
                    int k; while ((k = s.Read(b, 0, b.Length)) > 0) { last = Environment.TickCount; if (Stop) throw new Stopped(); if (length > 0 && m.Length + k > length) throw new IOException("The server sent too much."); m.Write(b, 0, k); if (length > 0) Interlocked.Add(ref Fetched, k); }
                    if (length > 0 ? m.Length != length : r.ContentLength >= 0 && m.Length != r.ContentLength) throw new IOException("The connection was cut.");
                    return m.ToArray();
                }
            } catch (Stopped) { throw; }
            catch (Exception e) {
                if (Stop) throw new Stopped();
                var w = e as WebException; var h = w == null ? null : w.Response as HttpWebResponse; if (h != null && h.StatusCode == HttpStatusCode.NotFound) throw new Exception("There is no version of the game to download yet.");
                if (length > 0 && m.Length > before) n = 0;      // it got further, so the patience starts anew
                if (n >= tries) throw; if (!quiet) for (int i = 0; i < 10 * n * n && !Stop; i++) Thread.Sleep(100);
            }
        }
    }
    public static string Hash(byte[] b, int n) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(b, 0, n)); }
    static string Hex(byte[] h) { var s = new StringBuilder(64); foreach (var x in h) s.Append(x.ToString("x2")); return s.ToString(); }

    /// Brings the folder to version m. The old game stays whole until every new file is complete and checked.
    public void Install(Manifest m, bool checkAll) {
        Directory.CreateDirectory(Home); Directory.CreateDirectory(Parts); var old = Installed(); Fetched = Reused = 0;
        // Where on this computer each piece already is
        var here = new Dictionary<string, KeyValuePair<string, long>>();
        if (old != null) foreach (var f in old.Files) { var p = Local(f.Path); if (!File.Exists(p) || new FileInfo(p).Length != f.Size) continue; long at = 0; foreach (var i in f.Pieces) { here[old.Pieces[i].Hash] = new KeyValuePair<string, long>(p, at); at += old.Pieces[i].Size; } }
        var same = old == null ? new Dictionary<string, string>() : old.Files.ToDictionary(f => f.Path, f => string.Join(",", f.Pieces.Select(i => old.Pieces[i].Hash)));
        var todo = m.Files.Where(f => { string s; var p = Local(f.Path); return !(same.TryGetValue(f.Path, out s) && s == string.Join(",", f.Pieces.Select(i => m.Pieces[i].Hash)) && File.Exists(p) && new FileInfo(p).Length == f.Size && !checkAll); }).ToList();
        long all = Math.Max(1, todo.Sum(f => f.Size)), done = 0;
        var space = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Home))).AvailableFreeSpace; long have = Directory.GetFiles(Parts, "*", SearchOption.AllDirectories).Sum(x => new FileInfo(x).Length);
        if (space + have < all + 200000000L) throw new Exception(string.Format("There is not enough room on this drive: {0:0.0} GB more is needed.", (all + 200000000L - space - have) / 1e9));
        var watch = Stopwatch.StartNew(); var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in todo) {
            var part = Path.Combine(Parts, f.Path.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(part)); made.Add(part);
            using (var o = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1 << 20)) {
                o.SetLength(f.Size); long[] at = new long[f.Pieces.Length]; long sum = 0; for (int i = 0; i < at.Length; i++) { at[i] = sum; sum += m.Pieces[f.Pieces[i]].Size; }
                if (sum != f.Size) throw new Exception("The list of files is damaged.");
                var need = new List<int>(); var b = new byte[m.Pieces.Length == 0 ? 1 : m.Pieces.Max(x => x.Size)];
                for (int i = 0; i < at.Length; i++) {
                    if (Stop) throw new Stopped(); var p = m.Pieces[f.Pieces[i]]; KeyValuePair<string, long> w;
                    // Left from a download that was broken off, or already in the old version
                    if (ReadAt(o, at[i], b, p.Size) && Hash(b, p.Size) == p.Hash) { done += p.Size; Reused += p.Size; }
                    else if (here.TryGetValue(p.Hash, out w) && Copy(w, b, p.Size) && Hash(b, p.Size) == p.Hash) { o.Position = at[i]; o.Write(b, 0, p.Size); done += p.Size; Reused += p.Size; }
                    else need.Add(i);
                    if ((i & 15) == 0) Tell("Checking the files", (double)done / all);
                }
                // Neighbours in a pack are fetched together, four requests at a time
                var runs = new List<List<int>>(); foreach (var i in need.OrderBy(i => m.Pieces[f.Pieces[i]].Pack).ThenBy(i => m.Pieces[f.Pieces[i]].At)) {
                    var p = m.Pieces[f.Pieces[i]]; var r = runs.Count > 0 ? runs[runs.Count - 1] : null;
                    if (r != null) { var q = m.Pieces[f.Pieces[r[r.Count - 1]]]; var first = m.Pieces[f.Pieces[r[0]]]; if (q.Pack == p.Pack && q.At + q.Packed == p.At && p.At + p.Packed - first.At <= 16 << 20) { r.Add(i); continue; } }
                    runs.Add(new List<int> { i });
                }
                int next = -1; Exception bad = null; var gate = new object();
                var crew = Enumerable.Range(0, Math.Min(4, runs.Count)).Select(_ => new Thread(() => {
                    try {
                        for (int k; bad == null && (k = Interlocked.Increment(ref next)) < runs.Count; ) {
                            var r = runs[k]; var a = m.Pieces[f.Pieces[r[0]]]; var z = m.Pieces[f.Pieces[r[r.Count - 1]]];
                            for (int go = 1; ; go++) {
                                var raw = Get(m.Packs[a.Pack], a.At, z.At + z.Packed - a.At, 6); bool fine = true;
                                foreach (var i in r) {
                                    var p = m.Pieces[f.Pieces[i]]; var x = Unpack(raw, (int)(p.At - a.At), p.Packed, p.Size);
                                    if (x == null || Hash(x, p.Size) != p.Hash) { fine = false; break; }
                                    lock (gate) { o.Position = at[i]; o.Write(x, 0, p.Size); }
                                }
                                if (fine) break; if (go == 3) throw new Exception("A part of the download arrived damaged three times. Please try again.");
                            }
                            lock (gate) { foreach (var i in r) done += m.Pieces[f.Pieces[i]].Size; double s = Math.Max(1, watch.Elapsed.TotalSeconds); Tell(string.Format("Downloading   {0:0} MB   {1:0.0} MB/s", Fetched / 1e6, Fetched / 1e6 / s), (double)done / all); }
                        }
                    } catch (Exception e) { lock (gate) if (bad == null) bad = e; }
                }) { IsBackground = true }).ToList();
                crew.ForEach(t => t.Start()); crew.ForEach(t => t.Join());
                if (bad != null) { if (bad is Stopped) throw new Stopped(); throw new Exception(bad.Message, bad); }
            }
        }
        // Everything is here and checked: put it in place
        Tell("Putting the new version in place", 1); File.Delete(Kept);
        foreach (var f in todo) { var p = Local(f.Path); Directory.CreateDirectory(Path.GetDirectoryName(p)); if (File.Exists(p)) File.Delete(p); File.Move(Path.Combine(Parts, f.Path.Replace('/', '\\')), p); }
        // Files of the old version that the new one no longer has. Only names from the old list are touched: saved games are never on it
        if (old != null) { var now = new HashSet<string>(m.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase); foreach (var f in old.Files) if (!now.Contains(f.Path) && File.Exists(Local(f.Path))) File.Delete(Local(f.Path)); }
        File.WriteAllText(Kept + ".new", LatestText); if (File.Exists(Kept)) File.Delete(Kept); File.Move(Kept + ".new", Kept);
        try { Directory.Delete(Parts, true); } catch { }
    }

    static bool ReadAt(Stream s, long at, byte[] b, int n) { s.Position = at; int k = 0, r; while (k < n && (r = s.Read(b, k, n - k)) > 0) k += r; return k == n; }
    static bool Copy(KeyValuePair<string, long> w, byte[] b, int n) { try { using (var s = new FileStream(w.Key, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16)) return ReadAt(s, w.Value, b, n); } catch { return false; } }
    static byte[] Unpack(byte[] raw, int at, int packed, int size) {
        if (packed == size) { var c = new byte[size]; Buffer.BlockCopy(raw, at, c, 0, size); return c; }
        try { var o = new byte[size]; using (var d = new DeflateStream(new MemoryStream(raw, at, packed), CompressionMode.Decompress)) { int k = 0, r; while (k < size && (r = d.Read(o, k, size - k)) > 0) k += r; return k == size ? o : null; } } catch { return null; }
    }

    /// A newer launcher replaces this one: the running file may be renamed, not overwritten
    public bool Renew(Manifest m, string me) {
        if (m.LauncherHash == null || Hash(File.ReadAllBytes(me), (int)new FileInfo(me).Length) == m.LauncherHash) return false;
        var b = Get(m.LauncherUrl, 0, -1, 4); if (Hash(b, b.Length) != m.LauncherHash) return false;
        var old = me + ".old"; if (File.Exists(old)) File.Delete(old); File.WriteAllBytes(me + ".new", b); File.Move(me, old);
        try { File.Move(me + ".new", me); } catch { File.Move(old, me); throw; } return true;
    }
}

class Window : Form {
    readonly Updater U; Manifest have, latest; string line = "Looking for the newest version", trouble; double part; bool busy = true, over; Rectangle button, small; Point grab; Image back, title;
    static readonly Color Ink = Color.FromArgb(244, 240, 230), Gold = Color.FromArgb(227, 200, 145), Dim = Color.FromArgb(180, 177, 166);

    public Window(Updater u) {
        U = u; Text = "What Remains of Tomorrow"; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen; DoubleBuffered = true; AutoScaleMode = AutoScaleMode.None;
        float k; using (var g = CreateGraphics()) k = g.DpiX / 96f; ClientSize = new Size((int)(960 * k), (int)(540 * k)); BackColor = Color.FromArgb(5, 8, 11);
        back = Load("back"); title = Load("title"); using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon")) if (s != null) Icon = new Icon(s);
        U.Tell = (s, p) => { line = s; part = p; Redraw(); }; Shown += (s, e) => Work(Look);
        MouseDown += (s, e) => { grab = e.Location; }; KeyPreview = true; KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); if (e.KeyCode == Keys.Enter) Press(); };
        MouseMove += (s, e) => { if (e.Button == MouseButtons.Left && !button.Contains(grab) && !small.Contains(grab) && !Cross.Contains(grab)) Location = new Point(Left + e.X - grab.X, Top + e.Y - grab.Y); bool o = button.Contains(e.Location); if (o != over) { over = o; Invalidate(); } Cursor = o || small.Contains(e.Location) || Cross.Contains(e.Location) ? Cursors.Hand : Cursors.Default; };
        MouseUp += (s, e) => { if (Cross.Contains(e.Location) && Cross.Contains(grab)) Close(); else if (button.Contains(e.Location) && button.Contains(grab)) Press(); else if (small.Contains(e.Location) && small.Contains(grab)) Mend(); };
        FormClosing += (s, e) => { U.Stop = true; };
    }
    Rectangle Cross { get { int c = ClientSize.Height / 14; return new Rectangle(ClientSize.Width - c - 6, 6, c, c); } }
    static Image Load(string n) { var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(n); return s == null ? null : Image.FromStream(s); }
    void Redraw() { if (IsHandleCreated && !IsDisposed) try { BeginInvoke((Action)Invalidate); } catch (InvalidOperationException) { } }
    bool Ready { get { return have != null && latest != null && have.Version == latest.Version; } }
    string Word { get { return busy ? "" : have == null ? (latest == null ? "Try again" : "Install") : latest == null || Ready ? "Play" : "Update"; } }

    void Work(Action a) {
        busy = true; trouble = null; Invalidate();
        new Thread(() => { try { a(); } catch (Stopped) { } catch (Exception e) { trouble = Plain(e); } busy = false; Redraw(); }) { IsBackground = true }.Start();
    }
    static string Plain(Exception e) { return e is WebException ? "Could not reach GitHub. Check the internet connection." : e is UnauthorizedAccessException ? "Windows did not allow the files to be written. Is the game still running?" : e is IOException ? "The files could not be written. Is the game still running?" : e.Message; }

    void Look() {
        have = U.Installed(); part = 0; line = "Looking for the newest version"; Redraw();
        latest = null; latest = U.Latest();
        try { if (U.Renew(latest, Application.ExecutablePath)) { Process.Start(Application.ExecutablePath); BeginInvoke((Action)Close); return; } } catch (Stopped) { throw; } catch { }
        // An update starts by itself; the first download waits for the player
        if (have != null && !Ready) Fetch(false);
    }
    void Fetch(bool all) {
        if (latest == null) latest = U.Latest(); if (Running()) throw new Exception("Close the game first, then update.");
        U.Install(latest, all); have = U.Installed();
    }
    void Mend() { if (!busy && have != null) Work(() => { latest = U.Latest(); Fetch(true); }); }
    bool Running() { if (have == null) return false; var e = U.Game; foreach (var p in Process.GetProcesses()) try { if (p.ProcessName.StartsWith("Aspen") && p.MainModule.FileName.StartsWith(e, StringComparison.OrdinalIgnoreCase)) return true; } catch { } return false; }
    void Press() {
        if (busy) return;
        if (Word == "Play") { try { Process.Start(new ProcessStartInfo(U.Local(have.Exe)) { WorkingDirectory = U.Game, UseShellExecute = false }); Close(); } catch (Exception e) { trouble = e.Message; Invalidate(); } }
        else if (Word == "Try again") Work(Look); else Work(() => Fetch(false));
    }

    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit; int w = ClientSize.Width, h = ClientSize.Height; float u = h / 540f;
        if (back != null) g.DrawImage(back, 0, 0, w, h);
        using (var b = new LinearGradientBrush(new RectangleF(-1, 0, w * .75f + 3, h), Color.FromArgb(225, 5, 8, 11), Color.FromArgb(0, 5, 8, 11), LinearGradientMode.Horizontal)) g.FillRectangle(b, 0, 0, w * .75f, h);
        using (var b = new LinearGradientBrush(new RectangleF(0, h * .55f - 1, w, h * .45f + 2), Color.FromArgb(0, 5, 8, 11), Color.FromArgb(235, 5, 8, 11), LinearGradientMode.Vertical)) g.FillRectangle(b, 0, h * .55f, w, h * .45f);
        if (title != null) g.DrawImage(title, 42 * u, 30 * u, 385 * u, 385 * u * title.Height / title.Width);
        using (var big = new Font("Segoe UI Semibold", 21 * u, GraphicsUnit.Pixel)) using (var mid = new Font("Segoe UI", 15 * u, GraphicsUnit.Pixel)) using (var tiny = new Font("Segoe UI", 13 * u, GraphicsUnit.Pixel)) using (var ink = new SolidBrush(Ink)) using (var dim = new SolidBrush(Dim)) using (var gold = new SolidBrush(Gold)) {
            var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }; float y = 462 * u;
            var notes = latest != null ? latest.Notes : have != null ? have.Notes : ""; if (notes != "" && !busy) { g.DrawString("New in this version", tiny, gold, 50 * u, 228 * u); g.DrawString(notes, mid, ink, new RectangleF(50 * u, 248 * u, 400 * u, 170 * u)); }
            button = Rectangle.Empty; small = Rectangle.Empty;
            if (busy) {
                g.DrawString(line, mid, ink, 50 * u, y - 22 * u); using (var t = new SolidBrush(Color.FromArgb(60, 255, 255, 255))) g.FillRectangle(t, 52 * u, y + 8 * u, w - 104 * u, 6 * u); g.FillRectangle(gold, 52 * u, y + 8 * u, (float)((w - 104 * u) * Math.Max(0, Math.Min(1, part))), 6 * u);
            } else {
                button = Rectangle.Round(new RectangleF(50 * u, y - 24 * u, 190 * u, 52 * u)); using (var b = new SolidBrush(over ? Color.FromArgb(244, 222, 176) : Gold)) g.FillRectangle(b, button); using (var d = new SolidBrush(Color.FromArgb(20, 18, 14))) g.DrawString(Word, big, d, button, center);
                long size = latest == null ? 0 : latest.Files.Sum(f => f.Size);
                var info = trouble ?? (have == null ? (latest == null ? "" : string.Format("Version {0}   {1:0.0} GB on disk", latest.Version, size / 1e9)) : Ready ? "Version " + have.Version + "   Up to date" : "Version " + have.Version);
                using (var r = new SolidBrush(trouble != null ? Color.FromArgb(255, 154, 134) : Dim)) g.DrawString(info, mid, r, new RectangleF(258 * u, y - 24 * u, w - 440 * u, 52 * u), new StringFormat { LineAlignment = StringAlignment.Center });
                if (have != null) { small = Rectangle.Round(new RectangleF(w - 160 * u, y - 14 * u, 120 * u, 32 * u)); g.DrawString("Check files", mid, dim, small, center); }
            }
            using (var p = new Pen(Dim, 1.6f * u)) { var c = Cross; int q = c.Width / 3; g.DrawLine(p, c.Left + q, c.Top + q, c.Right - q, c.Bottom - q); g.DrawLine(p, c.Right - q, c.Top + q, c.Left + q, c.Bottom - q); }
        }
    }
}

static class Program {
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int id);

    [STAThread] static int Main(string[] a) {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; ServicePointManager.DefaultConnectionLimit = 8;
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatRemainsOfTomorrow"), address = Address.Url; bool quiet = false, all = false;
        for (int i = 0; i < a.Length; i++) { if (a[i] == "-home") home = a[++i]; else if (a[i] == "-from") address = a[++i]; else if (a[i] == "-quiet") quiet = true; else if (a[i] == "-check") all = true; }
        var u = new Updater(home, address);
        if (quiet) {      // For tests: installs or updates without a window
            AttachConsole(-1); try { var w = Stopwatch.StartNew(); var m = u.Latest(); u.Install(m, all); File.WriteAllText(Path.Combine(home, "result.txt"), string.Format("ok version {0} fetched {1} reused {2} in {3:0.0}s", m.Version, u.Fetched, u.Reused, w.Elapsed.TotalSeconds)); return 0; }
            catch (Exception e) { Directory.CreateDirectory(home); File.WriteAllText(Path.Combine(home, "result.txt"), "failed: " + e.Message); return 1; }
        }
        bool first; using (new Mutex(true, "WhatRemainsOfTomorrow.Launcher", out first)) {
            if (!first) Thread.Sleep(1500);      // the launcher that has just renewed itself is still closing
            try { File.Delete(Application.ExecutablePath + ".old"); } catch { }
            SetProcessDPIAware(); Application.EnableVisualStyles(); Application.Run(new Window(u)); return 0;
        }
    }
}
