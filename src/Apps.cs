using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PcRecorder
{
    /// <summary>Lists apps that have a window, so their sound can be recorded on its own.</summary>
    static class AppList
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

        static string ProcessName(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; } catch { return ""; }
        }

        public static bool Alive(int pid) { return ProcessName(pid) != ""; }

        public static List<Device> List()
        {
            var titles = new Dictionary<int, List<string>>();
            var order = new List<int>();
            int self = Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                int cloaked, pid;
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero || (GetWindowLong(h, -20) & 0x80) != 0) return true;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                var sb = new StringBuilder(256);
                if (GetWindowText(h, sb, 256) == 0) return true;
                GetWindowThreadProcessId(h, out pid);
                if (ProcessName(pid) == "ApplicationFrameHost")
                {
                    // Store apps: the real process owns a child window
                    int host = pid, real = pid;
                    EnumChildWindows(h, delegate(IntPtr c, IntPtr l2)
                    {
                        int cp; GetWindowThreadProcessId(c, out cp);
                        if (cp != host) { real = cp; return false; }
                        return true;
                    }, IntPtr.Zero);
                    if (real == host) return true;
                    pid = real;
                }
                if (pid == self) return true;
                if (!titles.ContainsKey(pid)) { titles[pid] = new List<string>(); order.Add(pid); }
                titles[pid].Add(sb.ToString());
                return true;
            }, IntPtr.Zero);

            var list = new List<Device>();
            foreach (int pid in order)
            {
                string name = ProcessName(pid);
                // Explorer is the parent of most apps, so "only Explorer" would record nearly everything
                if (name == "" || name.Equals("explorer", StringComparison.OrdinalIgnoreCase)) continue;
                var t = titles[pid];
                string title = t[0].Length > 40 ? t[0].Substring(0, 40) + "…" : t[0];
                list.Add(new Device { Id = "pid:" + pid, Name = "アプリだけ: " + name + " ― " + title + (t.Count > 1 ? "（ほか" + (t.Count - 1) + "窓）" : "") });
            }
            return list;
        }
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOperation
    {
        [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateOperation op);
    }

    /// <summary>Audio client that hears one process and its children (Windows 10 2004 or later).</summary>
    class ProcessLoopback : IActivateHandler, IAgileObject
    {
        [DllImport("Mmdevapi.dll", ExactSpelling = true)]
        static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid, IntPtr prms, IActivateHandler h, out IActivateOperation op);

        readonly ManualResetEvent done = new ManualResetEvent(false);
        public int ActivateCompleted(IActivateOperation op) { done.Set(); return 0; }

        public static IAudioClient Activate(int pid)
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS { ProcessLoopback, pid, include process tree } inside a VT_BLOB PROPVARIANT
            IntPtr blob = Marshal.AllocHGlobal(12), prop = Marshal.AllocHGlobal(24);
            try
            {
                Marshal.WriteInt32(blob, 0, 1); Marshal.WriteInt32(blob, 4, pid); Marshal.WriteInt32(blob, 8, 0);
                for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(prop, i, 0);
                Marshal.WriteInt16(prop, 0, 65); Marshal.WriteInt32(prop, 8, 12); Marshal.WriteIntPtr(prop, 16, blob);

                var handler = new ProcessLoopback();
                var iid = typeof(IAudioClient).GUID;
                IActivateOperation op; int hr; object o;
                Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, prop, handler, out op));
                if (!handler.done.WaitOne(3000)) throw new TimeoutException("アプリの音声に接続できませんでした");
                Marshal.ThrowExceptionForHR(op.GetActivateResult(out hr, out o));
                Marshal.ThrowExceptionForHR(hr);
                GC.KeepAlive(handler);
                return (IAudioClient)o;
            }
            finally { Marshal.FreeHGlobal(prop); Marshal.FreeHGlobal(blob); }
        }
    }
}
