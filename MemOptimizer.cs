using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace MemOpt
{
    /// <summary>优化范围位标志，7 项优化各占一位</summary>
    [Flags]
    internal enum MemSwapScope
    {
        None = 0,
        EmptyWorkingSets = 1 << 0,
        FlushFileCache = 1 << 1,
        FlushModifiedList = 1 << 2,
        PurgeStandbyList = 1 << 3,
        PurgeLowPriorityStandbyList = 1 << 4,
        RegistryReconciliation = 1 << 5,
        CombinePhysicalMemory = 1 << 6,
        All = 0x7F
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_FILECACHE_INFORMATION
        {
            public UIntPtr CurrentSize;
            public UIntPtr PeakSize;
            public UIntPtr PageFaultCount;
            public UIntPtr MinimumWorkingSet;
            public UIntPtr MaximumWorkingSet;
            public UIntPtr CurrentSizeIncludingTransitionInPages;
            public UIntPtr PeakSizeIncludingTransitionInPages;
            public UIntPtr TransitionRePurposeCount;
            public UIntPtr Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORY_COMBINE_INFORMATION_EX
        {
            public IntPtr Handle;
            public UIntPtr PagesCombined;
            public uint Flags;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("ntdll.dll")]
        public static extern uint NtSetSystemInformation(int SystemInformationClass, IntPtr SystemInformation, uint SystemInformationLength);

        [DllImport("ntdll.dll")]
        public static extern uint RtlNtStatusToDosError(uint Status);

        [DllImport("ntdll.dll")]
        public static extern uint RtlAdjustPrivilege(int Privilege, [MarshalAs(UnmanagedType.U1)] bool bEnable,
            [MarshalAs(UnmanagedType.U1)] bool bCurrentThread, [MarshalAs(UnmanagedType.U1)] out bool Enabled);

        // SYSTEM_INFORMATION_CLASS，用于 NtSetSystemInformation 调用
        public const int SystemMemoryListInformation = 80;
        public const int SystemFileCacheInformationEx = 81;
        public const int SystemCombinePhysicalMemoryInformation = 130;
        public const int SystemRegistryReconciliationInformation = 155;

        // SE_PRIVILEGE
        public const int SeIncreaseQuotaPrivilege = 5;
        public const int SeProfileSingleProcessPrivilege = 13;

        // MEMORY_LIST_COMMAND
        public const int MemoryEmptyWorkingSets = 2;
        public const int MemoryFlushModifiedList = 3;
        public const int MemoryPurgeStandbyList = 4;
        public const int MemoryPurgeLowPriorityStandbyList = 5;

        public const uint PROCESS_SET_QUOTA = 0x0100;
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
    }

    /// <summary>单个优化动作的执行结果</summary>
    internal class StepResult
    {
        public string Name;
        public MemSwapScope Flag;
        public bool Ok;
        public bool Skipped;
        public string Detail;
    }

    internal class OptimizeResult
    {
        public ulong AvailBefore;
        public ulong AvailAfter;
        public bool Admin;
        public List<StepResult> Steps = new List<StepResult>();
        public TimeSpan Elapsed;
        public int DoneCount;

        public long DeltaBytes
        {
            get
            {
                if (AvailAfter <= AvailBefore) return 0;
                return (long)(AvailAfter - AvailBefore);
            }
        }

        public double ReleasedMB
        {
            get { return Math.Round(DeltaBytes / 1024.0 / 1024.0, 1); }
        }
    }

    /// <summary>系统级内存操作实现，统一封装 NtSetSystemInformation 调用</summary>
    internal static class MemSwapWorks
    {
        private static bool SetSystemInformation(int infoClass, IntPtr info, uint length, out int dosError)
        {
            uint status = Native.NtSetSystemInformation(infoClass, info, length);
            if (status == 0)
            {
                dosError = 0;
                return true;
            }
            dosError = (int)Native.RtlNtStatusToDosError(status);
            return false;
        }

        private static bool ExecuteMemoryListOperation(int infoValue, out int dosError)
        {
            GCHandle handle = GCHandle.Alloc(infoValue, GCHandleType.Pinned);
            try
            {
                return SetSystemInformation(Native.SystemMemoryListInformation,
                    handle.AddrOfPinnedObject(), sizeof(int), out dosError);
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        }

        private static bool ExecuteStructureOperation<T>(T structure, int infoClass, out int dosError) where T : struct
        {
            GCHandle handle = GCHandle.Alloc(structure, GCHandleType.Pinned);
            try
            {
                return SetSystemInformation(infoClass, handle.AddrOfPinnedObject(),
                    (uint)Marshal.SizeOf(typeof(T)), out dosError);
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        }

        public static string ErrorText(int dosError)
        {
            if (dosError == 0) return "成功";
            try
            {
                return new Win32Exception(dosError).Message + "（错误码 " + dosError + "）";
            }
            catch
            {
                return "错误码 " + dosError;
            }
        }

        /// <summary>1. 清空全部进程工作集</summary>
        public static bool EmptyWorkingSets(out int dosError)
        {
            return ExecuteMemoryListOperation(Native.MemoryEmptyWorkingSets, out dosError);
        }

        /// <summary>2. 刷新系统文件缓存</summary>
        public static bool FlushFileCache(out int dosError)
        {
            Native.SYSTEM_FILECACHE_INFORMATION scfi = new Native.SYSTEM_FILECACHE_INFORMATION();
            scfi.MaximumWorkingSet = new UIntPtr(uint.MaxValue);
            scfi.MinimumWorkingSet = new UIntPtr(uint.MaxValue);
            return ExecuteStructureOperation(scfi, Native.SystemFileCacheInformationEx, out dosError);
        }

        /// <summary>3. 清空已修改页面列表</summary>
        public static bool FlushModifiedList(out int dosError)
        {
            return ExecuteMemoryListOperation(Native.MemoryFlushModifiedList, out dosError);
        }

        /// <summary>4. 清空待命内存列表</summary>
        public static bool PurgeStandbyList(out int dosError)
        {
            return ExecuteMemoryListOperation(Native.MemoryPurgeStandbyList, out dosError);
        }

        /// <summary>5. 清空低优先级待命内存列表</summary>
        public static bool PurgeLowPriorityStandbyList(out int dosError)
        {
            return ExecuteMemoryListOperation(Native.MemoryPurgeLowPriorityStandbyList, out dosError);
        }

        /// <summary>6. 注册表内存重整</summary>
        public static bool RegistryReconciliation(out int dosError)
        {
            return SetSystemInformation(Native.SystemRegistryReconciliationInformation, IntPtr.Zero, 0, out dosError);
        }

        /// <summary>7. 合并物理内存块</summary>
        public static bool CombinePhysicalMemory(out int dosError)
        {
            Native.MEMORY_COMBINE_INFORMATION_EX info = new Native.MEMORY_COMBINE_INFORMATION_EX();
            return ExecuteStructureOperation(info, Native.SystemCombinePhysicalMemoryInformation, out dosError);
        }
    }

    internal static class MemEngine
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

        public static bool IsBusy
        {
            get { return Gate.CurrentCount == 0; }
        }

        public static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        public static Native.MEMORYSTATUSEX GetInfo()
        {
            Native.MEMORYSTATUSEX s = new Native.MEMORYSTATUSEX();
            s.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            Native.GlobalMemoryStatusEx(ref s);
            return s;
        }

        public static string Fmt(ulong bytes)
        {
            double mb = bytes / 1024.0 / 1024.0;
            if (mb >= 1024.0) return (mb / 1024.0).ToString("0.0") + " GB";
            return Math.Round(mb).ToString("0") + " MB";
        }

        public static string FmtDelta(long bytes)
        {
            if (bytes <= 0) return "0 MB";
            return Fmt((ulong)bytes);
        }

        /// <summary>启用进程特权，封装 RtlAdjustPrivilege 调用</summary>
        public static bool SetPrivilege(int privilege, out string message)
        {
            try
            {
                bool enabled;
                uint status = Native.RtlAdjustPrivilege(privilege, true, false, out enabled);
                if (status != 0)
                {
                    int dos = (int)Native.RtlNtStatusToDosError(status);
                    message = MemSwapWorks.ErrorText(dos);
                    return false;
                }
                message = "成功";
                return true;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }

        /// <summary>逐进程回退方案：仅普通用户可用到的能力</summary>
        private static string FallbackWorkingSet(Action<string> log)
        {
            Process[] procs;
            try
            {
                procs = Process.GetProcesses();
            }
            catch (Exception ex)
            {
                return "枚举进程失败：" + ex.Message;
            }
            int ok = 0;
            int total = 0;
            for (int i = 0; i < procs.Length; i++)
            {
                Process p = procs[i];
                total++;
                IntPtr h = IntPtr.Zero;
                try
                {
                    h = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_SET_QUOTA, false, p.Id);
                    if (h != IntPtr.Zero && Native.EmptyWorkingSet(h)) ok++;
                }
                catch
                {
                }
                finally
                {
                    if (h != IntPtr.Zero) Native.CloseHandle(h);
                    try { p.Dispose(); } catch { }
                }
            }
            return "逐进程清理完成，成功 " + ok + "/" + total + " 个进程";
        }

        private static StepResult DoWorkingSets(bool admin, Action<string> log)
        {
            StepResult sr = new StepResult();
            sr.Flag = MemSwapScope.EmptyWorkingSets;
            sr.Name = "清空进程工作集";

            if (admin)
            {
                int dos;
                if (MemSwapWorks.EmptyWorkingSets(out dos))
                {
                    sr.Ok = true;
                    sr.Detail = "已通过系统内核清空全部进程工作集";
                    log("工作集：系统调用成功，全部进程工作集已回收。");
                    return sr;
                }
                log("工作集：系统调用失败（" + MemSwapWorks.ErrorText(dos) + "），改用逐进程清理。");
            }
            else
            {
                log("工作集：普通用户权限，使用逐进程清理方式。");
            }

            sr.Detail = FallbackWorkingSet(log);
            sr.Ok = sr.Detail.IndexOf("失败") < 0;
            log("工作集：" + sr.Detail + "。");
            return sr;
        }

        private static StepResult SimpleStep(MemSwapScope flag, string name, string okText, bool admin, Action<string> log, StepAction action)
        {
            StepResult sr = new StepResult();
            sr.Flag = flag;
            sr.Name = name;
            if (!admin)
            {
                sr.Skipped = true;
                sr.Detail = "需要管理员权限，已跳过";
                log(name + "：需要管理员权限，已跳过。");
                return sr;
            }
            int dos;
            try
            {
                if (action(out dos))
                {
                    sr.Ok = true;
                    sr.Detail = okText;
                    log(name + "：" + okText + "。");
                }
                else
                {
                    sr.Detail = "失败，" + MemSwapWorks.ErrorText(dos);
                    log(name + "：系统拒绝执行（" + MemSwapWorks.ErrorText(dos) + "）。");
                }
            }
            catch (Exception ex)
            {
                sr.Detail = "异常：" + ex.Message;
                log(name + "：执行异常（" + ex.Message + "）。");
            }
            return sr;
        }

        private delegate bool StepAction(out int dosError);

        public static OptimizeResult Optimize(int scope, Action<string> log)
        {
            // 防重入：用 SemaphoreSlim 保证同一时刻只执行一次优化
            if (!Gate.Wait(0))
            {
                log("已有优化正在进行中，本次请求已忽略。");
                return null;
            }

            try
            {
                OptimizeResult r = new OptimizeResult();
                Stopwatch sw = Stopwatch.StartNew();
                r.Admin = IsAdmin();
                log("当前权限：" + (r.Admin ? "管理员（全功能可用）" : "普通用户（仅工作集可用）"));

                r.AvailBefore = GetInfo().ullAvailPhys;
                log("优化前可用物理内存：" + Fmt(r.AvailBefore));

                if (r.Admin)
                {
                    string msg1, msg2;
                    bool p1 = SetPrivilege(Native.SeProfileSingleProcessPrivilege, out msg1);
                    bool p2 = SetPrivilege(Native.SeIncreaseQuotaPrivilege, out msg2);
                    log("权限提升：SeProfileSingleProcess=" + (p1 ? "成功" : msg1)
                        + "，SeIncreaseQuota=" + (p2 ? "成功" : msg2));
                    if (!p1 && !p2)
                    {
                        log("警告：系统调优权限获取失败，系统级优化项可能被拒绝。请允许管理员权限以使用内存优化。");
                    }
                }

                if ((scope & (int)MemSwapScope.EmptyWorkingSets) != 0)
                {
                    r.Steps.Add(DoWorkingSets(r.Admin, log));
                    Thread.Sleep(120);
                }

                if ((scope & (int)MemSwapScope.FlushFileCache) != 0)
                {
                    r.Steps.Add(SimpleStep(MemSwapScope.FlushFileCache, "刷新系统文件缓存",
                        "文件缓存已刷新", r.Admin, log, MemSwapWorks.FlushFileCache));
                    Thread.Sleep(120);
                }

                if ((scope & (int)MemSwapScope.FlushModifiedList) != 0)
                {
                    r.Steps.Add(SimpleStep(MemSwapScope.FlushModifiedList, "清空已修改页面列表",
                        "已修改页面列表已清空", r.Admin, log, MemSwapWorks.FlushModifiedList));
                    Thread.Sleep(120);
                }

                if ((scope & (int)MemSwapScope.PurgeStandbyList) != 0)
                {
                    r.Steps.Add(SimpleStep(MemSwapScope.PurgeStandbyList, "清空待命内存列表",
                        "待命内存列表已清空", r.Admin, log, MemSwapWorks.PurgeStandbyList));
                    Thread.Sleep(120);
                }

                if ((scope & (int)MemSwapScope.PurgeLowPriorityStandbyList) != 0)
                {
                    r.Steps.Add(SimpleStep(MemSwapScope.PurgeLowPriorityStandbyList, "清空低优先级待命列表",
                        "低优先级待命列表已清空", r.Admin, log, MemSwapWorks.PurgeLowPriorityStandbyList));
                    Thread.Sleep(120);
                }

                if ((scope & (int)MemSwapScope.RegistryReconciliation) != 0)
                {
                    r.Steps.Add(SimpleStep(MemSwapScope.RegistryReconciliation, "注册表内存重整",
                        "注册表内存已重整", r.Admin, log, MemSwapWorks.RegistryReconciliation));
                    Thread.Sleep(120);
                }

                if ((scope & (int)MemSwapScope.CombinePhysicalMemory) != 0)
                {
                    r.Steps.Add(SimpleStep(MemSwapScope.CombinePhysicalMemory, "合并物理内存块",
                        "物理内存块已合并", r.Admin, log, MemSwapWorks.CombinePhysicalMemory));
                    Thread.Sleep(120);
                }

                for (int i = 0; i < r.Steps.Count; i++)
                {
                    if (r.Steps[i].Ok) r.DoneCount++;
                }

                Thread.Sleep(600);
                r.AvailAfter = GetInfo().ullAvailPhys;
                sw.Stop();
                r.Elapsed = sw.Elapsed;
                log("优化后可用物理内存：" + Fmt(r.AvailAfter));
                log("本次耗时 " + sw.Elapsed.TotalSeconds.ToString("0.0") + " 秒，成功 "
                    + r.DoneCount + "/" + r.Steps.Count + " 项。");
                return r;
            }
            finally
            {
                Gate.Release();
            }
        }
    }
}

namespace MemOpt
{
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using System.Runtime.CompilerServices;
    using System.Text;
    using Microsoft.Web.WebView2.Core;
    using Microsoft.Web.WebView2.WinForms;

    /// <summary>WebView2 宿主窗体：承载 HTML 界面，负责真实数据推送与 JS 消息桥</summary>
    internal class MainForm : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;
        private const string UiResourceName = "MemOpt.ui.html";

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private static readonly string[] StepNames = new string[]
        {
            "清空进程工作集", "刷新系统文件缓存", "清空已修改页面列表",
            "清空待命内存列表", "清空低优先级待命列表", "注册表内存重整", "合并物理内存块"
        };

        private static readonly string[] StepKeys = new string[]
        {
            "EmptyWorkingSet", "SystemFileCache", "FlushModifiedList",
            "PurgeStandbyList", "PurgeLowPriority", "RegistryReconcile", "CombineMemory"
        };

        // 引擎日志行的实际前缀（与 StepNames 顺序一一对应）
        private static readonly string[] StepLogLabels = new string[]
        {
            "工作集", "刷新系统文件缓存", "清空已修改页面列表",
            "清空待命内存列表", "清空低优先级待命列表", "注册表内存重整", "合并物理内存块"
        };

        private readonly WebView2 web;
        private readonly System.Windows.Forms.Timer pump;
        private readonly bool autoRun;
        private readonly bool autoClose;
        private readonly int autoScope;
        private readonly string logFilePath;

        private bool coreReady;
        private bool running;
        private int intervalMs = 1000;

        public MainForm(bool runOnStart, int scope, bool closeWhenDone, string logPath)
        {
            autoRun = runOnStart;
            autoClose = closeWhenDone;
            autoScope = scope > 0 ? (scope & (int)MemSwapScope.All) : (int)MemSwapScope.All;
            logFilePath = logPath;

            Text = "内存优化";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(800, 956);
            MinimumSize = new Size(660, 520);
            BackColor = Color.FromArgb(244, 241, 234);
            DoubleBuffered = true;
            KeyPreview = true;

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { }

            web = new WebView2();
            web.Dock = DockStyle.Fill;
            web.AllowExternalDrop = false;
            web.DefaultBackgroundColor = Color.FromArgb(244, 241, 234);
            Controls.Add(web);

            pump = new System.Windows.Forms.Timer();
            pump.Interval = intervalMs;
            pump.Tick += delegate { PushMem(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            InitCore();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try { pump.Stop(); } catch { }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { web.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        private async void InitCore()
        {
            try
            {
                string dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MemOptimizer", "WebView2");
                if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
                await web.EnsureCoreWebView2Async(env);

                CoreWebView2 core = web.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.WebMessageReceived += OnWebMessage;

                coreReady = true;
                core.NavigationCompleted += OnNavCompleted;
                core.NavigateToString(LoadUiHtml());
            }
            catch (Exception ex)
            {
                MessageBox.Show("界面初始化失败：" + ex.Message
                    + "\r\n\r\n请确认系统中已安装 Microsoft Edge WebView2 Runtime。",
                    "内存优化", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        private async void OnNavCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            // 让窗体高度贴合 HTML 内容，避免滚动条或内容被裁切
            string probe =
                "(function(){var w=document.querySelector('.wrap');"
                + "if(!w)return 0;var r=w.getBoundingClientRect();"
                + "var cs=getComputedStyle(document.body);"
                + "var pb=parseFloat(cs.paddingBottom)||0;var mb=parseFloat(cs.marginBottom)||0;"
                + "return Math.ceil(r.bottom+pb+mb+2);})()";

            for (int round = 0; round < 6; round++)
            {
                try
                {
                    string json = await web.CoreWebView2.ExecuteScriptAsync(probe);
                    double cssH;
                    if (!double.TryParse(json, NumberStyles.Any, CultureInfo.InvariantCulture, out cssH)) break;
                    if (cssH < 200) break;

                    float scale = 1f;
                    try { using (Graphics g = CreateGraphics()) { scale = g.DpiX / 96f; } }
                    catch { }
                    if (scale < 1f) scale = 1f;

                    Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
                    int maxH = wa.Height - (int)(32 * scale);
                    double needH = cssH * scale * web.ZoomFactor;
                    int wantH = (int)Math.Ceiling(needH);

                    if (needH > maxH)
                    {
                        // 内容高于可用屏幕时按比例缩放，保证整页可见且无滚动条
                        double z = maxH / needH * web.ZoomFactor;
                        if (z < 0.8) z = 0.8;
                        web.ZoomFactor = z;
                        wantH = maxH;
                    }

                    if (Math.Abs(wantH - ClientSize.Height) <= 2) break;
                    ClientSize = new Size(ClientSize.Width, wantH);
                    CenterToScreen();
                    await System.Threading.Tasks.Task.Delay(220);
                }
                catch { break; }
            }
        }

        private static string LoadUiHtml()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(UiResourceName))
            {
                if (s == null)
                {
                    return "<html><body style=\"font-family:sans-serif;padding:24px\">界面资源缺失</body></html>";
                }
                using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                {
                    return r.ReadToEnd();
                }
            }
        }

        // ---------------- 与前端通信 ----------------

        private void SendToJs(string msg)
        {
            if (!coreReady || web.CoreWebView2 == null) return;
            try { web.CoreWebView2.PostWebMessageAsString(msg); }
            catch { }
        }

        /// <summary>后台线程安全地向前端推送消息</summary>
        private void Post(string msg)
        {
            try { BeginInvoke((MethodInvoker)delegate { SendToJs(msg); }); }
            catch { }
        }

        private static string CleanText(string text)
        {
            if (text == null) return "";
            string t = text.Replace("|", "／").Replace("\r", " ").Replace("\n", " ").Trim();
            return t;
        }

        private static string Num(double v)
        {
            return v.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg = null;
            try { msg = e.TryGetWebMessageAsString(); }
            catch { }

            if (string.IsNullOrEmpty(msg)) return;
            string[] p = msg.Split('|');
            string cmd = p[0];

            if (cmd == "ready")
            {
                PushPrivilege();
                PushMem();
                LogUi("ok", "引擎就绪 · NtSetSystemInformation");
                LogUi("t", "内存状态轮询已启动 · 间隔 " + (intervalMs / 1000) + "s");
                pump.Start();
                if (autoRun)
                {
                    int scope = autoScope;
                    BeginInvoke((MethodInvoker)delegate { RunOptimize(scope); });
                }
                return;
            }

            if (cmd == "optimize")
            {
                int scope;
                if (p.Length > 1 && int.TryParse(p[1], out scope) && scope > 0)
                {
                    RunOptimize(scope & (int)MemSwapScope.All);
                }
                return;
            }

            if (cmd == "drag")
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                return;
            }

            if (cmd == "minimize")
            {
                WindowState = FormWindowState.Minimized;
                return;
            }

            if (cmd == "close")
            {
                Close();
                return;
            }

            if (cmd == "adminRestart")
            {
                int scope;
                if (p.Length > 1 && int.TryParse(p[1], out scope))
                {
                    RestartAsAdmin(scope & (int)MemSwapScope.All);
                }
                else
                {
                    RestartAsAdmin((int)MemSwapScope.All);
                }
                return;
            }

            if (cmd == "refresh")
            {
                int sec;
                if (p.Length > 1 && int.TryParse(p[1], out sec) && sec >= 1 && sec <= 60)
                {
                    intervalMs = sec * 1000;
                    pump.Interval = intervalMs;
                    LogUi("t", "刷新间隔调整为 " + sec + " 秒");
                }
                return;
            }
        }

        private void PushPrivilege()
        {
            bool admin = MemEngine.IsAdmin();
            SendToJs("privilege|" + (admin ? "1" : "0"));
            WriteLogFile("权限：" + (admin ? "管理员" : "普通用户"));
        }

        private void PushMem()
        {
            if (!coreReady) return;
            try
            {
                Native.MEMORYSTATUSEX s = MemEngine.GetInfo();
                double totalMB = s.ullTotalPhys / 1024.0 / 1024.0;
                double availMB = s.ullAvailPhys / 1024.0 / 1024.0;
                double usedMB = totalMB - availMB;
                SendToJs("mem|" + Num(totalMB) + "|" + Num(usedMB) + "|" + Num(availMB) + "|" + s.dwMemoryLoad);
            }
            catch { }
        }

        private void LogUi(string level, string text)
        {
            string t = CleanText(text);
            SendToJs("log|" + level + "|" + t);
            WriteLogFile(t);
        }

        private void WriteLogFile(string text)
        {
            if (string.IsNullOrEmpty(logFilePath)) return;
            try
            {
                string line = DateTime.Now.ToString("HH:mm:ss") + "  " + text + "\r\n";
                File.AppendAllText(logFilePath, line, Encoding.UTF8);
            }
            catch { }
        }

        // ---------------- 执行真实优化 ----------------

        private void RunOptimize(int scope)
        {
            if (scope <= 0) return;
            if (running)
            {
                LogUi("er", "已有优化正在进行中，本次请求已忽略");
                return;
            }

            running = true;
            pump.Stop();

            Thread t = new Thread(delegate()
            {
                OptimizeResult r = null;
                try
                {
                    r = MemEngine.Optimize(scope, delegate(string line) { MemEngineLog(line); });
                }
                catch (Exception ex)
                {
                    Post("log|er|" + CleanText("优化线程异常：" + ex.Message));
                    WriteLogFile("优化线程异常：" + ex.Message);
                }

                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        running = false;
                        if (r != null) SendToJs(BuildDoneMsg(r));
                        PushMem();
                        pump.Start();
                        if (autoClose)
                        {
                            System.Windows.Forms.Timer quit = new System.Windows.Forms.Timer();
                            quit.Interval = 1500;
                            quit.Tick += delegate { quit.Stop(); quit.Dispose(); Close(); };
                            quit.Start();
                        }
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private static string BuildDoneMsg(OptimizeResult r)
        {
            double freedMB = r.DeltaBytes / 1024.0 / 1024.0;
            double beforeMB = r.AvailBefore / 1024.0 / 1024.0;
            double afterMB = r.AvailAfter / 1024.0 / 1024.0;
            return "done|" + Num(freedMB) + "|" + Num(beforeMB) + "|" + Num(afterMB)
                + "|" + r.DoneCount + "|" + r.Steps.Count + "|"
                + r.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static string LevelOf(string text)
        {
            if (text.IndexOf("失败") >= 0 || text.IndexOf("拒绝") >= 0
                || text.IndexOf("异常") >= 0 || text.IndexOf("警告") >= 0) return "er";
            if (text.IndexOf("成功") >= 0) return "ok";
            return "t";
        }

        private void MemEngineLog(string line)
        {
            string text = line == null ? "" : line.Trim();
            if (text.Length == 0) return;
            WriteLogFile(text);

            for (int i = 0; i < StepLogLabels.Length; i++)
            {
                string prefix = StepLogLabels[i] + "：";
                if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;

                string detail = text.Substring(prefix.Length).Trim();
                detail = detail.TrimEnd('。');
                string state = "0";
                if (detail.IndexOf("跳过") >= 0) state = "2";
                else if (detail.IndexOf("失败") < 0 && detail.IndexOf("拒绝") < 0
                         && detail.IndexOf("异常") < 0) state = "1";

                Post("step|" + StepKeys[i] + "|" + StepNames[i] + "|" + state + "|" + CleanText(detail));
                return;
            }

            Post("log|" + LevelOf(text) + "|" + CleanText(text));
        }

        private void RestartAsAdmin(int scope)
        {
            if (scope <= 0) scope = (int)MemSwapScope.All;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.Arguments = "--memory --scope=" + scope;
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("提权失败或被取消：" + ex.Message, "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    /// <summary>运行时自举：把内嵌的 WebView2 组件释放到本地固定目录，并在任何 WebView2 调用前指定加载路径。</summary>
    internal static class RuntimeBoot
    {
        private const string LoaderName = "WebView2Loader.dll";
        private const string CoreName = "Microsoft.Web.WebView2.Core.dll";
        private const string WinFormsName = "Microsoft.Web.WebView2.WinForms.dll";

        private const string CoreRes = "MemOpt.Microsoft.Web.WebView2.Core.dll";
        private const string WinFormsRes = "MemOpt.Microsoft.Web.WebView2.WinForms.dll";
        private const string LoaderRes = "MemOpt.WebView2Loader.dll";

        // 组件版本目录，升级内嵌组件时改这里即可
        private const string RuntimeVersion = "3351";

        private static readonly object Sync = new object();
        private static string runtimeDir;
        private static bool ready;

        internal static string RuntimeDir { get { return runtimeDir; } }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Init()
        {
            lock (Sync)
            {
                if (ready) return;
                ready = true;

                try
                {
                    runtimeDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "MemOptimizer", "runtime", RuntimeVersion);
                }
                catch { runtimeDir = null; }

                AppDomain.CurrentDomain.AssemblyResolve += ResolveManaged;

                try
                {
                    if (!string.IsNullOrEmpty(runtimeDir))
                    {
                        if (!Directory.Exists(runtimeDir)) Directory.CreateDirectory(runtimeDir);
                        EnsureFile(CoreRes, CoreName);
                        EnsureFile(WinFormsRes, WinFormsName);
                        EnsureFile(LoaderRes, LoaderName);
                    }
                }
                catch { }

                // 必须在创建任何 WebView2 环境前指定 native loader 目录
                ApplyLoaderPath();
            }
        }

        /// <summary>单独抽出，确保本方法在 AssemblyResolve 注册之后才被 JIT，从而能解析到释放出来的托管 dll。</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyLoaderPath()
        {
            if (string.IsNullOrEmpty(runtimeDir)) return;
            try { Microsoft.Web.WebView2.Core.CoreWebView2Environment.SetLoaderDllFolderPath(runtimeDir); }
            catch { }
        }

        private static void EnsureFile(string resName, string fileName)
        {
            if (string.IsNullOrEmpty(runtimeDir)) return;

            Assembly asm = Assembly.GetExecutingAssembly();
            string target = Path.Combine(runtimeDir, fileName);

            try
            {
                if (File.Exists(target))
                {
                    using (Stream rs = asm.GetManifestResourceStream(resName))
                    {
                        if (rs == null) return;
                        FileInfo fi = new FileInfo(target);
                        if (fi.Length == rs.Length) return;
                    }
                }
            }
            catch { }

            try
            {
                using (Stream rs = asm.GetManifestResourceStream(resName))
                {
                    if (rs == null) return;
                    byte[] buf = new byte[rs.Length];
                    int off = 0;
                    while (off < buf.Length)
                    {
                        int n = rs.Read(buf, off, buf.Length - off);
                        if (n <= 0) break;
                        off += n;
                    }
                    string tmp = target + ".tmp";
                    File.WriteAllBytes(tmp, buf);
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(tmp, target);
                }
            }
            catch
            {
                // 同名文件被占用时退化为直接覆盖，仍失败则忽略
                try
                {
                    using (Stream rs = asm.GetManifestResourceStream(resName))
                    {
                        if (rs == null) return;
                        byte[] buf = new byte[rs.Length];
                        int off = 0;
                        while (off < buf.Length)
                        {
                            int n = rs.Read(buf, off, buf.Length - off);
                            if (n <= 0) break;
                            off += n;
                        }
                        File.WriteAllBytes(target, buf);
                    }
                }
                catch { }
            }
        }

        private static Assembly ResolveManaged(object sender, ResolveEventArgs args)
        {
            string simple;
            try { simple = new AssemblyName(args.Name).Name; }
            catch { return null; }
            if (string.IsNullOrEmpty(simple)) return null;

            string resName = null;
            string fileName = null;
            if (string.Equals(simple, "Microsoft.Web.WebView2.Core", StringComparison.OrdinalIgnoreCase))
            {
                resName = CoreRes; fileName = CoreName;
            }
            else if (string.Equals(simple, "Microsoft.Web.WebView2.WinForms", StringComparison.OrdinalIgnoreCase))
            {
                resName = WinFormsRes; fileName = WinFormsName;
            }
            else return null;

            if (!string.IsNullOrEmpty(runtimeDir))
            {
                try
                {
                    string path = Path.Combine(runtimeDir, fileName);
                    if (File.Exists(path)) return Assembly.LoadFrom(path);
                }
                catch { }
            }

            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream rs = asm.GetManifestResourceStream(resName))
                {
                    if (rs == null) return null;
                    byte[] buf = new byte[rs.Length];
                    int off = 0;
                    while (off < buf.Length)
                    {
                        int n = rs.Read(buf, off, buf.Length - off);
                        if (n <= 0) break;
                        off += n;
                    }
                    return Assembly.Load(buf);
                }
            }
            catch { return null; }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // 先完成内嵌组件释放与加载路径注册，再触碰任何 WebView2 类型
            RuntimeBoot.Init();
            RunApp(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunApp(string[] args)
        {
            bool runOnStart = false;
            bool closeWhenDone = false;
            int scope = 0;
            string logPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--memory" || a == "-m" || a == "/memory")
                {
                    runOnStart = true;
                }
                else if (a == "--auto" || a == "-a" || a == "/auto")
                {
                    closeWhenDone = true;
                }
                else if (a.StartsWith("--scope=", StringComparison.Ordinal))
                {
                    int.TryParse(a.Substring(8), out scope);
                }
                else if (a.StartsWith("--log=", StringComparison.Ordinal))
                {
                    logPath = args[i].Substring(6);
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new MainForm(runOnStart, scope, closeWhenDone, logPath));
            }
            catch (Exception ex)
            {
                MessageBox.Show("程序启动失败：" + ex.Message, "内存优化",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
