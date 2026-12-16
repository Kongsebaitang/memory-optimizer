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

    /// <summary>浅米白金融终端配色（参考 LIVERMORE TERMINAL 风格）</summary>
    internal static class Pal
    {
        public static readonly Color Bg = Color.FromArgb(239, 230, 212);         // --bg        #EFE6D4
        public static readonly Color BgAlt = Color.FromArgb(233, 223, 203);      // --bg-2      #E9DFCB
        public static readonly Color Card = Color.FromArgb(255, 252, 245);       // --panel     #FFFCF5
        public static readonly Color CardAlt = Color.FromArgb(243, 234, 216);    // --panel-3   #F3EAD8
        public static readonly Color Line = Color.FromArgb(214, 206, 190);       // --line      rgba(21,24,29,.13)
        public static readonly Color LineStrong = Color.FromArgb(186, 176, 156); // --line-strong rgba(21,24,29,.24)
        public static readonly Color Text = Color.FromArgb(21, 24, 29);          // --text      #15181D
        public static readonly Color TextSub = Color.FromArgb(66, 61, 53);       // --text-dim  #423D35
        public static readonly Color TextFaint = Color.FromArgb(90, 83, 71);     // --text-faint #5A5347
        public static readonly Color Accent = Color.FromArgb(154, 123, 45);      // --gold      #9A7B2D
        public static readonly Color AccentDeep = Color.FromArgb(124, 95, 28);   // --gold-2    #7C5F1C
        public static readonly Color AccentSoft = Color.FromArgb(244, 238, 224); // --gold-dim  rgba(154,123,45,.11)
        public static readonly Color Ok = Color.FromArgb(30, 122, 88);           // --down      #1E7A58
        public static readonly Color Warn = Color.FromArgb(169, 134, 32);        // #A98620
        public static readonly Color Bad = Color.FromArgb(178, 58, 50);          // --up        #B23A32
        public static readonly Color LogBg = Color.FromArgb(251, 245, 232);      // --panel-2   #FBF5E8
    }

    internal static class Ui
    {
        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (radius <= 0 || r.Width <= 0 || r.Height <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        public static Color Darken(Color c, int amount)
        {
            return Color.FromArgb(c.A, Math.Max(0, c.R - amount), Math.Max(0, c.G - amount), Math.Max(0, c.B - amount));
        }
    }

    /// <summary>圆角卡片：浅填充 + 1px 细描边 + 极轻投影</summary>
    internal class CardPanel : Panel
    {
        public Color FillColor = Pal.Card;
        public Color BorderColor = Pal.Line;
        public int Radius = 14;
        public bool DrawShadow = true;

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Pal.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (DrawShadow)
            {
                using (GraphicsPath sp = Ui.Round(new Rectangle(1, 3, Width - 2, Height - 3), Radius))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(22, 60, 45, 20)))
                {
                    g.FillPath(sb, sp);
                }
            }
            using (GraphicsPath p = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 2), Radius))
            {
                using (SolidBrush b = new SolidBrush(FillColor)) g.FillPath(b, p);
                using (Pen pen = new Pen(BorderColor)) g.DrawPath(pen, p);
            }
        }
    }

    /// <summary>卡片标题条：9x1 金色短横 + 全大写等宽小标 + 衬线中文名，右侧可挂提示</summary>
    internal class CaptionBar : Control
    {
        public string En = "";
        public string Cn = "";
        public string Hint = "";

        private Font fEn = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold);
        private Font fCn = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        private Font fHint = new Font("Microsoft YaHei UI", 7.5f);

        public CaptionBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Pal.Card;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int cy = Height / 2;

            // 金色短横（识别该设计语言的关键细节）
            using (SolidBrush gold = new SolidBrush(Pal.Accent)) g.FillRectangle(gold, 0, cy, 9, 1);

            int x = 16;
            if (En.Length > 0)
            {
                Size se = TextRenderer.MeasureText(g, En, fEn);
                TextRenderer.DrawText(g, En, fEn, new Rectangle(x, 0, se.Width + 4, Height), Pal.TextFaint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                x += se.Width + 7;
            }
            if (Cn.Length > 0)
            {
                Size sc = TextRenderer.MeasureText(g, Cn, fCn);
                TextRenderer.DrawText(g, Cn, fCn, new Rectangle(x + 9, 0, sc.Width + 4, Height), Pal.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            }
            if (Hint.Length > 0)
            {
                Size sh = TextRenderer.MeasureText(g, Hint, fHint);
                TextRenderer.DrawText(g, Hint, fHint, new Rectangle(Width - sh.Width - 1, 0, sh.Width, Height),
                    Pal.TextFaint, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
        }
    }

    /// <summary>细条形进度</summary>
    internal class RoundProgress : Control
    {
        private int _value;
        public Color BarColor = Pal.Accent;
        public Color TrackColor = Pal.CardAlt;

        public RoundProgress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Pal.Card;
        }

        public int Value
        {
            get { return _value; }
            set
            {
                if (_value == value) return;
                _value = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = Height;
            Rectangle bg = new Rectangle(0, 0, Width - 1, h - 1);
            using (GraphicsPath p = Ui.Round(bg, h / 2))
            using (SolidBrush b = new SolidBrush(TrackColor))
            {
                g.FillPath(b, p);
            }
            int w = (int)((Width - 1) * Math.Max(0, Math.Min(100, _value)) / 100.0);
            if (w <= 0) return;
            if (w < h) w = h;
            Rectangle fg = new Rectangle(0, 0, w, h - 1);
            using (GraphicsPath p = Ui.Round(fg, h / 2))
            using (SolidBrush b = new SolidBrush(BarColor))
            {
                g.FillPath(b, p);
            }
        }
    }

    /// <summary>近 N 秒占用率迷你柱状图</summary>
    internal class MiniBarChart : Control
    {
        private readonly List<int> _data = new List<int>();
        private int _cap = 60;

        public Color BarColor = Pal.Accent;
        public Color LastColor = Pal.AccentDeep;
        public Color BaseColor = Pal.Line;

        public MiniBarChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Pal.Card;
        }

        public void Push(int v)
        {
            _data.Add(Math.Max(0, Math.Min(100, v)));
            while (_data.Count > _cap) _data.RemoveAt(0);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int h = Height;
            using (Pen bp = new Pen(BaseColor)) g.DrawLine(bp, 0, h - 1, Width, h - 1);
            int n = _data.Count;
            if (n == 0) return;
            float slot = (float)Width / _cap;
            float bw = Math.Max(2f, slot - 1.6f);
            for (int i = 0; i < n; i++)
            {
                int val = _data[i];
                float bh = (h - 5) * val / 100f;
                if (bh < 1.5f) bh = 1.5f;
                float x = Width - (n - i) * slot + (slot - bw) / 2f;
                bool last = (i == n - 1);
                Color cc = last ? LastColor : Ui.Mix(BarColor, Pal.Card, 0.25f);
                using (SolidBrush b = new SolidBrush(cc))
                {
                    g.FillRectangle(b, x, h - 2 - bh, bw, bh);
                }
            }
        }
    }

    /// <summary>扁平按钮：实心强调色 / 描边两种形态</summary>
    internal class FlatButton : Control
    {
        private bool _hover;
        private bool _down;

        public Color BaseColor = Pal.Accent;
        public Color TextColor = Color.FromArgb(255, 248, 230);   // --cta-ink #FFF8E6
        public bool Outline;
        public bool Gradient;                                      // 主 CTA：金色纵向渐变
        public Color GradientTop = Color.FromArgb(169, 138, 51);   // #A98A33
        public Color GradientBottom = Color.FromArgb(124, 95, 28); // #7C5F1C
        public int Radius = 8;

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Pal.Bg;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            _down = true;
            Invalidate();
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = BaseColor;
            Color text = TextColor;
            Color border = BaseColor;

            if (!Enabled)
            {
                fill = Pal.CardAlt;
                text = Pal.TextFaint;
                border = Pal.Line;
            }
            else if (Outline)
            {
                fill = _down ? Pal.CardAlt : (_hover ? Color.FromArgb(248, 245, 238) : Pal.Bg);
                text = _hover ? Pal.AccentDeep : Pal.TextSub;
                border = _hover ? Pal.Accent : Pal.Line;
            }
            else if (_down)
            {
                fill = Ui.Darken(BaseColor, 24);
                border = Gradient ? Color.FromArgb(92, 71, 19) : fill;
            }
            else if (_hover)
            {
                fill = Ui.Darken(BaseColor, 12);
                border = Gradient ? Color.FromArgb(92, 71, 19) : fill;
            }
            else if (Gradient)
            {
                border = Color.FromArgb(92, 71, 19);   // --cta-border #5C4713
            }

            using (GraphicsPath p = Ui.Round(rect, Radius))
            {
                if (Gradient && Enabled && !Outline)
                {
                    Color top = GradientTop, bottom = GradientBottom;
                    if (_down) { top = Ui.Darken(top, 18); bottom = Ui.Darken(bottom, 18); }
                    else if (_hover) { top = Ui.Darken(top, 8); bottom = Ui.Darken(bottom, 8); }
                    using (LinearGradientBrush lb = new LinearGradientBrush(rect, top, bottom, LinearGradientMode.Vertical))
                        g.FillPath(lb, p);
                    using (Pen hl = new Pen(Color.FromArgb(62, 255, 255, 255)))
                        g.DrawLine(hl, 8, 1, Width - 9, 1);
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                }
                using (Pen pen = new Pen(border)) g.DrawPath(pen, p);
            }
            Rectangle tr = (Gradient && !Outline)
                ? new Rectangle(rect.X, rect.Y + 1, rect.Width, rect.Height)
                : rect;
            TextRenderer.DrawText(g, Text, Font, tr, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal class TitleButton : Control
    {
        public bool IsClose;
        private bool _hover;

        public TitleButton(string text, bool isClose)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Text = text;
            IsClose = isClose;
            BackColor = Pal.Bg;
            ForeColor = Pal.TextSub;
            Font = new Font("Microsoft YaHei UI", 9f);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush bg = new SolidBrush(Pal.Bg)) g.FillRectangle(bg, 0, 0, Width, Height);
            Color fg = Pal.TextSub;
            if (_hover)
            {
                Color back = IsClose ? Pal.Bad : Pal.CardAlt;
                using (SolidBrush b = new SolidBrush(back)) g.FillRectangle(b, 0, 0, Width, Height);
                fg = IsClose ? Color.FromArgb(255, 250, 246) : Pal.Text;
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>方形勾选框 + 文字，整行可点</summary>
    internal class NiceCheck : Control
    {
        private bool _checked = true;
        private bool _hover;
        private Font tailFont = new Font("Microsoft YaHei UI", 7.5f);

        public string Tail;

        public event EventHandler CheckedChanged;

        public NiceCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Pal.Card;
            Cursor = Cursors.Hand;
            ForeColor = Pal.Text;
            Font = new Font("Microsoft YaHei UI", 9f);
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int size = 15;
            Rectangle box = new Rectangle(1, (Height - size) / 2, size, size);
            int alpha = Enabled ? 255 : 110;
            if (_checked)
            {
                using (GraphicsPath p = Ui.Round(box, 4))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, Pal.Accent)))
                {
                    g.FillPath(b, p);
                }
                float cx = box.X + size * 0.24f;
                float cy = box.Y + size * 0.52f;
                using (Pen pen = new Pen(Color.FromArgb(alpha, Color.FromArgb(255, 251, 244)), 1.8f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new PointF[] {
                        new PointF(cx, cy),
                        new PointF(cx + size * 0.2f, cy + size * 0.22f),
                        new PointF(cx + size * 0.54f, cy - size * 0.28f)
                    });
                }
            }
            else
            {
                using (GraphicsPath p = Ui.Round(box, 4))
                using (Pen pen = new Pen(Color.FromArgb(alpha, _hover ? Pal.AccentDeep : Color.FromArgb(198, 191, 178)), 1.3f))
                {
                    g.DrawPath(pen, p);
                }
            }
            int tx = size + 11;
            int tailW = 0;
            if (!string.IsNullOrEmpty(Tail))
            {
                Size tsz = TextRenderer.MeasureText(Tail, tailFont);
                tailW = tsz.Width + 8;
                TextRenderer.DrawText(g, Tail, tailFont,
                    new Rectangle(Width - tsz.Width - 1, 0, tsz.Width, Height),
                    Enabled ? Pal.TextFaint : Color.FromArgb(130, Pal.TextFaint),
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            }
            Color tc = Enabled ? (_checked ? ForeColor : Pal.TextSub) : Color.FromArgb(150, Pal.TextSub);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(tx, 0, Width - tx - tailW, Height), tc,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal class MainForm : Form
    {
        private const int BaseW = 720;
        private const int BaseH = 640;
        private const int HeaderH = 60;
        private const int StatusY = 60;
        private const int StatusH = 30;
        private const int BodyY = 100;

        private static readonly MemSwapScope[] CheckFlags = new MemSwapScope[]
        {
            MemSwapScope.EmptyWorkingSets,
            MemSwapScope.FlushFileCache,
            MemSwapScope.FlushModifiedList,
            MemSwapScope.PurgeStandbyList,
            MemSwapScope.PurgeLowPriorityStandbyList,
            MemSwapScope.RegistryReconciliation,
            MemSwapScope.CombinePhysicalMemory
        };

        private static readonly string[] CheckTexts = new string[]
        {
            "清空进程工作集（Working Set）",
            "刷新系统文件缓存（File Cache）",
            "清空已修改页面列表（Modified List）",
            "清空待命内存列表（Standby List）",
            "清空低优先级待命列表（Low Priority）",
            "注册表内存重整（Registry）",
            "合并物理内存块（Combine）"
        };

        private static readonly string[] CheckTails = new string[]
        {
            "免提权", "需管理员", "需管理员", "需管理员", "需管理员", "需管理员", "需管理员"
        };

        private float S = 1f;
        private bool quietMode;
        private bool autoClose;
        private string logFile;
        private int initialScope;
        private bool running;
        private string privText = "DETECTING";

        private Label lblBrand, lblSub, lblClock, lblDate, lblStatus;
        private Label lblPercent, lblPctUnit, lblUsed, lblAvail, lblDetail;
        private Label lblLastTime, lblLastRes, lblLastItem, lblPriv;
        private CardPanel cardMem, cardTrend, cardLast, cardOpt, cardLog;
        private RoundProgress bar;
        private MiniBarChart chart;
        private FlatButton btnRun, btnAdmin;
        private TitleButton btnMin, btnClose;
        private List<NiceCheck> checks = new List<NiceCheck>();
        private TextBox txtLog;
        private System.Windows.Forms.Timer timer;

        public MainForm(bool quiet, int scope, bool auto, string logPath)
        {
            quietMode = quiet;
            autoClose = auto;
            logFile = logPath;
            initialScope = scope;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            DoubleBuffered = true;
            BackColor = Pal.Bg;
            Text = "内存优化";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Font = new Font("Microsoft YaHei UI", 9f);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96f;
            if (S < 1f) S = 1f;
            ClientSize = new Size(Px(BaseW), Px(BaseH));
            Region = new Region(Ui.Round(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height), Px(10)));
            BuildUi();
            AttachDrag(this);
            AttachDrag(lblBrand);
            AttachDrag(lblSub);
            AttachDrag(lblClock);
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { RefreshMemLabel(); };
            timer.Start();
            RefreshMemLabel();
            ApplyPrivilegeUi();
        }

        private int Px(int v)
        {
            return (int)Math.Round(v * S);
        }

        private Label MakeLabel(string text, float size, FontStyle style, Color color, Color back)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", size, style);
            l.ForeColor = color;
            l.BackColor = back;
            l.AutoSize = false;
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }

        /// <summary>卡片标题：金线 + 等宽大写小标 + 衬线中文名</summary>
        private void AddCaption(CardPanel card, string en, string cn, string hint)
        {
            CaptionBar bar = new CaptionBar();
            bar.En = en;
            bar.Cn = cn;
            bar.Hint = hint;
            bar.SetBounds(Px(15), Px(13), card.Width - Px(30), Px(22));
            card.Controls.Add(bar);
        }

        private void BuildUi()
        {
            // ---------- 顶部品牌栏 ----------
            lblBrand = MakeLabel("内存优化", 9.5f, FontStyle.Bold, Pal.Text, Pal.Bg);
            lblBrand.SetBounds(Px(22), Px(12), Px(300), Px(22));
            Controls.Add(lblBrand);

            lblSub = MakeLabel("系统级内存优化  ·  7 项可选", 8f, FontStyle.Regular, Pal.AccentDeep, Pal.Bg);
            lblSub.SetBounds(Px(22), Px(33), Px(340), Px(18));
            Controls.Add(lblSub);

            lblClock = MakeLabel("--:--:--", 10.5f, FontStyle.Bold, Pal.Text, Pal.Bg);
            lblClock.TextAlign = ContentAlignment.MiddleRight;
            lblClock.SetBounds(Px(400), Px(12), Px(186), Px(22));
            Controls.Add(lblClock);

            lblDate = MakeLabel("", 8f, FontStyle.Regular, Pal.TextFaint, Pal.Bg);
            lblDate.TextAlign = ContentAlignment.MiddleRight;
            lblDate.SetBounds(Px(400), Px(33), Px(186), Px(18));
            Controls.Add(lblDate);

            btnClose = new TitleButton("✕", true);
            btnClose.SetBounds(ClientSize.Width - Px(58), Px(15), Px(36), Px(28));
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);

            btnMin = new TitleButton("─", false);
            btnMin.SetBounds(ClientSize.Width - Px(96), Px(15), Px(36), Px(28));
            btnMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            Controls.Add(btnMin);

            // ---------- 状态条 ----------
            lblStatus = MakeLabel("", 8f, FontStyle.Regular, Pal.TextSub, Pal.BgAlt);
            lblStatus.SetBounds(Px(22), Px(StatusY), Px(676), Px(StatusH));
            Controls.Add(lblStatus);

            // ---------- 左列：内存状态 ----------
            cardMem = new CardPanel();
            cardMem.SetBounds(Px(22), Px(BodyY), Px(308), Px(170));
            Controls.Add(cardMem);
            AddCaption(cardMem, "MEMORY STATUS", "内存占用", "1S REFRESH");

            lblPercent = MakeLabel("0", 38f, FontStyle.Bold, Pal.Accent, Pal.Card);
            lblPercent.SetBounds(Px(16), Px(34), Px(120), Px(60));
            cardMem.Controls.Add(lblPercent);

            lblPctUnit = MakeLabel("%", 12f, FontStyle.Bold, Pal.Accent, Pal.Card);
            lblPctUnit.SetBounds(Px(116), Px(56), Px(24), Px(26));
            cardMem.Controls.Add(lblPctUnit);

            lblUsed = MakeLabel("已用 —", 8.5f, FontStyle.Regular, Pal.TextSub, Pal.Card);
            lblUsed.TextAlign = ContentAlignment.MiddleRight;
            lblUsed.SetBounds(Px(146), Px(42), Px(146), Px(20));
            cardMem.Controls.Add(lblUsed);

            lblAvail = MakeLabel("可用 —", 8.5f, FontStyle.Regular, Pal.TextSub, Pal.Card);
            lblAvail.TextAlign = ContentAlignment.MiddleRight;
            lblAvail.SetBounds(Px(146), Px(62), Px(146), Px(20));
            cardMem.Controls.Add(lblAvail);

            bar = new RoundProgress();
            bar.SetBounds(Px(16), Px(104), Px(276), Px(6));
            cardMem.Controls.Add(bar);

            lblDetail = MakeLabel("总内存 —", 8f, FontStyle.Regular, Pal.TextFaint, Pal.Card);
            lblDetail.SetBounds(Px(16), Px(122), Px(276), Px(20));
            cardMem.Controls.Add(lblDetail);

            // ---------- 左列：占用趋势 ----------
            cardTrend = new CardPanel();
            cardTrend.SetBounds(Px(22), Px(278), Px(308), Px(112));
            Controls.Add(cardTrend);
            AddCaption(cardTrend, "TREND", "近 60 秒占用", "60S");

            chart = new MiniBarChart();
            chart.SetBounds(Px(16), Px(36), Px(276), Px(62));
            cardTrend.Controls.Add(chart);

            // ---------- 左列：上次结果 ----------
            cardLast = new CardPanel();
            cardLast.SetBounds(Px(22), Px(398), Px(308), Px(120));
            Controls.Add(cardLast);
            AddCaption(cardLast, "LAST RUN", "上次优化", "");

            lblLastTime = MakeLabel("尚未执行优化", 8.5f, FontStyle.Regular, Pal.TextSub, Pal.Card);
            lblLastTime.SetBounds(Px(16), Px(36), Px(276), Px(20));
            cardLast.Controls.Add(lblLastTime);

            lblLastRes = MakeLabel("—", 15f, FontStyle.Bold, Pal.AccentDeep, Pal.Card);
            lblLastRes.SetBounds(Px(16), Px(54), Px(276), Px(30));
            cardLast.Controls.Add(lblLastRes);

            lblLastItem = MakeLabel("成功项 — / 7    耗时 —", 8f, FontStyle.Regular, Pal.TextFaint, Pal.Card);
            lblLastItem.SetBounds(Px(16), Px(86), Px(276), Px(18));
            cardLast.Controls.Add(lblLastItem);

            // ---------- 右列：优化内容 ----------
            cardOpt = new CardPanel();
            cardOpt.SetBounds(Px(346), Px(BodyY), Px(352), Px(270));
            Controls.Add(cardOpt);
            AddCaption(cardOpt, "OPTIMIZE", "优化内容", "7 ITEMS");

            for (int i = 0; i < CheckTexts.Length; i++)
            {
                NiceCheck c = new NiceCheck();
                c.Text = CheckTexts[i];
                c.Tail = CheckTails[i];
                c.Checked = (initialScope & (int)CheckFlags[i]) != 0;
                c.SetBounds(Px(16), Px(38 + i * 32), Px(320), Px(28));
                c.CheckedChanged += delegate { RefreshStatusBar(); };
                cardOpt.Controls.Add(c);
                checks.Add(c);
            }

            // ---------- 右列：运行日志 ----------
            cardLog = new CardPanel();
            cardLog.SetBounds(Px(346), Px(378), Px(352), Px(140));
            Controls.Add(cardLog);
            AddCaption(cardLog, "LOG", "运行日志", "LIVE");

            txtLog = new TextBox();
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BorderStyle = BorderStyle.None;
            txtLog.BackColor = Pal.LogBg;
            txtLog.ForeColor = Pal.TextSub;
            txtLog.Font = new Font("Microsoft YaHei UI", 8.5f);
            txtLog.SetBounds(Px(16), Px(36), Px(310), Px(90));
            cardLog.Controls.Add(txtLog);

            // ---------- 主按钮 ----------
            btnRun = new FlatButton();
            btnRun.Text = "开始内存优化";
            btnRun.Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
            btnRun.BaseColor = Pal.AccentDeep;
            btnRun.Gradient = true;
            btnRun.Radius = 8;
            btnRun.SetBounds(Px(22), Px(534), Px(676), Px(52));
            btnRun.Click += delegate { RunOptimize(); };
            Controls.Add(btnRun);

            // ---------- 底部权限行 ----------
            lblPriv = MakeLabel("", 8.5f, FontStyle.Regular, Pal.TextSub, Pal.Bg);
            lblPriv.SetBounds(Px(22), Px(598), Px(440), Px(24));
            Controls.Add(lblPriv);

            btnAdmin = new FlatButton();
            btnAdmin.Text = "以管理员身份重启";
            btnAdmin.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            btnAdmin.Outline = true;
            btnAdmin.Radius = 6;
            btnAdmin.SetBounds(Px(520), Px(596), Px(178), Px(28));
            btnAdmin.Click += delegate { RestartAsAdmin(CurrentScope()); };
            Controls.Add(btnAdmin);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            using (SolidBrush b = new SolidBrush(Pal.Bg)) g.FillRectangle(b, 0, 0, Width, Height);
            using (SolidBrush b = new SolidBrush(Pal.BgAlt)) g.FillRectangle(b, 0, Px(StatusY), Width, Px(StatusH));
            using (Pen p = new Pen(Pal.Line))
            {
                g.DrawLine(p, 0, Px(StatusY), Width, Px(StatusY));
                g.DrawLine(p, 0, Px(StatusY + StatusH), Width, Px(StatusY + StatusH));
                g.DrawLine(p, Px(22), Px(524), Width - Px(22), Px(524));
            }
        }

        private void AttachDrag(Control c)
        {
            Point downMouse = Point.Empty;
            Point downForm = Point.Empty;
            bool moving = false;
            c.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                downMouse = c.PointToScreen(e.Location);
                downForm = Location;
                moving = true;
            };
            c.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!moving) return;
                Point cur = c.PointToScreen(e.Location);
                Location = new Point(downForm.X + (cur.X - downMouse.X), downForm.Y + (cur.Y - downMouse.Y));
            };
            c.MouseUp += delegate { moving = false; };
            c.MouseLeave += delegate { moving = false; };
        }

        private int CurrentScope()
        {
            int scope = 0;
            for (int i = 0; i < checks.Count; i++)
            {
                if (checks[i].Checked) scope |= (int)CheckFlags[i];
            }
            return scope & (int)MemSwapScope.All;
        }

        private void RefreshStatusBar()
        {
            lblStatus.Text = "PRIVILEGE  " + privText
                + "     ·     REFRESH  1S"
                + "     ·     SCOPE  " + CountScope(CurrentScope()) + " / 7"
                + "     ·     ENGINE  NtSetSystemInformation";
        }

        private void ApplyPrivilegeUi()
        {
            if (MemEngine.IsAdmin())
            {
                privText = "ADMIN";
                lblPriv.Text = "当前权限：管理员 · 7 项优化全部可用";
                lblPriv.ForeColor = Pal.Ok;
                btnAdmin.Visible = false;
            }
            else
            {
                privText = "USER";
                lblPriv.Text = "当前权限：普通用户 · 系统级优化项需管理员权限";
                lblPriv.ForeColor = Pal.Warn;
                btnAdmin.Visible = true;
            }
            RefreshStatusBar();
        }

        private void RefreshMemLabel()
        {
            try
            {
                Native.MEMORYSTATUSEX s = MemEngine.GetInfo();
                if (s.ullTotalPhys == 0) return;
                ulong used = s.ullTotalPhys - s.ullAvailPhys;
                int pct = (int)s.dwMemoryLoad;
                Color c = Pal.Accent;
                if (pct >= 80) c = Pal.Bad;
                else if (pct >= 60) c = Pal.Warn;
                lblPercent.Text = pct.ToString();
                lblPercent.ForeColor = c;
                lblPctUnit.ForeColor = c;
                bar.BarColor = c;
                bar.Value = pct;
                chart.Push(pct);
                lblUsed.Text = "已用 " + MemEngine.Fmt(used);
                lblAvail.Text = "可用 " + MemEngine.Fmt(s.ullAvailPhys);
                lblDetail.Text = "总内存 " + MemEngine.Fmt(s.ullTotalPhys) + "    ·    占用率 " + pct + "%";
                DateTime now = DateTime.Now;
                lblClock.Text = now.ToString("HH:mm:ss");
                lblDate.Text = now.ToString("yyyy-MM-dd") + "   星期" + "日一二三四五六"[(int)now.DayOfWeek];
            }
            catch
            {
            }
        }

        private void Log(string msg)
        {
            if (!txtLog.IsDisposed && txtLog.InvokeRequired)
            {
                try { txtLog.BeginInvoke(new Action<string>(Log), msg); } catch { }
                return;
            }
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            if (!string.IsNullOrEmpty(logFile))
            {
                try { System.IO.File.AppendAllText(logFile, line + "\r\n", System.Text.Encoding.UTF8); }
                catch { }
            }
            if (txtLog.IsDisposed) return;
            txtLog.AppendText(line + "\r\n");
        }

        private void SetRunningUi(bool run)
        {
            running = run;
            btnRun.Enabled = !run;
            btnRun.Text = run ? "正在优化，请稍候…" : "开始内存优化";
            for (int i = 0; i < checks.Count; i++) checks[i].Enabled = !run;
        }

        private void RunOptimize()
        {
            if (running) return;

            int scope = CurrentScope();
            if (scope == 0)
            {
                MessageBox.Show("请至少勾选一项优化内容。", "内存优化",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool admin = MemEngine.IsAdmin();
            bool needAdmin = (scope & ~(int)MemSwapScope.EmptyWorkingSets) != 0;

            // 需要管理员权限时走提权链路，以管理员身份重启并立即执行
            if (needAdmin && !admin && !quietMode)
            {
                DialogResult dr = MessageBox.Show(
                    "勾选的优化项中包含需要管理员权限的系统级操作。\n\n是否以管理员身份重新启动并立即执行优化？\n（选择“否”将只执行工作集清理）",
                    "需要管理员权限", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (dr == DialogResult.Yes)
                {
                    RestartAsAdmin(scope);
                    return;
                }
                scope &= (int)MemSwapScope.EmptyWorkingSets;
                if (scope == 0)
                {
                    MessageBox.Show("请允许管理员权限以使用内存优化。", "内存优化",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            SetRunningUi(true);
            if (!quietMode) txtLog.Clear();
            Log("========== 开始内存优化（" + CountScope(scope) + " 项）==========");

            Thread t = new Thread(delegate()
            {
                OptimizeResult r = null;
                try
                {
                    r = MemEngine.Optimize(scope, Log);
                }
                catch (Exception ex)
                {
                    Log("优化过程中出现异常：" + ex.Message);
                }
                if (r != null)
                {
                    Log("========== 完成：共优化 " + MemEngine.FmtDelta(r.DeltaBytes) + " ==========");
                    try
                    {
                        BeginInvoke(new Action<OptimizeResult>(ShowResult), r);
                    }
                    catch
                    {
                    }
                }
                else
                {
                    try
                    {
                        BeginInvoke(new Action(delegate() { SetRunningUi(false); }));
                    }
                    catch
                    {
                    }
                }
            });
            t.IsBackground = true;
            t.Name = "MemoryOptimize";
            t.Start();
        }

        private int CountScope(int scope)
        {
            int n = 0;
            for (int i = 0; i < CheckFlags.Length; i++)
            {
                if ((scope & (int)CheckFlags[i]) != 0) n++;
            }
            return n;
        }

        private void ShowResult(OptimizeResult r)
        {
            SetRunningUi(false);
            lblLastTime.Text = "上次执行：" + DateTime.Now.ToString("HH:mm:ss");
            lblLastRes.Text = MemEngine.FmtDelta(r.DeltaBytes);
            lblLastItem.Text = "成功 " + r.DoneCount + " / " + r.Steps.Count + " 项"
                + "    耗时 " + r.Elapsed.TotalSeconds.ToString("0.0") + " 秒";
            RefreshMemLabel();

            if (quietMode)
            {
                if (!autoClose)
                {
                    MessageBox.Show("内存优化结束，共优化 " + MemEngine.FmtDelta(r.DeltaBytes)
                        + "，目前可用内存 " + MemEngine.Fmt(r.AvailAfter),
                        "内存优化", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                Close();
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (quietMode)
            {
                Log("命令行模式：自动执行一次内存优化…");
                RunOptimize();
            }
        }

        private void RestartAsAdmin(int scope)
        {
            try
            {
                if (scope <= 0) scope = (int)MemSwapScope.All;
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

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            base.OnFormClosing(e);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool quiet = false;
            bool auto = false;
            string logPath = null;
            int scope = (int)MemSwapScope.All;
            foreach (string a in args)
            {
                string v = a.Trim().ToLower();
                if (v == "--memory" || v == "-m" || v == "/memory")
                {
                    quiet = true;
                }
                else if (v == "--auto" || v == "-a" || v == "/auto")
                {
                    auto = true;
                }
                else if (v.StartsWith("--scope="))
                {
                    int t;
                    if (int.TryParse(v.Substring(8), out t)) scope = t & (int)MemSwapScope.All;
                }
                else if (a.Trim().ToLower().StartsWith("--log="))
                {
                    string p = a.Trim().Substring(6).Trim('"');
                    if (p.Length > 0) logPath = p;
                }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(quiet, scope, auto, logPath));
        }
    }
}
