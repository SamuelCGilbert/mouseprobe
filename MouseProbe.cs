// MouseProbe: measures mouse event timing on Windows.
//
// It records two streams while you move the mouse:
//   raw  - WM_INPUT raw input, what games read (receiver / USB / hub path)
//   hook - a WH_MOUSE_LL hook installed by this program, which Windows calls
//          before it delivers the event to the rest of the system
// and the delay from our hook call to the matching raw input event, which
// grows when other programs' low-level mouse hooks answer slowly.
//
// Usage: MouseProbe.exe [--seconds 8] [--label name] [--out result.json] [--wait 180]
//   A window tells you when to move the mouse; the result is written as JSON.
//        MouseProbe.exe --monitor [--wait minutes] [--out log.txt]
//   Runs hidden and logs stutter while you use the PC normally (see MonitorForm).
// Project page: https://github.com/SamuelCGilbert/mouseprobe (GPL-3.0)
// Build: csc /target:winexe /out:MouseProbe.exe MouseProbe.cs  (see build.ps1)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class MouseProbe
{
    [STAThread]
    static int Main(string[] args)
    {
        double seconds = 8, wait = 180;
        string label = "run", outPath = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--seconds") seconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (args[i] == "--label") label = args[++i];
            else if (args[i] == "--out") outPath = args[++i];
            else if (args[i] == "--wait") wait = double.Parse(args[++i], CultureInfo.InvariantCulture);
        }
        Application.EnableVisualStyles();
        if (args.Contains("--monitor"))
        {
            Application.Run(new MonitorForm(wait, outPath ?? "mouseprobe-monitor.log"));
            return 0;
        }
        var form = new ProbeForm(seconds, wait, label);
        Application.Run(form);
        string json = form.ResultJson ?? "{\"label\":\"" + label + "\",\"error\":\"timed out waiting for movement\"}";
        if (outPath != null) File.WriteAllText(outPath, json);
        else Console.WriteLine(json);
        return form.ResultJson == null ? 1 : 0;
    }
}

// Monitor mode: runs hidden for --wait minutes and logs every gap in the
// middle of continuous mouse movement. For each gap it notes:
//   burst - events that arrived in the 3 ms after the gap. Many = Windows held
//           the events back (a slow hook or a stalled input thread) and then
//           released them together. Few = the mouse sent nothing (dropout).
//   jump  - cursor distance of the first event after the gap, compared with the
//           typical step. A big jump with no burst = the receiver/USB dropped out
//           and the mouse sent the accumulated movement in one report.
// Gaps with neither are left out: they are the hand pausing.
class MonitorForm : Form
{
    const int WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200, LLMHF_INJECTED = 1;
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public int X, Y; public uint MouseData, Flags, Time; public IntPtr Extra; }
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, int thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    const int N = 1 << 16;
    readonly long[] t = new long[N]; readonly int[] x = new int[N], y = new int[N];
    long n;                       // events recorded (ring index = n % N)
    long checkedUpTo = 1;
    readonly HookProc proc; IntPtr hook;
    readonly string logPath; readonly double minutes;
    readonly Timer timer = new Timer { Interval = 250 };
    readonly long startTick = Stopwatch.GetTimestamp();
    int gaps, moveSeconds; long lastMoveSecond = -1;

    public MonitorForm(double minutes, string logPath)
    {
        this.minutes = minutes; this.logPath = logPath;
        ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.None; Opacity = 0;
        proc = Hook;
        timer.Tick += (s, e) => Scan();
        File.AppendAllText(logPath, string.Format("# monitor started {0:yyyy-MM-dd HH:mm:ss}, {1} min\n", DateTime.Now, minutes));
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated) { CreateHandle(); hook = SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0); timer.Start(); }
        base.SetVisibleCore(false);
    }

    IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (int)wParam == WM_MOUSEMOVE)
        {
            long now = Stopwatch.GetTimestamp();
            var m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
            if ((m.Flags & LLMHF_INJECTED) == 0)
            {
                int i = (int)(n % N); t[i] = now; x[i] = m.X; y[i] = m.Y; n++;
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    double Ms(long a, long b) { return (b - a) * 1000.0 / Stopwatch.Frequency; }
    double Dist(long a, long b) { int i = (int)(a % N), j = (int)(b % N); double dx = x[j] - x[i], dy = y[j] - y[i]; return Math.Sqrt(dx * dx + dy * dy); }

    void Scan()
    {
        double f = Stopwatch.Frequency;
        long now = Stopwatch.GetTimestamp();
        if ((now - startTick) / f / 60 > minutes) { Finish(); return; }
        long end = n - 12;                  // need events after a gap to judge it
        if (checkedUpTo < n - N + 20) checkedUpTo = n - N + 20;
        for (long k = Math.Max(checkedUpTo, 9); k < end; k++)
        {
            long sec = (long)((t[k % N] - startTick) / f);
            if (sec != lastMoveSecond) { lastMoveSecond = sec; moveSeconds++; }
            double gap = Ms(t[(k - 1) % N], t[k % N]);
            if (gap < 12 || gap > 400) continue;
            // Moving steadily before and after: previous 8 and next 8 intervals short
            bool before = true, after = true;
            for (long q = k - 8; q < k - 1; q++) if (Ms(t[q % N], t[(q + 1) % N]) > 4) { before = false; break; }
            for (long q = k; q < k + 8; q++) if (Ms(t[q % N], t[(q + 1) % N]) > 4 && Ms(t[q % N], t[(q + 1) % N]) > gap / 4) { after = false; break; }
            if (!before || !after) continue;
            int burst = 0;
            for (long q = k + 1; q < end && Ms(t[k % N], t[q % N]) < 3; q++) burst++;
            var steps = new List<double>();
            for (long q = k - 8; q < k - 1; q++) steps.Add(Dist(q, q + 1));
            steps.Sort();
            double step = Math.Max(1, steps[steps.Count / 2]);
            double jump = Dist(k - 1, k) / step;
            string fg = "?";
            try { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); fg = Process.GetProcessById(pid).ProcessName; } catch { }
            // Cursor speed (px/ms) over the ~10 ms before the gap and after it.
            // A hand that stops slows down first; a freeze cuts off a fast movement.
            long b0 = k - 1; while (b0 > k - 60 && Ms(t[(b0 - 1) % N], t[(k - 1) % N]) < 10) b0--;
            double vBefore = Dist(b0, k - 1) / Math.Max(1, Ms(t[b0 % N], t[(k - 1) % N]));
            long a1 = k; while (a1 < end - 1 && Ms(t[k % N], t[(a1 + 1) % N]) < 10) a1++;
            double vAfter = Dist(k, a1) / Math.Max(1, Ms(t[k % N], t[a1 % N]));
            // A gap with no burst and no catch-up jump is almost always the hand
            // stopping briefly (tested: these show up just as often on a cable),
            // so only bursts and jumps count as stutters.
            string verdict = burst >= Math.Max(3, gap / 4) ? "HELD (events released in a burst: slow hook / busy system)"
                           : jump >= 3 ? "DROPOUT (no events, then one big jump: receiver/USB/wireless)"
                           : null;
            if (verdict == null) continue;
            gaps++;
            File.AppendAllText(logPath, string.Format(CultureInfo.InvariantCulture,
                "{0:HH:mm:ss.fff}  gap {1,6:0.0} ms  burst {2,3}  jump {3,5:0.0}x  speed {4,5:0.00}->{5,5:0.00} px/ms  fg={6}  {7}\n",
                DateTime.Now.AddMilliseconds(-Ms(t[k % N], now)), gap, burst, jump, vBefore, vAfter, fg, verdict));
        }
        checkedUpTo = Math.Max(checkedUpTo, end);
    }

    void Finish()
    {
        timer.Stop();
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        File.AppendAllText(logPath, string.Format("# monitor stopped {0:yyyy-MM-dd HH:mm:ss}, {1} gaps\n", DateTime.Now, gaps));
        Close();
    }
}

