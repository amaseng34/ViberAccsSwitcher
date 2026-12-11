using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ViberSwitcher
{
    class MainForm : Form
    {
        class Item
        {
            public string Name, Phone;
            public bool Active;
            public override string ToString() => Name;
        }

        readonly ListBox list = new ListBox();
        readonly Button btnSwitch = new Button(), btnAdd = new Button(), btnRename = new Button(), btnDelete = new Button();
        readonly CheckBox chkAuto = new CheckBox(), chkHot = new CheckBox();
        readonly Label status = new Label();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip(), itemMenu = new ContextMenuStrip();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ViberSwitcherShow");

        List<Item> items = new List<Item>();
        string signature;
        bool busy, exiting, allowVisible, trayHintShown;
        readonly float k;
        readonly Font fInitial, fPill, fName, fNameBold, fMenuBold;   // created once instead of on every paint

        int S(int v) => (int)Math.Round(v * k);
        Padding P(int l, int t, int r, int b) => new Padding(S(l), S(t), S(r), S(b));

        public MainForm(bool startHidden)
        {
            allowVisible = !startHidden;
            using (var g = CreateGraphics()) k = g.DpiX / 96f;

            Text = "Viber Switcher";
            Font = SystemFonts.MessageBoxFont;
            Icon = Program.MakeIcon(S(32));
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(480), S(590));
            MinimumSize = new Size(S(380), S(380));
            BackColor = Color.White;

            fInitial = new Font(Font.FontFamily, Font.Size * 1.25f, FontStyle.Bold);
            fPill = new Font(Font.FontFamily, Font.Size * 0.9f, FontStyle.Bold);
            fName = new Font(Font.FontFamily, Font.Size * 1.1f, FontStyle.Regular);
            fNameBold = new Font(Font.FontFamily, Font.Size * 1.1f, FontStyle.Bold);
            fMenuBold = new Font(trayMenu.Font, FontStyle.Bold);

            BuildUi();

            tray.Icon = Program.MakeIcon(SystemInformation.SmallIconSize.Width);
            tray.Text = "Viber Switcher";
            tray.ContextMenuStrip = trayMenu;
            tray.Visible = true;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };

            // folders are polled only while the window is visible; the tray menu and hotkeys refresh on demand
            timer.Tick += (s, e) => RefreshData(false);
            VisibleChanged += (s, e) => { timer.Enabled = Visible; if (Visible) RefreshData(false); };
            trayMenu.Opening += (s, e) => RefreshData(false);
        }

        // ---------- UI ----------

        void BuildUi()
        {
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = P(12, 10, 12, 8) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var header = new Label
            {
                Text = "Viber accounts", AutoSize = true, Margin = P(0, 0, 0, 0),
                Font = new Font(Font.FontFamily, Font.Size * 1.45f, FontStyle.Bold),
            };
            var sub = new Label
            {
                Text = "Double-click to switch, right-click for more",
                AutoSize = true, ForeColor = Color.Gray, Margin = P(1, 2, 0, 8),
            };

            list.Dock = DockStyle.Fill;
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = Math.Min(255, S(62));
            list.IntegralHeight = false;
            list.BorderStyle = BorderStyle.FixedSingle;
            list.Margin = P(0, 0, 0, 8);
            list.DrawItem += DrawItem;
            list.DoubleClick += (s, e) => SwitchSelected();
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) SwitchSelected();
                else if (e.KeyCode == Keys.Delete) DoDelete();
                else if (e.KeyCode == Keys.F2) DoRename();
            };
            list.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var i = list.IndexFromPoint(e.Location);
                if (i >= 0) { list.SelectedIndex = i; itemMenu.Show(list, e.Location); }
            };
            list.SelectedIndexChanged += (s, e) => UpdateButtons();

            itemMenu.Items.Add("Switch", null, (s, e) => SwitchSelected()).Font = new Font(Font, FontStyle.Bold);
            itemMenu.Items.Add("Rename…", null, (s, e) => DoRename());
            itemMenu.Items.Add("Delete…", null, (s, e) => DoDelete());
            itemMenu.Items.Add(new ToolStripSeparator());
            itemMenu.Items.Add("Create desktop shortcut", null, (s, e) => { if (Selected != null) Try(() => Core.ProfileShortcut(Selected.Name), "Shortcut created"); });
            itemMenu.Items.Add("Open profile folder", null, (s, e) => { if (Selected != null) Process.Start("explorer.exe", $"\"{Core.DirOf(Selected.Name)}\""); });

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = P(0, 0, 0, 6) };
            Btn(btnSwitch, "Switch", SwitchSelected, primary: true);
            Btn(btnAdd, "+ Add", DoAdd);
            Btn(btnRename, "Rename", DoRename);
            Btn(btnDelete, "Delete", DoDelete);
            buttons.Controls.AddRange(new Control[] { btnSwitch, btnAdd, btnRename, btnDelete });

            var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Margin = P(0, 2, 0, 4) };
            chkAuto.Text = "Start with Windows (minimized to tray)";
            chkAuto.AutoSize = true;
            chkAuto.Checked = Settings.Autostart;
            chkAuto.CheckedChanged += (s, e) => Try(() => Settings.Autostart = chkAuto.Checked, null);
            chkHot.Text = "Hotkeys Ctrl+Alt+1…9";
            chkHot.AutoSize = true;
            chkHot.Checked = Settings.Hotkeys;
            chkHot.CheckedChanged += (s, e) => { Settings.Hotkeys = chkHot.Checked; RegisterHotkeys(); list.Invalidate(); };
            options.Controls.AddRange(new Control[] { chkAuto, chkHot });

            var links = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = P(0, 0, 0, 2) };
            links.Controls.Add(Link("Refresh desktop shortcuts", () => Try(Core.RecreateShortcuts, "Shortcuts refreshed")));
            links.Controls.Add(Link("Profiles folder", () => Process.Start("explorer.exe", $"\"{Core.Root}\"")));
            links.Controls.Add(Link("Log", () => { if (System.IO.File.Exists(Core.LogFile)) Process.Start("notepad.exe", $"\"{Core.LogFile}\""); }));

            status.AutoSize = true;
            status.ForeColor = Color.DimGray;
            status.Margin = P(0, 4, 0, 0);

            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(header, 0, 0);
            table.Controls.Add(sub, 0, 1);
            table.Controls.Add(list, 0, 2);
            table.Controls.Add(buttons, 0, 3);
            table.Controls.Add(options, 0, 4);
            table.Controls.Add(links, 0, 5);
            table.Controls.Add(status, 0, 6);
            Controls.Add(table);
        }

        void Btn(Button b, string text, Action onClick, bool primary = false)
        {
            b.Text = text;
            b.AutoSize = true;
            b.Padding = P(8, 3, 8, 3);
            b.Margin = P(0, 0, 6, 0);
            b.Click += (s, e) => onClick();
            if (primary)
            {
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.BackColor = Program.Accent;
                b.ForeColor = Color.White;
                b.Font = new Font(Font, FontStyle.Bold);
            }
        }

        LinkLabel Link(string text, Action a)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, LinkColor = Program.Accent, ActiveLinkColor = Program.Accent, Margin = P(0, 0, 12, 0) };
            l.LinkClicked += (s, e) => a();
            return l;
        }

        static readonly Color[] Palette =
        {
            Color.FromArgb(115, 96, 242), Color.FromArgb(0, 150, 136), Color.FromArgb(239, 108, 0),
            Color.FromArgb(30, 136, 229), Color.FromArgb(216, 27, 96), Color.FromArgb(67, 160, 71),
            Color.FromArgb(121, 85, 72), Color.FromArgb(94, 53, 177),
        };

        static Color ColorFor(string name) => Palette[(int)((uint)name.Aggregate(17, (h, c) => h * 31 + c) % Palette.Length)];

        void DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var it = (Item)list.Items[e.Index];
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var r = e.Bounds;
            bool sel = (e.State & DrawItemState.Selected) != 0;

            using (var b = new SolidBrush(sel ? Color.FromArgb(238, 235, 254) : Color.White)) g.FillRectangle(b, r);
            if (sel) using (var b = new SolidBrush(Program.Accent)) g.FillRectangle(b, r.X, r.Y, S(3), r.Height);
            using (var p = new Pen(Color.FromArgb(235, 235, 235))) g.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);

            int pad = S(12), d = S(38);
            var circle = new Rectangle(r.X + pad, r.Y + (r.Height - d) / 2, d, d);
            using (var b = new SolidBrush(ColorFor(it.Name))) g.FillEllipse(b, circle);
            TextRenderer.DrawText(g, it.Name.Substring(0, 1).ToUpper(), fInitial, circle, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // right side: "active" badge and hotkey hint
            int right = r.Right - pad;
            if (it.Active)
            {
                {
                    var f = fPill;
                    var sz = TextRenderer.MeasureText("active", f);
                    var pill = new Rectangle(right - sz.Width - S(8), r.Y + S(10), sz.Width + S(8), sz.Height + S(2));
                    using (var path = Rounded(pill, pill.Height / 2))
                    using (var b = new SolidBrush(Color.FromArgb(46, 160, 67))) g.FillPath(b, path);
                    TextRenderer.DrawText(g, "active", f, pill, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
            if (chkHot.Checked && e.Index < 9)
            {
                var hk = $"Ctrl+Alt+{e.Index + 1}";
                var sz = TextRenderer.MeasureText(hk, Font);
                TextRenderer.DrawText(g, hk, Font, new Point(right - sz.Width, r.Bottom - sz.Height - S(9)), Color.DarkGray);
            }

            int x = circle.Right + pad;
            TextRenderer.DrawText(g, it.Name, it.Active ? fNameBold : fName, new Rectangle(x, r.Y + S(10), right - x - S(80), S(24)), Color.Black,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, it.Phone == "" ? "not signed in" : it.Phone, Font, new Point(x, r.Y + S(34)),
                it.Phone == "" ? Color.IndianRed : Color.Gray);
        }

        static GraphicsPath Rounded(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int dd = rad * 2;
            p.AddArc(r.X, r.Y, dd, dd, 180, 90);
            p.AddArc(r.Right - dd, r.Y, dd, dd, 270, 90);
            p.AddArc(r.Right - dd, r.Bottom - dd, dd, dd, 0, 90);
            p.AddArc(r.X, r.Bottom - dd, dd, dd, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---------- data ----------

        Item Selected => list.SelectedItem as Item;

        void RefreshData(bool force)
        {
            if (busy && !force) return;
            var active = Core.GetActive();
            var fresh = Core.GetProfiles().Select(n => new Item { Name = n, Active = n == active, Phone = Core.PhoneOf(n) }).ToList();
            var sig = string.Join("|", fresh.Select(i => $"{i.Name}/{i.Phone}/{i.Active}"));
            if (!force && sig == signature) return;
            signature = sig;

            var keep = Selected?.Name ?? active;
            items = fresh;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var i in items) list.Items.Add(i);
            var idx = items.FindIndex(i => i.Name == keep);
            list.SelectedIndex = idx >= 0 ? idx : (items.Count > 0 ? 0 : -1);
            list.EndUpdate();

            var t = active == "" ? "Viber Switcher" : $"Viber Switcher — {active}";
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
            if (!busy) status.Text = items.Count == 0 ? "No profiles yet — click \"Add\"." : $"Active account: {active}";
            BuildTrayMenu();
            RegisterHotkeys();
            UpdateButtons();
        }

        void BuildTrayMenu()
        {
            trayMenu.Items.Clear();
            var head = new ToolStripMenuItem("Switch to:") { Enabled = false };
            trayMenu.Items.Add(head);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var mi = new ToolStripMenuItem(it.Name) { Checked = it.Active };
                if (chkHot.Checked && i < 9) mi.ShortcutKeyDisplayString = $"Ctrl+Alt+{i + 1}";
                if (it.Active) mi.Font = fMenuBold;
                mi.Click += (s, e) => DoSwitch(it.Name);
                trayMenu.Items.Add(mi);
            }
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Open window", null, (s, e) => ShowFromTray());
            trayMenu.Items.Add("Add account…", null, (s, e) => { ShowFromTray(); DoAdd(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Exit", null, (s, e) => { exiting = true; Close(); });
        }

        void UpdateButtons()
        {
            bool has = Selected != null;
            btnSwitch.Enabled = has && !busy;
            btnRename.Enabled = has && !busy;
            btnDelete.Enabled = has && !busy && !Selected.Active;
            btnAdd.Enabled = !busy;
            list.Enabled = !busy;
            btnSwitch.Text = has && Selected.Active ? "Open Viber" : "Switch";
        }

        // ---------- actions ----------

        void SwitchSelected() { if (Selected != null) DoSwitch(Selected.Name); }

        void DoSwitch(string name)
        {
            var already = name == Core.GetActive();
            RunOp(already ? "Opening Viber…" : $"Switching to \"{name}\"…", () => Core.Switch(name),
                  already ? null : $"Switched to \"{name}\"");
        }

        void DoAdd()
        {
            if (busy || !AskInitIfNeeded()) return;
            var name = Prompt.Ask(this, "New account", "Profile name (e.g. your shop or business name):", "");
            if (string.IsNullOrEmpty(name)) return;
            try
            {
                Core.Validate(name);
                if (Core.GetProfiles().Contains(name, StringComparer.OrdinalIgnoreCase)) throw new Exception($"Profile \"{name}\" already exists.");
            }
            catch (Exception ex) { Error(ex.Message); return; }

            if (MessageBox.Show(this,
                    "Viber will be closed and reopened with no account.\n\n" +
                    $"Then scan the QR code with the phone that has the number for \"{name}\".\n" +
                    "The current account is kept, and you can switch back to it at any time.",
                    "New account", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;

            RunOp("Preparing new profile…", () => Core.AddNew(name), $"Profile \"{name}\" created — scan the QR code in Viber", () =>
            {
                try { Core.ProfileShortcut(name); } catch { }
            });
        }

        /// <summary>First run with Viber already signed in: name the current account. Returns false if the user cancels.</summary>
        bool AskInitIfNeeded()
        {
            if (!Core.NeedsInit) return true;
            var phone = Core.LivePhone;
            var name = Prompt.Ask(this, "Current account",
                phone == "" ? "Name for the account already signed in to Viber:" : $"Name for the signed-in account {phone}:", "");
            if (string.IsNullOrEmpty(name)) return false;
            try { Core.InitCurrent(name); }
            catch (Exception ex) { Error(ex.Message); return false; }
            try { Core.ProfileShortcut(name); } catch { }
            RefreshData(true);
            return true;
        }

        void DoRename()
        {
            var it = Selected;
            if (it == null || busy) return;
            var name = Prompt.Ask(this, "Rename", $"New name for \"{it.Name}\":", it.Name);
            if (string.IsNullOrEmpty(name) || name == it.Name) return;
            if (it.Active && MessageBox.Show(this, "This is the active profile: Viber will be restarted for a couple of seconds.", "Rename",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            Cursor = Cursors.WaitCursor;
            Try(() =>
            {
                Core.Rename(it.Name, name);
                if (Core.RemoveShortcut(it.Name)) Core.ProfileShortcut(name);
            }, $"Renamed: \"{it.Name}\" -> \"{name}\"");
            Cursor = Cursors.Default;
            RefreshData(true);
        }

        void DoDelete()
        {
            var it = Selected;
            if (it == null || busy) return;
            if (it.Active) { Error("The active profile cannot be deleted. Switch to another account first."); return; }
            if (MessageBox.Show(this,
                    $"Delete profile \"{it.Name}\"?\n\nIts folder with chat history will be moved to the Recycle Bin. " +
                    "This PC will stay in the phone's list of linked devices — you can unlink it there manually.",
                    "Delete profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Cursor = Cursors.WaitCursor;
            Try(() => { Core.Delete(it.Name); Core.RemoveShortcut(it.Name); }, $"Profile \"{it.Name}\" deleted");
            Cursor = Cursors.Default;
            RefreshData(true);
        }

        async void RunOp(string progress, Action op, string done, Action after = null)
        {
            if (busy) return;
            busy = true;
            status.Text = progress;
            UpdateButtons();
            Cursor = Cursors.AppStarting;
            try
            {
                await Task.Run(op);
                if (done != null)
                {
                    status.Text = done;
                    if (!Visible) tray.ShowBalloonTip(2500, "Viber Switcher", done, ToolTipIcon.Info);
                }
                after?.Invoke();
            }
            catch (Exception ex)
            {
                Core.Log("ERROR: " + ex.Message);
                status.Text = "Error: " + ex.Message;
                if (Visible) Error(ex.Message);
                else tray.ShowBalloonTip(5000, "Viber Switcher — error", ex.Message, ToolTipIcon.Error);
            }
            finally
            {
                busy = false;
                Cursor = Cursors.Default;
                RefreshData(true);
                if (done != null && !status.Text.StartsWith("Error")) status.Text = done;
            }
        }

        void Try(Action a, string ok)
        {
            try { a(); if (ok != null) status.Text = ok; }
            catch (Exception ex) { Core.Log("ERROR: " + ex.Message); Error(ex.Message); }
        }

        void Error(string msg) => MessageBox.Show(this, msg, "Viber Switcher", MessageBoxButtons.OK, MessageBoxIcon.Error);

        // ---------- hotkeys ----------

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        const int WM_HOTKEY = 0x0312;
        const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;

        void RegisterHotkeys()
        {
            if (!IsHandleCreated) return;
            for (int i = 0; i < 9; i++) UnregisterHotKey(Handle, i);
            if (!chkHot.Checked) return;
            for (int i = 0; i < Math.Min(9, items.Count); i++)
                RegisterHotKey(Handle, i, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)('1' + i));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                RefreshData(false);
                int id = m.WParam.ToInt32();
                if (id >= 0 && id < items.Count) DoSwitch(items[id].Name);
                return;
            }
            base.WndProc(ref m);
        }

        // ---------- window / tray ----------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RefreshData(true);
            // a second launch of the exe signals "show yourself"
            new Thread(() =>
            {
                while (showEvent.WaitOne())
                    try { BeginInvoke(new Action(ShowFromTray)); } catch { return; }
            }) { IsBackground = true }.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RefreshData(true);   // the list creates its handle after the form — refresh selection and buttons
            if (Core.NeedsInit) BeginInvoke(new Action(() => AskInitIfNeeded()));
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!allowVisible)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        public void ShowFromTray()
        {
            allowVisible = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!trayHintShown)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(3000, "Viber Switcher", "Still running in the tray. Use the tray icon menu to exit.", ToolTipIcon.Info);
                }
                return;
            }
            tray.Visible = false;
            base.OnFormClosing(e);
        }
    }
}
