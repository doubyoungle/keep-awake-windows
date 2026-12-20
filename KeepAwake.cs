using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace KeepAwakeTool
{
    internal static class NativeMethods
    {
        public const int PowerRequestDisplayRequired = 0;
        public const int PowerRequestSystemRequired = 1;

        public const uint ES_CONTINUOUS = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED = 0x00000001;
        public const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public const uint POWER_REQUEST_CONTEXT_VERSION = 0;
        public const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        public struct REASON_CONTEXT
        {
            public uint Version;
            public uint Flags;
            public IntPtr SimpleReasonString;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool PowerSetRequest(IntPtr powerRequest, int requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool PowerClearRequest(IntPtr powerRequest, int requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SetThreadExecutionState(uint flags);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
    }

    /// <summary>
    /// Holds one "do not idle-sleep" request for as long as this object is alive.
    /// Primary path: PowerCreateRequest/PowerSetRequest (handle dies with the process).
    /// Fallback: a dedicated thread calling SetThreadExecutionState.
    /// </summary>
    internal sealed class AwakeLock : IDisposable
    {
        private IntPtr handle;
        private Thread legacyThread;
        private readonly AutoResetEvent legacySignal = new AutoResetEvent(false);
        private volatile bool legacyStop;
        private volatile bool legacyScreen;
        private bool screenRequested;
        private bool disposed;

        public AwakeLock(string reason)
        {
            IntPtr reasonPtr = Marshal.StringToHGlobalUni(reason);
            try
            {
                NativeMethods.REASON_CONTEXT ctx = new NativeMethods.REASON_CONTEXT();
                ctx.Version = NativeMethods.POWER_REQUEST_CONTEXT_VERSION;
                ctx.Flags = NativeMethods.POWER_REQUEST_CONTEXT_SIMPLE_STRING;
                ctx.SimpleReasonString = reasonPtr;
                IntPtr h = NativeMethods.PowerCreateRequest(ref ctx);
                if (h != IntPtr.Zero && h != new IntPtr(-1))
                {
                    if (NativeMethods.PowerSetRequest(h, NativeMethods.PowerRequestSystemRequired))
                        handle = h;
                    else
                        NativeMethods.CloseHandle(h);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(reasonPtr);
            }

            if (handle == IntPtr.Zero)
                StartLegacy();
        }

        public string Mode
        {
            get { return handle != IntPtr.Zero ? "PowerCreateRequest" : "SetThreadExecutionState"; }
        }

        public bool SetScreen(bool keepOn)
        {
            screenRequested = keepOn;
            if (handle != IntPtr.Zero)
            {
                if (keepOn)
                    return NativeMethods.PowerSetRequest(handle, NativeMethods.PowerRequestDisplayRequired);
                NativeMethods.PowerClearRequest(handle, NativeMethods.PowerRequestDisplayRequired);
                return true;
            }
            legacyScreen = keepOn;
            legacySignal.Set();
            return true;
        }

        private void StartLegacy()
        {
            legacyStop = false;
            legacyScreen = screenRequested;
            legacyThread = new Thread(LegacyLoop);
            legacyThread.IsBackground = true;
            legacyThread.Name = "KeepAwakeLegacy";
            legacyThread.Start();
        }

        private void LegacyLoop()
        {
            while (!legacyStop)
            {
                uint flags = NativeMethods.ES_CONTINUOUS | NativeMethods.ES_SYSTEM_REQUIRED;
                if (legacyScreen) flags |= NativeMethods.ES_DISPLAY_REQUIRED;
                NativeMethods.SetThreadExecutionState(flags);
                legacySignal.WaitOne(10000);
            }
            NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (handle != IntPtr.Zero)
            {
                NativeMethods.PowerClearRequest(handle, NativeMethods.PowerRequestSystemRequired);
                if (screenRequested)
                    NativeMethods.PowerClearRequest(handle, NativeMethods.PowerRequestDisplayRequired);
                NativeMethods.CloseHandle(handle);
                handle = IntPtr.Zero;
            }
            if (legacyThread != null)
            {
                legacyStop = true;
                legacySignal.Set();
                legacyThread.Join(2000);
                legacyThread = null;
            }
            legacySignal.Close();
        }
    }

    internal static class TrayIcons
    {
        private const int IconSize = 32;

        private static readonly Color AwakeColor = Color.FromArgb(0xF5, 0x9E, 0x0B);
        private static readonly Color SleepColor = Color.FromArgb(0x94, 0xA3, 0xB8);

        /// <summary>Draws the 32x32 tray artwork: a coffee cup, with steam when awake.</summary>
        public static Bitmap Draw(bool awake)
        {
            Bitmap bmp = new Bitmap(IconSize, IconSize, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                using (SolidBrush circle = new SolidBrush(awake ? AwakeColor : SleepColor))
                    g.FillEllipse(circle, 1f, 1f, 30f, 30f);

                if (awake)
                {
                    using (Pen steam = new Pen(Color.FromArgb(235, 255, 255, 255), 2f))
                    {
                        steam.StartCap = LineCap.Round;
                        steam.EndCap = LineCap.Round;
                        g.DrawBezier(steam, 13f, 11.5f, 11f, 10f, 15f, 9f, 13f, 7f);
                        g.DrawBezier(steam, 18.5f, 11.5f, 16.5f, 10f, 20.5f, 9f, 18.5f, 7f);
                    }
                }

                using (SolidBrush white = new SolidBrush(Color.White))
                {
                    using (GraphicsPath cup = RoundedRect(9f, 14f, 12f, 10f, 3f))
                        g.FillPath(white, cup);
                    using (Pen pen = new Pen(Color.White, 2f))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawArc(pen, 19.5f, 16f, 5f, 5f, -90f, 180f);
                        g.DrawLine(pen, 8f, 26.5f, 23f, 26.5f);
                    }
                }
            }
            return bmp;
        }

        /// <summary>Builds a real 32bpp ICO in memory so the alpha channel survives in the tray.</summary>
        public static Icon Create(bool awake)
        {
            byte[] bgra = new byte[IconSize * IconSize * 4];
            using (Bitmap bmp = Draw(awake))
            {
                BitmapData data = bmp.LockBits(new Rectangle(0, 0, IconSize, IconSize), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte[] row = new byte[IconSize * 4];
                    for (int y = 0; y < IconSize; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        // ICO stores XOR pixels bottom-up.
                        Buffer.BlockCopy(row, 0, bgra, (IconSize - 1 - y) * IconSize * 4, row.Length);
                    }
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }

            // 1bpp AND mask: 32 rows, each row padded to 4 bytes.
            byte[] mask = new byte[IconSize * 4];
            for (int y = 0; y < IconSize; y++)
            {
                for (int x = 0; x < IconSize; x++)
                {
                    if (bgra[(y * IconSize + x) * 4 + 3] == 0)
                        mask[y * 4 + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }

            int xorSize = bgra.Length;
            uint imageSize = (uint)(40 + xorSize + mask.Length);
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            // ICONDIR
            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)1);
            // ICONDIRENTRY
            w.Write((byte)IconSize);
            w.Write((byte)IconSize);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(imageSize);
            w.Write((uint)22);
            // BITMAPINFOHEADER (height doubled: XOR bitmap + AND mask)
            w.Write((uint)40);
            w.Write(IconSize);
            w.Write(IconSize * 2);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write((uint)0);
            w.Write(imageSize - 40);
            w.Write(0);
            w.Write(0);
            w.Write((uint)0);
            w.Write((uint)0);
            w.Write(bgra);
            w.Write(mask);
            w.Flush();
            ms.Position = 0;
            return new Icon(ms);
        }

        private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath path = new GraphicsPath();
            float d = r * 2f;
            path.AddArc(x, y, d, d, 180f, 90f);
            path.AddArc(x + w - d, y, d, d, 270f, 90f);
            path.AddArc(x + w - d, y + h - d, d, d, 0f, 90f);
            path.AddArc(x, y + h - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class Options
    {
        public TimeSpan? For;
        public bool Screen;
        public bool Headless;
        public bool Help;
        public string Error;

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string lower = a.ToLowerInvariant();
                if (lower == "--help" || lower == "-h" || a == "/?" || lower == "/help")
                {
                    o.Help = true;
                }
                else if (lower == "--screen" || lower == "--display")
                {
                    o.Screen = true;
                }
                else if (lower == "--headless" || lower == "--no-tray")
                {
                    o.Headless = true;
                }
                else if (lower == "--for" || lower.StartsWith("--for="))
                {
                    string value = lower.StartsWith("--for=") ? a.Substring(6) : (i + 1 < args.Length ? args[++i] : null);
                    TimeSpan dur;
                    if (value == null || !Program.TryParseDuration(value, out dur))
                    {
                        string shown = string.IsNullOrEmpty(value) ? "(空)" : value;
                        o.Error = "无效的时长：" + shown + "。示例：90（分钟）、45m、2h、1h30m。";
                        return o;
                    }
                    o.For = dur;
                }
                else
                {
                    o.Error = "未知参数：" + a;
                    return o;
                }
            }
            return o;
        }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private const string AppTitle = "KeepAwake";

        private static readonly string[] TimerLabels = { "不定时", "30 分钟", "1 小时", "2 小时", "4 小时", "8 小时" };
        private static readonly TimeSpan[] TimerValues = { TimeSpan.Zero, TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(4), TimeSpan.FromHours(8) };

        private readonly NotifyIcon notifyIcon;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem awakeItem;
        private readonly ToolStripMenuItem screenItem;
        private readonly ToolStripMenuItem timerItem;
        private readonly List<ToolStripMenuItem> timerChoices = new List<ToolStripMenuItem>();
        private readonly Icon iconOn;
        private readonly Icon iconOff;
        private readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();

        private AwakeLock awakeLock;
        private bool screenOn;
        private DateTime? timerEnd;
        private int timerIndex;
        private bool cleaned;
        private bool disposed;

        public TrayApp(Options options)
        {
            iconOn = TrayIcons.Create(true);
            iconOff = TrayIcons.Create(false);

            menu = new ContextMenuStrip();
            menu.ShowCheckMargin = true;
            menu.ShowImageMargin = false;
            try { menu.Font = new Font("Microsoft YaHei UI", 9f); } catch { }

            awakeItem = new ToolStripMenuItem("保持唤醒");
            awakeItem.Click += delegate { SetAwake(awakeLock == null); };
            menu.Items.Add(awakeItem);

            screenItem = new ToolStripMenuItem("同时保持屏幕常亮");
            screenItem.Click += delegate
            {
                screenOn = !screenOn;
                if (awakeLock != null) awakeLock.SetScreen(screenOn);
                UpdateUi();
            };
            menu.Items.Add(screenItem);

            timerItem = new ToolStripMenuItem("定时关闭");
            ToolStripDropDownMenu timerMenu = timerItem.DropDown as ToolStripDropDownMenu;
            if (timerMenu != null)
            {
                timerMenu.ShowCheckMargin = true;
                timerMenu.ShowImageMargin = false;
            }
            for (int i = 0; i < TimerLabels.Length; i++)
            {
                int index = i;
                ToolStripMenuItem choice = new ToolStripMenuItem(TimerLabels[i]);
                choice.Click += delegate { ApplyTimer(index); };
                timerChoices.Add(choice);
                timerItem.DropDownItems.Add(choice);
            }
            menu.Items.Add(timerItem);
            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { Shutdown(); };
            menu.Items.Add(exitItem);

            notifyIcon = new NotifyIcon();
            notifyIcon.Icon = iconOff;
            notifyIcon.Text = AppTitle;
            notifyIcon.ContextMenuStrip = menu;
            notifyIcon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) SetAwake(awakeLock == null);
            };

            tick.Interval = 500;
            tick.Tick += OnTick;

            screenOn = options.Screen;
            if (options.For.HasValue)
            {
                timerEnd = DateTime.Now + options.For.Value;
                timerIndex = FindPresetIndex(options.For.Value);
            }
            SetAwake(true);
            notifyIcon.Visible = true;
        }

        private static int FindPresetIndex(TimeSpan value)
        {
            for (int i = 1; i < TimerValues.Length; i++)
            {
                if (TimerValues[i] == value) return i;
            }
            return -1;
        }

        private void SetAwake(bool on)
        {
            if (cleaned) return;
            if (on && awakeLock == null)
            {
                try
                {
                    awakeLock = new AwakeLock(Program.LockReason);
                    if (screenOn) awakeLock.SetScreen(true);
                }
                catch (Exception ex)
                {
                    awakeLock = null;
                    MessageBox.Show("无法开启保持唤醒：" + ex.Message, AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            else if (!on && awakeLock != null)
            {
                awakeLock.Dispose();
                awakeLock = null;
                timerEnd = null;
                timerIndex = 0;
            }
            UpdateUi();
        }

        private void ApplyTimer(int index)
        {
            timerIndex = index;
            if (index <= 0)
            {
                timerEnd = null;
                UpdateUi();
                return;
            }
            timerEnd = DateTime.Now + TimerValues[index];
            if (awakeLock == null) SetAwake(true);
            else UpdateUi();
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (awakeLock != null && timerEnd.HasValue && DateTime.Now >= timerEnd.Value)
            {
                timerIndex = 0;
                SetAwake(false);
                notifyIcon.ShowBalloonTip(4000, AppTitle, "定时已到，已恢复自动睡眠。", ToolTipIcon.Info);
                return;
            }
            UpdateUi();
        }

        private TimeSpan Remaining()
        {
            if (!timerEnd.HasValue) return TimeSpan.Zero;
            TimeSpan left = timerEnd.Value - DateTime.Now;
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }

        private static string FormatLeft(TimeSpan left)
        {
            if (left.TotalHours >= 1)
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)left.TotalHours, left.Minutes, left.Seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", left.Minutes, left.Seconds);
        }

        private void UpdateUi()
        {
            if (cleaned) return;
            bool on = awakeLock != null;
            bool counting = on && timerEnd.HasValue;
            TimeSpan left = counting ? Remaining() : TimeSpan.Zero;

            notifyIcon.Icon = on ? iconOn : iconOff;

            string tip;
            if (!on) tip = "保持唤醒：关";
            else if (counting) tip = "保持唤醒：开 · 剩余 " + FormatLeft(left);
            else tip = screenOn ? "保持唤醒：开 · 屏幕常亮" : "保持唤醒：开";
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            notifyIcon.Text = tip;

            awakeItem.Checked = on;
            screenItem.Enabled = on;
            screenItem.Checked = screenOn;
            timerItem.Text = counting ? "定时关闭（剩余 " + FormatLeft(left) + "）" : "定时关闭";
            for (int i = 0; i < timerChoices.Count; i++)
                timerChoices[i].Checked = (i == timerIndex);

            if (counting && !tick.Enabled) tick.Start();
            else if (!counting && tick.Enabled) tick.Stop();
        }

        private void Shutdown()
        {
            Cleanup();
            ExitThread();
        }

        private void Cleanup()
        {
            if (cleaned) return;
            cleaned = true;
            tick.Stop();
            try { notifyIcon.Visible = false; } catch { }
            if (awakeLock != null)
            {
                awakeLock.Dispose();
                awakeLock = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposed)
            {
                base.Dispose(disposing);
                return;
            }
            disposed = true;
            if (disposing)
            {
                Cleanup();
                tick.Dispose();
                notifyIcon.Dispose();
                menu.Dispose();
                iconOn.Dispose();
                iconOff.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        public const string LockReason = "KeepAwake: keeping the computer awake";

        private const string UsageText =
            "KeepAwake — 保持 Windows 不因空闲自动睡眠\n\n" +
            "用法：KeepAwake.exe [选项]\n\n" +
            "  （无选项）     显示托盘图标：左键切换保持唤醒开/关，右键可设屏幕常亮与定时\n" +
            "  --for <时长>   定时自动关闭：省略单位=分钟，s 秒、m 分、h 时，可组合，如 2h、1h30m\n" +
            "  --screen       同时保持屏幕常亮（默认只保系统不睡，屏幕仍可自动关闭）\n" +
            "  --headless     不显示托盘图标，只在后台持有防休眠锁（配合 --for 使用）\n" +
            "  --help         显示本说明";

        [STAThread]
        private static int Main(string[] args)
        {
#if SELFTEST
            if (args.Length > 0 && args[0] == "--selftest") return RunSelfTest(args);
#endif
            Options o = Options.Parse(args);
            if (o.Help)
            {
                MessageBox.Show(UsageText, "KeepAwake", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            if (o.Error != null)
            {
                MessageBox.Show(o.Error + "\n\n" + UsageText, "KeepAwake", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }
            try { NativeMethods.SetProcessDPIAware(); } catch { }

            if (o.Headless) return RunHeadless(o.Screen, o.For);

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\KeepAwakeTray_8F3C2A", out createdNew))
            {
                if (!createdNew) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (TrayApp app = new TrayApp(o))
                {
                    Application.Run(app);
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        private static int RunHeadless(bool screen, TimeSpan? duration)
        {
            using (AwakeLock awakeLock = new AwakeLock(LockReason))
            {
                if (screen) awakeLock.SetScreen(true);
                if (duration.HasValue) SleepFor(duration.Value);
                else Thread.Sleep(Timeout.Infinite);
            }
            return 0;
        }

        private static void SleepFor(TimeSpan span)
        {
            DateTime end = DateTime.Now + span;
            while (true)
            {
                TimeSpan left = end - DateTime.Now;
                if (left <= TimeSpan.Zero) return;
                int ms = (int)Math.Min(left.TotalMilliseconds, 60000.0);
                if (ms > 0) Thread.Sleep(ms);
            }
        }

        internal static bool TryParseDuration(string text, out TimeSpan result)
        {
            result = TimeSpan.Zero;
            if (string.IsNullOrEmpty(text)) return false;
            text = text.Trim().ToLowerInvariant();

            double bare;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out bare))
            {
                if (bare <= 0 || double.IsNaN(bare) || double.IsInfinity(bare)) return false;
                result = TimeSpan.FromMinutes(bare);
                return true;
            }

            double totalSeconds = 0;
            int i = 0;
            while (i < text.Length)
            {
                int start = i;
                while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
                if (i == start || i >= text.Length) return false;
                double value;
                if (!double.TryParse(text.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
                char unit = text[i++];
                if (value < 0) return false;
                if (unit == 'd') totalSeconds += value * 86400.0;
                else if (unit == 'h') totalSeconds += value * 3600.0;
                else if (unit == 'm') totalSeconds += value * 60.0;
                else if (unit == 's') totalSeconds += value;
                else return false;
            }
            if (totalSeconds <= 0 || totalSeconds > TimeSpan.MaxValue.TotalSeconds) return false;
            result = TimeSpan.FromSeconds(totalSeconds);
            return true;
        }

#if SELFTEST
        private static int RunSelfTest(string[] args)
        {
            string outDir = args.Length > 1 ? args[1] : Environment.CurrentDirectory;
            using (AwakeLock awakeLock = new AwakeLock(LockReason))
            {
                Console.WriteLine("lock=" + awakeLock.Mode);
                Console.WriteLine("setScreen(true)=" + awakeLock.SetScreen(true));
                Console.WriteLine("setScreen(false)=" + awakeLock.SetScreen(false));
            }
            Console.WriteLine("released");

            string[] samples = { "90", "45m", "2h", "1h30m", "3600s", "1.5h", "0", "abc", "1h30", "" };
            foreach (string sample in samples)
            {
                TimeSpan d;
                bool ok = TryParseDuration(sample, out d);
                Console.WriteLine("parse '" + sample + "' => " + (ok ? d.ToString() : "invalid"));
            }

            using (Bitmap onBmp = TrayIcons.Draw(true)) onBmp.Save(Path.Combine(outDir, "icon-on.png"), ImageFormat.Png);
            using (Bitmap offBmp = TrayIcons.Draw(false)) offBmp.Save(Path.Combine(outDir, "icon-off.png"), ImageFormat.Png);
            using (Icon icon = TrayIcons.Create(true))
                Console.WriteLine("icon size=" + icon.Size);
            Console.WriteLine("icons saved to " + outDir);
            return 0;
        }
#endif
    }
}
