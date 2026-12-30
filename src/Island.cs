using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DynamicIslandApp
{
    internal struct Geo
    {
        public float X, Y, W, H, R;
        public Geo(float x, float y, float w, float h, float r)
        {
            X = x; Y = y; W = w; H = h; R = r;
        }
        public RectangleF Rect { get { return new RectangleF(X, Y, W, H); } }
        public static Geo Lerp(Geo a, Geo b, float t)
        {
            return new Geo(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.W + (b.W - a.W) * t,
                a.H + (b.H - a.H) * t,
                a.R + (b.R - a.R) * t);
        }
    }

    internal sealed class Notice
    {
        public string Kind;
        public string Title;
        public string Sub;
        public DateTime At;
        public Notice(string kind, string title, string sub)
        {
            Kind = kind; Title = title; Sub = sub; At = DateTime.Now;
        }
    }

    internal enum Mode { Idle, Notify, Expanded }

    internal sealed class IslandForm : Form
    {
        // ---------- 尺寸（96 DPI 逻辑单位） ----------
        const float PAD = 14f;
        const float BASE_W = 392f;
        const float BASE_H = 364f;
        const float IDLE_W = 172f, IDLE_H = 42f, IDLE_R = 21f;
        const float IDLEM_W = 240f;
        const float NOTI_W = 312f, NOTI_H = 60f, NOTI_R = 20f;
        const float EXP_W = 364f, EXP_H = 328f, EXP_R = 26f;
        const float TOP_GAP = 6f;
        const float MUSIC_CARD_X = 20f, MUSIC_CARD_W = 324f, MUSIC_CARD_Y = 136f, MUSIC_CARD_H = 72f;

        // ---------- Win32 ----------
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int CX, CY; public SIZE(int cx, int cy) { CX = cx; CY = cy; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObj);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hWnd);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
        [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const byte VK_MEDIA_NEXT = 0xB0, VK_MEDIA_PREV = 0xB1, VK_MEDIA_PLAY_PAUSE = 0xB3;

        // 音乐卡三个按钮（相对卡片左上角）
        static readonly PointF[] BtnCenters = {
            new PointF(244f, 36f),
            new PointF(274f, 36f),
            new PointF(304f, 36f)
        };

        // ---------- 状态 ----------
        Mode _mode = Mode.Idle;
        Mode _fromMode = Mode.Idle;
        Geo _geo, _geoFrom, _geoTo;
        DateTime _animStart;
        bool _animating;
        const float ANIM_DUR = 0.28f;

        float _scale = 1f;
        int _winX, _winY;
        bool _dirty;
        int _lastSecond = -1;
        DateTime _lastBreath = DateTime.MinValue;
        float _breathPhase;

        bool _hover, _dragging, _downIsland;
        Point _downPos;
        int _downWinX, _downWinY;
        int _hoverCmd;
        bool _hoverGear;

        System.Windows.Forms.Timer _timer;
        NotifyIcon _tray;
        ContextMenuStrip _menu;
        ToolStripMenuItem _miPause, _miAutoStart;

        // 液态玻璃
        internal readonly GlassParams _glassP = new GlassParams();
        // 亚克力材质用自己的一套参数，切材质时不会把「液态玻璃」页的滑杆一起改掉
        internal readonly GlassParams _matP = new GlassParams
        {
            Enabled = true,
            BlurDiv = 12f,
            RefractPower = 0f,
            RefractBand = 6f,
            TintAlpha = 0.72f,
            Saturation = 1.05f,
            Dim = 0f,
            Highlight = 0.10f,
            Chroma = 0f,
            SharpMix = 0f,
            LayerAlpha = 0.95f
        };
        // 透明玻璃材质：几乎不遮挡背后画面，只留一点点模糊和边缘折射
        internal readonly GlassParams _transP = new GlassParams
        {
            Enabled = true,
            BlurDiv = 1.6f,
            RefractPower = 0.55f,
            RefractBand = 12f,
            TintAlpha = 0.08f,
            Saturation = 1.20f,
            Dim = 0f,
            Highlight = 0.14f,
            Chroma = 0.25f,
            SharpMix = 1.30f,
            LayerAlpha = 0.62f
        };
        internal GlassParams CurP
        {
            get
            {
                if (_matIdx == 1) { _transP.Enabled = _glassP.Enabled; return _transP; }
                if (_matIdx >= 2) { _matP.Enabled = _glassP.Enabled; return _matP; }
                return _glassP;
            }
        }
        LiquidGlass _glass = new LiquidGlass();
        SettingsForm _settings;
        internal bool _showMusic = true;

        // 可在设置里改的项（SettingsForm 直接读写）
        internal bool _showWeather = true;
        internal float _idleScale = 1f;
        internal float _animSpeed = 1f;
        internal int _accentIdx = 0;
        internal Color _customAccent = Color.Empty;
        internal bool _hasCustomAccent;
        internal bool _showCpu = true, _showMem = true, _showPower = true;
        internal bool _showCover = true, _showProgress = true;
        internal bool _showArtist = true, _showTime = true;
        internal bool _showDates = true, _showHistory = true;
        internal bool _settingsPin = false;   // 设置面板是否钉住（总在最前）
        /* 联动 · 自动发布器（独立开关，默认开）：只读它写的 live.json */
        internal readonly PublishLink _pub = new PublishLink();
        internal bool _pubLink = true;
        internal bool _idleSong = true;   // 收起时显示歌名（最多 15 秒，到点自己退回时间）
        internal DateTime _songHold = DateTime.MinValue;   // 歌名在胶囊上最多占到这一刻，到点自动退回时间
        bool _songOn;   // 当前胶囊是否正在显示歌名（用于宽度切换）
        bool _pubOn;    // 胶囊当前是否显示发布进度（用于宽度切换）
        DateTime _pubPollAt = DateTime.MinValue;
        // 长名字放不下时的横向流动
        float _marqueePos, _marqueeW;
        string _marqueeKey = "";
        bool _marqueeOn;
        bool _pubLiveOn;   // 上一帧的「联动块在不在显示」，用于发布结束后主动切回默认
        DateTime _pubDoneCheck = DateTime.MinValue;
        internal float _lowBat = 20f, _statAlpha = 1f;
        internal int _expandMode = 0;        // 0=点击展开 1=悬停展开 2=一直展开
        internal int _feelIdx = 1;            // 玻璃手感预设
        internal float _feelScale = 1f;       // 手感强度
        internal bool _mediaFallback = true;  // 更多播放器（窗口标题兜底）
        DateTime _hoverEnterAt = DateTime.MinValue;
        DateTime _hoverLeaveAt = DateTime.MinValue;
        internal bool _clipNotify = true, _powerNotify = true;
        internal float _noticeSec = 3.4f;
        internal float _pollMs = 1000f;
        internal bool _notifyPausedPub { get { return _notifyPaused; } set { _notifyPaused = value; if (_miPause != null) _miPause.Checked = value; } }

        internal static readonly Color[] AccentSetA = {
            Color.FromArgb(255, 90, 200, 250),   // 冰蓝
            Color.FromArgb(255, 170, 130, 255),  // 紫
            Color.FromArgb(255, 255, 120, 180),  // 粉
            Color.FromArgb(255, 90, 230, 210),   // 青
            Color.FromArgb(255, 140, 220, 120),  // 绿
            Color.FromArgb(255, 255, 170, 90)    // 橙
        };
        internal static readonly Color[] AccentSetB = {
            Color.FromArgb(255, 10, 132, 255),
            Color.FromArgb(255, 110, 70, 230),
            Color.FromArgb(255, 230, 60, 130),
            Color.FromArgb(255, 20, 180, 200),
            Color.FromArgb(255, 60, 170, 90),
            Color.FromArgb(255, 235, 130, 40)
        };
        internal static readonly string[] AccentNames = { "冰蓝", "紫", "粉", "青", "绿", "橙" };

        internal static readonly string[] FeelNames = { "水感清透", "果冻", "磨砂厚玻璃", "光学玻璃" };
        internal static readonly string[] ExpandNames = { "点击展开", "悬停展开", "一直展开" };
        internal static readonly string[] MatNames = { "液态玻璃", "透明玻璃", "亚克力", "亚克力厚" };
        internal int _matIdx = 0;   // 胶囊材质：0 液态玻璃 1 透明玻璃 2 亚克力 3 亚克力厚

        /// <summary>套用一档玻璃手感（预设只改玻璃参数，不动其它设置）</summary>
        internal void ApplyFeel(int idx)
        {
            float bu, rp, rb, ta, sa, hi, ch, sh, dm;
            if (idx == 0) { bu = 6f; rp = 1.95f; rb = 42f; ta = 0.42f; sa = 1.80f; hi = 0.10f; ch = 0.55f; sh = 1.25f; dm = 0.26f; }
            else if (idx == 2) { bu = 12f; rp = 1.00f; rb = 26f; ta = 0.72f; sa = 1.20f; hi = 0.05f; ch = 0.15f; sh = 0.60f; dm = 0.50f; }
            else if (idx == 3) { bu = 4f; rp = 1.75f; rb = 46f; ta = 0.42f; sa = 1.65f; hi = 0.12f; ch = 0.65f; sh = 1.55f; dm = 0.26f; }
            else { idx = 1; bu = 2.5f; rp = 1.60f; rb = 36f; ta = 0.26f; sa = 1.40f; hi = 0.10f; ch = 0.40f; sh = 1.60f; dm = 0.10f; }

            _feelIdx = idx;
            float k = _feelScale;
            _glassP.BlurDiv = bu;
            _glassP.RefractPower = Math.Max(0f, rp * k);
            _glassP.RefractBand = Math.Max(6f, rb * k);
            _glassP.TintAlpha = ta;
            _glassP.Saturation = sa;
            _glassP.Highlight = hi;
            _glassP.Chroma = Math.Max(0f, ch * k);
            _glassP.SharpMix = Math.Max(0f, sh * k);
            _glassP.Dim = dm;
            ApplyMat();
        }

        /// <summary>材质切换只选择参数集；两套滑杆数值均由用户调整并持久化，不能在切换时重置。</summary>
        internal void ApplyMat()
        {
            if (_matIdx < 0) _matIdx = 0;
            if (_matIdx > MatNames.Length - 1) _matIdx = MatNames.Length - 1;
        }

        internal void SetMat(int i)
        {
            _matIdx = i;
            ApplyMat();   // 只套材质自己的参数，不动「液态玻璃」页里你调好的滑杆
        }

        internal void ApplyAccent()
        {
            if (_accentIdx == AccentSetA.Length && _hasCustomAccent)
            {
                Accent = _customAccent;
                Accent2 = Color.FromArgb(255,
                    Math.Max(0, _customAccent.R - 34),
                    Math.Max(0, _customAccent.G - 34),
                    Math.Max(0, _customAccent.B - 34));
                return;
            }
            int i = _accentIdx;
            if (i < 0 || i >= AccentSetA.Length) i = 0;
            Accent = AccentSetA[i];
            Accent2 = AccentSetB[i];
        }

        internal void SetCustomAccent(Color c)
        {
            _customAccent = c;
            _hasCustomAccent = true;
            _accentIdx = AccentSetA.Length;
            ApplyAccent();
        }

        float AnimDur { get { return ANIM_DUR / Math.Max(0.4f, _animSpeed); } }

        string _clock = "--:--";
        string _dateText = "", _weekText = "";
        string _shotPath;
        bool _startExpanded, _startNotify;
        double _cpu = -1;
        ulong _prevIdle, _prevKernel, _prevUser;
        double _memPct = -1, _memUsedGB;
        bool _hasBattery; int _batteryPct = 100; bool _onAc = true;

        string _city = "江西 · 大余";
        double _lat = 25.396, _lon = 114.361;
        double _temp = double.NaN, _tmax = double.NaN, _tmin = double.NaN, _humidity = double.NaN;
        int _wcode = -1;
        bool _weatherOk;

        // 媒体
        bool _mediaOn;
        string _mApp = "", _mTitle = "", _mArtist = "", _mStatus = "";
        bool _mPlaying;
        string _mOldTitle = "";
        bool _mWasPlaying;
        double _mPos, _mDur;
        DateTime _mPosStamp = DateTime.MinValue;
        Process _mediaProc;
        bool _mediaDemo;
        string _mediaFail = "";

        readonly List<Notice> _history = new List<Notice>();
        Notice _notice;
        DateTime _noticeUntil;
        bool _notifyPaused;

        static readonly HttpClient Http = new HttpClient();

        Font _fBig, _fIdle, _fDate, _fWeek, _fTemp, _fLabel, _fValue, _fNTitle, _fNSub, _fTiny, _fCity, _fSong, _fArtist;
        Font _fPubName, _fPubNameS, _fPubHead;

        static readonly Color Ink = Color.FromArgb(255, 246, 248, 251);
        static readonly Color Ink2 = Color.FromArgb(255, 178, 185, 196);
        static readonly Color Ink3 = Color.FromArgb(255, 146, 153, 165);
        internal static Color Accent = Color.FromArgb(255, 90, 200, 250);
        internal static Color Accent2 = Color.FromArgb(255, 10, 132, 255);
        static readonly Color Good = Color.FromArgb(255, 48, 209, 88);
        static readonly Color Warn = Color.FromArgb(255, 255, 159, 10);
        static readonly Color Purp = Color.FromArgb(255, 191, 90, 242);

        public IslandForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Text = "灵动岛";
            // 先存一次 CPU 采样基线，否则第一秒会显示 "--"
            ulong i0, k0, u0;
            if (GetSystemTimes(out i0, out k0, out u0)) { _prevIdle = i0; _prevKernel = k0; _prevUser = u0; }
            BackColor = Color.Black;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            _geo = IdleGeo();
            _geoTo = _geo;
            string[] args0 = Environment.GetCommandLineArgs();
            _mediaDemo = Array.IndexOf(args0, "-demo") >= 0;
            _startExpanded = Array.IndexOf(args0, "-expand") >= 0;
            _startNotify = Array.IndexOf(args0, "-notify") >= 0;
            foreach (string a in args0)
            {
                if (a.StartsWith("-shot:", StringComparison.OrdinalIgnoreCase)) _shotPath = a.Substring(6);
                if (string.Equals(a, "-settings", StringComparison.OrdinalIgnoreCase)) _startSettings = true;
            }
        }

        bool _startSettings;
        bool _offline;

        // 离屏渲染：不显示窗口，直接出图（用于自检，不打扰用户桌面）
        internal static int FeelOverride = -1;
        internal static int MatOverride = -1;
        internal static string GlassDbgOverride = null;

        public void RunOffscreen(string path, bool demo, bool expanded, bool notify)
        {
            StringBuilder log = new StringBuilder();
            try
            {
                _offline = true;
                _mediaDemo = demo;
                CreateHandle();
                log.AppendLine("handle ok " + Handle);
                LoadConfig();
                if (_pubLink) _pub.Poll();   // 联动自检：离屏也读一次 live.json
                if (FeelOverride >= 0) { ApplyFeel(FeelOverride); ApplyNow(); }
                if (MatOverride >= 0) { SetMat(MatOverride); ApplyNow(); }
                TickData();
                _temp = 11; _tmax = 13; _tmin = 8; _humidity = 56; _wcode = 2; _weatherOk = true;
                if (demo)
                {
                    _mediaOn = true;
                    _mTitle = "晴天";
                    _mArtist = "周杰伦 · 叶惠美";
                    _mStatus = "Playing";
                    _mPlaying = true;
                    _mPos = 72; _mDur = 269;
                    _mApp = "demo";
                    _songHold = DateTime.Now.AddSeconds(15);
                }
                Mode m = expanded ? Mode.Expanded : (notify ? Mode.Notify : Mode.Idle);
                if (notify) { _notice = new Notice("clip", "已复制到剪贴板", "智能体提示消息"); }
                SetMode(m);
                _animating = false;
                _geo = _geoTo;
                _dirty = true;
                log.AppendLine("geo " + _geo.X + "," + _geo.Y + "," + _geo.W + "," + _geo.H);

                using (Bitmap b = BuildBitmap(true))
                {
                    log.AppendLine("bitmap " + b.Width + "x" + b.Height);
                    Rectangle cr = new Rectangle(
                        (int)((_geo.X - 10f) * _scale),
                        (int)((_geo.Y - 10f) * _scale),
                        (int)((_geo.W + 20f) * _scale),
                        (int)((_geo.H + 20f) * _scale));
                    cr.Intersect(new Rectangle(0, 0, b.Width, b.Height));
                    using (Bitmap cropped = b.Clone(cr, b.PixelFormat))
                        cropped.Save(path, ImageFormat.Png);
                    log.AppendLine("saved " + path);
                }
            }
            catch (Exception ex)
            {
                log.AppendLine("ERR " + ex);
            }
            try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(path), "_render.log"), log.ToString(), Encoding.UTF8); } catch { }
            _glass.Dispose();
        }

        Geo IdleGeo()
        {
            bool songOn = _mediaOn && _idleSong && _mPlaying && DateTime.Now < _songHold;
            float w = (songOn ? Math.Max(IDLEM_W, 200f) : (_showWeather ? IDLE_W : 118f)) * _idleScale;
            // 顺序：歌名（限时 15 秒）> 发布进度 > 时间天气。发布不再抢最高优先，只是补位
            if (!songOn && _pubLink && _pub.Running) w = Math.Max(w, 248f * _idleScale);
            return new Geo(PAD + (EXP_W - w) / 2f, PAD, w, IDLE_H, IDLE_R);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
                return cp;
            }
        }

        // =====================================================================
        //  启动
        // =====================================================================
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                _scale = g.DpiX / 96f;
                if (_scale < 0.8f) _scale = 1f;
            }
            BuildFonts();
            Size = new Size((int)Math.Round(BASE_W * _scale), (int)Math.Round(BASE_H * _scale));
            CenterOnScreen();
            AddClipboardFormatListener(Handle);
            if (!_offline) Render();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            LoadConfig();
            if (FeelOverride >= 0) ApplyFeel(FeelOverride);
            if (MatOverride >= 0) SetMat(MatOverride);
            if (!string.IsNullOrEmpty(GlassDbgOverride)) _glass.DebugCapturePath = GlassDbgOverride;
            SetupTray();
            StartPushServer();
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 16;
            _timer.Tick += OnTick;
            _timer.Start();
            TickData();
            RefreshWeather();
            if (_mediaDemo)
            {
                _mediaOn = true;
                _mTitle = "晴天";
                _mArtist = "周杰伦 · 叶惠美";
                _mStatus = "Playing";
                _mPlaying = true;
                _mPos = 72;
                _mDur = 269;
                _mPosStamp = DateTime.Now;
                _mApp = "demo";
                _dirty = true;
            }
            else
            {
                StartMedia();
            }

            if (_startNotify || _startExpanded || _expandMode == 2)
            {
                if (_startNotify)
                {
                    _notice = new Notice("clip", "已复制到剪贴板", "智能体提示消息");
                    _noticeUntil = DateTime.Now.AddHours(1);
                }
                SetMode((_startNotify || _startExpanded) ? (_startNotify ? Mode.Notify : Mode.Expanded) : Mode.Expanded);
                _animating = false;
                _geo = _geoTo;
                _dirty = true;
            }

            if (_startSettings) OpenSettings();

            if (!string.IsNullOrEmpty(_shotPath))
            {
                string path = _shotPath;
                System.Windows.Forms.Timer shotTimer = new System.Windows.Forms.Timer();
                shotTimer.Interval = 2600;
                shotTimer.Tick += delegate(object s2, EventArgs e2)
                {
                    shotTimer.Stop();
                    try
                    {
                        using (Bitmap b = BuildBitmap(true))
                        {
                            Rectangle cr = new Rectangle(
                                (int)((_geo.X - 10f) * _scale),
                                (int)((_geo.Y - 10f) * _scale),
                                (int)((_geo.W + 20f) * _scale),
                                (int)((_geo.H + 20f) * _scale));
                            cr.Intersect(new Rectangle(0, 0, b.Width, b.Height));
                            using (Bitmap cropped = b.Clone(cr, b.PixelFormat))
                                cropped.Save(path, ImageFormat.Png);
                        }
                    }
                    catch { }
                    Close();
                };
                shotTimer.Start();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_timer != null) _timer.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            StopMedia();
            base.OnFormClosing(e);
        }

        void BuildFonts()
        {
            DisposeFonts();
            float b = _scale;
            _fBig = MakeFont("Segoe UI Semibold", 30f * b);
            _fIdle = MakeFont("Segoe UI Semibold", 15.5f * b);
            _fDate = MakeFont("Microsoft YaHei UI", 9f * b);
            _fWeek = MakeFont("Microsoft YaHei UI", 9f * b);
            _fTemp = MakeFont("Segoe UI Light", 21f * b);
            _fLabel = MakeFont("Microsoft YaHei UI", 8f * b);
            _fValue = MakeFont("Segoe UI Semibold", 12f * b);
            _fNTitle = MakeFont("Microsoft YaHei UI", 9.5f * b);
            _fNSub = MakeFont("Microsoft YaHei UI", 8.5f * b);
            _fTiny = MakeFont("Microsoft YaHei UI", 7.8f * b);
            _fCity = MakeFont("Microsoft YaHei UI", 8.5f * b);
            _fSong = MakeFont("Microsoft YaHei UI", 9.5f * b);
            _fArtist = MakeFont("Microsoft YaHei UI", 8f * b);
            // 联动 · 自动发布器：名字要看清，所以单独给两档大字
            _fPubName = MakeFont("Microsoft YaHei UI", 13.6f * b);
            _fPubNameS = MakeFont("Microsoft YaHei UI", 11.2f * b);
            _fPubHead = MakeFont("Microsoft YaHei UI", 9.8f * b);
        }

        static Font MakeFont(string family, float px)
        {
            try { return new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch { return new Font("Microsoft YaHei UI", px, FontStyle.Regular, GraphicsUnit.Pixel); }
        }

        void DisposeFonts()
        {
            Font[] all = { _fBig, _fIdle, _fDate, _fWeek, _fTemp, _fLabel, _fValue, _fNTitle, _fNSub, _fTiny, _fCity, _fSong, _fArtist, _fPubName, _fPubNameS, _fPubHead };
            foreach (Font f in all) if (f != null) f.Dispose();
        }

        void CenterOnScreen()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int cw = (int)Math.Round(BASE_W * _scale);
            _winX = wa.Left + (wa.Width - cw) / 2;
            _winY = wa.Top + (int)Math.Round(TOP_GAP * _scale) - (int)Math.Round(PAD * _scale);
            Location = new Point(_winX, _winY);
        }

        // =====================================================================
        //  主循环
        // =====================================================================
        void OnTick(object sender, EventArgs e)
        {
            bool need = false;

            if (_animating)
            {
                float el = (float)(DateTime.Now - _animStart).TotalSeconds;
                float t = el / AnimDur;
                if (t >= 1f) { t = 1f; _animating = false; _geo = _geoTo; }
                else _geo = Geo.Lerp(_geoFrom, _geoTo, EaseOutBack(t));
                need = true;
            }

            DateTime now = DateTime.Now;
            if (now.Second != _lastSecond)
            {
                _lastSecond = now.Second;
                need = true;
                TickData();
                if (_mode == Mode.Notify && now > _noticeUntil) SetMode(Mode.Idle);
            }

            if ((now - _lastBreath).TotalMilliseconds > 60)
            {
                _lastBreath = now;
                if (_mode == Mode.Idle)
                {
                    _breathPhase += 0.10f; need = true;
                    bool songNow = _mediaOn && _idleSong && _mPlaying && DateTime.Now < _songHold;
                    if (songNow != _songOn) { _songOn = songNow; RetargetIdle(); }   // 歌名上场/到点下场都要换成对应宽度
                    bool pubNow = _pubLink && _pub.Running && !songNow;
                    if (pubNow != _pubOn) { _pubOn = pubNow; RetargetIdle(); }
                }
                else if (_mode == Mode.Expanded && _mediaOn && _mPlaying) need = true;
                else if (_mode == Mode.Idle && _pubLink && _pub.Running) need = true;
            }

            /* 联动 · 自动发布器：0.7 秒读一次它的实时进度 */
            if (_pubLink && (now - _pubPollAt).TotalMilliseconds > 700)
            {
                _pubPollAt = now;
                string was = _pub.State;
                bool wasRun = _pub.Running;
                if (_pub.Poll())
                {
                    need = true;
                    RetargetIdle();
                    RetargetExpanded();
                }
                if (was == "run" && _pub.State == "done" && _pub.Text.Length > 0)
                {
                    if (_pub.Fail > 0)
                        PushNotice("publish", "自动发布器：有 " + _pub.Fail + " 个没改完", _pub.FailNames.Length > 0 ? _pub.FailNames : _pub.Text);
                    else
                        PushNotice("publish", "自动发布器：发布完成", _pub.Text);
                }
                else if (!wasRun && _pub.Running)
                {
                    RetargetIdle();
                }
            }

            /* 联动 · 发布结束（或发完那 8 秒提示到点、或对方写了 idle）后，主动切回默认界面 */
            if (_pubLink)
            {
                bool liveNow = _pub.Live;
                if (liveNow != _pubLiveOn)
                {
                    _pubLiveOn = liveNow;
                    _marqueeKey = "";
                    _marqueeOn = false;
                    need = true;
                    RetargetIdle();
                    RetargetExpanded();
                }
                else if (liveNow && _pub.State == "done")
                {
                    // 提示期里至少每 300ms 复检一次，8 秒一到立刻退回默认，不等下一次内容变化
                    if ((now - _pubDoneCheck).TotalMilliseconds > 300)
                    {
                        _pubDoneCheck = now;
                        if (!_pub.Live) { _pubLiveOn = false; need = true; RetargetIdle(); RetargetExpanded(); }
                    }
                }
            }

            // 长名字放不下 → 横向流动
            if (_marqueeOn)
            {
                _marqueePos += 1.5f;
                if (_marqueePos > _marqueeW + 28f) _marqueePos = 0f;
                need = true;
            }

            if (_dirty) { _dirty = false; need = true; }

            // 液态玻璃跟随当前屏幕画面：轻量定时重绘（不隐藏窗口，因此不闪）
            if (CurP.Enabled && !_animating && !_dragging && _settings == null &&
                (now - _lastGlass).TotalMilliseconds > 170)
            {
                _lastGlass = now;
                need = true;
            }

            if (need) Render();

            // 悬停展开：鼠标停在胶囊上自动展开，移开自动收起
            if (_expandMode == 1 && !_dragging && _settings == null)
            {
                Point cp = Cursor.Position;
                EvalHoverMode(HitIsland(cp.X, cp.Y), now);
            }
        }

        void EvalHoverMode(bool inNow, DateTime now)
        {
            if (_expandMode != 1) return;
            EvalHover(inNow, now);
        }

        /// <summary>悬停展开的状态机（独立出来便于离屏自检）</summary>
        void EvalHover(bool inNow, DateTime now)
        {
            if (_mode == Mode.Idle)
            {
                if (inNow)
                {
                    if (_hoverEnterAt == DateTime.MinValue) _hoverEnterAt = now;
                    if ((now - _hoverEnterAt).TotalMilliseconds > 280) { _hoverEnterAt = DateTime.MinValue; SetMode(Mode.Expanded); }
                }
                else _hoverEnterAt = now;
            }
            else if (_mode == Mode.Expanded)
            {
                if (!inNow)
                {
                    if (_hoverLeaveAt == DateTime.MinValue) _hoverLeaveAt = now;
                    if ((now - _hoverLeaveAt).TotalMilliseconds > 460) { _hoverLeaveAt = DateTime.MinValue; SetMode(Mode.Idle); }
                }
                else _hoverLeaveAt = now;
            }
        }

        /// <summary>离屏自检：悬停展开/收起与「一直展开」</summary>
        public void RunHoverTest(string path)
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                _offline = true;
                CreateHandle();
                LoadConfig();
                _expandMode = 1;

                DateTime t0 = DateTime.Now;
                _hoverEnterAt = DateTime.MinValue;
                EvalHoverMode(true, t0);
                sb.AppendLine("悬停首帧: mode=" + _mode + " (期望 Idle)");
                EvalHoverMode(true, t0.AddMilliseconds(400));
                sb.AppendLine("悬停 400ms 后: mode=" + _mode + " (期望 Expanded)");

                _animating = false;
                _geo = _geoTo;

                _hoverLeaveAt = DateTime.MinValue;
                EvalHoverMode(false, t0.AddSeconds(1));
                sb.AppendLine("移开首帧: mode=" + _mode + " (期望 Expanded)");
                EvalHoverMode(false, t0.AddSeconds(2));
                sb.AppendLine("移开 1s 后: mode=" + _mode + " (期望 Idle)");

                _expandMode = 0;
                _hoverEnterAt = DateTime.MinValue;
                EvalHoverMode(true, t0.AddSeconds(3));
                EvalHoverMode(true, t0.AddSeconds(4));
                sb.AppendLine("点击模式悬停 1s: mode=" + _mode + " (期望仍 Idle)");

                _expandMode = 2;
                ExpandNow();
                sb.AppendLine("一直展开: mode=" + _mode + " (期望 Expanded)");
            }
            catch (Exception ex)
            {
                sb.AppendLine("hovertest error: " + ex.Message);
            }
            try { File.WriteAllText(path, sb.ToString(), Encoding.UTF8); }
            catch { }
        }

        DateTime _lastGlass = DateTime.MinValue;

        static float EaseOutBack(float t)
        {
            float s = 1.02f;
            t = t - 1f;
            return t * t * ((s + 1f) * t + s) + 1f;
        }

        void SetMode(Mode m)
        {
            if (m == _mode && !_animating) return;
            _fromMode = _animating ? _fromMode : _mode;
            _mode = m;
            Geo target;
            if (m == Mode.Idle) target = IdleGeo();
            else if (m == Mode.Notify) target = new Geo(PAD + (EXP_W - NOTI_W) / 2f, PAD, NOTI_W, NOTI_H, NOTI_R);
            else target = new Geo(PAD, PAD, EXP_W, EXP_H + PubExtra(), EXP_R);

            _geoFrom = _geo;
            _geoTo = target;
            _animStart = DateTime.Now;
            _animating = true;
            _hoverCmd = 0;
            _dirty = true;
        }

        /// <summary>展开态底部联动块的高度：画布 BASE_H 只有 364，块本身固定占底部这一格，不再把卡片撑高</summary>
        float PubExtra()
        {
            return 0f;
        }

        /// <summary>发布状态变了：展开态下面那格高度跟着变（只动高度，不重开窗口）</summary>
        internal void RetargetExpanded()
        {
            if (_mode != Mode.Expanded) return;
            Geo target = new Geo(PAD, PAD, EXP_W, EXP_H + PubExtra(), EXP_R);
            if (Math.Abs(target.H - _geoTo.H) < 0.5f) return;
            _geoFrom = _geo;
            _geoTo = target;
            _animStart = DateTime.Now;
            _animating = true;
            _dirty = true;
        }

        internal void RetargetIdle()
        {
            if (_mode != Mode.Idle) return;
            Geo target = IdleGeo();
            if (Math.Abs(target.W - _geoTo.W) < 0.5f) return;
            _geoFrom = _geo;
            _geoTo = target;
            _animStart = DateTime.Now;
            _animating = true;
            _dirty = true;
        }

        void ToggleExpand()
        {
            if (_mode == Mode.Expanded) SetMode(Mode.Idle);
            else SetMode(Mode.Expanded);
        }

        // =====================================================================
        //  数据
        // =====================================================================
        static readonly string[] WeekCn = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

        void TickData()
        {
            DateTime now = DateTime.Now;
            _clock = now.ToString("HH:mm");
            _dateText = string.Format("{0}月{1}日", now.Month, now.Day);
            _weekText = WeekCn[(int)now.DayOfWeek];

            ulong idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                if (_prevKernel != 0)
                {
                    ulong di = idle - _prevIdle;
                    ulong dk = kernel - _prevKernel;
                    ulong du = user - _prevUser;
                    ulong total = dk + du;
                    if (total > 0)
                    {
                        double v = 100.0 * (double)(total - di) / (double)total;
                        if (v < 0) v = 0;
                        if (v > 100) v = 100;
                        _cpu = _cpu < 0 ? v : _cpu * 0.45 + v * 0.55;
                    }
                }
                _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
            }

            MEMORYSTATUSEX ms = new MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref ms))
            {
                _memPct = ms.dwMemoryLoad;
                _memUsedGB = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
            }

            PowerStatus ps = SystemInformation.PowerStatus;
            _onAc = ps.PowerLineStatus == PowerLineStatus.Online;
            _hasBattery = ps.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery;
            if (_hasBattery && ps.BatteryLifePercent >= 0)
                _batteryPct = (int)Math.Round(ps.BatteryLifePercent * 100);

            _dirty = true;
        }

        async void RefreshWeather()
        {
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code&daily=temperature_2m_max,temperature_2m_min&timezone=Asia%2FShanghai&forecast_days=1",
                    _lat, _lon);
                string json = await Http.GetStringAsync(url);
                int ci = json.IndexOf("\"current\"");
                if (ci > 0)
                {
                    double t = ExtractNumber(json, "temperature_2m", ci);
                    if (!double.IsNaN(t)) _temp = t;
                    double h = ExtractNumber(json, "relative_humidity_2m", ci);
                    if (!double.IsNaN(h)) _humidity = h;
                    double w = ExtractNumber(json, "weather_code", ci);
                    if (!double.IsNaN(w)) _wcode = (int)Math.Round(w);
                }
                int di = json.IndexOf("\"daily\"");
                if (di > 0)
                {
                    double mx = ExtractNumber(json, "temperature_2m_max", di);
                    double mn = ExtractNumber(json, "temperature_2m_min", di);
                    if (!double.IsNaN(mx)) _tmax = mx;
                    if (!double.IsNaN(mn)) _tmin = mn;
                }
                _weatherOk = !double.IsNaN(_temp);
            }
            catch
            {
                _weatherOk = false;
            }
            _dirty = true;
        }

        // 注意：第三个参数有两种历史用法：
        // 1) 天气/媒体解析传非负的搜索起始位置；
        // 2) 配置读取传负数作为“缺省值”（如 -1）。负数时必须从 0 搜索并在缺失/解析失败时返回该缺省值。
        static double ExtractNumber(string json, string key, int fromOrDefault)
        {
            bool useDefault = fromOrDefault < 0;
            int from = useDefault ? 0 : fromOrDefault;
            int i = json.IndexOf("\"" + key + "\"", from, StringComparison.Ordinal);
            if (i < 0) return useDefault ? fromOrDefault : double.NaN;
            int c = json.IndexOf(':', i);
            if (c < 0) return useDefault ? fromOrDefault : double.NaN;
            int p = c + 1;
            while (p < json.Length && (json[p] == ' ' || json[p] == '\r' || json[p] == '\n' || json[p] == '\t')) p++;
            int st = p;
            while (p < json.Length && (char.IsDigit(json[p]) || json[p] == '-' || json[p] == '.' || json[p] == 'e' || json[p] == 'E' || json[p] == '+')) p++;
            if (p <= st) return useDefault ? fromOrDefault : double.NaN;
            double v;
            if (double.TryParse(json.Substring(st, p - st), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return useDefault ? fromOrDefault : double.NaN;
        }

        static string ExtractString(string json, string key)
        {
            int i = json.IndexOf("\"" + key + "\"", StringComparison.Ordinal);
            if (i < 0) return "";
            int c = json.IndexOf(':', i);
            if (c < 0) return "";
            int p = c + 1;
            while (p < json.Length && json[p] != '"') p++;
            if (p >= json.Length) return "";
            StringBuilder sb = new StringBuilder();
            p++;
            while (p < json.Length)
            {
                char ch = json[p];
                if (ch == '"') break;
                if (ch == '\\' && p + 1 < json.Length)
                {
                    char nx = json[p + 1];
                    if (nx == 'u' && p + 5 < json.Length)
                    {
                        int code;
                        if (int.TryParse(json.Substring(p + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            sb.Append((char)code);
                        p += 6;
                        continue;
                    }
                    if (nx == 'n' || nx == 't' || nx == 'r') sb.Append(' ');
                    else sb.Append(nx);
                    p += 2;
                    continue;
                }
                sb.Append(ch);
                p++;
            }
            return sb.ToString();
        }

        static string WeatherText(int code)
        {
            if (code < 0) return "天气 --";
            if (code == 0) return "晴";
            if (code == 1) return "基本晴";
            if (code == 2) return "多云";
            if (code == 3) return "阴";
            if (code == 45 || code == 48) return "雾";
            if (code >= 51 && code <= 57) return "毛毛雨";
            if (code >= 61 && code <= 67) return code >= 65 ? "大雨" : "小雨";
            if (code >= 71 && code <= 77) return "雪";
            if (code >= 80 && code <= 82) return code == 82 ? "暴雨" : "阵雨";
            if (code == 85 || code == 86) return "阵雪";
            if (code >= 95) return "雷阵雨";
            return "多云";
        }

        static string WeatherGlyph(int code)
        {
            if (code < 0) return "cloud";
            if (code == 0 || code == 1) return "sun";
            if (code == 2) return "suncloud";
            if (code == 3) return "cloud";
            if (code == 45 || code == 48) return "fog";
            if (code >= 51 && code <= 67) return "rain";
            if (code >= 71 && code <= 86) return "snow";
            if (code >= 95) return "storm";
            return "cloud";
        }

        // =====================================================================
        //  媒体桥（PowerShell + WinRT 媒体会话）
        // =====================================================================
        string ScriptPath(string resName, string fileName)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DynamicIsland", "scripts");
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, fileName);
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
                {
                    if (s == null) return null;
                    byte[] buf = new byte[s.Length];
                    int read = 0;
                    while (read < buf.Length)
                    {
                        int n = s.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    File.WriteAllBytes(target, buf);
                }
                return File.Exists(target) ? target : null;
            }
            catch { return null; }
        }

        internal void StartMedia()
        {
            try
            {
                StopMedia();
                string script = ScriptPath("MediaPoll.ps1", "media-poll.ps1");
                if (script == null) { _mediaFail = "脚本释放失败"; _dirty = true; return; }

                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe");
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\" -ParentPid " + Process.GetCurrentProcess().Id
                    + " -IntervalMs " + ((int)Math.Max(200f, Math.Min(5000f, _pollMs))).ToString()
                    + " -Fallback " + (_mediaFallback ? "1" : "0");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                _mediaProc = new Process();
                _mediaProc.StartInfo = psi;
                _mediaProc.EnableRaisingEvents = true;
                _mediaProc.OutputDataReceived += OnMediaLine;
                _mediaProc.Exited += OnMediaExited;
                _mediaProc.Start();
                _mediaProc.BeginOutputReadLine();
                _mediaProc.BeginErrorReadLine();
                _mediaFail = "";
            }
            catch (Exception ex)
            {
                _mediaFail = ex.Message;
            }
            _dirty = true;
        }

        void StopMedia()
        {
            try
            {
                if (_mediaProc != null && !_mediaProc.HasExited)
                {
                    _mediaProc.Kill();
                    _mediaProc.WaitForExit(600);
                }
            }
            catch { }
            try { if (_mediaProc != null) _mediaProc.Dispose(); } catch { }
            _mediaProc = null;
        }

        void OnMediaExited(object sender, EventArgs e)
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    _mediaOn = false;
                    _mediaFail = "媒体服务已退出，可从托盘菜单重连";
                    _dirty = true;
                });
            }
            catch { }
        }

        void OnMediaLine(object sender, DataReceivedEventArgs e)
        {
            string line = e.Data;
            if (string.IsNullOrEmpty(line)) return;
            bool playing = line.IndexOf("\"ok\":1", StringComparison.Ordinal) >= 0;
            bool none = line.IndexOf("\"ok\":0", StringComparison.Ordinal) >= 0;
            if (!playing && !none) return;

            string title = playing ? ExtractString(line, "title") : "";
            string artist = playing ? ExtractString(line, "artist") : "";
            string app = playing ? ExtractString(line, "app") : "";
            string status = playing ? ExtractString(line, "status") : "";
            double pos = playing ? ExtractNumber(line, "pos", 0) : 0;
            double dur = playing ? ExtractNumber(line, "dur", 0) : 0;

            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    bool was = _mediaOn;
                    bool nowOn = playing && !string.IsNullOrEmpty(title) && _showMusic;
                    _mediaOn = nowOn;
                    if (nowOn)
                    {
                        _mTitle = title;
                        _mArtist = artist;
                        _mApp = app;
                        _mStatus = status;
                        _mPlaying = status == "Playing";
                        // 换了歌或重新开始播放：歌名重新计时（最多 15 秒），到点自己退回时间/天气
                        if (_mPlaying && (title != _mOldTitle || !_mWasPlaying))
                            _songHold = DateTime.Now.AddSeconds(15);
                        _mOldTitle = title;
                        _mWasPlaying = _mPlaying;
                        if (!double.IsNaN(pos)) _mPos = pos;
                        if (!double.IsNaN(dur)) _mDur = dur;
                        _mPosStamp = DateTime.Now;
                        _mediaFail = "";
                    }
                    if (was != nowOn) RetargetIdle();
                    _dirty = true;
                });
            }
            catch { }
        }

        void MediaCommand(string action)
        {
            if (_mediaDemo)
            {
                if (action == "next") { _mTitle = "稻香"; _mArtist = "周杰伦 · 魔杰座"; _mPos = 0; }
                else if (action == "prev") { _mTitle = "七里香"; _mArtist = "周杰伦 · 七里香"; _mPos = 0; }
                else { _mPlaying = !_mPlaying; _mStatus = _mPlaying ? "Playing" : "Paused"; }
                _mPosStamp = DateTime.Now;
                _dirty = true;
                return;
            }
            if (!_mediaOn) return;
            try
            {
                string script = ScriptPath("MediaCtl.ps1", "media-ctl.ps1");
                if (script == null) return;
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe");
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\" " + action;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.StandardOutputEncoding = Encoding.UTF8;

                Process p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    string l = ev.Data;
                    if (l == null) return;
                    if (l.IndexOf("ok=1", StringComparison.Ordinal) >= 0) return;
                    SendMediaKey(action);
                };
                p.Start();
                p.BeginOutputReadLine();
            }
            catch { }
        }

        static void SendMediaKey(string action)
        {
            byte vk = action == "next" ? VK_MEDIA_NEXT : (action == "prev" ? VK_MEDIA_PREV : VK_MEDIA_PLAY_PAUSE);
            try
            {
                keybd_event(vk, 0, 0, UIntPtr.Zero);
                Thread.Sleep(25);
                keybd_event(vk, 0, 2, UIntPtr.Zero);
            }
            catch { }
        }

        // =====================================================================
        //  通知
        // =====================================================================
        void PushNotice(string kind, string title, string sub)
        {
            if (_notifyPaused) return;
            Notice n = new Notice(kind, title, sub);
            _history.Insert(0, n);
            while (_history.Count > 4) _history.RemoveAt(_history.Count - 1);
            if (_mode == Mode.Expanded) { _dirty = true; return; }
            _notice = n;
            _noticeUntil = DateTime.Now.AddSeconds(Math.Max(0.8f, _noticeSec));
            SetMode(Mode.Notify);
        }

        // =====================================================================
        //  交互
        // =====================================================================
        internal void SnapToTop()
        {
            Rectangle wa = Screen.FromPoint(new Point(_winX + 10, _winY + 10)).WorkingArea;
            _winY = wa.Top + (int)Math.Round(TOP_GAP * _scale) - (int)Math.Round(PAD * _scale);
            int cw = (int)Math.Round(BASE_W * _scale);
            if (_winX < wa.Left) _winX = wa.Left;
            if (_winX + cw > wa.Right) _winX = wa.Right - cw;
            _dirty = true;
        }

        bool HitIsland(int sx, int sy)
        {
            float pad = 6f * _scale;
            float x = (sx - _winX) / _scale;
            float y = (sy - _winY) / _scale;
            return x >= _geo.X - pad && x <= _geo.X + _geo.W + pad && y >= _geo.Y - pad && y <= _geo.Y + _geo.H + pad;
        }

        int HitMusicButton(int clientX, int clientY)
        {
            if (_mode != Mode.Expanded) return 0;
            float x = clientX / _scale - _geo.X;
            float y = clientY / _scale - _geo.Y;
            float[] rs = { 13f, 16f, 13f };
            for (int i = 0; i < 3; i++)
            {
                float dx = x - (MUSIC_CARD_X + BtnCenters[i].X);
                float dy = y - (MUSIC_CARD_Y + BtnCenters[i].Y);
                if (dx * dx + dy * dy <= (rs[i] + 3f) * (rs[i] + 3f)) return i + 1;
            }
            return 0;
        }

        // ---------- 设置齿轮（展开态右上角） ----------
        void DrawGear(Graphics g, float cx, float cy, float r, float a, bool hot)
        {
            Color c = hot ? Accent : Ca(Ink2, a * 0.9f);
            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            using (SolidBrush b = new SolidBrush(c))
                for (int i = 0; i < 8; i++)
                {
                    GraphicsState rs = g.Save();
                    g.RotateTransform(i * 45f);
                    g.FillRectangle(b, -r * 0.17f, -r * 1.04f, r * 0.34f, r * 0.38f);
                    g.Restore(rs);
                }
            g.Restore(st);
            using (Pen ep = new Pen(c, r * 0.36f))
                g.DrawEllipse(ep, cx - r * 0.55f, cy - r * 0.55f, r * 1.10f, r * 1.10f);
            if (hot)
                using (Pen hp = new Pen(Ca(Accent, 0.55f), 1f))
                    g.DrawEllipse(hp, cx - r * 0.78f, cy - r * 0.78f, r * 1.56f, r * 1.56f);
        }

        bool HitGear(int clientX, int clientY)
        {
            if (_mode != Mode.Expanded) return false;
            float x = clientX / _scale - _geo.X;
            float y = clientY / _scale - _geo.Y;
            float gx = _geo.W - 20f - 12f;
            float gy = 22f;
            float dx = x - gx, dy = y - gy;
            return dx * dx + dy * dy <= 16f * 16f;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084)
            {
                int lp = (int)(long)m.LParam;
                int sx = (short)(lp & 0xFFFF);
                int sy = (short)((lp >> 16) & 0xFFFF);
                m.Result = (IntPtr)(HitIsland(sx, sy) ? 1 : -1);
                return;
            }
            if (m.Msg == 0x031D)
            {
                OnClipboardChanged();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _downPos = Cursor.Position;
                _downWinX = _winX;
                _downWinY = _winY;
                _dragging = false;
                _downIsland = true;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_downIsland)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _downPos.X;
                int dy = cur.Y - _downPos.Y;
                if (!_dragging && (Math.Abs(dx) > 5 || Math.Abs(dy) > 5)) _dragging = true;
                if (_dragging)
                {
                    _winX = _downWinX + dx;
                    _winY = _downWinY + dy;
                    _dirty = true;
                }
                return;
            }
            int h = HitMusicButton(e.X, e.Y);
            if (h != _hoverCmd) { _hoverCmd = h; _dirty = true; }
            bool gh = HitGear(e.X, e.Y);
            if (gh != _hoverGear) { _hoverGear = gh; _dirty = true; }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Capture = false;
            _downIsland = false;
            if (_dragging)
            {
                _dragging = false;
                SnapToTop();
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                if (HitGear(e.X, e.Y)) { OpenSettings(); return; }
                if (HitPublishBlock(e.X, e.Y)) { OpenAutoPublisher(); return; }
                int cmd = HitMusicButton(e.X, e.Y);
                if (cmd == 1) { MediaCommand("prev"); return; }
                if (cmd == 2) { MediaCommand("toggle"); return; }
                if (cmd == 3) { MediaCommand("next"); return; }
                ToggleExpand();
            }
            else if (e.Button == MouseButtons.Right && _menu != null)
            {
                _menu.Show(Cursor.Position);
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            _dirty = true;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            if (_hoverCmd != 0) { _hoverCmd = 0; _dirty = true; }
            if (_hoverGear) { _hoverGear = false; _dirty = true; }
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.StatusChange) return;
            if (!_powerNotify) return;
            try
            {
                Invoke((MethodInvoker)delegate
                {
                    bool wasAc = _onAc;
                    TickData();
                    if (wasAc != _onAc)
                        PushNotice("power", _onAc ? "已接通电源" : "已切换到电池", _onAc
                            ? (_hasBattery ? string.Format("电量 {0}%，正在充电", _batteryPct) : "交流供电")
                            : string.Format("剩余电量 {0}%", _batteryPct));
                });
            }
            catch { }
        }

        string _lastClip = "";
        void OnClipboardChanged()
        {
            if (!_clipNotify) return;
            try
            {
                string txt = "";
                if (Clipboard.ContainsText()) txt = Clipboard.GetText();
                if (string.IsNullOrEmpty(txt)) return;
                if (txt.Length > 400) txt = txt.Substring(0, 400);
                string key = txt.Length.ToString() + "|" + txt.GetHashCode().ToString();
                if (key == _lastClip) return;
                _lastClip = key;

                string line = txt.Replace("\r", " ").Replace("\n", " ").Trim();
                if (line.Length > 26) line = line.Substring(0, 26) + "…";
                PushNotice("clip", "已复制到剪贴板", line);
            }
            catch { }
        }

        // =====================================================================
        //  托盘 / 推送服务
        // =====================================================================
        void SetupTray()
        {
            _tray = new NotifyIcon();
            try { _tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { _tray.Icon = SystemIcons.Application; }
            _tray.Text = "灵动岛 · 桌面悬浮胶囊";
            _tray.Visible = true;
            _tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) ToggleExpand();
            };

            _menu = new ContextMenuStrip();
            _menu.Font = new Font("Microsoft YaHei UI", 9f);
            ToolStripMenuItem miSettings = new ToolStripMenuItem("设置…");
            miSettings.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            miSettings.Click += delegate { OpenSettings(); };
            ToolStripMenuItem miToggle = new ToolStripMenuItem("展开 / 收起");
            miToggle.Click += delegate { ToggleExpand(); };
            ToolStripMenuItem miCenter = new ToolStripMenuItem("回到屏幕顶部居中");
            miCenter.Click += delegate { CenterOnScreen(); _dirty = true; };
            ToolStripMenuItem miMedia = new ToolStripMenuItem("重新连接媒体服务");
            miMedia.Click += delegate { if (!_mediaDemo) StartMedia(); };
            _miPause = new ToolStripMenuItem("暂停通知");
            _miPause.CheckOnClick = true;
            _miPause.Checked = _notifyPaused;
            _miPause.Click += delegate { _notifyPaused = _miPause.Checked; };
            _miAutoStart = new ToolStripMenuItem("开机自动启动");
            _miAutoStart.CheckOnClick = true;
            _miAutoStart.Checked = IsAutoStart();
            _miAutoStart.Click += delegate { SetAutoStart(_miAutoStart.Checked); };
            ToolStripMenuItem miHelp = new ToolStripMenuItem("使用说明 / 外部推送…");
            miHelp.Click += delegate
            {
                MessageBox.Show(
                    "音乐\r\n在 QQ 音乐 / 网易云 / 酷狗 / 浏览器里播放，胶囊会自动显示歌曲；\r\n" +
                    "展开后可以用 上一首 / 播放暂停 / 下一首 三个按钮控制。\r\n\r\n" +
                    "推送消息\r\n" +
                    "Invoke-RestMethod \"http://127.0.0.1:52718/notify?title=构建完成&sub=用时 42 秒\" -NoProxy\r\n" +
                    "其他命令：/expand 展开、/collapse 收起、/toggle 切换、/next 下一首、/prev 上一首、/playpause 播放暂停\r\n" +
                    "本机设了系统代理，调用本地接口请加 -NoProxy。",
                    "灵动岛 · 使用说明", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { Close(); };

            _menu.Items.Add(miSettings);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(miToggle);
            _menu.Items.Add(miCenter);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(miMedia);
            _menu.Items.Add(_miPause);
            _menu.Items.Add(_miAutoStart);
            _menu.Items.Add(miHelp);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(miExit);
            _tray.ContextMenuStrip = _menu;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "DynamicIsland";

        internal static bool IsAutoStart()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                if (k == null) return false;
                return k.GetValue(RunName) != null;
            }
        }

        internal static void SetAutoStart(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null) return;
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(RunName, false);
            }
        }

        void StartPushServer()
        {
            Thread th = new Thread(delegate()
            {
                try
                {
                    TcpListener lis = new TcpListener(IPAddress.Loopback, 52718);
                    lis.Start();
                    while (true)
                    {
                        TcpClient c = lis.AcceptTcpClient();
                        ThreadPool.QueueUserWorkItem(delegate(object state) { ServeClient((TcpClient)state); }, c);
                    }
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        void ServeClient(TcpClient c)
        {
            try
            {
                using (c)
                using (NetworkStream ns = c.GetStream())
                {
                    ns.ReadTimeout = 3000;
                    byte[] buf = new byte[8192];
                    int n = ns.Read(buf, 0, buf.Length);
                    string req = Encoding.UTF8.GetString(buf, 0, n);
                    string[] lines = req.Split('\n');
                    string first = lines.Length > 0 ? lines[0].Trim() : "";
                    string target = "";
                    string[] parts = first.Split(' ');
                    if (parts.Length >= 2) target = parts[1];

                    HandleCommand(target);

                    byte[] body = Encoding.UTF8.GetBytes("{\"ok\":true}");
                    string head = "HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                    byte[] hb = Encoding.UTF8.GetBytes(head);
                    ns.Write(hb, 0, hb.Length);
                    ns.Write(body, 0, body.Length);
                }
            }
            catch { }
        }

        void HandleCommand(string target)
        {
            string path = target;
            string query = "";
            int q = target.IndexOf('?');
            if (q >= 0) { path = target.Substring(0, q); query = target.Substring(q + 1); }

            Dictionary<string, string> kv = new Dictionary<string, string>();
            if (query.Length > 0)
            {
                foreach (string pair in query.Split('&'))
                {
                    int eq = pair.IndexOf('=');
                    string k = eq < 0 ? pair : pair.Substring(0, eq);
                    string v = eq < 0 ? "" : pair.Substring(eq + 1);
                    try { kv[Uri.UnescapeDataString(k)] = Uri.UnescapeDataString(v.Replace("+", " ")); } catch { }
                }
            }

            string cmd = path.Trim('/').ToLowerInvariant();
            string title = kv.ContainsKey("title") ? kv["title"] : (kv.ContainsKey("text") ? kv["text"] : "");
            string sub = kv.ContainsKey("sub") ? kv["sub"] : "";
            string kind = kv.ContainsKey("kind") ? kv["kind"] : "push";

            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (cmd == "expand") { SetMode(Mode.Expanded); return; }
                    if (cmd == "collapse") { SetMode(Mode.Idle); return; }
                    if (cmd == "toggle") { ToggleExpand(); return; }
                    if (cmd == "next") { MediaCommand("next"); return; }
                    if (cmd == "prev") { MediaCommand("prev"); return; }
                    if (cmd == "playpause") { MediaCommand("toggle"); return; }
                    if (title.Length == 0) return;
                    PushNotice(kind, title, sub);
                });
            }
            catch { }
        }

        // =====================================================================
        //  配置
        // =====================================================================
        internal void LoadConfig()
        {
            try
            {
                string p = Path.Combine(Application.StartupPath, "config.json");
                if (!File.Exists(p)) return;
                string json = File.ReadAllText(p, Encoding.UTF8);
                int ci = json.IndexOf("\"city\"");
                if (ci > 0)
                {
                    int c = json.IndexOf('"', json.IndexOf(':', ci) + 1);
                    int e2 = json.IndexOf('"', c + 1);
                    if (c > 0 && e2 > c) _city = json.Substring(c + 1, e2 - c - 1);
                }
                double la = ExtractNumber(json, "lat", 0);
                double lo = ExtractNumber(json, "lon", 0);
                if (!double.IsNaN(la)) _lat = la;
                if (!double.IsNaN(lo)) _lon = lo;

                // 液态玻璃参数
                double v;
                v = ExtractNumber(json, "matIdx", -1); if (v >= 0) _matIdx = (int)v;
                // 旧配置只有「液态玻璃 / 亚克力 / 亚克力厚」三档，现在第二档插了「透明玻璃」，旧索引要后移一位
                if (json.IndexOf("\"transTint\"", StringComparison.OrdinalIgnoreCase) < 0 && _matIdx > 0) _matIdx += 1;
                v = ExtractNumber(json, "feelIdx", -2); if (v >= -1) _feelIdx = (int)v;
                v = ExtractNumber(json, "feelScale", -1); if (v > 0) _feelScale = (float)v;
                ApplyFeel(_feelIdx);   // 先套手感预设，再用下面存的单项滑杆值覆盖
                v = ExtractNumber(json, "glassEnabled", -1); if (!double.IsNaN(v) && v >= 0) _glassP.Enabled = v > 0.5;
                v = ExtractNumber(json, "glassBlur", -1); if (v >= 0) _glassP.BlurDiv = (float)v;
                v = ExtractNumber(json, "glassRefract", -1); if (v >= 0) _glassP.RefractPower = (float)v;
                v = ExtractNumber(json, "glassBand", -1); if (v >= 0) _glassP.RefractBand = (float)v;
                v = ExtractNumber(json, "glassTint", -1); if (v >= 0) _glassP.TintAlpha = (float)v;
                v = ExtractNumber(json, "glassSat", -1); if (v >= 0) _glassP.Saturation = (float)v;
                v = ExtractNumber(json, "glassHi", -1); if (v >= 0) _glassP.Highlight = (float)v;
                v = ExtractNumber(json, "glassChroma", -1); if (v >= 0) _glassP.Chroma = (float)v;
                v = ExtractNumber(json, "glassDim", -1); if (v >= 0) _glassP.Dim = (float)v;
                v = ExtractNumber(json, "glassSharp", -1); if (v >= 0) _glassP.SharpMix = (float)v;
                v = ExtractNumber(json, "glassAlpha", -1); if (v > 0) _glassP.LayerAlpha = (float)v;

                // 亚克力材质独立参数（旧配置缺少这些键时，沿用当前玻璃启用状态和亚克力默认外观）
                v = ExtractNumber(json, "matEnabled", -1); if (v >= 0) _matP.Enabled = v > 0.5; else _matP.Enabled = _glassP.Enabled;
                v = ExtractNumber(json, "matBlur", -1); if (v >= 0) _matP.BlurDiv = (float)v;
                v = ExtractNumber(json, "matRefract", -1); if (v >= 0) _matP.RefractPower = (float)v;
                v = ExtractNumber(json, "matBand", -1); if (v >= 0) _matP.RefractBand = (float)v;
                v = ExtractNumber(json, "matTint", -1); if (v >= 0) _matP.TintAlpha = (float)v;
                v = ExtractNumber(json, "matSat", -1); if (v >= 0) _matP.Saturation = (float)v;
                v = ExtractNumber(json, "matHi", -1); if (v >= 0) _matP.Highlight = (float)v;
                v = ExtractNumber(json, "matChroma", -1); if (v >= 0) _matP.Chroma = (float)v;
                v = ExtractNumber(json, "matDim", -1); if (v >= 0) _matP.Dim = (float)v;
                v = ExtractNumber(json, "matSharp", -1); if (v >= 0) _matP.SharpMix = (float)v;

                // 透明玻璃材质独立参数（旧配置没有这些键时沿用默认的「几乎全透」外观）
                v = ExtractNumber(json, "transEnabled", -1); if (v >= 0) _transP.Enabled = v > 0.5; else _transP.Enabled = _glassP.Enabled;
                v = ExtractNumber(json, "transBlur", -1); if (v >= 0) _transP.BlurDiv = (float)v;
                v = ExtractNumber(json, "transRefract", -1); if (v >= 0) _transP.RefractPower = (float)v;
                v = ExtractNumber(json, "transBand", -1); if (v >= 0) _transP.RefractBand = (float)v;
                v = ExtractNumber(json, "transTint", -1); if (v >= 0) _transP.TintAlpha = (float)v;
                v = ExtractNumber(json, "transSat", -1); if (v >= 0) _transP.Saturation = (float)v;
                v = ExtractNumber(json, "transHi", -1); if (v >= 0) _transP.Highlight = (float)v;
                v = ExtractNumber(json, "transChroma", -1); if (v >= 0) _transP.Chroma = (float)v;
                v = ExtractNumber(json, "transDim", -1); if (v >= 0) _transP.Dim = (float)v;
                v = ExtractNumber(json, "transSharp", -1); if (v >= 0) _transP.SharpMix = (float)v;
                v = ExtractNumber(json, "transAlpha", -1); if (v > 0) _transP.LayerAlpha = (float)v;
                v = ExtractNumber(json, "matAlpha", -1); if (v > 0) _matP.LayerAlpha = (float)v;

                // 旧配置没有亚克力参数时，给一套稳定的亚克力默认值；之后完全以 mat* 持久化值为准。
                if (json.IndexOf("\"matBlur\"", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    _matP.Enabled = _glassP.Enabled;
                    _matP.BlurDiv = 12f;
                    _matP.RefractPower = 0f;
                    _matP.RefractBand = 6f;
                    _matP.TintAlpha = 0.72f;
                    _matP.Saturation = 1.05f;
                    _matP.Dim = 0f;
                    _matP.Highlight = 0.10f;
                    _matP.Chroma = 0f;
                    _matP.SharpMix = 0f;
                }

                v = ExtractNumber(json, "showMusic", -1); if (v >= 0) _showMusic = v > 0.5;

                // 外观 / 媒体 / 通知 / 系统
                v = ExtractNumber(json, "showWeather", -1); if (v >= 0) _showWeather = v > 0.5;
                v = ExtractNumber(json, "idleScale", -1); if (v >= 0.5) _idleScale = (float)v;
                v = ExtractNumber(json, "animSpeed", -1); if (v > 0) _animSpeed = (float)v;
                v = ExtractNumber(json, "accent", -1); if (v >= 0) _accentIdx = (int)v;
                string customAccentHex = ExtractString(json, "customAccent");
                if (!string.IsNullOrEmpty(customAccentHex))
                {
                    try
                    {
                        _customAccent = ColorTranslator.FromHtml(customAccentHex);
                        _hasCustomAccent = true;
                    }
                    catch { }
                }
                v = ExtractNumber(json, "showCpu", -1); if (v >= 0) _showCpu = v > 0.5;
                v = ExtractNumber(json, "showMem", -1); if (v >= 0) _showMem = v > 0.5;
                v = ExtractNumber(json, "showPower", -1); if (v >= 0) _showPower = v > 0.5;
                v = ExtractNumber(json, "showCover", -1); if (v >= 0) _showCover = v > 0.5;
                v = ExtractNumber(json, "showProgress", -1); if (v >= 0) _showProgress = v > 0.5;
                v = ExtractNumber(json, "showArtist", -1); if (v >= 0) _showArtist = v > 0.5;
                v = ExtractNumber(json, "showTime", -1); if (v >= 0) _showTime = v > 0.5;
                v = ExtractNumber(json, "showDates", -1); if (v >= 0) _showDates = v > 0.5;
                v = ExtractNumber(json, "showHistory", -1); if (v >= 0) _showHistory = v > 0.5;
                v = ExtractNumber(json, "settingsPin", -1); if (v >= 0) _settingsPin = v > 0.5;
                v = ExtractNumber(json, "lowBat", -1); if (v > 0) _lowBat = (float)v;
                v = ExtractNumber(json, "statAlpha", -1); if (v > 0) _statAlpha = (float)v;
                v = ExtractNumber(json, "expandMode", -1); if (v >= 0) _expandMode = (int)v;
                v = ExtractNumber(json, "mediaFallback", -1); if (v >= 0) _mediaFallback = v > 0.5;
                v = ExtractNumber(json, "clipNotify", -1); if (v >= 0) _clipNotify = v > 0.5;
                v = ExtractNumber(json, "powerNotify", -1); if (v >= 0) _powerNotify = v > 0.5;
                v = ExtractNumber(json, "noticeSec", -1); if (v > 0) _noticeSec = (float)v;
                v = ExtractNumber(json, "pollMs", -1); if (v > 0) _pollMs = (float)v;
                v = ExtractNumber(json, "pubLink", -1); if (v >= 0) _pubLink = v > 0.5;
                v = ExtractNumber(json, "idleSong", -1); if (v >= 0) _idleSong = v > 0.5;
            }
            catch { }
            ApplyAccent();
        }

        internal void SaveConfig()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.Append("{\r\n");
                sb.Append("  \"city\": \"" + _city + "\",\r\n");
                sb.Append("  \"lat\": " + _lat.ToString("0.000", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"lon\": " + _lon.ToString("0.000", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassEnabled\": " + (_glassP.Enabled ? "1" : "0") + ",\r\n");
                sb.Append("  \"glassBlur\": " + _glassP.BlurDiv.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassRefract\": " + _glassP.RefractPower.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassBand\": " + _glassP.RefractBand.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassTint\": " + _glassP.TintAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassSat\": " + _glassP.Saturation.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassHi\": " + _glassP.Highlight.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassChroma\": " + _glassP.Chroma.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassDim\": " + _glassP.Dim.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"glassSharp\": " + _glassP.SharpMix.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matEnabled\": " + (_matP.Enabled ? "1" : "0") + ",\r\n");
                sb.Append("  \"matBlur\": " + _matP.BlurDiv.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matRefract\": " + _matP.RefractPower.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matBand\": " + _matP.RefractBand.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matTint\": " + _matP.TintAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matSat\": " + _matP.Saturation.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matHi\": " + _matP.Highlight.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matChroma\": " + _matP.Chroma.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matDim\": " + _matP.Dim.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"matSharp\": " + _matP.SharpMix.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transEnabled\": " + (_transP.Enabled ? "1" : "0") + ",\r\n");
        sb.Append("  \"transBlur\": " + _transP.BlurDiv.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transRefract\": " + _transP.RefractPower.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transBand\": " + _transP.RefractBand.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transTint\": " + _transP.TintAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transSat\": " + _transP.Saturation.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transHi\": " + _transP.Highlight.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transChroma\": " + _transP.Chroma.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transDim\": " + _transP.Dim.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transSharp\": " + _transP.SharpMix.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"transAlpha\": " + _transP.LayerAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"matAlpha\": " + _matP.LayerAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
        sb.Append("  \"glassAlpha\": " + _glassP.LayerAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"showMusic\": " + (_showMusic ? "1" : "0") + ",\r\n");
                sb.Append("  \"showWeather\": " + (_showWeather ? "1" : "0") + ",\r\n");
                sb.Append("  \"idleScale\": " + _idleScale.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"animSpeed\": " + _animSpeed.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"accent\": " + _accentIdx + ",\r\n");
                sb.Append("  \"customAccent\": \"" + (_hasCustomAccent ? ColorTranslator.ToHtml(_customAccent) : "") + "\",\r\n");
                sb.Append("  \"showCpu\": " + (_showCpu ? "1" : "0") + ",\r\n");
                sb.Append("  \"showMem\": " + (_showMem ? "1" : "0") + ",\r\n");
                sb.Append("  \"showPower\": " + (_showPower ? "1" : "0") + ",\r\n");
                sb.Append("  \"showCover\": " + (_showCover ? "1" : "0") + ",\r\n");
                sb.Append("  \"showProgress\": " + (_showProgress ? "1" : "0") + ",\r\n");
                sb.Append("  \"showArtist\": " + (_showArtist ? "1" : "0") + ",\r\n");
                sb.Append("  \"showTime\": " + (_showTime ? "1" : "0") + ",\r\n");
                sb.Append("  \"showDates\": " + (_showDates ? "1" : "0") + ",\r\n");
                sb.Append("  \"settingsPin\": " + (_settingsPin ? "1" : "0") + ",\r\n");
                sb.Append("  \"showHistory\": " + (_showHistory ? "1" : "0") + ",\r\n");
                sb.Append("  \"lowBat\": " + _lowBat.ToString("0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"statAlpha\": " + _statAlpha.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"expandMode\": " + _expandMode + ",\r\n");
                sb.Append("  \"matIdx\": " + _matIdx + ",\r\n");
                sb.Append("  \"feelIdx\": " + _feelIdx + ",\r\n");
                sb.Append("  \"feelScale\": " + _feelScale.ToString("0.00", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"mediaFallback\": " + (_mediaFallback ? "1" : "0") + ",\r\n");
                sb.Append("  \"clipNotify\": " + (_clipNotify ? "1" : "0") + ",\r\n");
                sb.Append("  \"powerNotify\": " + (_powerNotify ? "1" : "0") + ",\r\n");
                sb.Append("  \"noticeSec\": " + _noticeSec.ToString("0.0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"pollMs\": " + _pollMs.ToString("0", CultureInfo.InvariantCulture) + ",\r\n");
                sb.Append("  \"pubLink\": " + (_pubLink ? "1" : "0") + "\r\n");
            sb.Append("  \"idleSong\": " + (_idleSong ? "1" : "0") + "\r\n");
                sb.Append("}\r\n");
                File.WriteAllText(Path.Combine(Application.StartupPath, "config.json"), sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        void OpenSettings()
        {
            if (_settings != null && !_settings.IsDisposed)
            {
                _settings.ShowNoActivate(); // 只提到前面，不抢前台焦点
                return;
            }
            _settings = null;
            _glass.Invalidate();
            _settings = new SettingsForm(this);
            _settings.ShowNoActivate();
        }

        internal void OnSettingsClosed()
        {
            _settings = null;
            try { _glass.Invalidate(); } catch { }
            ApplyNow();
        }

        /// <summary>立即展开（设置里切到「一直展开」时用）</summary>
        internal void ExpandNow()
        {
            if (_mode != Mode.Expanded) SetMode(Mode.Expanded);
        }

        internal void TestNotice()
        {
            PushNotice("info", "测试通知", "来自设置面板 · 通知管线正常");
        }

        /// <summary>离屏命中自检（完全不显示窗口）</summary>
        public void RunSettingsHitTest(string path)
        {
            try
            {
                _offline = true;
                CreateHandle();
                LoadConfig();
                SettingsForm sf = new SettingsForm(this);
                sf.HitTestTo(path);
                sf.Dispose();
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(path, "hittest error: " + ex + "\r\n", Encoding.UTF8); } catch { }
            }
        }

        /// <summary>离屏连续点击自检：不显示窗口，遍历设置页控件并输出截图/日志。</summary>
        public void RunSettingsInteractionTest(string dir)
        {
            try
            {
                _offline = true;
                CreateHandle();
                LoadConfig();
                SettingsForm sf = new SettingsForm(this);
                sf.RunInteractionSelfTest(dir);
                sf.Dispose();
            }
            catch (Exception ex)
            {
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "interaction-error.txt"), ex.ToString(), Encoding.UTF8); } catch { }
            }
        }

        /// <summary>设置面板改动后立即作用到主窗口</summary>
        internal void ApplyNow()
        {
            try { if (_glass != null) _glass.Invalidate(); } catch { }
            // 只有收起态才允许按新的收起宽度重算几何；展开态必须保留 EXP_W/EXP_H，
            // 否则在设置里改任意一项都会把“一直展开/全屏展开”的主窗几何打回收起尺寸。
            if (_mode == Mode.Idle) RetargetIdle();
            _dirty = true;
        }

        /// <summary>离屏渲染设置面板（自检用：完全不显示窗口，不打扰用户）</summary>
        public void RunSettingsShot(string path, int page)
        {
            try
            {
                _offline = true;
                CreateHandle();
                LoadConfig();
                if (FeelOverride >= 0) { ApplyFeel(FeelOverride); ApplyNow(); }
                if (MatOverride >= 0) { SetMat(MatOverride); ApplyNow(); }
                TickData();
                _temp = 11; _tmax = 13; _tmin = 8; _humidity = 56; _wcode = 2; _weatherOk = true;
                SettingsForm sf = new SettingsForm(this);
                sf.ShotPage(path, page);
                sf.Dispose();
            }
            catch (Exception ex)
            {
                try
                {
                    string lg = Path.Combine(Path.GetDirectoryName(path), "_render.log");
                    File.AppendAllText(lg, "settingsshot error: " + ex + "\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }

        // =====================================================================
        //  渲染
        // =====================================================================
        Bitmap BuildBitmap(bool withBackdrop)
        {
            int cw = (int)Math.Round(BASE_W * _scale);
            int ch = (int)Math.Round(BASE_H * _scale);
            Bitmap bmp = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(withBackdrop ? Color.FromArgb(255, 13, 15, 20) : Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(_scale, _scale);
                DrawAll(g, cw, ch);
            }
            GlassParams lp = CurP;
            if (lp.Enabled && !withBackdrop)
            {
                // 整窗送屏不透明度跟材质走：透明玻璃压得低，背后画面才真正透出来
                float la = Math.Max(0.30f, Math.Min(1f, lp.LayerAlpha));
                LiquidGlass.ApplyGlobalAlpha(bmp, (int)Math.Round(la * 255f));
                LiquidGlass.Premultiply(bmp);   // ULW 要预乘，否则边缘发白
                _glass.SetOwn(bmp, _winX + "|" + _winY + "|" + cw + "|" + ch);
            }
            return bmp;
        }

        void Render()
        {
            using (Bitmap bmp = BuildBitmap(false))
                Blit(bmp);
        }

        void Blit(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero;
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                oldBmp = SelectObject(memDc, hBmp);
                POINT src = new POINT(0, 0);
                SIZE size = new SIZE(bmp.Width, bmp.Height);
                POINT dst = new POINT(_winX, _winY);
                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.BlendOp = 0;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = 1;
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                if (hBmp != IntPtr.Zero) { SelectObject(memDc, oldBmp); DeleteObject(hBmp); }
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        void DrawAll(Graphics g, int cwPx, int chPx)
        {
            DrawGlow(g);

            RectangleF body = _geo.Rect;
            Bitmap glass = null;
            GlassParams gp = CurP;
            if (gp.Enabled)
                glass = _glass.Get(Handle, _winX, _winY, cwPx, chPx, body, _geo.R, _scale, gp, _animating, !_animating && !_dragging && _settings == null);

            using (GraphicsPath path = RRect(body, _geo.R))
            {
                if (glass != null)
                {
                    GraphicsState gs = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    g.DrawImage(glass, new RectangleF(0, 0, BASE_W, BASE_H));
                    g.Restore(gs);
                    // 玻璃顶部的镜面高光条（模拟玻璃厚度）
                    GraphicsState gs2 = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using (LinearGradientBrush hl = new LinearGradientBrush(
                        new RectangleF(body.X, body.Y, body.Width, body.Height * 0.16f),
                        Color.FromArgb(16, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    {
                        g.FillRectangle(hl, body.X, body.Y, body.Width, body.Height * 0.16f);
                    }
                    g.Restore(gs2);
                }
                else
                {
                    using (LinearGradientBrush lb = new LinearGradientBrush(
                        new RectangleF(body.X, body.Y - 1, body.Width, body.Height + 2),
                        Color.FromArgb(255, 17, 18, 23), Color.FromArgb(255, 4, 5, 7), 90f))
                    {
                        g.FillPath(lb, path);
                    }
                    GraphicsState st = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using (LinearGradientBrush hl = new LinearGradientBrush(
                        new RectangleF(body.X, body.Y, body.Width, body.Height * 0.5f),
                        Color.FromArgb(8, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    {
                        g.FillRectangle(hl, body.X, body.Y, body.Width, body.Height * 0.5f);
                    }
                    g.Restore(st);
                }

                // 不再画外沿白色描边（用户反馈不要白边）；改用极淡的内侧轮廓，几乎看不见
                float alpha = _hover ? 0.10f : 0.05f;
                using (Pen p = new Pen(Color.FromArgb((int)(alpha * 255), 255, 255, 255), 1f))
                    g.DrawPath(p, path);
            }

            float t = 1f;
            if (_animating)
            {
                float el = (float)(DateTime.Now - _animStart).TotalSeconds;
                t = el / AnimDur;
                if (t > 1f) t = 1f;
            }

            GraphicsState contentState = g.Save();
            using (GraphicsPath clip = RRect(body, _geo.R))
            {
                g.SetClip(clip, CombineMode.Intersect);
                if (_animating && _fromMode != _mode)
                {
                    float aOut = 1f - Math.Min(1f, t * 1.9f);
                    float aIn = Math.Max(0f, (t - 0.3f) / 0.7f);
                    if (aOut > 0.01f) DrawContent(g, _fromMode, aOut);
                    if (aIn > 0.01f) DrawContent(g, _mode, aIn);
                }
                else
                {
                    DrawContent(g, _mode, 1f);
                }
            }
            g.Restore(contentState);
        }

        void DrawGlow(Graphics g)
        {
            for (int i = 3; i >= 1; i--)
            {
                float e = i * 2.2f;
                using (GraphicsPath gp = RRect(new RectangleF(_geo.X - e, _geo.Y - e + 1.5f, _geo.W + e * 2, _geo.H + e * 2), _geo.R + e))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(8, 90, 200, 250)))
                    g.FillPath(b, gp);
            }
        }

        void DrawContent(Graphics g, Mode mode, float a)
        {
            if (a <= 0f) return;
            a = Math.Min(1f, a);
            if (mode == Mode.Idle) DrawIdle(g, a);
            else if (mode == Mode.Notify) DrawNotify(g, a);
            else DrawExpanded(g, a);
        }

        // ---------------- 收起态 ----------------
        void DrawIdle(Graphics g, float a)
        {
            float x = _geo.X, y = _geo.Y, w = _geo.W, h = _geo.H;
            float cy = y + h / 2f;

            // 第 1 顺位：正在放歌且还在 15 秒窗口内 —— 歌名先上场（发布不抢位）
            if (_mediaOn && _idleSong && _mPlaying && DateTime.Now < _songHold)
            {
                Color noteColor = _mPlaying ? Accent : Ink2;
                DrawGlyph(g, "note", new RectangleF(x + 16f, cy - 8f, 16f, 16f), Ca(noteColor, a));
                using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                    g.DrawString(_mTitle, _fNSub, b, new RectangleF(x + 38f, y, w - 38f - 50f, h), sf);
                using (StringFormat sf2 = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far })
                using (SolidBrush b2 = new SolidBrush(Ca(Ink3, a)))
                    g.DrawString(_clock, _fTiny, b2, new RectangleF(x + w - 54f, y, 42f, h), sf2);
                return;
            }

            // 第 2 顺位：发布中（歌名没上场时才补位），只报「正在跑的那一个应用」
            if (_pubLink && _pub.Running)
            {
                float pl = 0.5f + 0.5f * (float)Math.Sin(_breathPhase);
                using (SolidBrush gl = new SolidBrush(Ca(Warn, (0.10f + 0.14f * pl) * a)))
                    g.FillEllipse(gl, x + 19f - 4.6f, cy - 4.6f, 9.2f, 9.2f);
                using (SolidBrush dt = new SolidBrush(Ca(Warn, a)))
                    g.FillEllipse(dt, x + 19f - 3.2f, cy - 3.2f, 6.4f, 6.4f);
                DrawScrollText(g, _pub.Current.Length > 0 ? _pub.Current : "正在检查改动…",
                    _fPubNameS, Ink, new RectangleF(x + 30f, y, w - 30f - 54f, h), a, StringAlignment.Near);
                using (StringFormat sf2 = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap })
                using (SolidBrush b2 = new SolidBrush(Ca(Warn, a)))
                    g.DrawString(_pub.Badge, _fDate, b2, new RectangleF(x + w - 50f, y, 40f, h), sf2);
                return;
            }


            float pulse = 0.5f + 0.5f * (float)Math.Sin(_breathPhase);
            float r = 3.2f;
            float glowR = r + 3.0f + 2.2f * pulse;
            using (SolidBrush glow = new SolidBrush(Ca(Accent, (0.10f + 0.12f * pulse) * a)))
                g.FillEllipse(glow, x + 19f - glowR, cy - glowR, glowR * 2f, glowR * 2f);
            using (SolidBrush dot = new SolidBrush(Ca(Accent, a)))
                g.FillEllipse(dot, x + 19f - r, cy - r, r * 2f, r * 2f);

            if (!_showWeather)
            {
                using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center })
                using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                    g.DrawString(_clock, _fIdle, b, new RectangleF(x + 28f, y, w - 34f, h), sf);
                return;
            }

            using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
            using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near })
                g.DrawString(_clock, _fIdle, b, new RectangleF(x + 34f, y, 88f, h), sf);

            string right = double.IsNaN(_temp) ? "--" : string.Format("{0}°", (int)Math.Round(_temp));
            using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far })
            using (SolidBrush b = new SolidBrush(Ca(Ink2, a)))
                g.DrawString(right, _fDate, b, new RectangleF(x + w - 44f, y, 34f, h), sf);

            DrawGlyph(g, WeatherGlyph(_wcode), new RectangleF(x + w - 62f, cy - 8f, 16f, 16f), Ca(Ink2, a * 0.9f));
        }

        // ---------------- 通知态 ----------------
        void DrawNotify(Graphics g, float a)
        {
            float x = _geo.X, y = _geo.Y, w = _geo.W, h = _geo.H;
            Notice n = _notice;
            string kind = n != null ? n.Kind : "info";
            string title = n != null ? n.Title : "";
            string sub = n != null ? n.Sub : "";

            IconPlate(g, new RectangleF(x + 12f, y + (h - 36f) / 2f, 36f, 36f), kind, a);

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                    g.DrawString(title, _fNTitle, b, new RectangleF(x + 58f, y + 12f, w - 74f, 17f), sf);
                if (sub.Length > 0)
                {
                    using (SolidBrush b2 = new SolidBrush(Ca(Ink2, a)))
                        g.DrawString(sub, _fNSub, b2, new RectangleF(x + 58f, y + 31f, w - 74f, 16f), sf);
                }
            }
        }

        // ---------------- 展开态 ----------------
        void DrawExpanded(Graphics g, float a)
        {
            float x = _geo.X, y = _geo.Y, w = _geo.W, h = _geo.H;
            float p = 20f;

            SizeF cs = g.MeasureString(_clock, _fBig);
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                g.DrawString(_clock, _fBig, b, new RectangleF(x + p, y + 8f, cs.Width + 12f, 44f), sf);

            // 顶行右侧（日期 / 星期 / 齿轮）：按实测文字宽度排布，互不重叠；
            // 展开动画过程中高度还没长够时不画，避免挤成一团
            float gearCx = x + w - p - 12f;
            if (h >= 96f)
            {
                // 右上角设置齿轮（点它直接打开设置）
                DrawGear(g, gearCx, y + 22f, 10f, a, _hoverGear);

                if (_showDates)
                {
                    float right = gearCx - 20f;
                    float left = x + p + cs.Width + 14f;
                    if (right - left > 44f)
                    {
                        string dt = _dateText;
                        if (g.MeasureString(dt, _fDate).Width > right - left)
                        {
                            DateTime now = DateTime.Now;
                            dt = string.Format("{0}/{1}", now.Month, now.Day);
                        }
                        using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap })
                        {
                            using (SolidBrush b = new SolidBrush(Ca(Ink2, a)))
                                g.DrawString(dt, _fDate, b, new RectangleF(left, y + 16f, right - left, 16f), sf);
                            using (SolidBrush b2 = new SolidBrush(Ca(Ink3, a)))
                                g.DrawString(_weekText, _fWeek, b2, new RectangleF(left, y + 33f, right - left, 16f), sf);
                        }
                    }
                }
            }

            using (Pen pen = new Pen(Ca(Color.White, 0.07f * a), 1f))
                g.DrawLine(pen, x + p, y + 60f, x + w - p, y + 60f);

            DrawGlyph(g, WeatherGlyph(_wcode), new RectangleF(x + p, y + 72f, 28f, 28f), Ca(_weatherOk ? Accent : Ink3, a));
            string tempTxt = double.IsNaN(_temp) ? "--°" : string.Format("{0}°", (int)Math.Round(_temp));
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near })
            {
                using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                    g.DrawString(tempTxt, _fTemp, b, new RectangleF(x + p + 38f, y + 64f, 90f, 30f), sf);
                using (SolidBrush b2 = new SolidBrush(Ca(Ink2, a)))
                using (StringFormat sf2 = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near })
                    g.DrawString(WeatherText(_wcode), _fNSub, b2, new RectangleF(x + p + 40f, y + 95f, 120f, 18f), sf2);
            }

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near })
            {
                string hl = (double.IsNaN(_tmax) || double.IsNaN(_tmin)) ? "" :
                    string.Format("{0}° / {1}°", (int)Math.Round(_tmax), (int)Math.Round(_tmin));
                using (SolidBrush b = new SolidBrush(Ca(Ink2, a)))
                    g.DrawString(hl, _fDate, b, new RectangleF(x + w - p - 130f, y + 70f, 130f, 16f), sf);
                using (SolidBrush b2 = new SolidBrush(Ca(Ink3, a)))
                    g.DrawString(_city, _fCity, b2, new RectangleF(x + w - p - 150f, y + 88f, 150f, 16f), sf);
                string hum = double.IsNaN(_humidity) ? "" : string.Format("湿度 {0}%", (int)Math.Round(_humidity));
                using (SolidBrush b3 = new SolidBrush(Ca(Ink3, a)))
                    g.DrawString(hum, _fTiny, b3, new RectangleF(x + w - p - 150f, y + 105f, 150f, 14f), sf);
            }

            DrawMusicCard(g, x + MUSIC_CARD_X, y + MUSIC_CARD_Y, a);

            int statCount = (_showCpu ? 1 : 0) + (_showMem ? 1 : 0) + (_showPower ? 1 : 0);
            if (statCount > 0)
            {
                float gap = 8f;
                float cw = (w - p * 2f - gap * (statCount - 1)) / statCount;
                float cy2 = y + 216f, chh = 54f;
                int slot = 0;
                if (_showCpu)
                {
                    DrawStatCard(g, new RectangleF(x + p + (cw + gap) * slot, cy2, cw, chh), "CPU",
                        _cpu < 0 ? "--" : string.Format("{0}%", (int)Math.Round(_cpu)),
                        _cpu < 0 ? 0f : (float)(_cpu / 100.0), Accent, a * _statAlpha);
                    slot++;
                }
                if (_showMem)
                {
                    DrawStatCard(g, new RectangleF(x + p + (cw + gap) * slot, cy2, cw, chh), "内存",
                        _memPct < 0 ? "--" : string.Format("{0}%", (int)Math.Round(_memPct)) + " · " + string.Format("{0:0.0}G", _memUsedGB),
                        _memPct < 0 ? 0f : (float)(_memPct / 100.0), Purp, a * _statAlpha);
                    slot++;
                }
                if (_showPower)
                {
                    string batLabel = _hasBattery ? "电量" : "电源";
                    string batValue; float batPct;
                    if (_hasBattery) { batValue = string.Format("{0}%", _batteryPct); batPct = _batteryPct / 100f; }
                    else { batValue = _onAc ? "交流" : "电池"; batPct = 1f; }
                    DrawStatCard(g, new RectangleF(x + p + (cw + gap) * slot, cy2, cw, chh), batLabel, batValue, batPct,
                        (_hasBattery && _batteryPct <= _lowBat) ? Warn : Good, a * _statAlpha);
                }
            }

            float ny = y + 272f;
            // 联动 · 自动发布器：正在发布 / 刚发完的 8 秒内，占住底部这一整格（整宽）
            if (_pubLink && _pub.Live)
            {
                DrawPublishBlock(g, x + p, ny, w - p * 2f, a);
                return;
            }
            using (SolidBrush b = new SolidBrush(Ca(Ink3, a * 0.9f)))
                g.DrawString("最近动态", _fTiny, b, new RectangleF(x + p, ny, 100f, 13f));

            if (_showHistory && _history.Count > 0)
            {
                Notice top = _history[0];
                DrawGlyph(g, KindGlyph(top.Kind), new RectangleF(x + p, ny + 17f, 13f, 13f), Ca(Accent, a * 0.95f));
                string line = top.Title;
                if (top.Sub.Length > 0) line = top.Title + " · " + top.Sub;
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (SolidBrush b = new SolidBrush(Ca(Ink2, a)))
                    g.DrawString(line, _fNSub, b, new RectangleF(x + p + 19f, ny + 15f, w - p * 2f - 64f, 17f), sf);

                using (StringFormat sf2 = new StringFormat { Alignment = StringAlignment.Far })
                using (SolidBrush b2 = new SolidBrush(Ca(Ink3, a * 0.8f)))
                    g.DrawString(top.At.ToString("HH:mm"), _fTiny, b2, new RectangleF(x + w - p - 50f, ny + 16f, 50f, 15f), sf2);
            }
            else
            {
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (SolidBrush b = new SolidBrush(Ca(Ink3, a * 0.85f)))
                    g.DrawString("暂无新通知 · 复制文字或插拔电源会记在这里", _fTiny, b, new RectangleF(x + p, ny + 15f, w - p * 2f, 15f), sf);
            }
        }

        // ---------------- 联动：自动发布器进度 ----------------
        /// <summary>一行字：放得下就居中排好，放不下就横向流动（前后接一圈）</summary>
        void DrawScrollText(Graphics g, string text, Font f, Color c, RectangleF r, float a, StringAlignment align)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 1f) return;
            SizeF sz = g.MeasureString(text, f);
            bool overflow = sz.Width > r.Width + 0.5f;
            string key = text + "|" + ((int)r.Width).ToString();
            if (key != _marqueeKey) { _marqueeKey = key; _marqueePos = 0f; _marqueeW = sz.Width; }
            _marqueeOn = overflow;
            using (SolidBrush b = new SolidBrush(Ca(c, a)))
            {
                if (!overflow)
                {
                    using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = align, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(text, f, b, r, sf);
                    return;
                }
                float gap = 28f;
                GraphicsState st = g.Save();
                g.SetClip(r, CombineMode.Intersect);
                using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap })
                {
                    float yy = r.Y + r.Height / 2f;
                    g.DrawString(text, f, b, new PointF(r.X - _marqueePos, yy), sf);
                    g.DrawString(text, f, b, new PointF(r.X - _marqueePos + sz.Width + gap, yy), sf);
                }
                g.Restore(st);
            }
        }

        void DrawPublishBlock(Graphics g, float px, float py, float pw, float a)
        {
            bool run = _pub.Running;
            int fails = _pub.Fail;
            Color bar = (run || fails > 0) ? Warn : Good;

            // 一行标题：整宽铺满，右侧是「点我查看 / 打开」；有没改完的也写在标题里
            string head = run
                ? ("自动发布器 · 发布中 " + _pub.Badge + (fails > 0 ? (" · " + fails + " 个没改完") : ""))
                : (fails > 0
                    ? ("自动发布器 · " + fails + " 个没改完")
                    : ("自动发布器 · " + (_pub.Version.Length > 0 ? "已发布 " + _pub.Version : "本轮完成")));
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush b = new SolidBrush(Ca(bar, a)))
                g.DrawString(head, _fPubHead, b, new RectangleF(px, py, pw - 62f, 16f), sf);

            using (StringFormat sf2 = new StringFormat { Alignment = StringAlignment.Far })
            using (SolidBrush b2 = new SolidBrush(Ca(Ink3, a * 0.85f)))
                g.DrawString(run ? "点我查看" : "打开", _fPubHead, b2, new RectangleF(px + pw - 62f, py, 62f, 16f), sf2);

            // 第二行：正在跑的那一个应用名，一个一条，放不下就流动
            float barY = py + 44f;
            float nameH = 22f;
            float nameY = py + 17f;
            string name = run
                ? (_pub.Current.Length > 0 ? _pub.Current : "正在检查改动…")
                : (fails > 0 ? _pub.FailNames : (_pub.TotalShown > 0 ? ("全部 " + _pub.TotalShown + " 个项目已跑完") : (_pub.Text.Length > 0 ? _pub.Text : "待命")));
            if (fails > 0 && _pub.FailNames.Length == 0) name = "有 " + fails + " 个没改完";
            DrawScrollText(g, name, _fPubName, (fails > 0 && !run) ? Warn : (run ? Ink : Ink2),
                new RectangleF(px, nameY, pw, nameH), a, StringAlignment.Near);

            RectangleF track = new RectangleF(px, barY, pw, 3f);
            using (GraphicsPath tp = RRect(track, 1.5f))
            using (SolidBrush tb = new SolidBrush(Ca(Color.White, 0.10f * a)))
                g.FillPath(tb, tp);
            float ratio = run ? (float)_pub.DoneShown / (float)_pub.TotalShown : 1f;
            if (ratio < 0f) ratio = 0f;
            if (ratio > 1f) ratio = 1f;
            float fw = Math.Max(3f, track.Width * ratio);
            RectangleF fill = new RectangleF(track.X, track.Y, fw, track.Height);
            using (GraphicsPath fp = RRect(fill, 1.5f))
            using (LinearGradientBrush fb = new LinearGradientBrush(fill, Ca(bar, 0.95f * a), Ca(Color.FromArgb(255, 255, 190, 90), 0.95f * a), 0f))
                g.FillPath(fb, fp);
        }

        bool HitPublishBlock(int clientX, int clientY)
        {
            if (_mode != Mode.Expanded || !_pubLink || !_pub.Live) return false;
            float px = clientX / _scale - _geo.X;
            float py = clientY / _scale - _geo.Y;
            return px >= 14f && px <= _geo.W - 14f && py >= 272f && py <= _geo.H - 6f;
        }

        void OpenAutoPublisher()
        {
            try { System.Diagnostics.Process.Start(@"D:\自动发布器\AutoPublisher.exe"); }
            catch { }
        }

        // ---------------- 音乐卡 ----------------
        void DrawMusicCard(Graphics g, float cx, float cy, float a)
        {
            RectangleF card = new RectangleF(cx, cy, MUSIC_CARD_W, MUSIC_CARD_H);
            using (GraphicsPath path = RRect(card, 14f))
            {
                using (SolidBrush bg = new SolidBrush(Ca(Color.FromArgb(255, 8, 10, 16), 0.34f * a)))
                    g.FillPath(bg, path);
                using (Pen pen = new Pen(Ca(Color.White, 0.10f * a), 1f))
                    g.DrawPath(pen, path);
            }

            RectangleF cover = new RectangleF(cx + 12f, cy + 14f, 44f, 44f);
            float tx0 = _showCover ? cx + 66f : cx + 16f;
            float titleW = _showCover ? 150f : 200f;
            if (_showCover)
            {
                using (GraphicsPath cp = RRect(cover, 13f))
                {
                    using (LinearGradientBrush lb = new LinearGradientBrush(cover,
                        Ca(Color.FromArgb(255, 110, 100, 255), a), Ca(Color.FromArgb(255, 30, 130, 220), a), 50f))
                        g.FillPath(lb, cp);

                    GraphicsState cst = g.Save();
                    g.SetClip(cp, CombineMode.Intersect);
                    using (SolidBrush hi = new SolidBrush(Ca(Color.White, 0.16f * a)))
                        g.FillEllipse(hi, cover.X + 24f, cover.Y - 12f, 42f, 34f);
                    g.Restore(cst);
                }
                DrawGlyph(g, "note", new RectangleF(cover.X + 13f, cover.Y + 13f, 18f, 18f), Ca(Color.White, a));
            }

            if (!_mediaOn)
            {
                using (SolidBrush b = new SolidBrush(Ca(Ink2, a)))
                    g.DrawString("暂无正在播放的音乐", _fSong, b, new RectangleF(tx0, cy + 16f, 200f, 18f));
                string hint = string.IsNullOrEmpty(_mediaFail)
                    ? "QQ 音乐 / 网易云播放后自动显示"
                    : ("媒体服务未连接：" + _mediaFail);
                using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                using (SolidBrush b2 = new SolidBrush(Ca(Ink3, a * 0.8f)))
                    g.DrawString(hint, _fTiny, b2, new RectangleF(tx0, cy + 38f, 224f, 16f), sf);
                DrawTransportButtons(g, cx, cy, a, false);
                return;
            }

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                    g.DrawString(string.IsNullOrEmpty(_mTitle) ? "未知曲目" : _mTitle, _fSong, b,
                        new RectangleF(tx0, _showArtist ? cy + 11f : cy + 20f, titleW, 17f), sf);
                if (_showArtist)
                {
                    string sub = string.IsNullOrEmpty(_mArtist) ? "未知歌手" : _mArtist;
                    using (SolidBrush b2 = new SolidBrush(Ca(Ink2, a)))
                        g.DrawString(sub, _fArtist, b2, new RectangleF(tx0, cy + 29f, titleW - 38f, 15f), sf);
                }
            }

            if (_showTime)
            {
                string tstr = FormatTime(_mPos) + " / " + (_mDur > 0.5 ? FormatTime(_mDur) : "--:--");
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Far })
                using (SolidBrush b = new SolidBrush(Ca(Ink3, a * 0.9f)))
                    g.DrawString(tstr, _fTiny, b, new RectangleF(cx + 180f, cy + 29f, 44f, 15f), sf);
            }

            double dur = _mDur > 0.5 ? _mDur : 0;
            double pos = _mPos;
            if (_mPlaying && _mPosStamp != DateTime.MinValue)
                pos += (DateTime.Now - _mPosStamp).TotalSeconds;
            if (dur > 0 && pos > dur) pos = dur;
            if (pos < 0) pos = 0;
            float ratio = dur > 0 ? (float)(pos / dur) : 0f;

            if (_showProgress)
            {
                RectangleF bar = new RectangleF(tx0, cy + 55f, 162f, 3f);
                using (GraphicsPath bp = RRect(bar, 1.5f))
                using (SolidBrush bgb = new SolidBrush(Ca(Color.White, 0.10f * a)))
                    g.FillPath(bgb, bp);
                float fw = Math.Max(0f, Math.Min(1f, ratio)) * bar.Width;
                if (fw > 1.5f)
                {
                    RectangleF fr = new RectangleF(bar.X, bar.Y, Math.Max(fw, 8f), bar.Height);
                    using (GraphicsPath fp = RRect(fr, 1.5f))
                    using (LinearGradientBrush fb = new LinearGradientBrush(fr, Ca(Accent, 0.95f * a), Ca(Color.FromArgb(255, 120, 110, 255), 0.95f * a), 0f))
                        g.FillPath(fb, fp);
                    using (SolidBrush knob = new SolidBrush(Ca(Color.White, 0.85f * a)))
                        g.FillEllipse(knob, bar.X + fw - 2.4f, bar.Y - 0.7f, 4.8f, 4.8f);
                }
            }

            DrawTransportButtons(g, cx, cy, a, true);
        }

        void DrawTransportButtons(Graphics g, float cx, float cy, float a, bool enabled)
        {
            float[] rs = { 13f, 16f, 13f };
            for (int i = 0; i < 3; i++)
            {
                float px = cx + BtnCenters[i].X;
                float py = cy + BtnCenters[i].Y;
                bool isMain = i == 1;
                bool hot = enabled && _hoverCmd == i + 1;
                float alpha = enabled ? a : a * 0.45f;

                if (isMain)
                {
                    using (SolidBrush bb = new SolidBrush(Ca(Accent2, (enabled ? 0.95f : 0.30f) * alpha * (hot ? 1f : 0.90f))))
                        g.FillEllipse(bb, px - rs[i], py - rs[i], rs[i] * 2f, rs[i] * 2f);
                }
                else
                {
                    using (SolidBrush bb = new SolidBrush(Ca(Color.White, (hot ? 0.16f : 0.08f) * alpha)))
                        g.FillEllipse(bb, px - rs[i], py - rs[i], rs[i] * 2f, rs[i] * 2f);
                }

                Color fg = isMain ? Ca(Color.White, alpha) : Ca(Ink, 0.9f * alpha);
                if (i == 1)
                {
                    if (_mPlaying) DrawPauseIcon(g, px, py, 9f, fg);
                    else DrawPlayIcon(g, px, py, 9.5f, fg);
                }
                else if (i == 0) DrawPrevIcon(g, px, py, 8.5f, fg);
                else DrawNextIcon(g, px, py, 8.5f, fg);
            }
        }

        void DrawPlayIcon(Graphics g, float cx, float cy, float s, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                PointF[] pts = { new PointF(cx - s * 0.40f, cy - s * 0.62f), new PointF(cx + s * 0.66f, cy), new PointF(cx - s * 0.40f, cy + s * 0.62f) };
                g.FillPolygon(b, pts);
            }
        }

        void DrawPauseIcon(Graphics g, float cx, float cy, float s, Color c)
        {
            float bw = s * 0.30f, bh = s * 1.20f;
            using (GraphicsPath p1 = RRect(new RectangleF(cx - s * 0.48f, cy - bh / 2f, bw, bh), bw * 0.35f))
            using (GraphicsPath p2 = RRect(new RectangleF(cx + s * 0.18f, cy - bh / 2f, bw, bh), bw * 0.35f))
            using (SolidBrush b = new SolidBrush(c))
            {
                g.FillPath(b, p1);
                g.FillPath(b, p2);
            }
        }

        void DrawPrevIcon(Graphics g, float cx, float cy, float s, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                g.FillRectangle(b, cx - s * 0.92f, cy - s * 0.58f, s * 0.22f, s * 1.16f);
                PointF[] pts = { new PointF(cx + s * 0.74f, cy - s * 0.58f), new PointF(cx + s * 0.74f, cy + s * 0.58f), new PointF(cx - s * 0.56f, cy) };
                g.FillPolygon(b, pts);
            }
        }

        void DrawNextIcon(Graphics g, float cx, float cy, float s, Color c)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                g.FillRectangle(b, cx + s * 0.70f, cy - s * 0.58f, s * 0.22f, s * 1.16f);
                PointF[] pts = { new PointF(cx - s * 0.74f, cy - s * 0.58f), new PointF(cx - s * 0.74f, cy + s * 0.58f), new PointF(cx + s * 0.56f, cy) };
                g.FillPolygon(b, pts);
            }
        }

        static string FormatTime(double sec)
        {
            if (sec < 0) sec = 0;
            int total = (int)Math.Round(sec);
            return string.Format("{0}:{1:00}", total / 60, total % 60);
        }

        void DrawStatCard(Graphics g, RectangleF r, string label, string value, float pct, Color tint, float a)
        {
            using (GraphicsPath path = RRect(r, 11f))
            {
                using (SolidBrush bg = new SolidBrush(Ca(Color.FromArgb(255, 8, 10, 16), 0.34f * a)))
                    g.FillPath(bg, path);
                using (Pen pen = new Pen(Ca(Color.White, 0.09f * a), 1f))
                    g.DrawPath(pen, path);
            }
            using (SolidBrush b = new SolidBrush(Ca(Ink3, a)))
                g.DrawString(label, _fLabel, b, new RectangleF(r.X + 10f, r.Y + 7f, r.Width - 20f, 13f));
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush b = new SolidBrush(Ca(Ink, a)))
                g.DrawString(value, _fValue, b, new RectangleF(r.X + 10f, r.Y + 21f, r.Width - 16f, 20f), sf);

            RectangleF bar = new RectangleF(r.X + 10f, r.Bottom - 12f, r.Width - 20f, 3f);
            using (GraphicsPath bp = RRect(bar, 1.5f))
            using (SolidBrush bgb = new SolidBrush(Ca(Color.White, 0.08f * a)))
                g.FillPath(bgb, bp);
            float fw = Math.Max(0f, Math.Min(1f, pct)) * bar.Width;
            if (fw > 1.5f)
            {
                using (GraphicsPath fp = RRect(new RectangleF(bar.X, bar.Y, fw, bar.Height), 1.5f))
                using (SolidBrush fb = new SolidBrush(Ca(tint, 0.92f * a)))
                    g.FillPath(fb, fp);
            }
        }

        void IconPlate(Graphics g, RectangleF r, string kind, float a)
        {
            using (GraphicsPath path = RRect(r, 11f))
            using (LinearGradientBrush lb = new LinearGradientBrush(r, Ca(Accent2, 0.38f * a), Ca(Color.FromArgb(255, 80, 40, 190), 0.32f * a), 45f))
                g.FillPath(lb, path);
            DrawGlyph(g, KindGlyph(kind), new RectangleF(r.X + 9f, r.Y + 9f, 18f, 18f), Ca(Color.White, a));
        }

        static string KindGlyph(string kind)
        {
            if (kind == "clip") return "clip";
            if (kind == "power") return "bolt";
            if (kind == "weather") return "sun";
            if (kind == "media") return "note";
            return "spark";
        }

        // =====================================================================
        //  图形工具
        // =====================================================================
        static Color Ca(Color c, float a)
        {
            int al = (int)Math.Round(Math.Max(0f, Math.Min(1f, a)) * c.A);
            return Color.FromArgb(al, c.R, c.G, c.B);
        }

        static GraphicsPath RRect(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(r);
                path.CloseFigure();
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        void DrawGlyph(Graphics g, string kind, RectangleF r, Color color)
        {
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Min(r.Width, r.Height);
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float u = s / 24f;

            using (Pen pen = new Pen(color, Math.Max(1.1f, 1.6f * u)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                using (SolidBrush br = new SolidBrush(color))
                {
                    switch (kind)
                    {
                        case "sun":
                            g.FillEllipse(br, cx - 5f * u, cy - 5f * u, 10f * u, 10f * u);
                            for (int i = 0; i < 8; i++)
                            {
                                double ang = i * Math.PI / 4.0;
                                g.DrawLine(pen,
                                    cx + (float)Math.Cos(ang) * 7.6f * u, cy + (float)Math.Sin(ang) * 7.6f * u,
                                    cx + (float)Math.Cos(ang) * 10.4f * u, cy + (float)Math.Sin(ang) * 10.4f * u);
                            }
                            break;

                        case "suncloud":
                        {
                            using (GraphicsPath cloud = CloudPath(cx - 1.2f * u, cy + 1.8f * u, u))
                            {
                                GraphicsState s1 = g.Save();
                                using (Region rg = new Region())
                                {
                                    rg.MakeInfinite();
                                    rg.Exclude(cloud);
                                    g.SetClip(rg, CombineMode.Intersect);
                                    g.FillEllipse(br, cx + 5.0f * u, cy - 11.0f * u, 6.2f * u, 6.2f * u);
                                }
                                g.Restore(s1);
                                using (SolidBrush fb = new SolidBrush(color))
                                    g.FillPath(fb, cloud);
                            }
                        }
                        break;

                        case "cloud":
                        {
                            using (GraphicsPath cloud = CloudPath(cx - 1.2f * u, cy + 1.4f * u, u))
                            using (SolidBrush fb = new SolidBrush(color))
                                g.FillPath(fb, cloud);
                        }
                        break;

                        case "rain":
                        {
                            using (GraphicsPath cloud = CloudPath(cx - 1.2f * u, cy - 2.4f * u, u))
                            using (SolidBrush fb = new SolidBrush(color))
                                g.FillPath(fb, cloud);
                            using (Pen rp = new Pen(color, Math.Max(1.1f, 1.5f * u)))
                            {
                                rp.StartCap = LineCap.Round;
                                rp.EndCap = LineCap.Round;
                                for (int i = -1; i <= 1; i++)
                                    g.DrawLine(rp, cx + i * 4.4f * u - 0.6f * u, cy + 6.8f * u, cx + i * 4.4f * u - 2.2f * u, cy + 10.8f * u);
                            }
                        }
                        break;

                        case "snow":
                        {
                            using (GraphicsPath cloud = CloudPath(cx - 1.2f * u, cy - 2.4f * u, u))
                            using (SolidBrush fb = new SolidBrush(color))
                                g.FillPath(fb, cloud);
                            for (int i = -1; i <= 1; i++)
                                g.FillEllipse(br, cx + i * 4.4f * u - 1.1f * u, cy + 8.4f * u, 2.2f * u, 2.2f * u);
                        }
                        break;

                        case "storm":
                        {
                            using (GraphicsPath cloud = CloudPath(cx - 1.2f * u, cy - 2.4f * u, u))
                            using (SolidBrush fb = new SolidBrush(color))
                                g.FillPath(fb, cloud);
                            PointF[] zig = { new PointF(cx + 1.0f * u, cy + 2.6f * u), new PointF(cx - 2.4f * u, cy + 7.4f * u), new PointF(cx + 0.4f * u, cy + 7.4f * u), new PointF(cx - 1.4f * u, cy + 11.0f * u) };
                            g.FillPolygon(br, zig);
                        }
                        break;

                        case "fog":
                            for (int i = -1; i <= 1; i++)
                                g.DrawLine(pen, cx - 8.4f * u, cy + i * 4.4f * u, cx + 8.4f * u, cy + i * 4.4f * u);
                            break;

                        case "bolt":
                            PointF[] bz = { new PointF(cx + 1.8f * u, cy - 10f * u), new PointF(cx - 5.4f * u, cy + 1.8f * u), new PointF(cx - 0.6f * u, cy + 1.8f * u), new PointF(cx - 2.6f * u, cy + 10f * u), new PointF(cx + 5.6f * u, cy - 2.4f * u), new PointF(cx + 0.4f * u, cy - 2.4f * u) };
                            g.FillPolygon(br, bz);
                            break;

                        case "clip":
                        {
                            using (Pen p2 = new Pen(color, Math.Max(1.1f, 1.5f * u)))
                            {
                                p2.StartCap = LineCap.Round;
                                p2.EndCap = LineCap.Round;
                                using (GraphicsPath cp = RRect(new RectangleF(cx - 5.4f * u, cy - 7.4f * u, 10.8f * u, 15f * u), 2.4f * u))
                                    g.DrawPath(p2, cp);
                                g.DrawLine(p2, cx - 2.8f * u, cy - 9.2f * u, cx + 2.8f * u, cy - 9.2f * u);
                            }
                        }
                        break;

                        case "note":
                        {
                            g.FillEllipse(br, cx - 4.6f * u, cy + 2.6f * u, 7.0f * u, 5.2f * u);
                            using (Pen p3 = new Pen(color, Math.Max(1.2f, 1.9f * u)))
                            {
                                p3.StartCap = LineCap.Round;
                                p3.EndCap = LineCap.Round;
                                g.DrawLine(p3, cx + 2.2f * u, cy + 5.0f * u, cx + 2.2f * u, cy - 8.6f * u);
                                using (GraphicsPath flag = new GraphicsPath())
                                {
                                    flag.AddBezier(cx + 2.2f * u, cy - 8.6f * u, cx + 7.8f * u, cy - 6.2f * u, cx + 7.4f * u, cy - 2.8f * u, cx + 3.2f * u, cy - 1.8f * u);
                                    g.DrawPath(p3, flag);
                                }
                            }
                        }
                        break;

                        case "spark":
                            g.FillEllipse(br, cx - 3f * u, cy - 3f * u, 6f * u, 6f * u);
                            g.FillEllipse(br, cx + 4.4f * u, cy - 6.6f * u, 3f * u, 3f * u);
                            break;

                        default:
                            g.FillEllipse(br, cx - 3.4f * u, cy - 3.4f * u, 6.8f * u, 6.8f * u);
                            break;
                    }
                }
            }
            g.Restore(st);
        }

        static void DrawCloud(Graphics g, Brush br, float cx, float cy, float u)
        {
            using (GraphicsPath p = CloudPath(cx, cy, u))
                g.FillPath(br, p);
        }

        static GraphicsPath CloudPath(float cx, float cy, float u)
        {
            GraphicsPath p = new GraphicsPath();
            p.FillMode = FillMode.Winding;
            using (GraphicsPath body = RRect(new RectangleF(cx - 8.3f * u, cy + 0.6f * u, 16.6f * u, 4.8f * u), 2.4f * u))
                p.AddPath(body, false);
            p.AddEllipse(cx - 8.7f * u, cy - 3.5f * u, 6.4f * u, 6.4f * u);
            p.AddEllipse(cx - 4.8f * u, cy - 5.4f * u, 10.8f * u, 10.8f * u);
            return p;
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            string[] argv = Environment.GetCommandLineArgs();
            string renderPath = null;
            string settingsShot = null;
            string settingsTest = null;
            string hitTest = null;
            string hoverTest = null;
            foreach (string a in argv)
            {
                if (a.StartsWith("-render:", StringComparison.OrdinalIgnoreCase)) renderPath = a.Substring(8);
                if (a.StartsWith("-settingsshot:", StringComparison.OrdinalIgnoreCase)) settingsShot = a.Substring(14);
                if (a.StartsWith("-settingstest:", StringComparison.OrdinalIgnoreCase)) settingsTest = a.Substring(14);
                if (a.StartsWith("-hittest:", StringComparison.OrdinalIgnoreCase)) hitTest = a.Substring(9);
                if (a.StartsWith("-hovertest:", StringComparison.OrdinalIgnoreCase)) hoverTest = a.Substring(11);
                if (a.StartsWith("-feel:", StringComparison.OrdinalIgnoreCase)) int.TryParse(a.Substring(6), out IslandForm.FeelOverride);
                if (a.StartsWith("-mat:", StringComparison.OrdinalIgnoreCase)) int.TryParse(a.Substring(5), out IslandForm.MatOverride);
                if (a.StartsWith("-glassdbg:", StringComparison.OrdinalIgnoreCase)) IslandForm.GlassDbgOverride = a.Substring(10);
                if (a.StartsWith("-glass:", StringComparison.OrdinalIgnoreCase))
                {
                    try { LiquidGlass.CapOverride = (Bitmap)Image.FromFile(a.Substring(7)); }
                    catch { LiquidGlass.CapOverride = null; }
                }
            }

            if (hoverTest != null)
            {
                IslandForm vf = new IslandForm();
                vf.RunHoverTest(hoverTest);
                return;
            }

            if (hitTest != null)
            {
                IslandForm hf = new IslandForm();
                hf.RunSettingsHitTest(hitTest);
                return;
            }

            if (settingsTest != null)
            {
                IslandForm testForm = new IslandForm();
                testForm.RunSettingsInteractionTest(settingsTest);
                return;
            }

            if (settingsShot != null)
            {
                int page = 0;
                foreach (string a in argv)
                    if (a.StartsWith("-page:", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(a.Substring(6), out page);
                IslandForm sf0 = new IslandForm();
                sf0.RunSettingsShot(settingsShot, page);
                return;
            }

            // 离屏渲染：完全不显示窗口，画完直接存 PNG（自检用，不打扰用户）
            if (renderPath != null)
            {
                IslandForm f = new IslandForm();
                f.RunOffscreen(renderPath,
                    Array.IndexOf(argv, "-demo") >= 0,
                    Array.IndexOf(argv, "-expand") >= 0,
                    Array.IndexOf(argv, "-notify") >= 0);
                return;
            }

            bool created;
            using (Mutex mtx = new Mutex(true, "DynamicIsland.SingleInstance.v1", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new IslandForm());
            }
        }
    }
}
