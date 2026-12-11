using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ViberSwitcher
{
    static class Program
    {
        public static readonly Color Accent = Color.FromArgb(115, 96, 242);   // Viber purple

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string Arg(string key)
            {
                var i = Array.FindIndex(args, a => a.Equals(key, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }
            bool Has(string key) => args.Any(a => a.Equals(key, StringComparison.OrdinalIgnoreCase));

            // Switch from a shortcut: no window, only an error message if something goes wrong.
            var sw = Arg("--switch");
            if (sw != null)
            {
                try { Core.Switch(sw); return 0; }
                catch (Exception e)
                {
                    Core.Log("ERROR: " + e.Message);
                    MessageBox.Show(e.Message, "Viber Switcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }
            if (Has("--shortcuts")) { Core.RecreateShortcuts(); return 0; }
            var ico = Arg("--make-icon");
            if (ico != null) { WriteIco(ico); return 0; }

            // Single instance: a second launch just brings up the running window.
            using (var single = new Mutex(true, @"Local\ViberSwitcherApp", out bool created))
            {
                if (!created)
                {
                    try { using (var ev = EventWaitHandle.OpenExisting(@"Local\ViberSwitcherShow")) ev.Set(); } catch { }
                    return 0;
                }
                Settings.FixAutostartPath();
                Application.Run(new MainForm(startHidden: Has("--tray")));
            }
            return 0;
        }

        // ---------- logo: purple circle with two arrows (⇄) ----------

        public static Bitmap DrawLogo(int s)
        {
            var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var b = new SolidBrush(Accent)) g.FillEllipse(b, 0.5f, 0.5f, s - 1.5f, s - 1.5f);
                float w = Math.Max(1.6f, s / 10f);
                Arrow(g, s * 0.37f, true, s, w);
                Arrow(g, s * 0.63f, false, s, w);
            }
            return bmp;
        }

        static void Arrow(Graphics g, float y, bool right, float s, float w)
        {
            float x0 = right ? 0.24f * s : 0.76f * s, x1 = right ? 0.58f * s : 0.42f * s, tip = right ? 0.78f * s : 0.22f * s;
            float h = Math.Max(2f, 0.12f * s);
            using (var p = new Pen(Color.White, w) { StartCap = LineCap.Round }) g.DrawLine(p, x0, y, x1, y);
            g.FillPolygon(Brushes.White, new[] { new PointF(tip, y), new PointF(x1, y - h), new PointF(x1, y + h) });
        }

        public static Icon MakeIcon(int size) => Icon.FromHandle(DrawLogo(size).GetHicon());

        static void WriteIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            var pngs = sizes.Select(s =>
            {
                using (var b = DrawLogo(s)) using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
            }).ToArray();
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }

    /// <summary>Small text input dialog.</summary>
    static class Prompt
    {
        public static string Ask(IWin32Window owner, string title, string text, string value)
        {
            using (var f = new Form())
            {
                float k; using (var g = f.CreateGraphics()) k = g.DpiX / 96f;
                int S(int v) => (int)(v * k);
                f.Text = title; f.Font = SystemFonts.MessageBoxFont;
                f.FormBorderStyle = FormBorderStyle.FixedDialog; f.MaximizeBox = f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterParent; f.ShowInTaskbar = false;
                f.ClientSize = new Size(S(380), S(130));
                var lbl = new Label { Text = text, Left = S(12), Top = S(12), Width = S(356), Height = S(22) };
                var tb = new TextBox { Text = value, Left = S(12), Top = S(38), Width = S(356) };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = S(196), Top = S(84), Width = S(84), Height = S(30) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = S(284), Top = S(84), Width = S(84), Height = S(30) };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.Shown += (s, e) => { tb.Focus(); tb.SelectAll(); };
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }
    }
}
