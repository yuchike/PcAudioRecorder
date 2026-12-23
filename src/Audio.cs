using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PcRecorder
{
    // ---- WASAPI interop ----
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection c);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice d);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int Item(int i, out IMMDevice d);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore s);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid Fmt; public int Pid; }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant { public short Vt; public short R1, R2, R3; public IntPtr P1; public IntPtr P2; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetAt(int i, out PropertyKey k);
        [PreserveSig] int GetValue(ref PropertyKey k, out PropVariant v);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int share, uint flags, long duration, long period, IntPtr f, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint n);
        [PreserveSig] int GetStreamLatency(out long l);
        [PreserveSig] int GetCurrentPadding(out uint p);
        [PreserveSig] int IsFormatSupported(int s, IntPtr f, out IntPtr c);
        [PreserveSig] int GetMixFormat(out IntPtr f);
        [PreserveSig] int GetDevicePeriod(out long a, out long b);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out long pos, out long qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, int flags);
    }

    /// <summary>WAVEFORMATEXTENSIBLE, always 48 kHz float.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WaveFormat
    {
        public short Tag, Channels;
        public int Rate, BytesPerSec;
        public short Align, Bits, Extra, ValidBits;
        public int Mask;
        public Guid SubFormat;
        public static WaveFormat Float48k(int channels, int mask)
        {
            return new WaveFormat
            {
                Tag = unchecked((short)0xFFFE), Channels = (short)channels, Rate = 48000, BytesPerSec = 192000 * channels,
                Align = (short)(4 * channels), Bits = 32, Extra = 22, ValidBits = 32, Mask = mask,
                SubFormat = new Guid("00000003-0000-0010-8000-00aa00389b71")
            };
        }
    }

    class Device
    {
        public string Id;      // "" = Windows の既定, null = 使わない
        public string Name;
        public override string ToString() { return Name; }

        public static List<Device> List(int flow)
        {
            var list = new List<Device>();
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDeviceCollection c;
            if (en.EnumAudioEndpoints(flow, 1, out c) != 0) return list;
            int n; c.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; string id; IPropertyStore s;
                if (c.Item(i, out d) != 0 || d.GetId(out id) != 0) continue;
                string name = id;
                if (d.OpenPropertyStore(0, out s) == 0)
                {
                    var key = new PropertyKey { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 };
                    PropVariant v;
                    if (s.GetValue(ref key, out v) == 0 && v.Vt == 31)
                    {
                        name = Marshal.PtrToStringUni(v.P1);
                        Marshal.FreeCoTaskMem(v.P1);
                    }
                }
                list.Add(new Device { Id = id, Name = name });
            }
            return list;
        }

        public static string DefaultRenderId()
        {
            IMMDevice d; string id;
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.GetDefaultAudioEndpoint(0, 0, out d) != 0) return null;
            return d.GetId(out id) == 0 ? id : null;
        }
    }

    /// <summary>One shared-mode stream; Windows resamples to 48 kHz float, we mix down to stereo.</summary>
    class AudioStream : IDisposable
    {
        const uint Loopback = 0x20000, AutoConvert = 0x80000000, GoodSrc = 0x08000000;
        IAudioClient client;
        IAudioCaptureClient cap;
        IAudioRenderClient ren;
        uint bufferFrames;
        float[] left, right; // gain of each device channel in the stereo result

        /// <summary>Windows lowers the volume a lot when it folds surround to stereo, so do it here at full level.</summary>
        void SetGains(int channels, int mask)
        {
            left = new float[channels]; right = new float[channels];
            if (channels == 1) { left[0] = right[0] = 1; return; }
            if (mask == 0) { left[0] = right[1] = 1; return; }
            //                FL FR FC    LFE BL    BR    FLC FRC BC    SL    SR
            float[] l = { 1, 0, 0.707f, 0, 0.707f, 0, 1, 0, 0.5f, 0.707f, 0 };
            float[] r = { 0, 1, 0.707f, 0, 0, 0.707f, 0, 1, 0.5f, 0, 0.707f };
            for (int bit = 0, c = 0; bit < l.Length && c < channels; bit++)
                if ((mask & (1 << bit)) != 0) { left[c] = l[bit]; right[c] = r[bit]; c++; }
        }

        static void Check(int hr) { if (hr != 0) Marshal.ThrowExceptionForHR(hr); }

        AudioStream(string id, uint flags, bool render, bool silent)
        {
            IMMDevice d; object o;
            Check(((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDevice(id, out d));
            var iid = typeof(IAudioClient).GUID;
            Check(d.Activate(ref iid, 23, IntPtr.Zero, out o));
            client = (IAudioClient)o;
            try
            {
                IntPtr f;
                Check(client.GetMixFormat(out f));
                int channels = Marshal.ReadInt16(f, 2);
                int mask = Marshal.ReadInt16(f) == unchecked((short)0xFFFE) ? Marshal.ReadInt32(f, 20) : 0;
                Marshal.FreeCoTaskMem(f);
                SetGains(channels, mask);
                f = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WaveFormat)));
                try
                {
                    Marshal.StructureToPtr(WaveFormat.Float48k(channels, mask), f, false);
                    Check(client.Initialize(0, flags | AutoConvert | GoodSrc, 5000000, 0, f, IntPtr.Zero));
                }
                finally { Marshal.FreeHGlobal(f); }
                Check(client.GetBufferSize(out bufferFrames));
                iid = render ? typeof(IAudioRenderClient).GUID : typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref iid, out o));
                if (render) ren = (IAudioRenderClient)o; else cap = (IAudioCaptureClient)o;
                if (silent) FeedSilence();
                if (!render || silent) Check(client.Start()); // the player starts with its first samples
            }
            catch { Dispose(); throw; }
        }

        public static AudioStream OpenLoopback(string id) { return new AudioStream(id, Loopback, false, false); }
        public static AudioStream OpenMic(string id) { return new AudioStream(id, 0, false, false); }
        public static AudioStream OpenSilence(string id) { return new AudioStream(id, 0, true, true); }
        public static AudioStream OpenPlayer(string id) { return new AudioStream(id, 0, true, false); }
        public static AudioStream OpenProcess(int pid) { return new AudioStream(pid); }

        static void DefaultLayout(out int channels, out int mask)
        {
            channels = 2; mask = 3;
            IMMDevice d; object o; IntPtr f;
            var iid = typeof(IAudioClient).GUID;
            if (((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(0, 0, out d) != 0) return;
            if (d.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return;
            if (((IAudioClient)o).GetMixFormat(out f) == 0)
            {
                if (Marshal.ReadInt16(f) == unchecked((short)0xFFFE)) { channels = Marshal.ReadInt16(f, 2); mask = Marshal.ReadInt32(f, 20); }
                Marshal.FreeCoTaskMem(f);
            }
            Marshal.ReleaseComObject(o);
        }

        /// <summary>Captures one app only, in the output device's channel layout so Windows does not fold (and quieten) it.</summary>
        AudioStream(int pid)
        {
            client = ProcessLoopback.Activate(pid);
            IntPtr f = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WaveFormat)));
            try
            {
                object o;
                int channels, mask;
                DefaultLayout(out channels, out mask);
                SetGains(channels, mask);
                Marshal.StructureToPtr(WaveFormat.Float48k(channels, mask), f, false);
                Check(client.Initialize(0, Loopback | AutoConvert | GoodSrc, 5000000, 0, f, IntPtr.Zero));
                var iid = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref iid, out o));
                cap = (IAudioCaptureClient)o;
                Check(client.Start());
            }
            catch { Dispose(); throw; }
            finally { Marshal.FreeHGlobal(f); }
        }

        public int Queued { get { uint p; Check(client.GetCurrentPadding(out p)); return (int)p; } }
        public int Space { get { return (int)bufferFrames - Queued; } }

        bool started;
        /// <summary>Plays stereo samples on the front speakers.</summary>
        public void Write(float[] s)
        {
            int n = s.Length / 2, ch = left.Length; IntPtr p;
            var raw = new float[n * ch];
            for (int i = 0; i < n; i++)
                if (ch == 1) raw[i] = (s[i * 2] + s[i * 2 + 1]) / 2;
                else { raw[i * ch] = s[i * 2]; raw[i * ch + 1] = s[i * 2 + 1]; }
            Check(ren.GetBuffer((uint)n, out p));
            Marshal.Copy(raw, 0, p, raw.Length);
            Check(ren.ReleaseBuffer((uint)n, 0));
            if (!started) { started = true; Check(client.Start()); }
        }

        /// <summary>Appends everything captured so far. Throws if the device went away.</summary>
        public void Read(List<float> dest)
        {
            while (true)
            {
                uint n, flags; IntPtr p; long a, b;
                Check(cap.GetNextPacketSize(out n));
                if (n == 0) return;
                int hr = cap.GetBuffer(out p, out n, out flags, out a, out b);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                if (hr != 0) return;
                var tmp = new float[n * 2];
                if ((flags & 2) == 0)
                {
                    int ch = left.Length;
                    var raw = new float[n * ch];
                    Marshal.Copy(p, raw, 0, raw.Length);
                    for (int i = 0; i < n; i++)
                    {
                        float l = 0, r = 0;
                        for (int c = 0; c < ch; c++) { float s = raw[i * ch + c]; l += s * left[c]; r += s * right[c]; }
                        tmp[i * 2] = l; tmp[i * 2 + 1] = r;
                    }
                }
                dest.AddRange(tmp);
                Check(cap.ReleaseBuffer(n));
            }
        }

        public void FeedSilence()
        {
            uint pad; IntPtr p;
            Check(client.GetCurrentPadding(out pad));
            uint n = bufferFrames - pad;
            if (n == 0) return;
            Check(ren.GetBuffer(n, out p));
            Check(ren.ReleaseBuffer(n, 2));
        }

        public void Dispose()
        {
            if (client == null) return;
            client.Stop();
            if (cap != null) Marshal.ReleaseComObject(cap);
            if (ren != null) Marshal.ReleaseComObject(ren);
            Marshal.ReleaseComObject(client);
            client = null; cap = null; ren = null;
        }
    }

    /// <summary>16-bit 48 kHz stereo WAV. The header is refreshed every second so a crash keeps the audio.</summary>
    class WavWriter : IDisposable
    {
        public const long MaxBytes = 4200000000L; // WAV cannot exceed 4 GB (about 6 hours)
        readonly FileStream fs;
        long data, lastHeader;
        public long Frames { get { return data / 4; } }
        public bool Full { get { return data >= MaxBytes; } }

        public WavWriter(string path)
        {
            fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536);
            Header();
        }

        void Header()
        {
            fs.Position = 0;
            var w = new BinaryWriter(fs);
            w.Write(0x46464952); w.Write((uint)(36 + data)); w.Write(0x45564157);
            w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)2);
            w.Write(48000); w.Write(192000); w.Write((short)4); w.Write((short)16);
            w.Write(0x61746164); w.Write((uint)data);
            w.Flush();
            fs.Position = 44 + data;
            lastHeader = data;
        }

        public void Write(float[] s)
        {
            var b = new byte[s.Length * 2];
            for (int i = 0; i < s.Length; i++)
            {
                short v = (short)Math.Round(Math.Max(-1f, Math.Min(1f, s[i])) * 32767);
                b[i * 2] = (byte)v; b[i * 2 + 1] = (byte)(v >> 8);
            }
            fs.Write(b, 0, b.Length);
            data += b.Length;
            if (data - lastHeader >= 192000) Header();
        }

        public void Dispose() { try { Header(); } finally { fs.Dispose(); } }
    }

    /// <summary>Background capture of PC audio (plus optional mic), with metering and recording.</summary>
    class Engine : IDisposable
    {
        readonly object gate = new object();
        readonly Thread thread;
        volatile bool quit;
        volatile bool active = true;
        volatile string sysId = "", micId;
        float peak, limit = 1;
        WavWriter writer;
        Stopwatch clock;
        string error;

        public volatile bool AppExited;
        public volatile string DeviceError;
        public volatile string MicError;
        public bool Active { set { active = value; } }
        public string SystemId { set { sysId = value; } }
        public string MicId { set { micId = value; } }

        public Engine()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "audio", Priority = ThreadPriority.AboveNormal };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public float TakePeak() { lock (gate) { var p = peak; peak = 0; return p; } }
        public TimeSpan Recorded { get { lock (gate) return writer == null ? TimeSpan.Zero : TimeSpan.FromSeconds(writer.Frames / 48000.0); } }
        public string WriteError { get { lock (gate) return error; } }

        public void Start(string wavPath)
        {
            lock (gate) { error = null; writer = new WavWriter(wavPath); clock = Stopwatch.StartNew(); }
        }

        public void Stop()
        {
            lock (gate) { if (writer == null) return; var w = writer; writer = null; w.Dispose(); }
        }

        static void Close(ref AudioStream s)
        {
            if (s == null) return;
            try { s.Dispose(); } catch { }
            s = null;
        }

        void Loop()
        {
            AudioStream sys = null, mic = null, silence = null;
            string sysOpen = null, micOpen = null;
            var sysBuf = new List<float>(); var micBuf = new List<float>();
            bool micReady = false;
            var time = Stopwatch.StartNew();
            long nextCheck = 0, nextMic = 0;

            while (!quit)
            {
                bool recording; lock (gate) recording = writer != null;
                if (!active && !recording)
                {
                    Close(ref sys); Close(ref mic); Close(ref silence);
                    nextCheck = nextMic = 0;
                    Thread.Sleep(50);
                    continue;
                }

                // PC audio: follow the selected device, or the Windows default when it changes
                if (time.ElapsedMilliseconds >= nextCheck)
                {
                    nextCheck = time.ElapsedMilliseconds + 500;
                    try
                    {
                        string want = sysId == "" ? Device.DefaultRenderId() : sysId;
                        int pid = want != null && want.StartsWith("pid:") ? int.Parse(want.Substring(4)) : 0;
                        AppExited = pid != 0 && !AppList.Alive(pid);
                        if (AppExited) throw new InvalidOperationException("アプリが終了しました");
                        if (sys == null || want != sysOpen)
                        {
                            Close(ref sys); Close(ref silence);
                            if (want == null) throw new InvalidOperationException("出力デバイスが見つかりません");
                            sys = pid != 0 ? AudioStream.OpenProcess(pid) : AudioStream.OpenLoopback(want);
                            sysOpen = want;
                        }
                        DeviceError = null;
                    }
                    catch (Exception e) { Close(ref sys); DeviceError = e.Message; }
                }
                try
                {
                    // Loopback sends nothing while the PC is quiet; a silent stream keeps it running.
                    if (recording && sys != null && !sysOpen.StartsWith("pid:"))
                    {
                        if (silence == null) silence = AudioStream.OpenSilence(sysOpen);
                        else silence.FeedSilence();
                    }
                    else Close(ref silence);
                    if (sys != null) sys.Read(sysBuf);
                }
                catch (Exception e) { Close(ref sys); Close(ref silence); DeviceError = e.Message; }

                // Microphone
                string wantMic = micId;
                if (wantMic != micOpen) { Close(ref mic); micBuf.Clear(); micReady = false; micOpen = wantMic; nextMic = 0; MicError = null; }
                if (wantMic != null)
                {
                    try
                    {
                        if (mic == null && time.ElapsedMilliseconds >= nextMic)
                        {
                            nextMic = time.ElapsedMilliseconds + 500;
                            mic = AudioStream.OpenMic(wantMic);
                            MicError = null;
                        }
                        if (mic != null) mic.Read(micBuf);
                    }
                    catch (Exception e) { Close(ref mic); MicError = e.Message; }
                }

                lock (gate)
                {
                    int need = sysBuf.Count;
                    if (writer != null)
                    {
                        // If the output device vanished, keep the timeline in step with real time.
                        long behind = (long)(clock.Elapsed.TotalSeconds * 48000) - writer.Frames - need / 2;
                        if (behind > 24000) need += (int)Math.Min(behind - 4800, 48000) * 2;
                    }
                    else if (need == 0 && micBuf.Count > 0) need = micBuf.Count;

                    if (need > 0)
                    {
                        var mix = new float[need];
                        sysBuf.CopyTo(mix);
                        // Small cushion so the two devices' clocks do not cause gaps in the mic
                        if (!micReady && micBuf.Count >= 3840) micReady = true;
                        if (micReady)
                        {
                            int n = Math.Min(need, micBuf.Count);
                            for (int i = 0; i < n; i++) mix[i] += micBuf[i];
                            micBuf.RemoveRange(0, n);
                            if (n < need) micReady = false;
                        }
                        // Limiter: turn down instantly when the mix would clip, recover over about half a second
                        for (int i = 0; i + 1 < need; i += 2)
                        {
                            float a = Math.Max(Math.Abs(mix[i]), Math.Abs(mix[i + 1]));
                            limit = Math.Min(1f, limit + 0.00004f);
                            if (a * limit > 0.98f) limit = 0.98f / a;
                            mix[i] *= limit; mix[i + 1] *= limit;
                            if (a * limit > peak) peak = a * limit;
                        }
                        if (writer != null)
                        {
                            try
                            {
                                writer.Write(mix);
                                if (writer.Full) error = "WAVの上限（約6時間）に達したため停止しました";
                            }
                            catch (Exception e) { error = "書き込めませんでした: " + e.Message; }
                        }
                    }
                    if (micBuf.Count > 48000) micBuf.RemoveRange(0, micBuf.Count - 9600);
                }
                sysBuf.Clear();
                Thread.Sleep(10);
            }
            Close(ref sys); Close(ref mic); Close(ref silence);
        }

        public void Dispose() { quit = true; thread.Join(2000); Stop(); }
    }

    /// <summary>WAV to MP3 with the encoder built into Windows (Media Foundation).</summary>
    static partial class Mp3
    {
        [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr t);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr s);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out IntPtr b);
        [DllImport("mf.dll")] static extern int MFTranscodeGetAudioOutputAvailableTypes(ref Guid sub, int flags, IntPtr cfg, out IntPtr coll);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attrs, out IntPtr w);

        delegate int DGetU32(IntPtr t, ref Guid k, out int v);
        delegate int DSetU32(IntPtr t, ref Guid k, int v);
        delegate int DSetGuid(IntPtr t, ref Guid k, ref Guid v);
        delegate int DLong(IntPtr t, long v);
        delegate int DPtr(IntPtr t, IntPtr v);
        delegate int DInt(IntPtr t, int v);
        delegate int DNone(IntPtr t);
        delegate int DOutInt(IntPtr t, out int v);
        delegate int DItem(IntPtr t, int i, out IntPtr v);
        delegate int DLock(IntPtr t, out IntPtr p, out int max, out int cur);
        delegate int DAddStream(IntPtr t, IntPtr type, out int idx);
        delegate int DInput(IntPtr t, int idx, IntPtr type, IntPtr attrs);
        delegate int DWrite(IntPtr t, int idx, IntPtr sample);

        static T Fn<T>(IntPtr obj, int slot)
        {
            IntPtr f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(f, typeof(T));
        }
        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
        static void Free(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

        static Guid Major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            Channels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"), Rate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
            Avg = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731"), Align = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d"),
            Bits = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), Audio = new Guid("73647561-0000-0010-8000-00aa00389b71"),
            Pcm = new Guid("00000001-0000-0010-8000-00aa00389b71"), Mp3Fmt = new Guid("00000055-0000-0010-8000-00aa00389b71");

        static int GetU32(IntPtr t, Guid k) { int v; return Fn<DGetU32>(t, 7)(t, ref k, out v) == 0 ? v : 0; }
        static void SetU32(IntPtr t, Guid k, int v) { Check(Fn<DSetU32>(t, 21)(t, ref k, v)); }

        /// <summary>Picks the 48 kHz stereo type closest to 192 kbps.</summary>
        static IntPtr OutputType()
        {
            IntPtr coll, best = IntPtr.Zero; int n, bestDiff = int.MaxValue;
            Check(MFTranscodeGetAudioOutputAvailableTypes(ref Mp3Fmt, 0x3F, IntPtr.Zero, out coll));
            Check(Fn<DOutInt>(coll, 3)(coll, out n));
            for (int i = 0; i < n; i++)
            {
                IntPtr t; Check(Fn<DItem>(coll, 4)(coll, i, out t));
                int diff = Math.Abs(GetU32(t, Avg) - 24000);
                if (GetU32(t, Rate) == 48000 && GetU32(t, Channels) == 2 && diff < bestDiff) { Free(ref best); best = t; bestDiff = diff; }
                else Free(ref t);
            }
            Free(ref coll);
            if (best == IntPtr.Zero) throw new InvalidOperationException("MP3エンコーダーが見つかりません");
            return best;
        }

        public static void FromWav(string wav, string mp3)
        {
            Check(MFStartup(0x20070, 0));
            IntPtr writer = IntPtr.Zero, outT = IntPtr.Zero, inT = IntPtr.Zero;
            try
            {
                outT = OutputType();
                Check(MFCreateMediaType(out inT));
                Check(Fn<DSetGuid>(inT, 24)(inT, ref Major, ref Audio));
                Check(Fn<DSetGuid>(inT, 24)(inT, ref Sub, ref Pcm));
                SetU32(inT, Channels, 2); SetU32(inT, Rate, 48000); SetU32(inT, Bits, 16);
                SetU32(inT, Align, 4); SetU32(inT, Avg, 192000);

                int idx;
                Check(MFCreateSinkWriterFromURL(mp3, IntPtr.Zero, IntPtr.Zero, out writer));
                Check(Fn<DAddStream>(writer, 3)(writer, outT, out idx));
                Check(Fn<DInput>(writer, 4)(writer, idx, inT, IntPtr.Zero));
                Check(Fn<DNone>(writer, 5)(writer));

                using (var fs = File.OpenRead(wav))
                {
                    fs.Position = 44;
                    var chunk = new byte[96000]; // 0.5 s
                    long frames = 0; int len;
                    while ((len = fs.Read(chunk, 0, chunk.Length) & ~3) > 0)
                    {
                        IntPtr buf = IntPtr.Zero, sample = IntPtr.Zero;
                        try
                        {
                            IntPtr p; int max, cur;
                            Check(MFCreateMemoryBuffer(len, out buf));
                            Check(Fn<DLock>(buf, 3)(buf, out p, out max, out cur));
                            Marshal.Copy(chunk, 0, p, len);
                            Check(Fn<DNone>(buf, 4)(buf));
                            Check(Fn<DInt>(buf, 6)(buf, len));
                            Check(MFCreateSample(out sample));
                            Check(Fn<DPtr>(sample, 42)(sample, buf));
                            Check(Fn<DLong>(sample, 36)(sample, frames * 10000000 / 48000));
                            Check(Fn<DLong>(sample, 38)(sample, (len / 4) * 10000000L / 48000));
                            Check(Fn<DWrite>(writer, 6)(writer, idx, sample));
                        }
                        finally { Free(ref sample); Free(ref buf); }
                        frames += len / 4;
                    }
                }
                Check(Fn<DNone>(writer, 11)(writer));
            }
            finally { Free(ref writer); Free(ref inT); Free(ref outT); MFShutdown(); }
        }
    }
}
