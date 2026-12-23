using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PcRecorder
{
    /// <summary>A piece of the source audio with its volume ramps. Immutable.</summary>
    class Segment
    {
        public readonly long Src, Len;
        readonly float[][] ramps; // each {start gain, end gain}; the gains multiply

        public Segment(long src, long len, float[][] r) { Src = src; Len = len; ramps = r; }

        public float Gain(long i)
        {
            float g = 1, t = (float)((double)i / Len);
            foreach (var r in ramps) g *= r[0] + (r[1] - r[0]) * t;
            return g;
        }

        public Segment Slice(long off, long len)
        {
            var n = new float[ramps.Length][];
            double a = (double)off / Len, b = (double)(off + len) / Len;
            for (int i = 0; i < n.Length; i++)
            {
                float s = ramps[i][0], d = ramps[i][1] - s;
                n[i] = new[] { (float)(s + d * a), (float)(s + d * b) };
            }
            return new Segment(Src + off, len, n);
        }

        public Segment Scale(float a, float b)
        {
            var n = new float[ramps.Length + 1][];
            ramps.CopyTo(n, 0);
            n[ramps.Length] = new[] { a, b };
            return new Segment(Src, Len, n);
        }
    }

    /// <summary>
    /// Non-destructive edit of one recording. The decoded sound sits in a temp file and edits only
    /// rearrange segments, so long recordings stay light and undo is exact.
    /// </summary>
    class AudioDoc : IDisposable
    {
        const int Block = 64, Coarse = 64; // frames per fine peak, fine peaks per coarse peak
        const int Join = 240;              // 5 ms fade on both sides of a cut, so it does not click
        readonly FileStream pcm;
        readonly List<ushort> fine = new List<ushort>(), coarse = new List<ushort>();
        readonly Stack<List<Segment>> undo = new Stack<List<Segment>>(), redo = new Stack<List<Segment>>();
        List<Segment> segs = new List<Segment>(), savedSegs;

        public readonly string Path;
        public List<Segment> Segments { get { return segs; } }
        public long Length { get { return Total(segs); } }
        public bool CanUndo { get { return undo.Count > 0; } }
        public bool CanRedo { get { return redo.Count > 0; } }
        public bool Dirty { get { return segs != savedSegs; } }
        public void MarkSaved(List<Segment> s) { savedSegs = s; }

        public AudioDoc(string path)
        {
            Path = path;
            pcm = new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pcrec_" + Guid.NewGuid().ToString("N") + ".pcm"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose);
            try
            {
                int peak = 0, inBlock = 0, big = 0, inBig = 0;
                Mp3.Decode(path, delegate(byte[] b, int n)
                {
                    pcm.Write(b, 0, n);
                    for (int i = 0; i + 3 < n; i += 4)
                    {
                        int l = Math.Abs((int)(short)(b[i] | b[i + 1] << 8)), r = Math.Abs((int)(short)(b[i + 2] | b[i + 3] << 8));
                        if (l > peak) peak = l;
                        if (r > peak) peak = r;
                        if (++inBlock < Block) continue;
                        fine.Add((ushort)peak); if (peak > big) big = peak;
                        peak = inBlock = 0;
                        if (++inBig == Coarse) { coarse.Add((ushort)big); big = inBig = 0; }
                    }
                });
                fine.Add((ushort)peak); coarse.Add((ushort)Math.Max(big, peak));
                long frames = pcm.Length / 4;
                if (frames == 0) throw new InvalidOperationException("音声が入っていません");
                segs.Add(new Segment(0, frames, new float[0][]));
                savedSegs = segs;
            }
            catch { pcm.Dispose(); throw; }
        }

        static long Total(List<Segment> s) { long n = 0; foreach (var x in s) n += x.Len; return n; }

        static List<Segment> Range(List<Segment> s, long a, long b)
        {
            var r = new List<Segment>(); long at = 0;
            foreach (var x in s)
            {
                long from = Math.Max(a, at) - at, to = Math.Min(b, at + x.Len) - at;
                if (to > from) r.Add(from == 0 && to == x.Len ? x : x.Slice(from, to - from));
                at += x.Len;
            }
            return r;
        }

        static List<Segment> Scaled(List<Segment> s, long a, long b, float g0, float g1)
        {
            long len = Total(s);
            a = Math.Max(0, a); b = Math.Min(len, b);
            if (b <= a) return s;
            var r = Range(s, 0, a); long at = 0;
            foreach (var x in Range(s, a, b))
            {
                double t0 = (double)at / (b - a), t1 = (double)(at + x.Len) / (b - a);
                r.Add(x.Scale((float)(g0 + (g1 - g0) * t0), (float)(g0 + (g1 - g0) * t1)));
                at += x.Len;
            }
            r.AddRange(Range(s, b, len));
            return r;
        }

        void Set(List<Segment> s) { undo.Push(segs); redo.Clear(); segs = s; }
        public void Undo() { if (CanUndo) { redo.Push(segs); segs = undo.Pop(); } }
        public void Redo() { if (CanRedo) { undo.Push(segs); segs = redo.Pop(); } }

        public void Keep(long a, long b) { Set(Range(segs, a, b)); }

        public void Delete(long a, long b)
        {
            var left = Range(segs, 0, a); var right = Range(segs, b, Length);
            if (left.Count > 0 && right.Count > 0)
            {
                left = Scaled(left, a - Join, a, 1, 0);
                right = Scaled(right, 0, Join, 0, 1);
            }
            left.AddRange(right);
            Set(left);
        }

        public void Scale(long a, long b, float g0, float g1) { Set(Scaled(segs, a, b, g0, g1)); }

        /// <summary>Changes volume, never past the point of clipping. Returns the gain used.</summary>
        public float Volume(long a, long b, float gain)
        {
            float p = Peak(a, b);
            if (p <= 0) return 1;
            if (gain > 1) gain = Math.Max(1, Math.Min(gain, 0.98f / p));
            if (Math.Abs(gain - 1) > 0.001f) Scale(a, b, gain, gain);
            return gain;
        }

        /// <summary>Loudest level between two positions (0..1), from the peak tables.</summary>
        public float Peak(long a, long b)
        {
            float max = 0; long at = 0;
            foreach (var x in segs)
            {
                long from = Math.Max(a, at) - at, to = Math.Min(b, at + x.Len) - at;
                at += x.Len;
                if (to <= from) continue;
                bool big = to - from >= Block * Coarse * 2;
                var table = big ? coarse : fine; int size = big ? Block * Coarse : Block;
                long last = Math.Min(table.Count - 1, (x.Src + to - 1) / size);
                for (long i = (x.Src + from) / size; i <= last; i++)
                {
                    // Volume can change inside the block, so take the louder end
                    float g0 = x.Gain(Math.Max(from, i * size - x.Src)), g1 = x.Gain(Math.Min(to, (i + 1) * size - x.Src));
                    float v = table[(int)i] / 32767f * Math.Max(g0, g1);
                    if (v > max) max = v;
                }
            }
            return max;
        }

        /// <summary>Reads finished stereo samples; safe to call from the playback and save threads.</summary>
        public float[] Read(List<Segment> s, long pos, int frames)
        {
            var o = new float[frames * 2]; long at = 0; int w = 0;
            foreach (var x in s)
            {
                long from = Math.Max(pos, at) - at, to = Math.Min(pos + frames, at + x.Len) - at;
                at += x.Len;
                if (to <= from) continue;
                var b = new byte[(to - from) * 4];
                lock (pcm)
                {
                    pcm.Position = (x.Src + from) * 4;
                    int got = 0, k;
                    while (got < b.Length && (k = pcm.Read(b, got, b.Length - got)) > 0) got += k;
                }
                for (int i = 0; i < to - from; i++)
                {
                    float g = x.Gain(from + i);
                    o[w++] = (short)(b[i * 4] | b[i * 4 + 1] << 8) / 32767f * g;
                    o[w++] = (short)(b[i * 4 + 2] | b[i * 4 + 3] << 8) / 32767f * g;
                }
            }
            return o;
        }

        /// <summary>Writes to temp files first, so a failure never damages an existing file.</summary>
        public void Save(List<Segment> s, string target)
        {
            string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(target));
            string wav = System.IO.Path.Combine(dir, "~" + Guid.NewGuid().ToString("N") + ".wav"), mp3 = System.IO.Path.ChangeExtension(wav, ".mp3");
            try
            {
                using (var w = new WavWriter(wav))
                {
                    long len = Total(s);
                    for (long p = 0; p < len; p += 48000)
                    {
                        w.Write(Read(s, p, (int)Math.Min(48000, len - p)));
                        if (w.Full) throw new InvalidOperationException("長すぎて保存できません（約6時間まで）");
                    }
                }
                bool toMp3 = !target.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
                if (toMp3) Mp3.FromWav(wav, mp3);
                if (File.Exists(target)) File.Replace(toMp3 ? mp3 : wav, target, null);
                else File.Move(toMp3 ? mp3 : wav, target);
            }
            finally { File.Delete(wav); File.Delete(mp3); }
        }

        public void Dispose() { lock (pcm) pcm.Dispose(); }
    }

    static partial class Mp3
    {
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, IntPtr attrs, out IntPtr r);
        delegate int DSelect(IntPtr t, int idx, int on);
        delegate int DSetType(IntPtr t, int idx, IntPtr reserved, IntPtr type);
        delegate int DOutPtr(IntPtr t, out IntPtr p);
        delegate int DReadSample(IntPtr t, int idx, int flags, out int actual, out int sflags, out long time, out IntPtr sample);

        /// <summary>Decodes any file Windows can play to 48 kHz 16-bit stereo.</summary>
        public static void Decode(string path, Action<byte[], int> sink)
        {
            const int All = unchecked((int)0xFFFFFFFE), FirstAudio = unchecked((int)0xFFFFFFFD);
            Check(MFStartup(0x20070, 0));
            IntPtr reader = IntPtr.Zero, type = IntPtr.Zero;
            try
            {
                if (MFCreateSourceReaderFromURL(path, IntPtr.Zero, out reader) < 0) throw new InvalidOperationException("この形式のファイルは開けません");
                Fn<DSelect>(reader, 4)(reader, All, 0);
                if (Fn<DSelect>(reader, 4)(reader, FirstAudio, 1) < 0) throw new InvalidOperationException("音声が入っていません");
                Check(MFCreateMediaType(out type));
                Check(Fn<DSetGuid>(type, 24)(type, ref Major, ref Audio));
                Check(Fn<DSetGuid>(type, 24)(type, ref Sub, ref Pcm));
                SetU32(type, Channels, 2); SetU32(type, Rate, 48000); SetU32(type, Bits, 16); SetU32(type, Align, 4); SetU32(type, Avg, 192000);
                Check(Fn<DSetType>(reader, 7)(reader, FirstAudio, IntPtr.Zero, type));
                var read = Fn<DReadSample>(reader, 9);
                while (true)
                {
                    int actual, flags; long time; IntPtr sample, buf = IntPtr.Zero;
                    Check(read(reader, FirstAudio, 0, out actual, out flags, out time, out sample));
                    if (sample != IntPtr.Zero)
                    {
                        try
                        {
                            IntPtr p; int max, len;
                            Check(Fn<DOutPtr>(sample, 41)(sample, out buf));
                            Check(Fn<DLock>(buf, 3)(buf, out p, out max, out len));
                            var b = new byte[len & ~3];
                            Marshal.Copy(p, b, 0, b.Length);
                            Fn<DNone>(buf, 4)(buf);
                            sink(b, b.Length);
                        }
                        finally { Free(ref buf); Free(ref sample); }
                    }
                    if ((flags & 1) != 0) throw new InvalidOperationException("ファイルが途中で壊れています");
                    if ((flags & 2) != 0) break;
                }
            }
            finally { Free(ref type); Free(ref reader); MFShutdown(); }
        }
    }

    /// <summary>Plays part of a document on the default output.</summary>
    class Player
    {
        Thread thread;
        volatile bool stop, playing;
        long position;
        public volatile string Error;
        public bool Playing { get { return playing; } }
        public long Position { get { return Interlocked.Read(ref position); } }

        public void Play(AudioDoc doc, long from, long to)
        {
            Stop();
            Error = null; stop = false; playing = true; Interlocked.Exchange(ref position, from);
            var segs = doc.Segments;
            thread = new Thread(delegate()
            {
                try
                {
                    using (var s = AudioStream.OpenPlayer(Device.DefaultRenderId()))
                    {
                        long pos = from;
                        while (!stop)
                        {
                            int n = (int)Math.Min(s.Space, to - pos);
                            if (n > 0) { s.Write(doc.Read(segs, pos, n)); pos += n; }
                            int queued = s.Queued;
                            Interlocked.Exchange(ref position, pos - queued);
                            if (pos >= to && queued == 0) break;
                            Thread.Sleep(10);
                        }
                    }
                }
                catch (Exception e) { Error = "再生できません: " + e.Message; }
                playing = false;
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public void Stop() { stop = true; if (thread != null) thread.Join(); thread = null; }
    }
}
