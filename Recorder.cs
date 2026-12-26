// 鲸语 桌面版 —— 悬浮球 + 录音 / 录屏
//
// 安全边界（用户明确要求，不可违反）：
//   · 不写注册表、不装服务、不改系统目录、不碰任何系统应用
//   · 只读：屏幕画面、麦克风（Windows 隐私设置已允许）
//   · 只写：输出根目录（config.ini 的 root=，默认 %USERPROFILE%\Videos\鲸语）与程序自身目录
//   · 录音走 WASAPI；录屏走便携版 ffmpeg（程序目录下 ffmpeg\bin\ffmpeg.exe，不进 PATH）
//
// 编译：csc /target:winexe /win32icon:app.ico /out:JingYu.exe /r:System.Windows.Forms.dll
//           /r:System.Drawing.dll Recorder.cs WasapiRecorder.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DshRecorder
{
    static class Program
    {
        static readonly string LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "_recorder.log");

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        internal static void Log(string msg)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine); }
            catch { }
        }

        [STAThread]
        static void Main()
        {
            SetProcessDPIAware();
            Log("enter");
            try
            {
                bool created;
                using (var mutex = new Mutex(true, "DshRecorder-SingleInstance", out created))
                {
                    if (!created)
                    {
                        Log("already running");
                        MessageBox.Show("鲸语 已经在运行了。", "鲸语",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Log("creating form");
                    var form = new BallForm();
                    Log("form created, running");
                    Application.Run(form);
                    Log("exited");
                }
            }
            catch (Exception ex)
            {
                Log("FATAL: " + ex);
                MessageBox.Show("启动失败：" + ex.Message, "鲸语");
            }
        }
    }

    /// <summary>深色菜单渲染：深底、浅字、蓝色选中条、细分割线。</summary>
    /// <summary>
    /// 自绘弹出菜单：无边框 Form + 圆角 + 系统投影 + 渐变背景 + 悬停高亮。
    /// 为什么不用 ContextMenuStrip：它由系统绘制，圆角/投影/渐变都做不了，
    /// 视觉上永远像 Win95 菜单。自绘 Form 才能做出「卡片」的立体感。
    /// </summary>
    class PopupMenu : Form
    {
        public class Item
        {
            public string Text = "";
            public Action OnClick;
            public bool IsSeparator;
            public bool Danger;
            public bool Accent;
            public bool Checked;
            public bool HasSub;
            public bool KeepOpen;   // 点击后不关闭菜单（切换类项）

            public static Item Separator() { return new Item { IsSeparator = true }; }
        }

        const int ITEM_H = 36;
        const int SEP_H = 9;
        const int PAD_Y = 8;
        const int PAD_X = 8;

        readonly List<Item> _items;
        int _hover = -1;

        public PopupMenu(List<Item> items, int width)
        {
            _items = items;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(18, 26, 38);
            Font = new Font("Microsoft YaHei UI", 10f);

            int h = PAD_Y * 2;
            foreach (var it in _items) h += it.IsSeparator ? SEP_H : ITEM_H;
            ClientSize = new Size(width, h);
            ApplyRoundedRegion();
        }

        void ApplyRoundedRegion()
        {
            var path = new GraphicsPath();
            int d = 18;
            int w = Width, h = Height;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(w - d - 1, 0, d, d, 270, 90);
            path.AddArc(w - d - 1, h - d - 1, d, d, 0, 90);
            path.AddArc(0, h - d - 1, d, d, 90, 90);
            path.CloseAllFigures();
            Region = new Region(path);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW -> 系统投影（立体的关键）
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var full = new Rectangle(0, 0, Width, Height);

            // 卡片背景：竖向渐变
            using (var br = new LinearGradientBrush(full,
                Color.FromArgb(44, 60, 84),
                Color.FromArgb(12, 18, 28),
                LinearGradientMode.Vertical))
            {
                g.FillRectangle(br, full);
            }

            // 顶部高光 + 底部压边
            using (var p = new Pen(Color.FromArgb(96, 156, 214)))
                g.DrawLine(p, 12, 1, Width - 13, 1);
            using (var p = new Pen(Color.FromArgb(6, 10, 16)))
                g.DrawLine(p, 12, Height - 2, Width - 13, Height - 2);

            // 描边
            using (var p = new Pen(Color.FromArgb(104, 158, 208)))
            {
                var path = new GraphicsPath();
                int d = 18;
                path.AddArc(1, 1, d, d, 180, 90);
                path.AddArc(Width - d - 2, 1, d, d, 270, 90);
                path.AddArc(Width - d - 2, Height - d - 2, d, d, 0, 90);
                path.AddArc(1, Height - d - 2, d, d, 90, 90);
                path.CloseAllFigures();
                g.DrawPath(p, path);
            }

            int y = PAD_Y;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.IsSeparator)
                {
                    using (var p = new Pen(Color.FromArgb(56, 78, 102)))
                        g.DrawLine(p, PAD_X + 8, y + 4, Width - PAD_X - 8, y + 4);
                    using (var p = new Pen(Color.FromArgb(10, 15, 22)))
                        g.DrawLine(p, PAD_X + 8, y + 5, Width - PAD_X - 8, y + 5);
                    y += SEP_H;
                    continue;
                }

                var r = new Rectangle(PAD_X, y, Width - PAD_X * 2, ITEM_H - 4);
                if (i == _hover)
                {
                    using (var path = RoundRect(r, 8))
                    using (var br = new LinearGradientBrush(r,
                        Color.FromArgb(70, 132, 190),
                        Color.FromArgb(28, 66, 108),
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(br, path);
                    }
                    using (var p = new Pen(Color.FromArgb(120, 190, 245)))
                        g.DrawPath(p, RoundRect(r, 8));

                    // 选中时左侧亮条
                    using (var b = new SolidBrush(Color.FromArgb(120, 210, 255)))
                        g.FillRectangle(b, r.Left + 3, r.Top + 6, 2, r.Height - 12);
                }

                Color fg = it.Danger
                    ? Color.FromArgb(255, 150, 150)
                    : it.Accent ? Color.FromArgb(140, 230, 200) : Color.FromArgb(230, 238, 248);

                // 勾选标记
                if (it.Checked)
                {
                    using (var b = new SolidBrush(Color.FromArgb(120, 210, 255)))
                        g.FillEllipse(b, r.Left + 5, r.Top + r.Height / 2 - 3, 6, 6);
                }

                // 右箭头（有子菜单）
                if (it.HasSub)
                {
                    using (var b = new SolidBrush(Color.FromArgb(150, 180, 210)))
                    {
                        float ax = r.Right - 14, ay = r.Top + r.Height / 2f;
                        var arrow = new PointF[]
                        {
                            new PointF(ax, ay - 5),
                            new PointF(ax + 6, ay),
                            new PointF(ax, ay + 5),
                        };
                        g.FillPolygon(b, arrow);
                    }
                }

                using (var b = new SolidBrush(fg))
                {
                    var sf = new StringFormat
                    {
                        LineAlignment = StringAlignment.Center,
                        FormatFlags = StringFormatFlags.NoWrap,
                    };
                    g.DrawString(it.Text, Font, b,
                        new RectangleF(r.Left + 18, r.Top, r.Width - 38, r.Height), sf);
                }
                y += ITEM_H;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.Y);
            if (idx != _hover) { _hover = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != -1) { _hover = -1; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int idx = HitTest(e.Y);
            if (idx < 0 || idx >= _items.Count || _items[idx].IsSeparator) return;
            var it = _items[idx];
            var act = it.OnClick;
            if (it.KeepOpen)
            {
                if (act != null) act();
                Invalidate();   // 切换项文字在 act 里已更新，重绘菜单
                return;
            }
            Close();
            if (act != null) act();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // 延迟关闭：点击菜单项时鼠标还在菜单上，不能误关
            var t = new System.Windows.Forms.Timer { Interval = 200 };
            t.Tick += (s, ev) =>
            {
                t.Stop();
                if (!Bounds.Contains(Cursor.Position)) Close();
            };
            t.Start();
        }

        int HitTest(int y)
        {
            int yy = PAD_Y;
            for (int i = 0; i < _items.Count; i++)
            {
                int h = _items[i].IsSeparator ? SEP_H : ITEM_H;
                if (y >= yy && y < yy + h) return _items[i].IsSeparator ? -1 : i;
                yy += h;
            }
            return -1;
        }

        static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseAllFigures();
            return path;
        }
    }

    /// <summary>区域截图选择器：全屏半透明遮罩 + 拖框，松手后截取并触发事件。</summary>
    class RegionSelector : Form
    {
        Point _start, _current;
        bool _dragging;
        readonly bool _captureImage;

        public class SelectedEventArgs : EventArgs
        {
            public Bitmap Bitmap;
            public Rectangle Rect;
        }

        public event EventHandler<SelectedEventArgs> RegionSelected;

        public RegionSelector(bool captureImage)
        {
            _captureImage = captureImage;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;
            BackColor = Color.Black;
            Opacity = 0.35;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            KeyPreview = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _start = e.Location;
            _current = _start;
            _dragging = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;
            _current = e.Location;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;

            var r = MakeRect(_start, _current);
            if (r.Width < 5 || r.Height < 5)
            {
                Close();
                return;
            }

            var bounds = Bounds;

            if (!_captureImage)
            {
                Close();
                if (RegionSelected != null)
                    RegionSelected(this, new SelectedEventArgs { Rect = r });
                return;
            }

            // 先隐藏遮罩，等它彻底消失再截图（否则截到的是遮罩）
            Hide();
            Application.DoEvents();
            System.Threading.Thread.Sleep(250);
            Application.DoEvents();

            Bitmap shot = null;
            try
            {
                shot = new Bitmap(r.Width, r.Height);
                using (var g = Graphics.FromImage(shot))
                {
                    g.CopyFromScreen(bounds.Left + r.X, bounds.Top + r.Y, 0, 0, r.Size);
                }
            }
            catch { }

            Close();

            if (shot != null && RegionSelected != null)
            {
                RegionSelected(this, new SelectedEventArgs { Bitmap = shot, Rect = r });
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!_dragging) return;
            var r = MakeRect(_start, _current);
            using (var pen = new Pen(Color.FromArgb(120, 210, 255), 2f))
                e.Graphics.DrawRectangle(pen, r);
            using (var pen = new Pen(Color.White, 1f))
                e.Graphics.DrawRectangle(pen, r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2);

            string label = r.Width + " x " + r.Height;
            using (var font = new Font("Microsoft YaHei UI", 10f))
            using (var brush = new SolidBrush(Color.White))
            using (var bg = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
            {
                var sz = e.Graphics.MeasureString(label, font);
                var pos = new PointF(r.X, Math.Max(0, r.Y - sz.Height - 4));
                e.Graphics.FillRectangle(bg, pos.X, pos.Y, sz.Width, sz.Height);
                e.Graphics.DrawString(label, font, brush, pos);
            }
        }

        static Rectangle MakeRect(Point a, Point b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            int w = Math.Abs(a.X - b.X);
            int h = Math.Abs(a.Y - b.Y);
            return new Rectangle(x, y, w, h);
        }
    }

    class BallForm : Form
    {
        // 输出根目录：读程序目录 config.ini 的 root=，没有就用系统"视频"文件夹\鲸语
        static string OutputRoot = LoadOutputRoot();
        static string AUDIO_DIR { get { return Path.Combine(OutputRoot, "音频"); } }
        static string VIDEO_DIR { get { return Path.Combine(OutputRoot, "视频"); } }
        static string SHOT_DIR { get { return Path.Combine(OutputRoot, "截图"); } }

        static string LoadOutputRoot()
        {
            try
            {
                string cfg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini");
                if (File.Exists(cfg))
                {
                    foreach (var line in File.ReadAllLines(cfg, System.Text.Encoding.UTF8))
                    {
                        var s = line.Trim();
                        if (s.StartsWith("root=", StringComparison.OrdinalIgnoreCase))
                        {
                            var v = s.Substring(5).Trim().Trim('"');
                            if (v.Length > 0) return v;
                        }
                    }
                }
            }
            catch { }

            // 默认：当前用户的"视频"文件夹\鲸语（任何 Windows 都有）
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            return Path.Combine(videos, "鲸语");
        }

        static readonly string ExeDir = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string Ffmpeg = Path.Combine(ExeDir, "ffmpeg", "bin", "ffmpeg.exe");
        static readonly string PosFile = Path.Combine(ExeDir, "position.txt");
        static readonly string MicFile = Path.Combine(ExeDir, "mic.txt");
        static readonly string DeepFilterExe = Path.Combine(ExeDir, "bin", "deep-filter.exe");
        static readonly string VoiceRefFile = Path.Combine(ExeDir, "models", "my_voice.wav");
        static readonly string PyExe = Path.Combine(ExeDir, "pyenv", "Scripts", "python.exe");
        static readonly string VoiceScript = Path.Combine(ExeDir, "voiceprint_filter.py");

        readonly Color C_IDLE = Color.FromArgb(16, 20, 26);
        readonly Color C_AUDIO = Color.FromArgb(190, 40, 60);
        readonly Color C_VIDEO = Color.FromArgb(30, 110, 190);

        enum Mode { Idle, Audio, Video }

        Mode mode = Mode.Idle;
        Process proc;
        WasapiRecorder mic;
        WasapiRecorder pcAudio;
        string micName = "";
        int micIndex = -1;
        bool recordMic = true;              // 录屏是否录麦克风（静音视频开关，构造函数里读盘）
        int recordSource = 0;               // 录屏声音来源：0=麦克风 1=电脑声 2=麦克风+电脑声
        string _tmpLoop = "";
        PopupMenu _popup;
        bool _suppressMenu;
        bool _docked;
        Image _girlImg;
        const int BALL_W = 88;
        const int BALL_H = 101;
        Image _sideImg;
        Image _leftImg, _rightImg, _topImg, _bottomImg;
        string _side = "";
        bool _expanded = false;             // 贴边时鼠标悬停展开成正常浮窗
        Point _dockPos;
        Point _showPos;
        System.Windows.Forms.Timer devPoll;
        string _lastDeviceSig = "";
        string lastFile = "";
        int tick;
        System.Windows.Forms.Timer pulse;
        System.Windows.Forms.Timer clickTimer;

        Point dragOffset;
        Point dragStartScreen;
        System.Windows.Forms.Timer _hoverTimer;
        System.Windows.Forms.Timer _intervalShot;
        bool _hotkeysOk;
        NotifyIcon _tray;

        // 热键
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        const int WM_HOTKEY = 0x0312;
        const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4;
        bool dragging;
        bool moved;

        

        public BallForm()
        {
            recordMic = LoadRecordMic();
            recordSource = LoadRecordSource();
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(76, 76);
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = C_IDLE;
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;

            // 有 2D 小鲸鱼娘图片就用图片（透明背景），否则画鲸鱼
            string imgPath = Path.Combine(ExeDir, "models", "whale_girl.png");
            try
            {
                if (File.Exists(imgPath))
                {
                    // 用流读取再复制，避免锁住文件（方便随时替换图片）
                    using (var fs = new FileStream(imgPath, FileMode.Open, FileAccess.Read))
                    using (var ms = new MemoryStream())
                    {
                        fs.CopyTo(ms);
                        ms.Position = 0;
                        _girlImg = Image.FromStream(ms);
                    }
                    Size = new Size(BALL_W, BALL_H);
                    BackColor = Color.Black;

                    _sideImg = LoadImg(Path.Combine(ExeDir, "models", "whale_girl_side.png"));
                    _leftImg = LoadImg(Path.Combine(ExeDir, "models", "whale_girl_left.png")) ?? _sideImg;
                    _rightImg = LoadImg(Path.Combine(ExeDir, "models", "whale_girl_right.png")) ?? _sideImg;
                    _topImg = LoadImg(Path.Combine(ExeDir, "models", "whale_girl_top.png")) ?? _sideImg;
                    _bottomImg = LoadImg(Path.Combine(ExeDir, "models", "whale_girl_bottom.png")) ?? _sideImg;
                }
            }
            catch { _girlImg = null; }

            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 40, wa.Bottom - Height - 120);

            Cursor = Cursors.SizeAll;

            MouseDown += OnDown;
            MouseMove += OnMove;
            MouseUp += OnUp;

            pulse = new System.Windows.Forms.Timer { Interval = 550 };
            pulse.Tick += (s, e) =>
            {
                if (mode == Mode.Idle) return;
                tick++;
                UpdateLayeredImage();
            };
            pulse.Start();

            // 贴边展开/收起的防抖：鼠标离开 300ms 后才真的收起
            _hoverTimer = new System.Windows.Forms.Timer { Interval = 300 };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                if (_docked && !dragging && !Bounds.Contains(Cursor.Position))
                {
                    _expanded = false;
                    if (HasSideImages) ClientSize = SideSize();
                    Location = _dockPos;
                    UpdateLayeredImage();
                }
            };

            // 每 3 秒看一眼录音设备：插入耳机麦自动切过去，拔掉自动回默认
            devPoll = new System.Windows.Forms.Timer { Interval = 3000 };
            devPoll.Tick += (s, e) => PollAudioDevices();
            devPoll.Start();

            // 托盘图标：右键菜单（左键单击弹菜单）
            try
            {
                Icon trayIcon = null;
                try
                {
                    string trayPath = Path.Combine(ExeDir, "tray.ico");
                    string appPath = Path.Combine(ExeDir, "app.ico");
                    if (File.Exists(trayPath)) trayIcon = new Icon(trayPath);
                    else if (File.Exists(appPath)) trayIcon = new Icon(appPath);
                }
                catch { }
                if (trayIcon == null) trayIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
                _tray = new NotifyIcon
                {
                    Icon = trayIcon,
                    Text = "鲸语",
                    Visible = true,
                };
                _tray.MouseClick += (s, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        ShowMenu();
                    }
                    else if (e.Button == MouseButtons.Right)
                    {
                        ShowMenu();
                    }
                };
            }
            catch { _tray = null; }

            // 单击延迟 250ms 再弹菜单，避免双击时先弹出菜单
            clickTimer = new System.Windows.Forms.Timer { Interval = 250 };
            clickTimer.Tick += (s, e) =>
            {
                clickTimer.Stop();
                Program.Log("click timer fired -> ShowMenu");
                ShowMenu();
            };

            LoadMic();
            RoundCorners();
            UpdateVisual();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 强制成正方形（DPI/字体缩放会把窗口拉宽），再重新贴右下角
            ClientSize = _girlImg != null ? new Size(BALL_W, BALL_H) : new Size(76, 76);
            RoundCorners();
            var wa = Screen.PrimaryScreen.WorkingArea;
            var saved = LoadPos();
            if (saved != Point.Empty) Location = saved;
            else Location = new Point(wa.Right - Width - 40, wa.Bottom - Height - 120);
            Program.Log("shown bounds=" + Bounds + " saved=" + saved + " visible=" + Visible);
            UpdateLayeredImage();

            // 全局快捷键：Ctrl+Alt+S 区域截图 / R 录屏 / A 录音 / T 全屏截图
            _hotkeysOk = RegisterHotKey(Handle, 1, MOD_CONTROL | MOD_ALT, (uint)Keys.S)
                      && RegisterHotKey(Handle, 2, MOD_CONTROL | MOD_ALT, (uint)Keys.R)
                      && RegisterHotKey(Handle, 3, MOD_CONTROL | MOD_ALT, (uint)Keys.A)
                      && RegisterHotKey(Handle, 4, MOD_CONTROL | MOD_ALT, (uint)Keys.T)
                      && RegisterHotKey(Handle, 5, MOD_CONTROL | MOD_ALT, (uint)Keys.V);   // 区域录屏
            Program.Log("hotkeys registered: " + _hotkeysOk);

            if (Environment.GetEnvironmentVariable("DSHR_TEST_SHOT") == "1")
            {
                var ts = new System.Windows.Forms.Timer { Interval = 2500 };
                ts.Tick += (s, ev) =>
                {
                    ts.Stop();
                    CaptureScreen();
                    Program.Log("AUTO TEST: screenshot done, file=" + lastFile + " exists=" + File.Exists(lastFile));
                };
                ts.Start();
            }

            if (Environment.GetEnvironmentVariable("DSHR_TEST_VIDEO") == "1")
            {
                Program.Log("AUTO TEST: start video in 1s");
                var t1 = new System.Windows.Forms.Timer { Interval = 1000 };
                t1.Tick += (s, ev) =>
                {
                    t1.Stop();
                    StartVideo();
                    Program.Log("AUTO TEST: video started, mode=" + mode);
                    var t2 = new System.Windows.Forms.Timer { Interval = 6000 };
                    t2.Tick += (s2, ev2) =>
                    {
                        t2.Stop();
                        Program.Log("AUTO TEST: stopping");
                        StopRecord();
                        Program.Log("AUTO TEST: stopped, final=" + lastFile + " exists=" + File.Exists(lastFile));
                    };
                    t2.Start();
                };
                t1.Start();
            }
        }

        void RoundCorners()
        {
            if (_girlImg != null)
            {
                // 透明区域不占窗口：Region 由 UpdateLayeredImage 按人物 alpha 轮廓设置
                return;
            }
            var path = new GraphicsPath();
            path.AddEllipse(0, 0, ClientSize.Width, ClientSize.Height);
            Region = new Region(path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 呼吸感：轻微缩放，让它是「活的」
            if (_girlImg != null)
            {
                UpdateLayeredImage();
                return;
            }

            float breathe = 1f + (float)(Math.Sin(tick * 0.09) * 0.022);
            float cx = Width / 2f, cy = Height / 2f;
            float s = Math.Min(Width, Height) * 0.92f * breathe;

            DrawWhale(g, cx, cy, s);

            // 录音/录屏状态：外圈闪烁 + 右上角状态点
            if (mode != Mode.Idle)
            {
                bool on = (tick / 4) % 2 == 0;
                Color ring = mode == Mode.Audio
                    ? Color.FromArgb(255, 90, 110)
                    : Color.FromArgb(90, 180, 255);
                using (var pen = new Pen(on ? ring : Color.FromArgb(110, ring), 3f))
                    g.DrawEllipse(pen, 2f, 2f, Width - 5f, Height - 5f);

                using (var b = new SolidBrush(on ? ring : Color.FromArgb(120, ring)))
                    g.FillEllipse(b, Width - 21f, 9f, 11f, 11f);
            }
        }

        /// <summary>
        /// 圆胖小鲸鱼（伪 3D：线性渐变 + 顶部高光 + 肚皮 + 贴地投影）。
        /// 76px 的尺寸上真 3D（DirectX/OpenGL）不值得，GDI+ 渐变已够立体；
        /// 以后要换真 3D 只改这一个方法，别动别处。
        /// </summary>
        static void DrawWhale(Graphics g, float cx, float cy, float s)
        {
            // 侧面游动的鲸鱼：流线身体 + 背鳍 + 尾鳍 + 眼睛
            float w = s * 0.92f, h = s * 0.50f;

            // 投影
            using (var sh = new SolidBrush(Color.FromArgb(55, 0, 0, 0)))
                g.FillEllipse(sh, cx - w * 0.42f, cy + h * 0.58f, w * 0.84f, h * 0.18f);

            // 尾鳍
            using (var b = new SolidBrush(Color.FromArgb(10, 68, 130)))
            {
                g.FillPolygon(b, new[]
                {
                    new PointF(cx + w * 0.38f, cy + h * 0.05f),
                    new PointF(cx + w * 0.60f, cy - h * 0.40f),
                    new PointF(cx + w * 0.50f, cy + h * 0.14f),
                });
                g.FillPolygon(b, new[]
                {
                    new PointF(cx + w * 0.38f, cy + h * 0.05f),
                    new PointF(cx + w * 0.56f, cy + h * 0.46f),
                    new PointF(cx + w * 0.48f, cy + h * 0.12f),
                });
            }

            // 背鳍
            using (var b = new SolidBrush(Color.FromArgb(24, 96, 158)))
                g.FillPolygon(b, new[]
                {
                    new PointF(cx - w * 0.08f, cy - h * 0.42f),
                    new PointF(cx + w * 0.04f, cy - h * 0.66f),
                    new PointF(cx + w * 0.14f, cy - h * 0.40f),
                });

            // 身体（径向渐变，立体）
            var rect = new RectangleF(cx - w / 2f, cy - h / 2f, w, h);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(rect);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterColor = Color.FromArgb(150, 228, 255);
                    pgb.SurroundColors = new[] { Color.FromArgb(10, 68, 130) };
                    pgb.FocusScales = new PointF(0.10f, 0.10f);
                    g.FillPath(pgb, path);
                }
            }

            // 肚皮
            using (var b = new SolidBrush(Color.FromArgb(255, 255, 255)))
                g.FillEllipse(b, cx - w * 0.36f, cy + h * 0.16f, w * 0.70f, h * 0.30f);

            // 高光
            using (var b = new SolidBrush(Color.FromArgb(160, 255, 255, 255)))
                g.FillEllipse(b, cx - w * 0.30f, cy - h * 0.32f, w * 0.34f, h * 0.16f);

            // 眼睛
            using (var white = new SolidBrush(Color.White))
            using (var dark = new SolidBrush(Color.FromArgb(18, 42, 62)))
            using (var spark = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
            {
                float ex = cx - w * 0.34f, ey = cy - h * 0.18f;
                float ew = w * 0.16f, eh = h * 0.30f;
                g.FillEllipse(white, ex, ey, ew, eh);
                g.FillEllipse(dark, ex + ew * 0.22f, ey + eh * 0.24f, ew * 0.56f, eh * 0.52f);
                g.FillEllipse(spark, ex + ew * 0.34f, ey + eh * 0.32f, ew * 0.16f, eh * 0.16f);
            }

            // 嘴
            using (var pen = new Pen(Color.FromArgb(210, 18, 42, 62), s * 0.016f))
                g.DrawArc(pen, cx - w * 0.46f, cy + h * 0.06f, w * 0.28f, h * 0.26f, 25f, 130f);

            // 胸鳍
            using (var b = new SolidBrush(Color.FromArgb(140, 24, 96, 158)))
                g.FillPolygon(b, new[]
                {
                    new PointF(cx - w * 0.20f, cy + h * 0.24f),
                    new PointF(cx - w * 0.10f, cy + h * 0.44f),
                    new PointF(cx - w * 0.02f, cy + h * 0.22f),
                });
        }

        // ---- 逐像素透明（Layered Window）----
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct POINT { public int X, Y; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct SIZE { public int cx, cy; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
            ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc,
            int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr hObject);

        int ExStyle
        {
            get { return GetWindowLong(Handle, -20); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        Image CurrentImage
        {
            get
            {
                if (!_docked || _expanded) return _girlImg;
                if (_side == "left" && _leftImg != null) return _leftImg;
                if (_side == "right" && _rightImg != null) return _rightImg;
                if (_side == "top" && _topImg != null) return _topImg;
                if (_side == "bottom" && _bottomImg != null) return _bottomImg;
                return _sideImg ?? _girlImg;
            }
        }

        static Image LoadImg(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
                using (var ms = new MemoryStream())
                {
                    fs.CopyTo(ms);
                    ms.Position = 0;
                    return Image.FromStream(ms);
                }
            }
            catch { return null; }
        }

        bool HasSideImages
        {
            get { return _sideImg != null || _leftImg != null || _rightImg != null || _topImg != null || _bottomImg != null; }
        }

        Size SideSize()
        {
            return new Size(BALL_W, BALL_H);
        }

        void UpdateLayeredImage()
        {
            if (CurrentImage == null) return;
            Program.Log("layered: hwnd=" + Handle + " exstyle=0x" + ExStyle.ToString("X"));
            try
            {
                using (var bmp = new Bitmap(Width, Height,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(CurrentImage, new Rectangle(0, 0, Width, Height));

                        // 录音时画电平条
                        if (mode == Mode.Audio && mic != null)
                        {
                            float lv = Math.Min(1f, mic.Level * 6f);
                            int barMax = (int)(Width * 0.7f);
                            int barW = (int)(barMax * lv);
                            int bx = (Width - barMax) / 2;
                            int by = Height - 10;

                            using (var bg = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                                g.FillRectangle(bg, bx - 2, by - 2, barMax + 4, 9);
                            using (var b = new SolidBrush(Color.FromArgb(230, 120, 220, 170)))
                                g.FillRectangle(b, bx, by, barW, 5);
                        }
                    }

                    ApplyAlphaRegion(bmp);

                    IntPtr screenDc = GetDC(IntPtr.Zero);
                    IntPtr memDc = CreateCompatibleDC(screenDc);
                    IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                    IntPtr oldBitmap = SelectObject(memDc, hBitmap);

                    var size = new SIZE { cx = Width, cy = Height };
                    var ptSrc = new POINT();
                    var ptDst = new POINT { X = Left, Y = Top };
                    var blend = new BLENDFUNCTION
                    {
                        BlendOp = 0,
                        BlendFlags = 0,
                        SourceConstantAlpha = 255,
                        AlphaFormat = 1,
                    };

                    UpdateLayeredWindow(Handle, screenDc, ref ptDst, ref size,
                        memDc, ref ptSrc, 0, ref blend, 2);

                    SelectObject(memDc, oldBitmap);
                    DeleteObject(hBitmap);
                    DeleteDC(memDc);
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
            catch (Exception ex)
            {
                Program.Log("layered update failed: " + ex.Message);
            }
        }

        /// <summary>按当前画面的 alpha 轮廓设置窗口 Region：透明处不占空间、鼠标可穿透到下面窗口。</summary>
        void ApplyAlphaRegion(Bitmap bmp)
        {
            try
            {
                var rects = new List<Rectangle>();
                var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    int stride = data.Stride;
                    byte[] row = new byte[stride];
                    for (int y = 0; y < bmp.Height; y++)
                    {
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * stride), row, 0, stride);
                        int start = -1;
                        for (int x = 0; x < bmp.Width; x++)
                        {
                            bool solid = row[x * 4 + 3] > 24;
                            if (solid) { if (start < 0) start = x; }
                            else if (start >= 0) { rects.Add(new Rectangle(start, y, x - start, 1)); start = -1; }
                        }
                        if (start >= 0) rects.Add(new Rectangle(start, y, bmp.Width - start, 1));
                    }
                }
                finally { bmp.UnlockBits(data); }

                if (rects.Count == 0)
                {
                    Region = new Region(new Rectangle(0, 0, bmp.Width, bmp.Height));
                    return;
                }
                using (var path = new GraphicsPath())
                {
                    path.AddRectangles(rects.ToArray());
                    Region = new Region(path);
                }
            }
            catch { }
        }

        void OnDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Program.Log("mouse down clicks=" + e.Clicks);

            if (_popup != null && !_popup.IsDisposed)
            {
                _suppressMenu = true;
                _popup.Close();
                _popup = null;
            }
            else
            {
                _suppressMenu = false;
            }

            if (_docked)
            {
                _docked = false;
                _expanded = false;
                Location = _showPos;
            }

            dragging = true;
            moved = false;
            dragOffset = e.Location;
            dragStartScreen = PointToScreen(e.Location);
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            var screen = PointToScreen(e.Location);
            if (Math.Abs(screen.X - dragStartScreen.X) > 3 || Math.Abs(screen.Y - dragStartScreen.Y) > 3)
                moved = true;
            if (!moved) return;
            Location = new Point(screen.X - dragOffset.X, screen.Y - dragOffset.Y);
            UpdateLayeredImage();
        }

        void OnUp(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;

            if (moved)
            {
                SavePos();
                TryDock();
                return;
            }

            if (e.Clicks >= 2)
            {
                clickTimer.Stop();
                if (mode != Mode.Idle) StopRecord();
                return;
            }

            if (_suppressMenu)
            {
                _suppressMenu = false;
                return;
            }

            clickTimer.Stop();
            clickTimer.Start();
        }

        void ShowMenu()
        {
            if (_popup != null && !_popup.IsDisposed)
            {
                _popup.Close();
                _popup = null;
                return;
            }

            var items = new List<PopupMenu.Item>();

            if (mode == Mode.Idle)
            {
                items.Add(new PopupMenu.Item { Text = "开始录音（麦克风）   Ctrl+Alt+A", OnClick = StartAudio });
                items.Add(new PopupMenu.Item { Text = "开始录屏（含声音）   Ctrl+Alt+R", OnClick = () => StartVideo(null) });
                var recItem = new PopupMenu.Item
                {
                    Text = recordMic ? "录屏声音：开（" + SourceName() + "）" : "录屏声音：关（静音视频）",
                    KeepOpen = true,
                };
                recItem.OnClick = () =>
                {
                    ToggleRecordMic();
                    recItem.Text = recordMic ? "录屏声音：开（" + SourceName() + "）" : "录屏声音：关（静音视频）";
                };
                items.Add(recItem);
                var srcItem = new PopupMenu.Item
                {
                    Text = "声音来源：" + SourceName() + "（点击切换）",
                    KeepOpen = true,
                };
                srcItem.OnClick = () =>
                {
                    CycleRecordSource();
                    srcItem.Text = "声音来源：" + SourceName() + "（点击切换）";
                };
                items.Add(srcItem);
                items.Add(new PopupMenu.Item { Text = "录屏（区域选择）   Ctrl+Alt+V", OnClick = StartVideoRegion });
                items.Add(new PopupMenu.Item { Text = "截图（全屏）   Ctrl+Alt+T", OnClick = CaptureScreen });
                items.Add(new PopupMenu.Item { Text = "截图（区域选择）   Ctrl+Alt+S", OnClick = CaptureRegion });
                var shotItem = new PopupMenu.Item
                {
                    Text = (_intervalShot != null && _intervalShot.Enabled) ? "定时截图：开（30秒）" : "定时截图：关（30秒）",
                    KeepOpen = true,
                };
                shotItem.OnClick = () =>
                {
                    ToggleIntervalShot();
                    shotItem.Text = (_intervalShot != null && _intervalShot.Enabled) ? "定时截图：开（30秒）" : "定时截图：关（30秒）";
                };
                items.Add(shotItem);

                var devs = WasapiRecorder.ListDevices();
                string curName = (micIndex >= 0 && micIndex < devs.Count) ? devs[micIndex] : "系统默认";
                var micItem = new PopupMenu.Item
                {
                    Text = "麦克风：" + curName + "（点击切换）",
                    KeepOpen = true,
                };
                micItem.OnClick = () =>
                {
                    CycleMic();
                    var ds = WasapiRecorder.ListDevices();
                    string nm = (micIndex >= 0 && micIndex < ds.Count) ? ds[micIndex] : "系统默认";
                    micItem.Text = "麦克风：" + nm + "（点击切换）";
                };
                items.Add(micItem);
                items.Add(new PopupMenu.Item
                {
                    Text = File.Exists(VoiceRefFile) ? "重录声纹（10秒）" : "录制声纹（10秒）",
                    OnClick = RecordVoiceprint,
                });
            }
            else
            {
                items.Add(new PopupMenu.Item { Text = "停止并保存（再按一次快捷键）", OnClick = StopRecord, Accent = true });
            }

            items.Add(PopupMenu.Item.Separator());
            items.Add(new PopupMenu.Item { Text = "打开输出目录", OnClick = () => OpenDir(OutputRoot) });
            items.Add(new PopupMenu.Item { Text = "设置输出目录...", OnClick = ChooseOutputDir });
            if (lastFile.Length > 0 && File.Exists(lastFile))
                items.Add(new PopupMenu.Item { Text = "打开刚录的文件", OnClick = () => OpenFile(lastFile) });
            items.Add(PopupMenu.Item.Separator());
            items.Add(new PopupMenu.Item { Text = "退出", OnClick = () => { StopRecord(); Close(); }, Danger = true });

            var popup = new PopupMenu(items, 330);

            var screen = Screen.FromControl(this).WorkingArea;
            int x = Left + Width / 2 - popup.Width / 2;
            int y = Bottom + 10;
            if (y + popup.Height > screen.Bottom) y = Top - popup.Height - 10;
            if (y < screen.Top) y = screen.Top + 4;
            if (x + popup.Width > screen.Right) x = screen.Right - popup.Width - 8;
            if (x < screen.Left) x = screen.Left + 8;

            popup.Location = new Point(x, y);
            _popup = popup;
            popup.FormClosed += (s, e) => { if (_popup == popup) _popup = null; };
            Program.Log("show menu at " + x + "," + y + " size " + popup.Width + "x" + popup.Height);
            popup.Show();
        }

        void CycleMic()
        {
            var devs = WasapiRecorder.ListDevices();
            int n = devs.Count;
            if (n == 0) { micIndex = -1; SaveMic(); return; }
            if (micIndex < -1 || micIndex >= n) micIndex = -1;
            micIndex = micIndex + 1;
            if (micIndex >= n) micIndex = -1;
            SaveMic();
            Program.Log("micIndex=" + micIndex);
        }

        static bool IsHeadsetLike(string name)
        {
            var n = name.ToLowerInvariant();
            return n.Contains("耳机") || n.Contains("headset") || n.Contains("earphone")
                || n.Contains("usb audio") || n.Contains("usb microphone")
                || n.Contains("耳麦") || n.Contains("headphone");
        }

        void PollAudioDevices()
        {
            try
            {
                if (mode != Mode.Idle) return;

                var devs = WasapiRecorder.ListDevices();
                string sig = string.Join("|", devs.ToArray());
                if (sig == _lastDeviceSig) return;
                _lastDeviceSig = sig;

                int headset = -1;
                for (int i = 0; i < devs.Count; i++)
                {
                    if (IsHeadsetLike(devs[i])) { headset = i; break; }
                }

                if (headset >= 0 && micIndex != headset)
                {
                    micIndex = headset;
                    SaveMic();
                    Program.Log("auto switch to headset mic: " + devs[headset]);
                }
                else if (headset < 0 && micIndex >= 0 && micIndex >= devs.Count)
                {
                    micIndex = -1;
                    SaveMic();
                    Program.Log("headset mic gone, back to default");
                }
            }
            catch { }
        }

        void SaveMic()
        {
            try { File.WriteAllText(MicFile, micIndex.ToString()); } catch { }
        }

        void LoadMic()
        {
            try
            {
                if (File.Exists(MicFile)) micIndex = int.Parse(File.ReadAllText(MicFile).Trim());
            }
            catch { micIndex = -1; }
        }

        static readonly string MicOnFile = Path.Combine(ExeDir, "mic_on.txt");

        bool LoadRecordMic()
        {
            try
            {
                if (File.Exists(MicOnFile)) return File.ReadAllText(MicOnFile).Trim() != "0";
            }
            catch { }
            return true;
        }

        void SaveRecordMic()
        {
            try { File.WriteAllText(MicOnFile, recordMic ? "1" : "0"); } catch { }
        }

        void ToggleRecordMic()
        {
            recordMic = !recordMic;
            SaveRecordMic();
            Program.Log("recordMic=" + recordMic);
        }

        static readonly string SourceFile = Path.Combine(ExeDir, "source.txt");

        int LoadRecordSource()
        {
            try
            {
                if (File.Exists(SourceFile))
                {
                    int v;
                    if (int.TryParse(File.ReadAllText(SourceFile).Trim(), out v) && v >= 0 && v <= 2) return v;
                }
            }
            catch { }
            return 0;
        }

        void SaveRecordSource()
        {
            try { File.WriteAllText(SourceFile, recordSource.ToString()); } catch { }
        }

        string SourceName()
        {
            return recordSource == 1 ? "电脑声" : recordSource == 2 ? "麦克风+电脑声" : "麦克风";
        }

        void CycleRecordSource()
        {
            recordSource = (recordSource + 1) % 3;
            SaveRecordSource();
            Program.Log("recordSource=" + recordSource);
        }

        void TryDock()
        {
            var wa = Screen.FromControl(this).WorkingArea;
            int margin = 30;

            int x = Left, y = Top;
            bool dock = false;
            string side = "";

            if (Left <= wa.Left + margin) { x = wa.Left; dock = true; side = "left"; }
            else if (Right >= wa.Right - margin) { x = wa.Right - Width; dock = true; side = "right"; }

            if (Top <= wa.Top + margin) { y = wa.Top; dock = true; side = "top"; }
            else if (Bottom >= wa.Bottom - margin) { y = wa.Bottom - Height; dock = true; side = "bottom"; }

            if (!dock)
            {
                _docked = false;
                _expanded = false;
                return;
            }

            _showPos = new Point(
                Math.Max(wa.Left, Math.Min(wa.Right - Width, x)),
                Math.Max(wa.Top, Math.Min(wa.Bottom - Height, y)));

            // 贴边时换对应方向的形象，所有方向与浮窗同尺寸 88x101（图已补透明边对齐比例）
            _side = side;
            if (HasSideImages)
            {
                int w = BALL_W;
                int h = BALL_H;
                ClientSize = new Size(w, h);
                if (side == "left") x = wa.Left;
                else if (side == "right") x = wa.Right - w;
                else if (side == "top") y = wa.Top;
                else if (side == "bottom") y = wa.Bottom - h;
                x = Math.Max(wa.Left, Math.Min(wa.Right - w, x));
                y = Math.Max(wa.Top, Math.Min(wa.Bottom - h, y));
            }

            _dockPos = new Point(x, y);
            _docked = true;
            _expanded = false;
            Location = _dockPos;
            UpdateLayeredImage();
            Program.Log("docked at " + _dockPos + " show=" + _showPos + " side=" + side);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (_hoverTimer != null) _hoverTimer.Stop();
            if (_docked)
            {
                _expanded = true;
                if (_girlImg != null) ClientSize = new Size(BALL_W, BALL_H);
                Location = _showPos;
                UpdateLayeredImage();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_docked || dragging) return;
            if (_hoverTimer != null)
            {
                _hoverTimer.Stop();
                _hoverTimer.Start();
            }
        }

        void SavePos()
        {
            try
            {
                var p = _docked ? _showPos : Location;
                File.WriteAllText(PosFile, p.X + "," + p.Y);
            }
            catch { }
        }

        Point LoadPos()
        {
            try
            {
                if (!File.Exists(PosFile)) return Point.Empty;
                var parts = File.ReadAllText(PosFile).Trim().Split(',');
                if (parts.Length != 2) return Point.Empty;
                int x = int.Parse(parts[0]), y = int.Parse(parts[1]);
                var probe = new Rectangle(x, y, Width, Height);
                foreach (var sc in Screen.AllScreens)
                {
                    if (!sc.WorkingArea.IntersectsWith(probe)) continue;
                    // 夹到屏幕内，别让球一半在屏幕外
                    x = Math.Max(sc.WorkingArea.Left, Math.Min(sc.WorkingArea.Right - Width, x));
                    y = Math.Max(sc.WorkingArea.Top, Math.Min(sc.WorkingArea.Bottom - Height, y));
                    return new Point(x, y);
                }
            }
            catch { }
            return Point.Empty;
        }

        void UpdateVisual()
        {
            Invalidate();
        }

        // 工具窗口 + 系统投影：不出现在任务栏/Alt+Tab，鼠标悬停也不显示窗口名
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080;   // WS_EX_TOOLWINDOW
                if (_girlImg != null) cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                if (_girlImg == null) cp.ClassStyle |= 0x00020000; // 不要图片模式阴影，否则露矩形边
                return cp;
            }
        }

        // ---------- 录音（原生，零依赖） ----------

        void StartAudio()
        {
            if (mode != Mode.Idle) return;
            try
            {
                Directory.CreateDirectory(AUDIO_DIR);
                string file = Path.Combine(AUDIO_DIR, "mic-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".wav");
                mic = new WasapiRecorder(file, micIndex);
                mic.Start();
                mode = Mode.Audio;
                lastFile = file;
                UpdateVisual();
            }
            catch (Exception ex)
            {
                mode = Mode.Idle;
                UpdateVisual();
                MessageBox.Show("录音启动失败：" + ex.Message, "鲸语");
            }
        }

        // ---------- 录屏（ffmpeg 便携版） ----------

        // 录屏：ffmpeg 只录画面，麦克风由 WASAPI 同时录，停止时合并成一个 mp4
        string _tmpVideo = "";
        string _tmpAudio = "";
        string _finalFile = "";

        void StartVideoRegion()
        {
            if (mode != Mode.Idle) return;
            var sel = new RegionSelector(false);
            sel.RegionSelected += (s, e) =>
            {
                StartVideo(e.Rect);
            };
            sel.ShowDialog();
        }

        void StartVideo()
        {
            StartVideo(null);
        }

        void StartVideo(Rectangle? region)
        {
            if (mode != Mode.Idle) return;
            if (!File.Exists(Ffmpeg))
            {
                MessageBox.Show("找不到 ffmpeg：\n" + Ffmpeg, "鲸语",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                Directory.CreateDirectory(VIDEO_DIR);
                _finalFile = Path.Combine(VIDEO_DIR, "screen-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".mp4");
                _tmpVideo = _finalFile + ".v.mp4";
                _tmpAudio = _finalFile + ".wav";
                _tmpLoop = _finalFile + ".loop.wav";

                string regionFilter = "";
                if (region.HasValue)
                {
                    var rr = region.Value;
                    int rw = rr.Width - (rr.Width % 2);
                    int rh = rr.Height - (rr.Height % 2);
                    // 用 crop 滤镜裁剪，比 gdigrab 的 offset/video_size 稳（后者在部分环境报 Invalid argument）
                    regionFilter = "-vf \"crop=" + rw + ":" + rh + ":" + rr.X + ":" + rr.Y + "\" ";
                }

                var args = "-y -hide_banner -loglevel warning -f gdigrab -framerate 30 -i desktop " + regionFilter +
                           "-c:v libx264 -preset ultrafast -crf 25 -pix_fmt yuv420p \"" + _tmpVideo + "\"";
                var psi = new ProcessStartInfo(Ffmpeg, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = ExeDir,
                };
                Program.Log("StartVideo args=" + args);
                proc = Process.Start(psi);
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) Program.Log("ffmpeg: " + e.Data); };
                proc.BeginErrorReadLine();

                // 声音和画面同时开始录（静音模式下不启动任何声音）
                if (recordMic && recordSource != 1)
                {
                    try
                    {
                        mic = new WasapiRecorder(_tmpAudio, micIndex);
                        mic.Start();
                    }
                    catch (Exception ex)
                    {
                        Program.Log("video mic start failed: " + ex.Message);
                        mic = null;
                    }
                }
                if (recordMic && (recordSource == 1 || recordSource == 2))
                {
                    try
                    {
                        pcAudio = new WasapiRecorder(_tmpLoop, -1, true);
                        pcAudio.Start();
                    }
                    catch (Exception ex)
                    {
                        Program.Log("video loopback start failed: " + ex.Message);
                        pcAudio = null;
                    }
                }

                mode = Mode.Video;
                lastFile = _finalFile;
                UpdateVisual();
                Hide();   // 录制时隐藏悬浮球，避免被录进画面
            }
            catch (Exception ex)
            {
                mode = Mode.Idle;
                UpdateVisual();
                MessageBox.Show("录屏启动失败：" + ex.Message, "鲸语");
            }
        }

        void StopRecord()
        {
            if (!Visible) { try { Show(); } catch { } }   // 先恢复悬浮球，合并/降噪在后台跑
            if (mode == Mode.Audio && mic != null)
            {
                try { mic.Stop(); mic.Dispose(); } catch { }
                mic = null;
            }

            if (mode == Mode.Video)
            {
                if (proc != null)
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            try { proc.StandardInput.Write("q"); proc.StandardInput.Flush(); } catch { }
                            if (!proc.WaitForExit(5000)) { try { proc.Kill(); } catch { } }
                        }
                    }
                    catch { }
                    proc = null;
                }

                if (mic != null)
                {
                    try { mic.Stop(); mic.Dispose(); } catch { }
                    mic = null;
                }
                if (pcAudio != null)
                {
                    try { pcAudio.Stop(); pcAudio.Dispose(); } catch { }
                    pcAudio = null;
                }

                MergeVideo();
            }

            mode = Mode.Idle;
            UpdateVisual();
            if (!Visible) { try { Show(); } catch { } }   // 停止录制后恢复悬浮球
        }

        /// <summary>画面 mp4 + 声音合成一个文件；麦克风轨先声纹过滤再 AI 降噪，电脑声走 loopback 原样混入。</summary>
        void MergeVideo()
        {
            try
            {
                if (!File.Exists(_tmpVideo)) return;

                bool hasMic = File.Exists(_tmpAudio);
                bool hasLoop = File.Exists(_tmpLoop);

                string cleanAudio = _tmpAudio;
                if (hasMic)
                {
                    // 先声纹过滤（只留我的声音），再 AI 降噪
                    var vp = RunVoiceprintFilter(_tmpAudio);
                    var source = vp ?? _tmpAudio;

                    var processed = RunDeepFilter(source);
                    if (processed != null) cleanAudio = processed;
                    else cleanAudio = source;
                }

                string args = "";
                if (hasMic && hasLoop)
                {
                    // 麦克风轨增强，电脑声轨不加增益，两路混音
                    args = "-y -hide_banner -loglevel error -i \"" + _tmpVideo + "\" -i \"" + cleanAudio + "\" -i \"" + _tmpLoop + "\" " +
                           "-filter_complex \"[1:a]highpass=f=70,equalizer=f=2500:width_type=o:width=1.5:g=4,equalizer=f=6000:width_type=o:width=1:g=3,volume=9dB,alimiter=limit=0.95,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[m];[2:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo[l];[m][l]amix=inputs=2:duration=longest:normalize=0[a]\" " +
                           "-map 0:v -map \"[a]\" -c:v copy -c:a aac -b:a 128k -shortest \"" + _finalFile + "\"";
                }
                else if (hasMic && File.Exists(cleanAudio))
                {
                    args = "-y -hide_banner -loglevel error -i \"" + _tmpVideo + "\" -i \"" + cleanAudio +
                           "\" -c:v copy -af \"highpass=f=70," +
                           "equalizer=f=2500:width_type=o:width=1.5:g=4," +
                           "equalizer=f=6000:width_type=o:width=1:g=3," +
                           "volume=9dB,alimiter=limit=0.95\" -c:a aac -b:a 128k -shortest \"" + _finalFile + "\"";
                }
                else if (hasLoop)
                {
                    args = "-y -hide_banner -loglevel error -i \"" + _tmpVideo + "\" -i \"" + _tmpLoop + "\" " +
                           "-c:v copy -c:a aac -b:a 128k -shortest \"" + _finalFile + "\"";
                }

                if (args.Length > 0)
                {
                    var psi = new ProcessStartInfo(Ffmpeg, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        WorkingDirectory = ExeDir,
                    };
                    using (var mp = Process.Start(psi))
                    {
                        string err = mp.StandardError.ReadToEnd();
                        mp.WaitForExit(180000);
                        if (mp.ExitCode != 0) Program.Log("merge ffmpeg failed: " + err);
                    }
                }
                else
                {
                    File.Move(_tmpVideo, _finalFile);
                }

                if (File.Exists(_finalFile))
                {
                    try { File.Delete(_tmpVideo); } catch { }
                    try { File.Delete(_tmpLoop); } catch { }
                    // 调试时保留原始音频（DSHR_KEEP_RAW=1），方便核对声纹匹配
                    if (Environment.GetEnvironmentVariable("DSHR_KEEP_RAW") != "1")
                    {
                        try { File.Delete(_tmpAudio); } catch { }
                        try
                        {
                            var vpPath = Path.Combine(Path.GetDirectoryName(_tmpAudio), "vp_" + Path.GetFileName(_tmpAudio));
                            if (File.Exists(vpPath)) File.Delete(vpPath);
                        }
                        catch { }
                    }
                    try
                    {
                        var dfnDir = Path.Combine(Path.GetDirectoryName(_tmpAudio), "dfn");
                        if (Directory.Exists(dfnDir)) Directory.Delete(dfnDir, true);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Program.Log("merge failed: " + ex.Message);
            }
        }

        /// <summary>录 10 秒声纹样本（到 models/my_voice.wav）。</summary>
        void RecordVoiceprint()
        {
            if (mode != Mode.Idle) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(VoiceRefFile));
                mic = new WasapiRecorder(VoiceRefFile, micIndex);
                mic.Start();
                mode = Mode.Audio;
                UpdateVisual();
                Program.Log("voiceprint recording started");

                var t = new System.Windows.Forms.Timer { Interval = 10000 };
                t.Tick += (s, e) =>
                {
                    t.Stop();
                    if (mic != null) { try { mic.Stop(); mic.Dispose(); } catch { } mic = null; }
                    mode = Mode.Idle;
                    UpdateVisual();
                    lastFile = VoiceRefFile;
                    Program.Log("voiceprint saved: " + VoiceRefFile);
                };
                t.Start();
            }
            catch (Exception ex)
            {
                mode = Mode.Idle;
                UpdateVisual();
                MessageBox.Show("声纹录制失败：" + ex.Message, "鲸语");
            }
        }

        /// <summary>声纹过滤：只保留和 my_voice.wav 相似的声音。返回新文件路径，失败返回 null。</summary>
        string RunVoiceprintFilter(string wav)
        {
            try
            {
                if (!File.Exists(PyExe) || !File.Exists(VoiceScript) || !File.Exists(VoiceRefFile))
                    return null;

                string outWav = Path.Combine(Path.GetDirectoryName(wav), "vp_" + Path.GetFileName(wav));
                var psi = new ProcessStartInfo(PyExe,
                    "\"" + VoiceScript + "\" \"" + VoiceRefFile + "\" \"" + wav + "\" \"" + outWav + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    WorkingDirectory = ExeDir,
                };
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    string outp = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(300000);
                    Program.Log("voiceprint: " + outp.Trim() + (err.Length > 0 ? " err=" + err.Trim() : ""));
                }
                return File.Exists(outWav) ? outWav : null;
            }
            catch (Exception ex)
            {
                Program.Log("voiceprint failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>用 DeepFilterNet 对 wav 做 AI 降噪，返回处理后的文件路径；失败返回 null。</summary>
        string RunDeepFilter(string wav)
        {
            try
            {
                if (!File.Exists(DeepFilterExe)) return null;

                string outDir = Path.Combine(Path.GetDirectoryName(wav), "dfn");
                Directory.CreateDirectory(outDir);

                var psi = new ProcessStartInfo(DeepFilterExe,
                    "--pf --pf-beta 0.05 -o \"" + outDir + "\" \"" + wav + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardError.ReadToEnd();
                    p.StandardOutput.ReadToEnd();
                    p.WaitForExit(180000);
                }

                string result = Path.Combine(outDir, Path.GetFileName(wav));
                if (File.Exists(result))
                {
                    Program.Log("deepfilter ok: " + result);
                    return result;
                }
                Program.Log("deepfilter produced no file");
            }
            catch (Exception ex)
            {
                Program.Log("deepfilter failed: " + ex.Message);
            }
            return null;
        }

        /// <summary>用 ffmpeg 列出 DirectShow 音频设备，取第一个麦克风。</summary>
        string FindMic()
        {
            try
            {
                var psi = new ProcessStartInfo(Ffmpeg, "-hide_banner -list_devices true -f dshow -i dummy")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(6000);
                    var m = Regex.Matches(err, "\"([^\"]+)\"\\s*\\(audio\\)");
                    if (m.Count > 0) return m[0].Groups[1].Value;
                }
            }
            catch { }
            return "";
        }

        /// <summary>图形化选择输出目录，选完立即生效并写 config.ini。</summary>
        void ChooseOutputDir()
        {
            try
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "选择鲸语保存目录（音频/视频/截图会建在它下面）";
                    dlg.SelectedPath = OutputRoot;
                    dlg.ShowNewFolderButton = true;

                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    if (string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;

                    OutputRoot = dlg.SelectedPath.TrimEnd('\\', '/');

                    try
                    {
                        string cfg = Path.Combine(ExeDir, "config.ini");
                        string nl = Environment.NewLine;
                        File.WriteAllText(cfg,
                            "; 鲸语输出目录配置" + nl +
                            "; root=输出根目录（音频/视频/截图会建在它下面）" + nl +
                            "root=" + OutputRoot + nl,
                            System.Text.Encoding.UTF8);
                    }
                    catch (Exception ex) { Program.Log("save config failed: " + ex.Message); }

                    Directory.CreateDirectory(AUDIO_DIR);
                    Directory.CreateDirectory(VIDEO_DIR);
                    Directory.CreateDirectory(SHOT_DIR);

                    Program.Log("output dir -> " + OutputRoot);
                    string nl2 = Environment.NewLine;
                    MessageBox.Show("输出目录已改为：" + nl2 + OutputRoot + nl2 + nl2 + "音频 / 视频 / 截图都会存到这里。",
                        "鲸语", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                Program.Log("choose output dir failed: " + ex.Message);
            }
        }

        /// <summary>定时截图开关（每 30 秒一张）。</summary>
        void ToggleIntervalShot()
        {
            if (_intervalShot == null)
            {
                _intervalShot = new System.Windows.Forms.Timer { Interval = 30000 };
                _intervalShot.Tick += (s, e) => CaptureScreen();
            }
            if (_intervalShot.Enabled)
            {
                _intervalShot.Stop();
                Program.Log("interval shot: off");
            }
            else
            {
                _intervalShot.Start();
                Program.Log("interval shot: on (30s)");
                CaptureScreen();
            }
        }

        /// <summary>区域截图：弹出全屏遮罩，拖框选择后截图。</summary>
        void CaptureRegion()
        {
            try
            {
                var sel = new RegionSelector(true);
                sel.RegionSelected += (s, e) =>
                {
                    try
                    {
                        Directory.CreateDirectory(SHOT_DIR);
                        string file = Path.Combine(SHOT_DIR, "shot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                        e.Bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        lastFile = file;
                        Program.Log("region screenshot: " + file + " size=" + e.Bitmap.Width + "x" + e.Bitmap.Height);
                        try { Clipboard.SetImage(e.Bitmap); } catch { }
                    }
                    catch (Exception ex)
                    {
                        Program.Log("region save failed: " + ex.Message);
                    }
                };
                sel.ShowDialog();
            }
            catch (Exception ex)
            {
                Program.Log("region capture failed: " + ex.Message);
            }
        }

        /// <summary>在截图上画时间戳水印。</summary>
        static void DrawTimestamp(Graphics g, int w, int h)
        {
            try
            {
                string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                using (var font = new Font("Consolas", 14f, FontStyle.Bold))
                using (var brush = new SolidBrush(Color.FromArgb(210, 255, 255, 255)))
                using (var bg = new SolidBrush(Color.FromArgb(130, 0, 0, 0)))
                {
                    var sz = g.MeasureString(ts, font);
                    float x = w - sz.Width - 20;
                    float y = h - sz.Height - 20;
                    g.FillRectangle(bg, x - 6, y - 4, sz.Width + 12, sz.Height + 8);
                    g.DrawString(ts, font, brush, x, y);
                }
            }
            catch { }
        }

        /// <summary>全屏截图，保存到输出根目录的截图文夹。</summary>
        void CaptureScreen()
        {
            try
            {
                Directory.CreateDirectory(SHOT_DIR);
                var bounds = SystemInformation.VirtualScreen;
                using (var bmp = new Bitmap(bounds.Width, bounds.Height))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size);
                    DrawTimestamp(g, bounds.Width, bounds.Height);
                    string file = Path.Combine(SHOT_DIR, "shot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                    lastFile = file;
                    Program.Log("screenshot: " + file);
                    try { Clipboard.SetImage(bmp); } catch { }
                }
            }
            catch (Exception ex)
            {
                Program.Log("screenshot failed: " + ex.Message);
                MessageBox.Show("截图失败：" + ex.Message, "鲸语");
            }
        }

        void OpenDir(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch { }
        }

        void OpenFile(string file)
        {
            try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); } catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                Program.Log("hotkey: " + id);
                switch (id)
                {
                    case 1: if (mode == Mode.Idle) CaptureRegion(); break;
                    case 2:
                        if (mode == Mode.Idle) StartVideo();
                        else if (mode == Mode.Video) StopRecord();
                        break;
                    case 3:
                        if (mode == Mode.Idle) StartAudio();
                        else if (mode == Mode.Audio) StopRecord();
                        break;
                    case 4: if (mode == Mode.Idle) CaptureScreen(); break;
                    case 5:
                        if (mode == Mode.Idle) StartVideoRegion();
                        else if (mode == Mode.Video) StopRecord();
                        break;
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            StopRecord();
            try
            {
                if (_hotkeysOk)
                {
                    for (int i = 1; i <= 4; i++) UnregisterHotKey(Handle, i);
                }
            }
            catch { }

            try
            {
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            }
            catch { }
            base.OnFormClosing(e);
        }
    }
}
