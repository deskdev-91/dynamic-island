using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DynamicIslandApp
{
    /// <summary>灵动岛设置：左侧页签 + 右侧内容，自绘 UI + 液态玻璃背景，改动实时生效。</summary>
    internal sealed class SettingsForm : Form
    {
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

        // ---------- 布局（逻辑像素） ----------
        const float W = 620f, H = 786f, R = 26f;
        const float SIDE = 158f;              // 左页签栏宽
        const float CX0 = SIDE + 26f;         // 内容左边界
        const float CW = W - CX0 - 26f;       // 内容宽
        const float TOPY = 104f;              // 内容起始
        const float BOTY = H - 64f;           // 底部按钮顶

        sealed class Row
        {
            public int Kind;      // 0=开关 1=滑杆 2=说明 3=按钮 4=配色 5=分节标题
            public float Y, Ht;
            public string Label = "";
            public string Sub = "";
            public Func<bool> GetB; public Action<bool> SetB;
            public Func<float> GetF; public Action<float> SetF;
            public float Min, Max; public string Fmt = "0.00";
            public Action Click;
            public string[] Options;
            public Func<int> GetI; public Action<int> SetI;
        }

        sealed class Page
        {
            public string Name = "";
            public string Desc = "";
            public List<Row> Rows = new List<Row>();
        }

        readonly IslandForm _host;
        readonly LiquidGlass _glass = new LiquidGlass();

        // 设置面板自己的背景材质：固定亚克力（强模糊 + 深色 tint），
        // 不跟随「液态玻璃」页的参数，避免调那些滑杆时把面板自己也调糊/调透
        readonly GlassParams _acrP = BuildAcrylic();

        static GlassParams BuildAcrylic()
        {
            GlassParams p = new GlassParams();
            p.Enabled = true;
            p.BlurDiv = 14f;      // 亚克力：强模糊，背后只剩一团色块
            p.RefractPower = 0f;  // 不做折射（那是液态玻璃）
            p.RefractBand = 6f;
            p.TintAlpha = 0.90f;  // 近乎不透明，只透一点点色
            p.Saturation = 1.00f;
            p.Dim = 0.30f;        // 再压一层暗，保证上面白字绝对清楚
            p.Highlight = 0.06f;
            p.Chroma = 0f;
            p.SharpMix = 0f;
            p.Tint = Color.FromArgb(255, 8, 9, 12);
            return p;
        }
        readonly List<Page> _pages = new List<Page>();
        int _page;
        string _offlinePath;

        float _scale = 1f;
        int _winX, _winY;
        int _dragIndex = -1;
        int _hoverIndex = -1;
        int _hoverTab = -2;
        int _hoverSwatch = -1;
        bool _hoverClose, _hoverReset, _hoverDone, _hoverPin, _hoverHide;
        bool _pin;   // 图钉：钉住=总在最前；不钉=点抖音就退到后面
        bool _dragging;
        Point _dragStart;
        int _dragWinX, _dragWinY;
        System.Windows.Forms.Timer _tick;

        Font _fTitle, _fDesc, _fGroup, _fLabel, _fValue, _fBtn, _fHint, _fTab, _fInfo;

        static readonly Color Ink = Color.FromArgb(255, 246, 248, 251);
        static readonly Color Ink2 = Color.FromArgb(255, 172, 180, 192);
        static readonly Color Ink3 = Color.FromArgb(255, 128, 136, 150);

        GlassParams P { get { return _host._glassP; } }
        GlassParams MP { get { return _host._matP; } }
        GlassParams TP { get { return _host._transP; } }

        public SettingsForm(IslandForm host)
        {
            _host = host;

            FormBorderStyle = FormBorderStyle.None;
            // 放任务栏：万一被别的窗口盖住，点任务栏按钮就能把它叫回来
            ShowInTaskbar = true;
            _pin = host._settingsPin;
            // 不再 TopMost：点抖音它就退到后面去，需要时再点齿轮/托盘提上来
            TopMost = false;
            StartPosition = FormStartPosition.Manual;
            Text = "灵动岛 设置";
            BackColor = Color.Black;
            KeyPreview = true;
            DoubleBuffered = true;
            BuildPages();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000; // WS_EX_LAYERED
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE：点它也不会抢前台焦点
                return cp;
            }
        }

        // 显示时不激活：打开设置不会把正在播放/刷的窗口切到后台
        protected override bool ShowWithoutActivation { get { return true; } }

        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1);
        static readonly IntPtr HWND_NOTOPMOST = (IntPtr)(-2);
        System.Windows.Forms.Timer _untop;

        // 鼠标点在面板上也别激活窗口；MA_NOACTIVATE 让这一下点击照常传进来（不会丢第一下）
        /// <summary>
        /// 打开时浮到最前 0.9 秒让你看见它，然后自动取消置顶 ——
        /// 之后你点抖音，它就退到后面，不会一直压着；全程不激活、不抢焦点。
        /// 面板在任务栏有按钮，想找回来点一下就出来。
        /// </summary>
        internal void ShowNoActivate()
        {
            if (!Visible) Show();
            if (Handle == IntPtr.Zero) return;

            ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE

            if (_pin)
            {
                // 钉住了就一直浮在最前
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                return;
            }

            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);

            if (_untop == null)
            {
                _untop = new System.Windows.Forms.Timer();
                _untop.Interval = 900;
                _untop.Tick += delegate
                {
                    _untop.Stop();
                    if (!IsDisposed && Handle != IntPtr.Zero)
                        SetWindowPos(Handle, HWND_NOTOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                };
            }
            _untop.Stop();
            _untop.Start();

            // 不等待 120ms 定时器：显示后立即补一帧，避免外部窗口唤起时首帧错位。
            Render();
            BeginInvoke((MethodInvoker)delegate { if (!IsDisposed && Visible) Render(); });
        }

        // =====================================================================
        //  页面构建
        // =====================================================================
        void BuildPages()
        {
            _pages.Clear();

            // ---- 0 外观 ----
            Page p = NewPage("外观", "胶囊材质、主题色、收起尺寸与卡片内容");
            float y = TOPY;
            y = AddGroup(p, y, "胶囊材质（点一下切换）");
            y = AddSegmented(p, y, IslandForm.MatNames,
                delegate { return _host._matIdx; },
                delegate(int i) { _host.SetMat(i); });
            y = AddGroup(p, y + 6f, "主题色");
            Row sw = new Row();
            sw.Kind = 4; sw.Label = "强调色"; sw.Y = y; sw.Ht = 62f;
            p.Rows.Add(sw); y += 62f;
            y = AddSlider(p, y, "收起态宽度", 0.70f, 1.60f, "0.00",
                delegate { return _host._idleScale; }, delegate(float v) { _host._idleScale = v; });
            y = AddSlider(p, y, "动画速度", 0.50f, 2.50f, "0.00",
                delegate { return _host._animSpeed; }, delegate(float v) { _host._animSpeed = v; });
            y = AddGroup(p, y + 4f, "显示内容");
            y = AddToggle(p, y, "显示天气", delegate { return _host._showWeather; }, delegate(bool v) { _host._showWeather = v; });
            y = AddToggle(p, y, "显示日期与星期", delegate { return _host._showDates; }, delegate(bool v) { _host._showDates = v; });
            y = AddToggle(p, y, "显示专辑封面", delegate { return _host._showCover; }, delegate(bool v) { _host._showCover = v; });
            y = AddToggle(p, y, "显示播放进度", delegate { return _host._showProgress; }, delegate(bool v) { _host._showProgress = v; });
            y = AddGroup(p, y + 6f, "展开方式");
            y = AddSegmented(p, y, IslandForm.ExpandNames,
                delegate { return _host._expandMode; },
                delegate(int i) { _host._expandMode = i; if (i == 2) _host.ExpandNow(); });
            _pages.Add(p);

            // ---- 1 液态玻璃 ----
            p = NewPage("液态玻璃", "真实透出背后画面 · 模糊 + 折射 + 色散");
            y = TOPY;
            y = AddToggle(p, y, "启用液态玻璃（关掉则纯深色卡片）", delegate { return P.Enabled; }, delegate(bool v) { P.Enabled = v; });
            y = AddGroup(p, y + 2f, "手感预设（液态玻璃时生效，点一下套用整组参数）");
            y = AddSegmented(p, y, IslandForm.FeelNames,
                delegate { return _host._feelIdx; },
                delegate(int i) { _host.ApplyFeel(i); });
            y = AddSlider(p, y, "手感强度（折射/色散整体缩放）", 0.60f, 1.40f, "0.00",
                delegate { return _host._feelScale; },
                delegate(float v) { _host._feelScale = v; _host.ApplyFeel(_host._feelIdx); });
            y = AddSlider(p, y, "模糊程度（越左越清晰）", 2f, 16f, "0.0",
                delegate { return P.BlurDiv; }, delegate(float v) { P.BlurDiv = v; });
            y = AddSlider(p, y, "折射强度", 0f, 1.8f, "0.00",
                delegate { return P.RefractPower; }, delegate(float v) { P.RefractPower = v; });
            y = AddSlider(p, y, "折射带宽度", 6f, 46f, "0",
                delegate { return P.RefractBand; }, delegate(float v) { P.RefractBand = v; });
            y = AddSlider(p, y, "玻璃浓度（越左越透）", 0.05f, 0.95f, "0.00",
                delegate { return P.TintAlpha; }, delegate(float v) { P.TintAlpha = v; });
            y = AddSlider(p, y, "背景饱和度", 0.50f, 2.60f, "0.00",
                delegate { return P.Saturation; }, delegate(float v) { P.Saturation = v; });
            y = AddSlider(p, y, "边缘高光", 0f, 2f, "0.00",
                delegate { return P.Highlight; }, delegate(float v) { P.Highlight = v; });
            y = AddSlider(p, y, "边缘色散", 0f, 1.5f, "0.00",
                delegate { return P.Chroma; }, delegate(float v) { P.Chroma = v; });
            y = AddSlider(p, y, "边缘清晰层（清晰度）", 0f, 2.0f, "0.00",
                delegate { return P.SharpMix; }, delegate(float v) { P.SharpMix = v; });
            y = AddSlider(p, y, "整体压暗", 0f, 1f, "0.00",
                delegate { return P.Dim; }, delegate(float v) { P.Dim = v; });
            _pages.Add(p);

            // ---- 2 透明玻璃参数（独立于液态玻璃页，切材质不会串值） ----
            p = NewPage("透明玻璃", "几乎不遮挡背后画面 · 只留一点模糊与边缘折射");
            y = TOPY;
            y = AddToggle(p, y, "启用透明玻璃材质", delegate { return TP.Enabled; }, delegate(bool v) { TP.Enabled = v; });
            y = AddGroup(p, y + 2f, "透明玻璃外观（切换到透明玻璃材质时使用）");
            y = AddSlider(p, y, "模糊程度（越左越清晰）", 1f, 12f, "0.0",
                delegate { return TP.BlurDiv; }, delegate(float v) { TP.BlurDiv = v; });
            y = AddSlider(p, y, "玻璃浓度（越左越透）", 0.02f, 0.60f, "0.00",
                delegate { return TP.TintAlpha; }, delegate(float v) { TP.TintAlpha = v; });
            y = AddSlider(p, y, "折射强度", 0f, 1.80f, "0.00",
                delegate { return TP.RefractPower; }, delegate(float v) { TP.RefractPower = v; });
            y = AddSlider(p, y, "折射带宽度", 6f, 46f, "0",
                delegate { return TP.RefractBand; }, delegate(float v) { TP.RefractBand = v; });
            y = AddSlider(p, y, "边缘高光", 0f, 2f, "0.00",
                delegate { return TP.Highlight; }, delegate(float v) { TP.Highlight = v; });
            y = AddSlider(p, y, "边缘色散", 0f, 1.5f, "0.00",
                delegate { return TP.Chroma; }, delegate(float v) { TP.Chroma = v; });
            y = AddSlider(p, y, "边缘清晰层（清晰度）", 0f, 2.0f, "0.00",
                delegate { return TP.SharpMix; }, delegate(float v) { TP.SharpMix = v; });
            y = AddSlider(p, y, "背景饱和度", 0.50f, 2.60f, "0.00",
                delegate { return TP.Saturation; }, delegate(float v) { TP.Saturation = v; });
            y = AddSlider(p, y, "整体压暗", 0f, 1f, "0.00",
                delegate { return TP.Dim; }, delegate(float v) { TP.Dim = v; });
            y = AddSlider(p, y, "整窗不透明度（越左越透）", 0.30f, 1f, "0.00",
                delegate { return TP.LayerAlpha; }, delegate(float v) { TP.LayerAlpha = v; });
            _pages.Add(p);

            // ---- 3 亚克力参数（独立于液态玻璃页，避免切换材质后串值） ----
            p = NewPage("亚克力", "亚克力 / 亚克力厚材质的独立参数");
            y = TOPY;
            y = AddToggle(p, y, "启用亚克力材质", delegate { return MP.Enabled; }, delegate(bool v) { MP.Enabled = v; });
            y = AddGroup(p, y + 2f, "亚克力外观（切换到亚克力材质时使用）");
            y = AddSlider(p, y, "模糊程度（越大越糊）", 2f, 16f, "0.0",
                delegate { return MP.BlurDiv; }, delegate(float v) { MP.BlurDiv = v; });
            y = AddSlider(p, y, "折射强度", 0f, 1.8f, "0.00",
                delegate { return MP.RefractPower; }, delegate(float v) { MP.RefractPower = v; });
            y = AddSlider(p, y, "折射带宽度", 6f, 46f, "0",
                delegate { return MP.RefractBand; }, delegate(float v) { MP.RefractBand = v; });
            y = AddSlider(p, y, "玻璃浓度（越左越透）", 0.05f, 0.95f, "0.00",
                delegate { return MP.TintAlpha; }, delegate(float v) { MP.TintAlpha = v; });
            y = AddSlider(p, y, "背景饱和度", 0.50f, 2.60f, "0.00",
                delegate { return MP.Saturation; }, delegate(float v) { MP.Saturation = v; });
            y = AddSlider(p, y, "边缘高光", 0f, 2f, "0.00",
                delegate { return MP.Highlight; }, delegate(float v) { MP.Highlight = v; });
            y = AddSlider(p, y, "边缘色散", 0f, 1.5f, "0.00",
                delegate { return MP.Chroma; }, delegate(float v) { MP.Chroma = v; });
            y = AddSlider(p, y, "边缘清晰层（清晰度）", 0f, 2.0f, "0.00",
                delegate { return MP.SharpMix; }, delegate(float v) { MP.SharpMix = v; });
            y = AddSlider(p, y, "整体压暗", 0f, 1f, "0.00",
                delegate { return MP.Dim; }, delegate(float v) { MP.Dim = v; });
            _pages.Add(p);

            // ---- 3 信息卡 ----
            p = NewPage("信息卡", "展开态底部三张实时数据卡");
            y = TOPY;
            y = AddGroup(p, y, "显示哪些卡");
            y = AddToggle(p, y, "CPU 占用", delegate { return _host._showCpu; }, delegate(bool v) { _host._showCpu = v; });
            y = AddToggle(p, y, "内存占用", delegate { return _host._showMem; }, delegate(bool v) { _host._showMem = v; });
            y = AddToggle(p, y, "电量 / 电源", delegate { return _host._showPower; }, delegate(bool v) { _host._showPower = v; });
            y = AddToggle(p, y, "显示通知历史", delegate { return _host._showHistory; }, delegate(bool v) { _host._showHistory = v; });
            y = AddGroup(p, y + 6f, "参数");
            y = AddSlider(p, y, "卡片不透明度", 0.20f, 1f, "0.00",
                delegate { return _host._statAlpha; }, delegate(float v) { _host._statAlpha = v; });
            y = AddSlider(p, y, "低电量提醒阈值（%）", 5f, 50f, "0",
                delegate { return _host._lowBat; }, delegate(float v) { _host._lowBat = v; });
            y = AddInfo(p, y, "关掉的卡片自动隐藏，剩下的卡均分整行宽度。");
            _pages.Add(p);

            // ---- 3 通知 ----
            p = NewPage("通知", "复制文字、插拔电源时的胶囊提示");
            y = TOPY;
            y = AddToggle(p, y, "复制时提示", delegate { return _host._clipNotify; }, delegate(bool v) { _host._clipNotify = v; });
            y = AddToggle(p, y, "电源变化提示", delegate { return _host._powerNotify; }, delegate(bool v) { _host._powerNotify = v; });
            y = AddToggle(p, y, "暂停全部通知", delegate { return _host._notifyPausedPub; }, delegate(bool v) { _host._notifyPausedPub = v; });
            y = AddSlider(p, y + 6f, "停留时长（秒）", 1f, 8f, "0.0",
                delegate { return _host._noticeSec; }, delegate(float v) { _host._noticeSec = v; });
            y = AddInfo(p, y + 4f, "通知内容会同时记录在展开态的通知历史里。");
            _pages.Add(p);

            // ---- 4 媒体 ----
            p = NewPage("媒体", "歌曲信息读取与播放控制");
            y = TOPY;
            y = AddToggle(p, y, "显示音乐卡片", delegate { return _host._showMusic; }, delegate(bool v) { _host._showMusic = v; });
            y = AddToggle(p, y, "收起时也显示歌名（默认关，胶囊照常显示时间）", delegate { return _host._idleSong; }, delegate(bool v) { _host._idleSong = v; });
            y = AddSlider(p, y + 4f, "轮询间隔（毫秒）", 300f, 3000f, "0",
                delegate { return _host._pollMs; }, delegate(float v) { _host._pollMs = v; });
            y = AddToggle(p, y, "显示歌手名", delegate { return _host._showArtist; }, delegate(bool v) { _host._showArtist = v; });
            y = AddToggle(p, y, "显示播放时间", delegate { return _host._showTime; }, delegate(bool v) { _host._showTime = v; });
            y = AddToggle(p, y, "更多播放器（窗口标题兜底）", delegate { return _host._mediaFallback; }, delegate(bool v) { _host._mediaFallback = v; });
            y = AddButton(p, y + 4f, "重新连接媒体服务", delegate { _host.StartMedia(); });
            y = AddInfo(p, y + 4f, "首选系统媒体会话：QQ音乐 / 网易云 / 酷狗 / 酷我 / Spotify 等。");
            y = AddInfo(p, y, "兜底再读窗口标题：foobar2000 / PotPlayer / AIMP / MPC-HC / VLC。");
            y = AddInfo(p, y, "抖音的视频会话永远会被过滤，不会误显示成音乐。");
            _pages.Add(p);

            // ---- 5 系统 ----
            p = NewPage("系统", "开机启动、配置与推送");
            y = TOPY;
            y = AddToggle(p, y, "开机自动启动", delegate { return IslandForm.IsAutoStart(); }, delegate(bool v) { IslandForm.SetAutoStart(v); });
            y = AddButton(p, y + 6f, "打开配置文件目录", delegate { OpenConfigFolder(); });
            y = AddButton(p, y, "发送一条测试通知", delegate { _host.TestNotice(); });
            y = AddButton(p, y, "打开使用说明", delegate { OpenReadme(); });
            y = AddGroup(p, y + 8f, "联动 · 自动发布器");
            y = AddToggle(p, y, "显示发布进度（独立开关）", delegate { return _host._pubLink; }, delegate(bool v) { _host._pubLink = v; });
            y = AddButton(p, y, "打开自动发布器", delegate { try { System.Diagnostics.Process.Start(@"D:\自动发布器\AutoPublisher.exe"); } catch { } });
            y = AddInfo(p, y, "开着时：它一发布，收起态右侧显示「3/9」，展开态底部换成进度条，发完弹一条提示。");
            y = AddGroup(p, y + 8f, "推送接口");
            y = AddInfo(p, y, "http://127.0.0.1:52718/notify?title=标题&sub=内容");
            y = AddInfo(p, y, "本机调用请加 -NoProxy（系统代理会拦 127.0.0.1）。");
            _pages.Add(p);
        }

        void OpenReadme()
        {
            try
            {
                string p2 = System.IO.Path.Combine(Application.StartupPath, "README.txt");
                if (System.IO.File.Exists(p2)) System.Diagnostics.Process.Start("notepad.exe", "\"" + p2 + "\"");
            }
            catch { }
        }

        void OpenConfigFolder()
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Application.StartupPath + "\""); }
            catch { }
        }

        Page NewPage(string name, string desc)
        {
            Page p = new Page();
            p.Name = name; p.Desc = desc;
            return p;
        }

        float AddGroup(Page p, float y, string label)
        {
            Row r = new Row();
            r.Kind = 5; r.Label = label; r.Y = y; r.Ht = 28f;
            p.Rows.Add(r);
            return y + 30f;
        }

        float AddToggle(Page p, float y, string label, Func<bool> get, Action<bool> set)
        {
            Row r = new Row();
            r.Kind = 0; r.Label = label; r.Y = y; r.Ht = 34f;
            r.GetB = get; r.SetB = set;
            p.Rows.Add(r);
            return y + 38f;
        }

        float AddSlider(Page p, float y, string label, float min, float max, string fmt, Func<float> get, Action<float> set)
        {
            Row r = new Row();
            r.Kind = 1; r.Label = label; r.Y = y; r.Ht = 42f;
            r.Min = min; r.Max = max; r.Fmt = fmt; r.GetF = get; r.SetF = set;
            p.Rows.Add(r);
            return y + 46f;
        }

        float AddInfo(Page p, float y, string text)
        {
            Row r = new Row();
            r.Kind = 2; r.Sub = text; r.Y = y; r.Ht = 30f;
            p.Rows.Add(r);
            return y + 32f;
        }

        float AddButton(Page p, float y, string label, Action click)
        {
            Row r = new Row();
            r.Kind = 3; r.Label = label; r.Y = y; r.Ht = 40f;
            r.Click = click;
            p.Rows.Add(r);
            return y + 52f;
        }

        float AddSegmented(Page p, float y, string[] options, Func<int> get, Action<int> set)
        {
            Row r = new Row();
            r.Kind = 6; r.Options = options; r.Y = y; r.Ht = 36f;
            r.GetI = get; r.SetI = set;
            p.Rows.Add(r);
            return y + 42f;
        }

        // =====================================================================
        //  窗口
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
            Size = new Size((int)Math.Round(W * _scale), (int)Math.Round(H * _scale));
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int cw = (int)Math.Round(W * _scale), ch = (int)Math.Round(H * _scale);
            // 靠屏幕右侧出现：不压在正在看的视频正中间，想要居中自己拖
            _winX = Math.Max(wa.Left + (int)(16 * _scale), wa.Right - cw - (int)(28 * _scale));
            _winY = wa.Top + Math.Max(0, (wa.Height - ch) / 2);
            Location = new Point(_winX, _winY);
            Render();
        }

        void BuildFonts()
        {
            _fTitle = MakeFont("Microsoft YaHei UI", 15f * _scale, FontStyle.Bold);
            _fDesc = MakeFont("Microsoft YaHei UI", 8.6f * _scale, FontStyle.Regular);
            _fGroup = MakeFont("Microsoft YaHei UI", 9f * _scale, FontStyle.Bold);
            _fLabel = MakeFont("Microsoft YaHei UI", 10.2f * _scale, FontStyle.Regular);
            _fValue = MakeFont("Segoe UI Semibold", 9.2f * _scale, FontStyle.Regular);
            _fBtn = MakeFont("Microsoft YaHei UI", 9.4f * _scale, FontStyle.Regular);
            _fHint = MakeFont("Microsoft YaHei UI", 8f * _scale, FontStyle.Regular);
            _fTab = MakeFont("Microsoft YaHei UI", 10f * _scale, FontStyle.Regular);
            _fInfo = MakeFont("Microsoft YaHei UI", 8.6f * _scale, FontStyle.Regular);
        }

        static Font MakeFont(string fam, float px, FontStyle style)
        {
            try { return new Font(fam, px, style, GraphicsUnit.Pixel); }
            catch { return new Font("Microsoft YaHei UI", px, style, GraphicsUnit.Pixel); }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _tick = new System.Windows.Forms.Timer();
            _tick.Interval = 120;
            _tick.Tick += delegate { Render(); };
            _tick.Start();
            HookDisplayChanges();
            // 首次显示后再补两帧：外部小窗/全屏视频唤起或 DWM 合成变化时，
            // 不能只依赖第一次 UpdateLayeredWindow，避免出现“点一下才校正”。
            Render();
            BeginInvoke((MethodInvoker)delegate { Render(); });
            System.Windows.Forms.Timer once = new System.Windows.Forms.Timer();
            once.Interval = 220;
            once.Tick += delegate { once.Stop(); once.Dispose(); if (!IsDisposed) Render(); };
            once.Start();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && IsHandleCreated)
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed || !Visible) return;
                    EnsureWindowBounds();
                    Render();
                });
            }
        }

        void HookDisplayChanges()
        {
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged; } catch { }
        }

        void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    {
                        float ns = g.DpiX / 96f;
                        if (ns >= 0.8f && Math.Abs(ns - _scale) > 0.01f)
                        {
                            _scale = ns;
                            BuildFonts();
                            EnsureWindowBounds();
                        }
                    }
                    Render();
                });
            }
            catch { }
        }

        void EnsureWindowBounds()
        {
            int cw = (int)Math.Round(W * _scale);
            int ch = (int)Math.Round(H * _scale);
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
            if (_winX < wa.Left - cw / 2 || _winX > wa.Right - 80 || _winY < wa.Top - 40 || _winY > wa.Bottom - 80)
            {
                _winX = Math.Max(wa.Left + (int)(16 * _scale), wa.Right - cw - (int)(28 * _scale));
                _winY = wa.Top + Math.Max(0, (wa.Height - ch) / 2);
            }
            Size = new Size(cw, ch);
            Location = new Point(_winX, _winY);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_tick != null) _tick.Stop();
            if (_untop != null) _untop.Stop();
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { _host.OnSettingsClosed(); } catch { }
            _glass.Dispose();
            base.OnFormClosed(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { _host.SaveConfig(); Close(); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0021) // WM_MOUSEACTIVATE：不激活窗口，但这一下点击照样传进来
            {
                m.Result = (IntPtr)3; // MA_NOACTIVATE
                return;
            }
            if (m.Msg == 0x0084)
            {
                int lp = (int)(long)m.LParam;
                int sx = (short)(lp & 0xFFFF);
                int sy = (short)((lp >> 16) & 0xFFFF);
                float x = (sx - _winX) / _scale;
                float y = (sy - _winY) / _scale;
                m.Result = (IntPtr)(RoundedHit(x, y) ? 1 : -1);
                return;
            }
            if (m.Msg == 0x007E || m.Msg == 0x02E0) // WM_DISPLAYCHANGE / WM_DPICHANGED
            {
                base.WndProc(ref m);
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed) return;
                        EnsureWindowBounds();
                        Render();
                    });
                }
                return;
            }
            base.WndProc(ref m);
        }

        bool RoundedHit(float x, float y)
        {
            if (x < 0 || y < 0 || x > W || y > H) return false;
            float cx = Math.Min(Math.Max(x, R), W - R);
            float cy = Math.Min(Math.Max(y, R), H - R);
            float dx = x - cx, dy = y - cy;
            return dx * dx + dy * dy <= R * R + 1f;
        }

        /// <summary>离屏命中自检：逐页检查每个控件热区与越界，写入文本日志</summary>
        internal void HitTestTo(string logPath)
        {
            string dir = System.IO.Path.GetDirectoryName(logPath);
            string tmp = System.IO.Path.Combine(dir, "_hit.png");
            _offlinePath = tmp;
            CreateHandle();

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("scale=" + _scale.ToString("0.00") + "  W=" + W.ToString("0") + " H=" + H.ToString("0") + "  CW=" + CW.ToString("0"));
            sb.AppendLine("");

            for (int pi = 0; pi < _pages.Count; pi++)
            {
                _page = pi;
                sb.AppendLine("[page " + pi + "] " + _pages[pi].Name);

                for (int i = 0; i < _pages.Count; i++)
                {
                    int tv = TabAt(14f + 65f, TabY(i) + TAB_H / 2f);
                    if (tv != i) sb.AppendLine("  TAB " + i + " BAD -> " + tv);
                    if (TabY(i) + TAB_H > H - 60f) sb.AppendLine("  TAB " + i + " outside window");
                }

                foreach (Row r in _pages[pi].Rows)
                {
                    if (r.Kind == 0)
                    {
                        Row hit = RowAt(CX0 + 20f, r.Y + 17f);
                        bool inT = InToggle(r, CX0 + CW - 24f, r.Y + 17f);
                        sb.AppendLine("  toggle " + r.Label + " row=" + (hit == r ? "ok" : "BAD")
                            + " switch=" + (inT ? "ok" : "BAD"));
                    }
                    else if (r.Kind == 1)
                    {
                        Row hit = RowAt(CX0 + 20f, r.Y + 20f);
                        float vmin = SliderValue(CX0, r.Min, r.Max);
                        float vmax = SliderValue(CX0 + SliderTrackW, r.Min, r.Max);
                        bool ok = hit == r && Math.Abs(vmin - r.Min) < 0.001f && Math.Abs(vmax - r.Max) < 0.001f;
                        sb.AppendLine("  slider " + r.Label + " row=" + (hit == r ? "ok" : "BAD")
                            + " range=" + vmin.ToString("0.00") + ".." + vmax.ToString("0.00") + (ok ? " ok" : " BAD"));
                    }
                    else if (r.Kind == 2)
                    {
                        Row hit = RowAt(CX0 + 20f, r.Y + 8f);
                        sb.AppendLine("  info.. row=" + (hit == r ? "ok" : "BAD"));
                    }
                    else if (r.Kind == 3)
                    {
                        Row hit = RowAt(CX0 + 40f, r.Y + 18f);
                        sb.AppendLine("  button " + r.Label + " row=" + (hit == r ? "ok" : "BAD"));
                    }
                    else if (r.Kind == 4)
                    {
                        for (int i = 0; i < 7; i++)
                        {
                            int s = SwatchAt(CX0 + 25f + i * 46f, r.Y + 27f, r);
                            if (s != i) sb.AppendLine("  SWATCH " + i + " BAD -> " + s);
                        }
                    }

                    else if (r.Kind == 6)
                    {
                        Row hit = RowAt(CX0 + 20f, r.Y + 14f);
                        int n = r.Options.Length;
                        float segW = CW / n;
                        bool ok = hit == r;
                        for (int i = 0; i < n; i++)
                        {
                            int si = SegAt(CX0 + segW * i + segW / 2f, r);
                            if (si != i) { ok = false; sb.AppendLine("  SEG " + i + " BAD -> " + si); }
                        }
                        sb.AppendLine("  segmented " + n + " " + (ok ? "ok" : "BAD"));
                    }

                    float bottom = r.Y + r.Ht;
                    if (bottom > BOTY - 14f)
                        sb.AppendLine("  OVERFLOW " + r.Label + " bottom=" + bottom.ToString("0") + " limit=" + (BOTY - 14f).ToString("0"));
                }
                sb.AppendLine("");
            }

            sb.AppendLine("close=" + (CloseHit(W - 37f, 32f) ? "ok" : "BAD"));
            sb.AppendLine("reset=" + (ResetHit(CX0 + 50f, BOTY + 18f) ? "ok" : "BAD"));
            sb.AppendLine("done=" + (DoneHit(W - 26f - 50f, BOTY + 18f) ? "ok" : "BAD"));

            System.IO.File.WriteAllText(logPath, sb.ToString(), new System.Text.UTF8Encoding(true));
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            Close();
        }

        /// <summary>连续点击自检：离屏遍历所有页签、开关、滑杆和分段控件，并输出逐页截图与日志。</summary>
        internal string RunInteractionSelfTest(string dir)
        {
            try { System.IO.Directory.CreateDirectory(dir); } catch { }
            _offlinePath = null;
            CreateHandle();
            StringBuilder log = new StringBuilder();
            try
            {
                for (int pi = 0; pi < _pages.Count; pi++)
                {
                    ClickClient(75f, TabY(pi) + TAB_H / 2f);
                    RenderTo(System.IO.Path.Combine(dir, "page" + pi + "_before.png"));

                    Page pg = _pages[pi];
                    for (int ri = 0; ri < pg.Rows.Count; ri++)
                    {
                        Row r = pg.Rows[ri];
                        if (r.Kind == 0)
                            ClickClient(CX0 + CW - 24f, r.Y + 17f);
                        else if (r.Kind == 1)
                            ClickClient(CX0 + 120f, r.Y + 20f);
                        else if (r.Kind == 6 && r.Options != null)
                        {
                            float segW = CW / r.Options.Length;
                            for (int si = 0; si < r.Options.Length; si++)
                                ClickClient(CX0 + segW * (si + 0.5f), r.Y + 14f);
                        }
                    }

                    RenderTo(System.IO.Path.Combine(dir, "page" + pi + "_after.png"));
                    log.AppendLine("page " + pi + " " + pg.Name + " rows=" + pg.Rows.Count + " ok");
                }

                ClickClient(75f, TabY(0) + TAB_H / 2f);
                Row mat = null;
                foreach (Row r in _pages[0].Rows)
                    if (r.Kind == 6 && r.Options == IslandForm.MatNames) { mat = r; break; }

                if (mat != null)
                {
                    float glassBefore = _host._glassP.BlurDiv;
                    float matBefore = _host._matP.BlurDiv;
                    float transBefore = _host._transP.BlurDiv;
                    float segW = CW / mat.Options.Length;
                    int idxAcc = Array.IndexOf(IslandForm.MatNames, "亚克力");
                    int idxTrans = Array.IndexOf(IslandForm.MatNames, "透明玻璃");
                    int idxGlass = Array.IndexOf(IslandForm.MatNames, "液态玻璃");
                    ClickClient(CX0 + segW * (idxAcc + 0.5f), mat.Y + 14f);    // 亚克力
                    ClickClient(CX0 + segW * (idxTrans + 0.5f), mat.Y + 14f);  // 透明玻璃
                    ClickClient(CX0 + segW * (idxGlass + 0.5f), mat.Y + 14f);  // 液态玻璃
                    if (Math.Abs(_host._glassP.BlurDiv - glassBefore) > 0.001f)
                        log.AppendLine("FAIL: 切换材质改动了液态玻璃参数");
                    if (Math.Abs(_host._matP.BlurDiv - matBefore) > 0.001f)
                        log.AppendLine("NOTE: 亚克力参数在切换时被重置");
                    if (Math.Abs(_host._transP.BlurDiv - transBefore) > 0.001f)
                        log.AppendLine("NOTE: 透明玻璃参数在切换时被重置");
                    log.AppendLine("material independence glassBlur=" + _host._glassP.BlurDiv.ToString("0.0")
                        + " transBlur=" + _host._transP.BlurDiv.ToString("0.0")
                        + " matBlur=" + _host._matP.BlurDiv.ToString("0.0")
                        + " matIdx=" + _host._matIdx);

                    _host._glassP.BlurDiv = 3.3f;
                    _host._matP.BlurDiv = 11.1f;
                    _host._transP.BlurDiv = 7.7f;
                    string cfgPath = System.IO.Path.Combine(Application.StartupPath, "config.json");
                    log.AppendLine("cfgPath=" + cfgPath + " exists=" + System.IO.File.Exists(cfgPath));
                    _host.SaveConfig();
                    string savedJson = "";
                    try { savedJson = System.IO.File.ReadAllText(cfgPath, Encoding.UTF8); }
                    catch (Exception rex) { log.AppendLine("READ_CFG_FAIL=" + rex.Message); }
                    log.AppendLine("savedGlass33=" + savedJson.Contains("\"glassBlur\": 3.3")
                        + " savedMat111=" + savedJson.Contains("\"matBlur\": 11.1")
                        + " savedTrans77=" + savedJson.Contains("\"transBlur\": 7.7"));
                    IslandForm reloaded = new IslandForm();
                    try
                    {
                        reloaded.LoadConfig();
                        bool glassOk = Math.Abs(reloaded._glassP.BlurDiv - 3.3f) <= 0.01f;
                        bool matOk = Math.Abs(reloaded._matP.BlurDiv - 11.1f) <= 0.01f;
                        bool transOk = Math.Abs(reloaded._transP.BlurDiv - 7.7f) <= 0.01f;
                        log.AppendLine("reloaded glass=" + reloaded._glassP.BlurDiv.ToString("0.00")
                            + " trans=" + reloaded._transP.BlurDiv.ToString("0.00")
                            + " mat=" + reloaded._matP.BlurDiv.ToString("0.00"));
                        if (!glassOk) log.AppendLine("FAIL: 液态玻璃参数未持久化");
                        if (!matOk) log.AppendLine("FAIL: 亚克力参数未持久化");
                        if (!transOk) log.AppendLine("FAIL: 透明玻璃参数未持久化");
                        if (glassOk && matOk && transOk)
                            log.AppendLine("persistence ok glass=3.3 trans=7.7 mat=11.1");
                    }
                    finally { reloaded.Dispose(); }
                }

                ClickClient(75f, TabY(1) + TAB_H / 2f);
                RenderTo(System.IO.Path.Combine(dir, "glass-page.png"));
                ClickClient(75f, TabY(2) + TAB_H / 2f);
                RenderTo(System.IO.Path.Combine(dir, "acrylic-page.png"));
                log.AppendLine("ALL_OK");
            }
            catch (Exception ex)
            {
                log.AppendLine("ERROR: " + ex);
            }

            string logPath = System.IO.Path.Combine(dir, "interaction.txt");
            System.IO.File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true));
            return logPath;
        }

        void ClickClient(float x, float y)
        {
            MouseEventArgs down = new MouseEventArgs(MouseButtons.Left, 1, (int)x, (int)y, 0);
            OnMouseDown(down);
            MouseEventArgs up = new MouseEventArgs(MouseButtons.Left, 1, (int)x, (int)y, 0);
            OnMouseUp(up);
            Application.DoEvents();
        }

        void RenderTo(string path)
        {
            _offlinePath = path;
            try { Render(); }
            finally { _offlinePath = null; }
        }

        /// <summary>离屏出图：只渲染指定页签存 PNG，不显示窗口</summary>
        internal void ShotPage(string path, int page)
        {
            _offlinePath = path;
            if (page < 0 || page >= _pages.Count) page = 0;
            _page = page;
            CreateHandle();
            Close();
        }

        // =====================================================================
        //  命中
        // =====================================================================
        const float TAB_Y0 = 88f, TAB_H = 40f, TAB_GAP = 6f;
        float TabY(int i) { return TAB_Y0 + (TAB_H + TAB_GAP) * i; }

        int TabAt(float x, float y)
        {
            if (x < 14f || x > 14f + 130f) return -1;
            for (int i = 0; i < _pages.Count; i++)
            {
                float ty = TabY(i);
                if (y >= ty && y <= ty + TAB_H) return i;
            }
            return -1;
        }

        bool CloseHit(float x, float y)
        {
            float cx = W - 26f - 11f, cy = 32f;
            return Math.Abs(x - cx) <= 13f && Math.Abs(y - cy) <= 13f;
        }

        bool ResetHit(float x, float y) { return x >= CX0 && x <= CX0 + 104f && y >= BOTY && y <= BOTY + 38f; }
        bool DoneHit(float x, float y) { return x >= W - 26f - 104f && x <= W - 26f && y >= BOTY && y <= BOTY + 38f; }

        /// <summary>右上角图钉：钉住 = 设置面板总在最前；不钉 = 点抖音它就退到后面</summary>
        bool PinHit(float x, float y)
        {
            return Math.Abs(x - (W - 67f)) <= 13f && Math.Abs(y - 32f) <= 13f;
        }

        /// <summary>左上角的「收起」：一键把面板藏起来，不挡你要点的东西</summary>
        bool HideHit(float x, float y)
        {
            return Math.Abs(x - (W - 97f)) <= 13f && Math.Abs(y - 32f) <= 13f;
        }

        void ApplyPin()
        {
            _host._settingsPin = _pin;
            _host.SaveConfig();
            if (Handle == IntPtr.Zero) return;
            SetWindowPos(Handle, _pin ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        Row RowAt(float x, float y)
        {
            if (y < TOPY - 8f || y > BOTY - 8f) return null;
            List<Row> rows = _pages[_page].Rows;
            for (int i = 0; i < rows.Count; i++)
            {
                Row r = rows[i];
                if (y >= r.Y - 3f && y <= r.Y + r.Ht) return r;
            }
            return null;
        }

        int SwatchAt(float x, float y, Row r)
        {
            for (int i = 0; i < 7; i++)
            {
                float cx = CX0 + 25f + i * 46f;
                float cy = r.Y + 27f;
                float dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy <= 19f * 19f) return i;
            }
            return -1;
        }

        bool InToggle(Row r, float x, float y)
        {
            float bw = 48f, bh = 26f;
            float bx = CX0 + CW - bw, by = r.Y + 3f;
            return x >= bx - 6f && x <= bx + bw + 6f && y >= by - 6f && y <= by + bh + 6f;
        }

        float SliderTrackW { get { return CW - 84f; } }

        float SliderValue(float x, float min, float max)
        {
            float v = (x - CX0) / SliderTrackW;
            if (v < 0f) v = 0f;
            if (v > 1f) v = 1f;
            return min + (max - min) * v;
        }

        // =====================================================================
        //  交互
        // =====================================================================
        void Touch(bool save)
        {
            _host.ApplyAccent();
            if (save) _host.SaveConfig();
            _host.ApplyNow();
            Render();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            float x = e.X / _scale, y = e.Y / _scale;
            if (e.Button != MouseButtons.Left) return;

            if (CloseHit(x, y)) { _host.SaveConfig(); Close(); return; }
            if (HideHit(x, y)) { _host.SaveConfig(); Hide(); return; }
            if (PinHit(x, y)) { _pin = !_pin; ApplyPin(); Render(); return; }
            if (DoneHit(x, y)) { _host.SaveConfig(); Close(); return; }
            if (ResetHit(x, y)) { ResetAll(); return; }

            int tab = TabAt(x, y);
            if (tab >= 0)
            {
                if (tab != _page) { _page = tab; _hoverIndex = -1; }
                Render();
                return;
            }

            Row r = RowAt(x, y);
            if (r != null)
            {
                if (r.Kind == 4)
                {
                    int sw = SwatchAt(x, y, r);
                    if (sw == IslandForm.AccentSetA.Length)
                    {
                        Color start = _host._hasCustomAccent ? _host._customAccent : IslandForm.Accent;
                        using (SelfColorPickerForm dlg = new SelfColorPickerForm(start, true))
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                            {
                                _host.SetCustomAccent(dlg.SelectedColor);
                                Touch(true);
                            }
                        }
                    }
                    else if (sw >= 0) { _host._accentIdx = sw; Touch(true); }
                    return;
                }
                if (r.Kind == 0)
                {
                    bool nb = !r.GetB();
                    r.SetB(nb);
                    Touch(true);
                    return;
                }
                if (r.Kind == 1)
                {
                    _dragIndex = IndexOf(r);
                    r.SetF(SliderValue(x, r.Min, r.Max));
                    Touch(false);
                    return;
                }
                if (r.Kind == 6 && r.Options != null)
                {
                    int si = SegAt(x, r);
                    if (si >= 0) { r.SetI(si); Touch(true); }
                    return;
                }
                if (r.Kind == 3 && r.Click != null)
                {
                    r.Click();
                    Touch(true);
                    return;
                }
            }

            if (y < 88f && x > CX0 - 20f)
            {
                _dragging = true;
                _dragStart = Cursor.Position;
                _dragWinX = _winX;
                _dragWinY = _winY;
                Capture = true;
            }
        }

        int IndexOf(Row r)
        {
            List<Row> rows = _pages[_page].Rows;
            for (int i = 0; i < rows.Count; i++) if (rows[i] == r) return i;
            return -1;
        }

        Row RowByIndex(int idx)
        {
            List<Row> rows = _pages[_page].Rows;
            if (idx < 0 || idx >= rows.Count) return null;
            return rows[idx];
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float x = e.X / _scale, y = e.Y / _scale;

            if (_dragging)
            {
                Point pt = Cursor.Position;
                _winX = _dragWinX + (pt.X - _dragStart.X);
                _winY = _dragWinY + (pt.Y - _dragStart.Y);
                Location = new Point(_winX, _winY);
                Render();
                return;
            }

            if (_dragIndex >= 0 && (e.Button & MouseButtons.Left) != 0)
            {
                Row dr = RowByIndex(_dragIndex);
                if (dr != null) { dr.SetF(SliderValue(x, dr.Min, dr.Max)); Touch(false); }
                return;
            }

            bool close = CloseHit(x, y);
            bool pin = PinHit(x, y);
            bool hide = HideHit(x, y);
            bool reset = ResetHit(x, y);
            bool done = DoneHit(x, y);
            int tab = TabAt(x, y);
            Row h = (tab >= 0 || close || pin || hide || reset || done) ? null : RowAt(x, y);
            int hi = h == null ? -1 : IndexOf(h);
            int hsw = (h != null && h.Kind == 4) ? SwatchAt(x, y, h) : -1;

            if (close != _hoverClose || pin != _hoverPin || hide != _hoverHide || reset != _hoverReset || done != _hoverDone || tab != _hoverTab || hi != _hoverIndex || hsw != _hoverSwatch)
            {
                _hoverClose = close; _hoverPin = pin; _hoverHide = hide; _hoverReset = reset; _hoverDone = done;
                _hoverTab = tab; _hoverIndex = hi; _hoverSwatch = hsw;
                Render();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool wasDrag = _dragIndex >= 0;
            _dragIndex = -1;
            _dragging = false;
            Capture = false;
            if (wasDrag) { _host.SaveConfig(); }
        }

        void ResetAll()
        {
            GlassParams d = new GlassParams();
            P.Enabled = d.Enabled;
            P.BlurDiv = d.BlurDiv;
            P.RefractBand = d.RefractBand;
            P.RefractPower = d.RefractPower;
            P.TintAlpha = d.TintAlpha;
            P.Saturation = d.Saturation;
            P.Highlight = d.Highlight;
            P.Chroma = d.Chroma;
            P.Dim = d.Dim;
            P.SharpMix = d.SharpMix;

            _host._accentIdx = 0;
            _host._idleScale = 1f;
            _host._animSpeed = 1f;
            _host._showWeather = true;
            _host._showMusic = true;
            _host._showCover = true;
            _host._showProgress = true;
            _host._showArtist = true;
            _host._showTime = true;
            _host._showDates = true;
            _host._showHistory = true;
            _host._lowBat = 20f;
            _host._statAlpha = 1f;
            _host._expandMode = 0;
            _host._feelScale = 1f;
            _host._mediaFallback = true;
            _host.ApplyFeel(1);
            _host._showCpu = true;
            _host._showMem = true;
            _host._showPower = true;
            _host._clipNotify = true;
            _host._powerNotify = true;
            _host._notifyPausedPub = false;
            _host._noticeSec = 3.4f;
            _host._pollMs = 1000f;
            Touch(true);
        }

        // =====================================================================
        //  渲染
        // =====================================================================
        void Render()
        {
            int cw = (int)Math.Round(W * _scale);
            int ch = (int)Math.Round(H * _scale);
            using (Bitmap bmp = new Bitmap(cw, ch, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.ScaleTransform(_scale, _scale);
                    DrawAll(g, cw, ch);
                }
                LiquidGlass.ApplyGlobalAlpha(bmp, 246);
                LiquidGlass.Premultiply(bmp);
                if (_offlinePath != null)
                {
                    try { bmp.Save(_offlinePath, ImageFormat.Png); } catch { }
                    return;
                }
                Blit(bmp);
            }
        }

        void DrawAll(Graphics g, int cwPx, int chPx)
        {
            RectangleF body = new RectangleF(0, 0, W, H);

            // 设置面板使用确定性的深色亚克力底，不再抓屏/反解自身。
            // 这样天气小窗、时钟小窗、视频全屏等外部窗口唤起或 DWM 合成变化时，
            // 不会把旧页面/旧控件的抓屏残影当成背景，也不会造成“点一下才刷新”。
            using (GraphicsPath path = RRect(body, R))
            {
                DrawPanelBackground(g, body, path);
                using (Pen pen = new Pen(Color.FromArgb(14, 255, 255, 255), 1f))
                    g.DrawPath(pen, path);
            }

            DrawSidebar(g);
            DrawHeader(g);
            DrawContent(g);
            DrawFooter(g);
        }

        void DrawPanelBackground(Graphics g, RectangleF body, GraphicsPath path)
        {
            GraphicsState st = g.Save();
            g.SetClip(path, CombineMode.Intersect);

            using (LinearGradientBrush lb = new LinearGradientBrush(body,
                Color.FromArgb(255, 20, 22, 29), Color.FromArgb(255, 7, 8, 12), 90f))
                g.FillRectangle(lb, body);

            using (SolidBrush glow = new SolidBrush(Color.FromArgb(20, IslandForm.Accent.R, IslandForm.Accent.G, IslandForm.Accent.B)))
                g.FillEllipse(glow, W - 280f, -150f, 390f, 390f);
            using (SolidBrush glow2 = new SolidBrush(Color.FromArgb(12, 112, 82, 255)))
                g.FillEllipse(glow2, -180f, H - 300f, 420f, 420f);

            // 顶部轻微高光，保持亚克力层次但不依赖实时抓屏。
            using (LinearGradientBrush top = new LinearGradientBrush(new RectangleF(0, 0, W, 120f),
                Color.FromArgb(18, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                g.FillRectangle(top, 0, 0, W, 120f);

            g.Restore(st);
        }

        void DrawSidebar(Graphics g)
        {
            RectangleF bar = new RectangleF(0, 0, SIDE, H);
            using (GraphicsPath bp = RRect(bar, R))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(72, 4, 6, 10)))
                    g.FillPath(b, bp);
            }
            using (Pen p = new Pen(Color.FromArgb(40, 255, 255, 255), 1f))
                g.DrawLine(p, SIDE - 0.5f, R, SIDE - 0.5f, H - R);

            // 品牌
            float pulse = 0.5f;
            using (SolidBrush glow = new SolidBrush(Color.FromArgb(46, IslandForm.Accent.R, IslandForm.Accent.G, IslandForm.Accent.B)))
                g.FillEllipse(glow, 24f - 9f + pulse, 30f - 9f, 18f, 18f);
            using (SolidBrush dot = new SolidBrush(IslandForm.Accent))
                g.FillEllipse(dot, 24f - 4f, 30f - 4f, 8f, 8f);
            using (SolidBrush b = new SolidBrush(Ink))
                g.DrawString("灵动岛", _fTab, b, new RectangleF(40f, 20f, 106f, 20f));
            using (SolidBrush b = new SolidBrush(Ink3))
                g.DrawString("设置", _fHint, b, new RectangleF(40f, 38f, 106f, 16f));

            // 页签
            for (int i = 0; i < _pages.Count; i++)
            {
                bool sel = i == _page;
                bool hot = i == _hoverTab;
                RectangleF tr = new RectangleF(14f, TabY(i), 130f, TAB_H);
                if (sel)
                {
                    using (GraphicsPath tp = RRect(tr, 10f))
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(58, IslandForm.Accent.R, IslandForm.Accent.G, IslandForm.Accent.B)))
                        g.FillPath(sb, tp);
                    using (SolidBrush st = new SolidBrush(IslandForm.Accent))
                        g.FillRectangle(st, 14f + 3f, TabY(i) + 11f, 3f, TAB_H - 22f);
                }
                else if (hot)
                {
                    using (GraphicsPath tp = RRect(tr, 10f))
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(28, 255, 255, 255)))
                        g.FillPath(sb, tp);
                }
                using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Near })
                using (SolidBrush b = new SolidBrush(sel ? Ink : Ink2))
                    g.DrawString(_pages[i].Name, _fTab, b, new RectangleF(32f, TabY(i), 100f, TAB_H), sf);
            }

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center })
            using (SolidBrush b = new SolidBrush(Ink3))
                g.DrawString("本地运行 · 无联网上传", _fHint, b, new RectangleF(0, H - 46f, SIDE, 16f), sf);
        }

        void DrawHeader(Graphics g)
        {
            Page pg = _pages[_page];
            using (SolidBrush b = new SolidBrush(Ink))
                g.DrawString(pg.Name, _fTitle, b, new RectangleF(CX0, 22f, 320f, 26f));
            using (SolidBrush b = new SolidBrush(Ink3))
                g.DrawString(pg.Desc, _fDesc, b, new RectangleF(CX0, 52f, 380f, 18f));

            using (Pen p = new Pen(Color.FromArgb(34, 255, 255, 255), 1f))
                g.DrawLine(p, CX0, 84f, CX0 + CW, 84f);

            // 图钉：钉住 = 总在最前；不钉 = 点别的窗口它就退到后面
            float pcx = W - 67f, pcy = 32f;
            using (SolidBrush pb = new SolidBrush(_pin
                ? Color.FromArgb(255, 92, 108, 246)
                : (_hoverPin ? Color.FromArgb(255, 60, 66, 78) : Color.FromArgb(96, 255, 255, 255))))
                g.FillEllipse(pb, pcx - 11f, pcy - 11f, 22f, 22f);
            using (Pen pp = new Pen(_pin ? Color.White : Ink, 1.6f))
            {
                pp.StartCap = LineCap.Round; pp.EndCap = LineCap.Round;
                g.DrawArc(pp, pcx - 4.6f, pcy - 6.8f, 9.2f, 9.2f, 195f, 150f);
                g.DrawLine(pp, pcx, pcy - 1.8f, pcx, pcy + 5.6f);
            }

            // 收起：点一下把面板藏起来，不挡着你要点的东西
            float hcx = W - 97f, hcy = 32f;
            using (SolidBrush hb = new SolidBrush(_hoverHide ? Color.FromArgb(255, 60, 66, 78) : Color.FromArgb(96, 255, 255, 255)))
                g.FillEllipse(hb, hcx - 11f, hcy - 11f, 22f, 22f);
            using (Pen hp = new Pen(Ink, 1.8f))
            {
                hp.StartCap = LineCap.Round; hp.EndCap = LineCap.Round;
                g.DrawLine(hp, hcx - 4.6f, hcy + 1.2f, hcx + 4.6f, hcy + 1.2f);
            }

            float ccx = W - 26f - 11f, ccy = 32f;
            using (SolidBrush cb = new SolidBrush(_hoverClose ? Color.FromArgb(255, 60, 66, 78) : Color.FromArgb(96, 255, 255, 255)))
                g.FillEllipse(cb, ccx - 11f, ccy - 11f, 22f, 22f);
            using (Pen cp = new Pen(Ink, 1.6f))
            {
                cp.StartCap = LineCap.Round; cp.EndCap = LineCap.Round;
                g.DrawLine(cp, ccx - 4.2f, ccy - 4.2f, ccx + 4.2f, ccy + 4.2f);
                g.DrawLine(cp, ccx + 4.2f, ccy - 4.2f, ccx - 4.2f, ccy + 4.2f);
            }
        }

        void DrawContent(Graphics g)
        {
            GraphicsState st = g.Save();
            g.SetClip(new RectangleF(CX0 - 6f, 88f, CW + 12f, BOTY - 92f));
            List<Row> rows = _pages[_page].Rows;
            for (int i = 0; i < rows.Count; i++)
            {
                Row r = rows[i];
                switch (r.Kind)
                {
                    case 0: DrawToggle(g, r); break;
                    case 1: DrawSlider(g, r, i == _hoverIndex); break;
                    case 2: DrawInfo(g, r); break;
                    case 3: DrawButtonRow(g, r, i == _hoverIndex); break;
                    case 4: DrawSwatches(g, r); break;
                    case 5: DrawGroup(g, r); break;
                    case 6: DrawSegmented(g, r); break;
                }
            }
            g.Restore(st);
        }

        void DrawFooter(Graphics g)
        {
            using (Pen p = new Pen(Color.FromArgb(34, 255, 255, 255), 1f))
                g.DrawLine(p, CX0, BOTY - 14f, CX0 + CW, BOTY - 14f);

            DrawPill(g, new RectangleF(CX0, BOTY, 104f, 38f), "恢复默认", false, _hoverReset);
            DrawPill(g, new RectangleF(W - 26f - 104f, BOTY, 104f, 38f), "完成", true, _hoverDone);

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center })
            using (SolidBrush b = new SolidBrush(Ink3))
                g.DrawString("改动即时生效并自动保存", _fHint, b, new RectangleF(CX0 + 116f, BOTY + 12f, CW - 232f, 16f), sf);
        }

        void DrawGroup(Graphics g, Row r)
        {
            using (SolidBrush b = new SolidBrush(IslandForm.Accent))
                g.DrawString(r.Label, _fGroup, b, new RectangleF(CX0, r.Y + 6f, CW, 18f));
        }

        void DrawInfo(Graphics g, Row r)
        {
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (SolidBrush b = new SolidBrush(Ink3))
                g.DrawString(r.Sub, _fInfo, b, new RectangleF(CX0, r.Y + 6f, CW, 18f), sf);
        }

        void DrawToggle(Graphics g, Row r)
        {
            ShadowText(g, r.Label, _fLabel, Ink, new RectangleF(CX0, r.Y + 6f, CW - 74f, 22f));

            float bw = 48f, bh = 26f;
            float bx = CX0 + CW - bw, by = r.Y + 4f;
            bool on = r.GetB();
            using (GraphicsPath path = RRect(new RectangleF(bx, by, bw, bh), bh / 2f))
            {
                Color fill = on ? IslandForm.Accent2 : Color.FromArgb(255, 62, 66, 76);
                using (SolidBrush tb = new SolidBrush(fill))
                    g.FillPath(tb, path);
                if (!on)
                {
                    using (Pen bp = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
                        g.DrawPath(bp, path);
                }
            }
            float knob = bh - 6f;
            using (SolidBrush kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, on ? bx + bw - knob - 3f : bx + 3f, by + 3f, knob, knob);
        }

        void DrawSlider(Graphics g, Row r, bool hot)
        {
            float v = r.GetF();
            float pct = (v - r.Min) / (r.Max - r.Min);
            if (pct < 0f) pct = 0f;
            if (pct > 1f) pct = 1f;

            ShadowText(g, r.Label, _fLabel, hot ? Ink : Color.FromArgb(255, 228, 232, 240),
                new RectangleF(CX0, r.Y + 1f, CW - 96f, 20f));

            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Far })
                ShadowText(g, v.ToString(r.Fmt), _fValue, IslandForm.Accent,
                    new RectangleF(CX0 + CW - 84f, r.Y + 1f, 84f, 20f), sf);

            float tx = CX0, ty = r.Y + 28f;
            float tw = SliderTrackW;

            using (GraphicsPath tp = RRect(new RectangleF(tx, ty - 2f, tw, 6f), 3f))
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                g.FillPath(tb, tp);

            float fw = Math.Max(0f, tw * pct);
            if (fw > 2f)
            {
                using (GraphicsPath fp = RRect(new RectangleF(tx, ty - 2f, fw, 6f), 3f))
                using (LinearGradientBrush fb = new LinearGradientBrush(
                    new RectangleF(tx, ty, Math.Max(fw, 10f), 6f), IslandForm.Accent, IslandForm.Accent2, 0f))
                    g.FillPath(fb, fp);
            }

            float kx = tx + fw;
            using (SolidBrush gb = new SolidBrush(Color.FromArgb(96, IslandForm.Accent.R, IslandForm.Accent.G, IslandForm.Accent.B)))
                g.FillEllipse(gb, kx - 10f, ty + 1f - 10f, 20f, 20f);
            using (SolidBrush kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, kx - 6f, ty + 1f - 6f, 12f, 12f);
        }

        void DrawButtonRow(Graphics g, Row r, bool hot)
        {
            RectangleF rect = new RectangleF(CX0, r.Y + 2f, 186f, 36f);
            using (GraphicsPath path = RRect(rect, 18f))
            {
                int add = hot ? 26 : 0;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(42 + add, 255, 255, 255)))
                    g.FillPath(b, path);
                using (Pen p = new Pen(Color.FromArgb(70 + add, 255, 255, 255), 1f))
                    g.DrawPath(p, path);
            }
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (SolidBrush b = new SolidBrush(Ink))
                g.DrawString(r.Label, _fBtn, b, rect, sf);
        }

        void DrawSwatches(Graphics g, Row r)
        {
            for (int i = 0; i < 7; i++)
            {
                float cx = CX0 + 25f + i * 46f;
                float cy = r.Y + 27f;
                bool custom = i == IslandForm.AccentSetA.Length;
                bool sel = i == _host._accentIdx;
                bool hot = i == _hoverSwatch;

                Color c = custom
                    ? (_host._hasCustomAccent ? _host._customAccent : Color.FromArgb(118, 132, 154))
                    : IslandForm.AccentSetA[i];
                if (sel)
                {
                    using (SolidBrush halo = new SolidBrush(Color.FromArgb(60, c.R, c.G, c.B)))
                        g.FillEllipse(halo, cx - 21f, cy - 21f, 42f, 42f);
                    using (Pen ring = new Pen(Color.FromArgb(230, 255, 255, 255), 2f))
                        g.DrawEllipse(ring, cx - 16f, cy - 16f, 32f, 32f);
                }
                else if (hot)
                {
                    using (Pen ring = new Pen(Color.FromArgb(120, 255, 255, 255), 1.4f))
                        g.DrawEllipse(ring, cx - 16f, cy - 16f, 32f, 32f);
                }
                using (SolidBrush b = new SolidBrush(c))
                    g.FillEllipse(b, cx - 13f, cy - 13f, 26f, 26f);

                if (custom && !_host._hasCustomAccent)
                {
                    using (Pen plus = new Pen(Color.White, 1.8f))
                    {
                        plus.StartCap = LineCap.Round;
                        plus.EndCap = LineCap.Round;
                        g.DrawLine(plus, cx - 5f, cy, cx + 5f, cy);
                        g.DrawLine(plus, cx, cy - 5f, cx, cy + 5f);
                    }
                }
            }

        }

        void DrawSegmented(Graphics g, Row r)
        {
            int n = r.Options.Length;
            float segW = CW / n;
            using (GraphicsPath bp = RRect(new RectangleF(CX0, r.Y + 2f, CW, 32f), 9f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(80, 0, 0, 0)))
                g.FillPath(b, bp);
            int sel = r.GetI();
            for (int i = 0; i < n; i++)
            {
                RectangleF seg = new RectangleF(CX0 + segW * i + 2.5f, r.Y + 4.5f, segW - 5f, 27f);
                if (i == sel)
                {
                    using (GraphicsPath sp = RRect(seg, 8f))
                    using (LinearGradientBrush lb = new LinearGradientBrush(seg, IslandForm.Accent2, Color.FromArgb(255, 70, 40, 200), 45f))
                        g.FillPath(lb, sp);
                }
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (SolidBrush tb = new SolidBrush(i == sel ? Color.White : Ink2))
                    g.DrawString(r.Options[i], _fBtn, tb, seg, sf);
            }
        }

        int SegAt(float x, Row r)
        {
            int n = r.Options.Length;
            float segW = CW / n;
            if (x < CX0 || x > CX0 + CW) return -1;
            int i = (int)((x - CX0) / segW);
            if (i < 0) i = 0;
            if (i >= n) i = n - 1;
            return i;
        }

        void DrawPill(Graphics g, RectangleF r, string text, bool primary, bool hot)
        {
            using (GraphicsPath path = RRect(r, r.Height / 2f))
            {
                if (primary)
                {
                    using (LinearGradientBrush lb = new LinearGradientBrush(r, IslandForm.Accent2,
                        Color.FromArgb(255, 70, 40, 200), 45f))
                        g.FillPath(lb, path);
                }
                else
                {
                    int add = hot ? 24 : 0;
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(44 + add, 255, 255, 255)))
                        g.FillPath(b, path);
                    using (Pen p = new Pen(Color.FromArgb(70 + add, 255, 255, 255), 1f))
                        g.DrawPath(p, path);
                }
            }
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (SolidBrush b = new SolidBrush(primary ? Color.White : Ink))
                g.DrawString(text, _fBtn, b, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
        }

        void ShadowText(Graphics g, string text, Font f, Color color, RectangleF r)
        {
            ShadowText(g, text, f, color, r, null);
        }

        void ShadowText(Graphics g, string text, Font f, Color color, RectangleF r, StringFormat sf)
        {
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
            {
                g.DrawString(text, f, sh, new RectangleF(r.X + 1f, r.Y + 1.4f, r.Width, r.Height), sf);
                g.DrawString(text, f, sh, new RectangleF(r.X + 0.4f, r.Y + 0.6f, r.Width, r.Height), sf);
            }
            using (SolidBrush b = new SolidBrush(color))
                g.DrawString(text, f, b, r, sf);
        }

        void Blit(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, oldBmp = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                oldBmp = SelectObject(memDc, hBmp);
                POINT src = new POINT(0, 0);
                SIZE size = new SIZE(bmp.Width, bmp.Height);
                POINT dst = new POINT(_winX, _winY);
                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.BlendOp = 0; blend.BlendFlags = 0; blend.SourceConstantAlpha = 255; blend.AlphaFormat = 1;
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                if (hBmp != IntPtr.Zero) { SelectObject(memDc, oldBmp); DeleteObject(hBmp); }
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        static GraphicsPath RRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); p.CloseFigure(); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
