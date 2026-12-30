using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OpenInGoogleDocs
{
    // The colours of orivet.io.
    static class Theme
    {
        static Color Hex(int rgb) => Color.FromArgb(255, rgb >> 16 & 255, rgb >> 8 & 255, rgb & 255);
        public static readonly Color Background = Hex(0x17181b), Card = Hex(0x202226), Raised = Hex(0x292b30),
            Muted = Hex(0x33363c), MutedHover = Hex(0x3d4047), Text = Hex(0xf5f6f8), TextHover = Hex(0xdcdfe4),
            Soft = Hex(0xc3c7cf), Subtle = Hex(0x8f949e), Faint = Hex(0x6b7079), Green = Hex(0x4ade80), Red = Hex(0xf87171);

        public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
            (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    enum Weight { Medium, SemiBold, Bold }
    enum Align { Left, Center, Right }
    enum Look { Primary, Secondary, Link }

    static class Fonts
    {
        // One collection per weight: Windows may change the family name, so fonts are not looked up by it.
        static readonly Dictionary<Weight, PrivateFontCollection> Embedded = new Dictionary<Weight, PrivateFontCollection>();
        static readonly Dictionary<(Weight, float), Font> Cache = new Dictionary<(Weight, float), Font>();

        static Fonts()
        {
            foreach (Weight weight in Enum.GetValues(typeof(Weight)))
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(weight + ".ttf"))
                {
                    var bytes = new byte[stream.Length];
                    stream.Read(bytes, 0, bytes.Length);
                    var memory = Marshal.AllocCoTaskMem(bytes.Length); // GDI+ needs the font for the life of the process
                    Marshal.Copy(bytes, 0, memory, bytes.Length);
                    Embedded[weight] = new PrivateFontCollection();
                    Embedded[weight].AddMemoryFont(memory, bytes.Length);
                }
        }

        public static Font Get(Weight weight, float pixels)
        {
            if (!Cache.TryGetValue((weight, pixels), out var font))
            {
                Cache[(weight, pixels)] = font = Create(weight, pixels);
            }
            return font;
        }

        static Font Create(Weight weight, float pixels)
        {
#if TEST
            return new Font("OGD Inter " + weight, pixels, FontStyle.Regular, GraphicsUnit.Pixel); // Mono can't draw embedded fonts
#else
            return new Font(Embedded[weight].Families[0], pixels, FontStyle.Regular, GraphicsUnit.Pixel);
#endif
        }
    }

    // Draws in logical pixels and applies the monitor scale itself.
    class Canvas
    {
        public readonly Graphics G;
        readonly Window window;
        readonly float s;

        public Canvas(Graphics graphics, Window window, float scale)
        {
            G = graphics; this.window = window; s = scale;
            G.SmoothingMode = SmoothingMode.AntiAlias;
            G.PixelOffsetMode = PixelOffsetMode.HighQuality;
            G.TextRenderingHint = TextRenderingHint.AntiAlias;
        }

        public void Box(float x, float y, float w, float h, float radius, Color color)
        {
            if (w <= 0) return;
            using (var brush = new SolidBrush(color))
            using (var path = Rounded(x * s, y * s, w * s, h * s, Math.Min(radius, Math.Min(w, h) / 2) * s))
                G.FillPath(brush, path);
        }

        static GraphicsPath Rounded(float x, float y, float w, float h, float r)
        {
            var path = new GraphicsPath();
            if (r < 0.5f) { path.AddRectangle(new RectangleF(x, y, w, h)); return path; }
            float d = r * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        const float LineHeight = 1.45f, CapHeight = 0.727f; // CapHeight is Inter's

        // Returns the text height. lines > 1 allows wrapping.
        public float Text(string text, float x, float y, float w, float size, Weight weight, Color color, Align align = Align.Left, int lines = 1)
        {
            var font = Fonts.Get(weight, size * s);
            var rows = lines == 1 ? new List<string> { text } : Wrap(text, font, w * s, lines);
            float ascent = font.Size * font.FontFamily.GetCellAscent(FontStyle.Regular) / font.FontFamily.GetEmHeight(FontStyle.Regular);
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var brush = new SolidBrush(color))
            {
                format.Alignment = align == Align.Center ? StringAlignment.Center : align == Align.Right ? StringAlignment.Far : StringAlignment.Near;
                format.Trimming = StringTrimming.EllipsisCharacter;
                format.FormatFlags = StringFormatFlags.NoWrap;
                for (int i = 0; i < rows.Count; i++)
                {
                    // Capitals sit in the middle of the line, with the baseline on a whole pixel.
                    float middle = (y + (i + 0.5f) * size * LineHeight) * s;
                    float baseline = (float)Math.Round(middle + font.Size * CapHeight / 2);
                    G.DrawString(rows[i], font, brush, new RectangleF(x * s, baseline - ascent, w * s, font.Size * 2), format);
                }
            }
            return rows.Count * size * LineHeight;
        }

        List<string> Wrap(string text, Font font, float width, int max)
        {
            var result = new List<string>();
            var current = "";
            // Keeps short words from hanging at the end of a line.
            text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<=^| )(\w{1,2}) ", "$1\u00A0");
            foreach (var word in text.Replace("\n", " \n ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (word == "\n") { result.Add(current); current = ""; continue; }
                var next = current == "" ? word : current + " " + word;
                if (current != "" && result.Count < max - 1 && Measure(next, font) > width) { result.Add(current); current = word; }
                else current = next;
            }
            result.Add(current);
            return result;
        }

        float Measure(string text, Font font) => G.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width;
        public float Width(string text, float size, Weight weight) => Measure(text, Fonts.Get(weight, size * s)) / s;

        public void Button(string text, float x, float y, float w, float h, Look look, Action click, float size = 15, bool enter = false)
        {
            float hover = window.Hot(text + x + ":" + y, new RectangleF(x, y, w, h), click, enter);
            if (look == Look.Link)
            {
                Text(text, x, y + (h - size * LineHeight) / 2, w, size, Weight.SemiBold, Theme.Mix(Theme.Subtle, Theme.Text, hover), Align.Center);
                return;
            }
            var primary = look == Look.Primary;
            Box(x, y, w, h, h >= 44 ? 12 : 10, primary ? Theme.Mix(Theme.Text, Theme.TextHover, hover) : Theme.Mix(Theme.Muted, Theme.MutedHover, hover));
            Text(text, x + 8, y + (h - size * LineHeight) / 2, w - 16, size, Weight.SemiBold, primary ? Theme.Background : Theme.Text, Align.Center);
        }

        // A clickable area with no look of its own; returns how hovered it is.
        public float Area(string id, float x, float y, float w, float h, Action click) => window.Hot(id, new RectangleF(x, y, w, h), click, false);

        // Hides everything drawn so far, clicks included.
        public void Cover(float w, float h)
        {
            Box(0, 0, w, h, 0, Theme.Background);
            window.ForgetTargets();
        }

        public void Line(Color color, float width, params (float x, float y)[] points)
        {
            using (var pen = new Pen(color, width * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                G.DrawLines(pen, points.Select(p => new PointF(p.x * s, p.y * s)).ToArray());
        }

        public void Arc(float cx, float cy, float r, float start, float sweep, Color color, float width)
        {
            using (var pen = new Pen(color, width * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                G.DrawArc(pen, (cx - r) * s, (cy - r) * s, r * 2 * s, r * 2 * s, start, sweep);
        }

        public void Circle(float cx, float cy, float r, Color color) => Box(cx - r, cy - r, r * 2, r * 2, r, color);

        // The app mark: a page with an arrow leaving it. lift moves the arrow along its diagonal.
        public void Mark(float x, float y, float size, float lift = 0)
        {
            float u = size / 64, pen = 6 * u;
            var ink = Theme.Background;
            Box(x, y, size, size, 20 * u, Theme.Text);

            // The tip leaves the page's corner by the same 4 units upwards and to the right.
            Line(ink, pen, (x + 30 * u, y + 19 * u), (x + 21 * u, y + 19 * u));
            Arc(x + 21 * u, y + 24 * u, 5 * u, 180, 90, ink, pen);
            Line(ink, pen, (x + 16 * u, y + 24 * u), (x + 16 * u, y + 43 * u));
            Arc(x + 21 * u, y + 43 * u, 5 * u, 90, 90, ink, pen);
            Line(ink, pen, (x + 21 * u, y + 48 * u), (x + 40 * u, y + 48 * u));
            Arc(x + 40 * u, y + 43 * u, 5 * u, 0, 90, ink, pen);
            Line(ink, pen, (x + 45 * u, y + 43 * u), (x + 45 * u, y + 34 * u));

            float ax = x + lift * u, ay = y - lift * u;
            Line(ink, pen, (ax + 31 * u, ay + 33 * u), (ax + 49 * u, ay + 15 * u));
            Line(ink, pen, (ax + 39 * u, ay + 15 * u), (ax + 49 * u, ay + 15 * u), (ax + 49 * u, ay + 25 * u));
        }

        // value < 0 draws a running, indeterminate bar.
        public void Bar(float x, float y, float w, float h, float value, float clock, Color? color = null)
        {
            Box(x, y, w, h, h / 2, Theme.Muted);
            if (value >= 0) { Box(x, y, Math.Max(h, w * Math.Min(1, value)), h, h / 2, color ?? Theme.Text); return; }
            float t = clock * 0.75f % 1, eased = t * t * (3 - 2 * t), length = w * 0.36f;
            float from = Math.Max(x, x + (w + length) * eased - length), to = Math.Min(x + w, x + (w + length) * eased);
            if (to - from >= h) Box(from, y, to - from, h, h / 2, color ?? Theme.Text);
        }

        public void Spinner(float cx, float cy, float r, float clock) => Arc(cx, cy, r, clock * 400 % 360, 260, Theme.Text, r / 4.5f);

        // t from 0 to 1 is the entrance.
        public void Check(float cx, float cy, float r, float t)
        {
            float e = 1 - (float)Math.Pow(1 - Math.Min(1, t), 3);
            Circle(cx, cy, r * (0.6f + 0.4f * e), Theme.Mix(Theme.Muted, Theme.Green, e));
            if (t < 0.25f) return;
            float u = r / 16;
            Line(Theme.Background, 3 * u, (cx - 6.5f * u, cy + 0.5f * u), (cx - 2 * u, cy + 5 * u), (cx + 7 * u, cy - 4.5f * u));
        }

        public void Cross(float cx, float cy, float r, Color back, Color front)
        {
            Circle(cx, cy, r, back);
            float d = r * 0.34f;
            Line(front, r / 5.5f, (cx - d, cy - d), (cx + d, cy + d));
            Line(front, r / 5.5f, (cx + d, cy - d), (cx - d, cy + d));
        }

        public void FileIcon(FileKind kind, float x, float y, float size)
        {
            var icon = Icons.Get(kind?.Icon ?? "doc.ico");
            G.InterpolationMode = InterpolationMode.HighQualityBicubic;
            G.DrawImage(icon, x * s, y * s, size * s, size * s);
        }
    }

    static class Icons
    {
        static readonly Dictionary<string, Bitmap> Cache = new Dictionary<string, Bitmap>();

        public static Icon Load(string name, int size)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)) return new Icon(stream, size, size);
        }

        public static Bitmap Get(string name)
        {
            if (Cache.TryGetValue(name, out var bitmap)) return bitmap;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var reader = new BinaryReader(stream))
            {
                stream.Position = 4;
                int count = reader.ReadUInt16();
                stream.Position = 6 + (count - 1) * 16 + 8; // the largest one comes last, as PNG
                int length = reader.ReadInt32(), offset = reader.ReadInt32();
                stream.Position = offset;
                return Cache[name] = new Bitmap(new MemoryStream(reader.ReadBytes(length)));
            }
        }
    }

    // A borderless window. Subclasses draw everything in Render and declare buttons as they draw.
    abstract class Window : Form
    {
        protected const float TitleHeight = 48;
        protected float Clock;                 // seconds since opening
        protected CancellationTokenSource Work; // current background work
        readonly bool toast;
        // Full speed only while something moves. At rest the window repaints once a second, for messages that expire.
        const int Fast = 15, Rest = 1000;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = Fast };
        float awakeUntil;
        readonly System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        readonly Dictionary<string, float> hover = new Dictionary<string, float>();
        List<(string id, RectangleF area, Action click, bool enter)> targets = new List<(string, RectangleF, Action, bool)>();
        SizeF logical;
        float scale = 1;
        PointF mouse = new PointF(-1, -1);
        string pressed;

        protected Window(float width, float height, bool toast = false)
        {
            this.toast = toast;
            logical = new SizeF(width, height);
            Text = App.Name;
            Icon = Icons.Load("app.ico", 32);
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Background;
            DoubleBuffered = true;
            KeyPreview = true;
            ShowInTaskbar = !toast;
            TopMost = toast;
            timer.Tick += (_, __) => Tick();
        }

        protected abstract void Render(Canvas c);
        protected virtual void Animate(float dt) { }
        protected virtual bool Moving => false; // true while something on the window moves by itself

        protected override bool ShowWithoutActivation => toast;

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.Style |= 0x20000;                  // WS_MINIMIZEBOX: minimise from the taskbar
                p.ClassStyle |= 0x20000;             // CS_DROPSHADOW for Windows 10
                if (toast) p.ExStyle |= 0x08000000 | 0x80; // take no focus, stay out of Alt+Tab
                return p;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.StyleWindow(Handle);
            scale = Native.Scale(Handle);
            Place();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            timer.Start();
            if (toast) return;
            // After an update Windows would open the app behind other windows.
            TopMost = true;
            TopMost = false;
            Activate();
        }

        void Place()
        {
            var area = toast ? Screen.PrimaryScreen.WorkingArea : Screen.FromPoint(Cursor.Position).WorkingArea;
            var size = new Size((int)Math.Round(logical.Width * scale), (int)Math.Round(logical.Height * scale));
            int gap = (int)(16 * scale);
            Bounds = toast
                ? new Rectangle(area.Right - size.Width - gap, area.Bottom - size.Height - gap, size.Width, size.Height)
                : new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
        }

        protected void SetHeight(float height)
        {
            if (logical.Height == height) return;
            logical.Height = height;
            int h = (int)Math.Round(height * scale);
            Bounds = toast ? new Rectangle(Left, Bottom - h, Width, h) : new Rectangle(Left, Top, Width, h);
        }

        void Tick()
        {
            float now = (float)watch.Elapsed.TotalSeconds, dt = Math.Min(0.1f, now - Clock);
            Clock = now;
            Animate(dt);
            var over = mouse.X < 0 ? null : TargetAt(mouse);
            foreach (var target in targets)
            {
                hover.TryGetValue(target.id, out var h);
                hover[target.id] = h + ((target.id == over ? 1 : 0) - h) * Math.Min(1, dt * 14);
            }
            Cursor = over != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
            timer.Interval = Moving || Clock < awakeUntil ? Fast : Rest;
        }

        // Something changed: draw it now and give hover effects time to finish.
        protected void Wake()
        {
            awakeUntil = (float)watch.Elapsed.TotalSeconds + 0.5f;
            timer.Interval = Fast;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            targets = new List<(string, RectangleF, Action, bool)>();
            var canvas = new Canvas(e.Graphics, this, scale);
            e.Graphics.Clear(Theme.Background);
            Render(canvas);
            if (!toast) TitleButtons(canvas);
        }

        void TitleButtons(Canvas c)
        {
            float x = logical.Width - 44;
            float close = Hot("close", new RectangleF(x, 8, 32, 32), Close, false), min = Hot("min", new RectangleF(x - 36, 8, 32, 32), () => WindowState = FormWindowState.Minimized, false);
            c.Box(x, 8, 32, 32, 10, Color.FromArgb((int)(24 * close), Color.White));
            c.Box(x - 36, 8, 32, 32, 10, Color.FromArgb((int)(24 * min), Color.White));
            c.Line(Theme.Mix(Theme.Subtle, Theme.Text, close), 1.6f, (x + 11.5f, 19.5f), (x + 20.5f, 28.5f));
            c.Line(Theme.Mix(Theme.Subtle, Theme.Text, close), 1.6f, (x + 20.5f, 19.5f), (x + 11.5f, 28.5f));
            c.Line(Theme.Mix(Theme.Subtle, Theme.Text, min), 1.6f, (x - 25, 24), (x - 15, 24));
        }

        internal float Hot(string id, RectangleF area, Action click, bool enter)
        {
            targets.Add((id, area, click, enter));
            return hover.TryGetValue(id, out var h) ? h : 0;
        }

        internal void ForgetTargets() => targets.Clear();

        string TargetAt(PointF point) => targets.LastOrDefault(t => t.area.Contains(point)).id;
        PointF Logical(Point point) => new PointF(point.X / scale, point.Y / scale);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var before = TargetAt(mouse);
            mouse = Logical(e.Location);
            if (TargetAt(mouse) != before) Wake();
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            mouse = new PointF(-1, -1);
            Wake();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressed = e.Button == MouseButtons.Left ? TargetAt(Logical(e.Location)) : null;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var id = TargetAt(Logical(e.Location));
            if (id != null && id == pressed) targets.Last(t => t.id == id).click();
            pressed = null;
            Wake();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
            if (e.KeyCode == Keys.Enter) targets.FirstOrDefault(t => t.enter).click?.Invoke();
            Wake();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            Work?.Cancel();
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            const int NcHitTest = 0x84, DpiChanged = 0x2E0;
            if (m.Msg == DpiChanged)
            {
                scale = (m.WParam.ToInt64() & 0xFFFF) / 96f;
                var r = Marshal.PtrToStructure<Native.Rect>(m.LParam);
                Bounds = new Rectangle(r.Left, r.Top, (int)Math.Round(logical.Width * scale), (int)Math.Round(logical.Height * scale));
                return;
            }
            base.WndProc(ref m);
            if (m.Msg != NcHitTest || toast) return;
            // The top strip drags the window.
            long position = m.LParam.ToInt64();
            var point = Logical(PointToClient(new Point((short)(position & 0xFFFF), (short)(position >> 16 & 0xFFFF))));
            if (point.Y < TitleHeight && TargetAt(point) == null) m.Result = (IntPtr)2; // HTCAPTION
        }

        // Runs work in the background and reports on the window thread. done is not called after a cancel.
        protected void Background(Action<CancellationToken> work, Action<string> done)
        {
            Work?.Cancel();
            Start(Work = new CancellationTokenSource(), work, done);
        }

        // Like Background, but runs beside the main work instead of replacing it.
        protected void Aside(Action work, Action<string> done) => Start(new CancellationTokenSource(), _ => work(), done);

        void Start(CancellationTokenSource source, Action<CancellationToken> work, Action<string> done)
        {
            var thread = new Thread(() =>
            {
                string error = null;
                try { work(source.Token); }
                catch (Exception e) { error = Errors.Describe(e); }
                Post(() => { if (!source.IsCancellationRequested) done(error); });
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); // shortcuts are created through COM
            thread.Start();
        }

        protected void Post(Action action)
        {
            try { BeginInvoke((Action)(() => { action(); Wake(); })); }
            catch (InvalidOperationException) { } // the window is already closed
        }
    }

    static class Errors
    {
        public static string Describe(Exception e)
        {
            if (e is System.Net.WebException web) e = GoogleError.From(web);
            Log(e);
            return e is UserError ? e.Message : "Something went wrong: " + e.Message;
        }

        static void Log(Exception e)
        {
            try
            {
                Directory.CreateDirectory(App.Dir);
                File.AppendAllText(Path.Combine(App.Dir, "errors.log"), DateTime.Now.ToString("s") + " " + e + "\r\n\r\n");
            }
            catch (IOException) { }
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);

        // Windows 11 rounded corners, dark border and shadow. On Windows 10 these calls just return an error.
        public static void StyleWindow(IntPtr window)
        {
            try
            {
                int round = 2, border = 0x3c3633, dark = 1;
                DwmSetWindowAttribute(window, 20, ref dark, 4);
                DwmSetWindowAttribute(window, 33, ref round, 4);
                DwmSetWindowAttribute(window, 34, ref border, 4);
            }
            catch (DllNotFoundException) { }
        }

        public static float Scale(IntPtr window)
        {
            var test = App.Hook("OGD_SCALE");
            if (test != null) return float.Parse(test, System.Globalization.CultureInfo.InvariantCulture);
            try { return GetDpiForWindow(window) / 96f; }
            catch (Exception e) when (e is EntryPointNotFoundException || e is DllNotFoundException) { return 1; }
        }
    }
}