class ProbeForm : Form
{
    const int WM_INPUT = 0x00FF, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200, RID_INPUT = 0x10000003, RIM_TYPEMOUSE = 0;
    const int RIDEV_INPUTSINK = 0x00000100, LLMHF_INJECTED = 1;

    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public int Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTHEADER { public int Type, Size; public IntPtr Device, wParam; }
    [StructLayout(LayoutKind.Sequential)] struct RAWMOUSE { public ushort Flags; public ushort Pad; public ushort ButtonFlags, ButtonData; public uint RawButtons; public int LastX, LastY; public uint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public int X, Y; public uint MouseData, Flags, Time; public IntPtr Extra; }
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, int n, int size);
    [DllImport("user32.dll")] static extern int GetRawInputData(IntPtr h, int cmd, IntPtr data, ref int size, int headerSize);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, int thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    readonly double seconds, wait;
    readonly string label;
    readonly Label text;
    readonly HookProc hookProc;
    IntPtr hook;
    readonly long[] rawT = new long[400000];
    readonly IntPtr[] rawDev = new IntPtr[400000];
    readonly long[] hookT = new long[400000];
    int rawN, hookN;
    long startTick = -1, openTick;
    readonly Timer timer = new Timer { Interval = 100 };
    public string ResultJson;

    public ProbeForm(double seconds, double wait, string label)
    {
        this.seconds = seconds; this.wait = wait; this.label = label;
        Text = "Mouse probe: " + label;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        TopMost = true; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(900, 560); BackColor = Color.FromArgb(24, 24, 28);
        text = new Label { Dock = DockStyle.Fill, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 15f), Text = label + "\nMove the mouse in steady circles INSIDE this window to start." };
        Controls.Add(text);
        hookProc = HookCallback;
        timer.Tick += (s, e) => Tick();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var dev = new[] { new RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = RIDEV_INPUTSINK, Target = Handle } };
        RegisterRawInputDevices(dev, 1, Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        hook = SetWindowsHookEx(WH_MOUSE_LL, hookProc, GetModuleHandle(null), 0);
        openTick = Stopwatch.GetTimestamp();
        timer.Start();
    }

    // Windows 11 throttles raw input for background windows, so keep this one
    // in front (circle inside it; focus-follows-mouse moves focus otherwise).
    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }

    IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        long t = Stopwatch.GetTimestamp();
        if (code >= 0 && (int)wParam == WM_MOUSEMOVE && startTick >= 0 && hookN < hookT.Length)
        {
            var m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
            if ((m.Flags & LLMHF_INJECTED) == 0) hookT[hookN++] = t;
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    protected override void WndProc(ref Message msg)
    {
        if (msg.Msg == WM_INPUT)
        {
            long t = Stopwatch.GetTimestamp();
            int size = 0, hdr = Marshal.SizeOf(typeof(RAWINPUTHEADER));
            GetRawInputData(msg.LParam, RID_INPUT, IntPtr.Zero, ref size, hdr);
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetRawInputData(msg.LParam, RID_INPUT, buf, ref size, hdr) == size)
                {
                    var h = (RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(RAWINPUTHEADER));
                    var m = (RAWMOUSE)Marshal.PtrToStructure(buf + hdr, typeof(RAWMOUSE));
                    if (h.Type == RIM_TYPEMOUSE && (m.LastX != 0 || m.LastY != 0))
                    {
                        if (startTick < 0) { startTick = t; text.Text = label + "\nKeep circling inside this window..."; }
                        if (rawN < rawT.Length) { rawT[rawN] = t; rawDev[rawN] = h.Device; rawN++; }
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        base.WndProc(ref msg);
    }

    void Tick()
    {
        double f = Stopwatch.Frequency;
        long now = Stopwatch.GetTimestamp();
        if (startTick < 0)
        {
            if ((now - openTick) / f > wait) Close();
            return;
        }
        double el = (now - startTick) / f;
        if (el < seconds) { text.Text = label + string.Format("\nKeep circling... {0:0}s", Math.Ceiling(seconds - el)); return; }
        timer.Stop();
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        ResultJson = Analyse();
        text.Text = label + "\nDone - you can stop.";
        var close = new Timer { Interval = 1200 };
        close.Tick += (s, e) => Close();
        close.Start();
    }

    static double Pct(List<double> v, double p)
    {
        if (v.Count == 0) return 0;
        int i = (int)Math.Min(v.Count - 1, Math.Floor(p / 100.0 * v.Count));
        return v[i];
    }

    // Interval stats in ms. Gaps over 100 ms count as pauses in hand movement.
    static string Stats(List<long> ts, double f)
    {
        var iv = new List<double>();
        for (int i = 1; i < ts.Count; i++)
        {
            double d = (ts[i] - ts[i - 1]) * 1000.0 / f;
            if (d < 100) iv.Add(d);
        }
        if (iv.Count == 0) return "{}";
        double moving = iv.Sum() / 1000.0;
        var s = iv.OrderBy(x => x).ToList();
        double med = Pct(s, 50);
        double hitchAt = Math.Max(4.0, med * 8);
        int hitches = iv.Count(x => x >= hitchAt);
        return string.Format(CultureInfo.InvariantCulture,
            "{{\"events\":{0},\"rateHz\":{1:0},\"medianMs\":{2:0.000},\"p99Ms\":{3:0.000},\"p999Ms\":{4:0.000},\"maxMs\":{5:0.00},\"hitchThresholdMs\":{6:0.0},\"hitches\":{7},\"hitchesPerMin\":{8:0.0}}}",
            ts.Count, iv.Count / moving, med, Pct(s, 99), Pct(s, 99.9), s[s.Count - 1], hitchAt, hitches, hitches / moving * 60);
    }

    string Analyse()
    {
        double f = Stopwatch.Frequency;
        // Keep the device that sent most events (the mouse being moved).
        var main = Enumerable.Range(0, rawN).GroupBy(i => rawDev[i]).OrderByDescending(g => g.Count()).First().Key;
        var raw = Enumerable.Range(0, rawN).Where(i => rawDev[i] == main).Select(i => rawT[i]).ToList();
        var hk = hookT.Take(hookN).ToList();
        // Delay from our hook call to the next raw input event after it.
        var delays = new List<double>();
        int j = 0;
        foreach (long h in hk)
        {
            while (j < raw.Count && raw[j] < h) j++;
            if (j >= raw.Count) break;
            double d = (raw[j] - h) * 1000.0 / f;
            if (d < 100) delays.Add(d);
        }
        delays.Sort();
        string delay = delays.Count == 0 ? "{}" : string.Format(CultureInfo.InvariantCulture,
            "{{\"medianMs\":{0:0.000},\"p99Ms\":{1:0.000},\"p999Ms\":{2:0.000},\"maxMs\":{3:0.00}}}",
            Pct(delays, 50), Pct(delays, 99), Pct(delays, 99.9), delays[delays.Count - 1]);
        return string.Format("{{\"label\":\"{0}\",\"raw\":{1},\"hook\":{2},\"hookToRaw\":{3}}}",
            label.Replace("\"", "'"), Stats(raw, f), Stats(hk, f), delay);
    }
}
