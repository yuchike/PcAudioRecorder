using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace PcRecorder
{
    /// <summary>Waveform with selection, cursor, zoom (wheel) and time ruler.</summary>
    class WaveView : FrameworkElement
    {
        static Brush B(byte r, byte g, byte b, byte a = 255) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Back = B(0x1C, 0x24, 0x30), Wave = B(0x8F, 0xA3, 0xBF), WaveSel = B(0xFF, 0x8A, 0x80), Sel = B(0xFF, 0x6B, 0x61, 0x38), Text = B(0xC3, 0xCB, 0xD8), Line = B(0x3A, 0x46, 0x58), White = B(255, 255, 255);
        static readonly Typeface Face = new Typeface("Bahnschrift, Consolas");
        const double Ruler = 24;

        public AudioDoc Doc;
        public long A, B2, Caret, PlayPos = -1; // selection is A..B2, in frames
        public double Start, PerPixel = 1;
        public event Action Changed;
        long anchor; bool dragging;

        public bool HasSelection { get { return B2 > A; } }
        public double Visible { get { return ActualWidth * PerPixel; } }
        double FitScale { get { return Doc == null || ActualWidth < 1 ? 1 : Math.Max(1, Doc.Length / ActualWidth); } }

        public WaveView() { ClipToBounds = true; Cursor = Cursors.IBeam; SizeChanged += delegate { Clamp(); }; }

        public void Fit() { PerPixel = FitScale; Start = 0; Clamp(); }

        public void Clamp()
        {
            if (Doc == null) return;
            long len = Doc.Length;
            A = Math.Min(A, len); B2 = Math.Min(B2, len); Caret = Math.Min(Caret, len);
            PerPixel = Math.Max(Math.Min(16, FitScale), Math.Min(FitScale, PerPixel));
            Start = Math.Max(0, Math.Min(len - Visible, Start));
            Notify();
        }

        void Notify() { InvalidateVisual(); if (Changed != null) Changed(); }
        public void Select(long a, long b) { A = Math.Min(a, b); B2 = Math.Max(a, b); Caret = A; Notify(); }

        public void Zoom(double factor, double x)
        {
            double at = Start + x * PerPixel;
            PerPixel = Math.Max(Math.Min(16, FitScale), Math.Min(FitScale, PerPixel * factor));
            Start = at - x * PerPixel;
            Clamp();
        }

        long FrameAt(MouseEventArgs e)
        {
            double f = Start + e.GetPosition(this).X * PerPixel;
            return (long)Math.Max(0, Math.Min(Doc.Length, f));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (Doc == null) return;
            long f = FrameAt(e);
            // Shift+click extends the selection
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) anchor = HasSelection ? (Math.Abs(f - A) < Math.Abs(f - B2) ? B2 : A) : Caret;
            else anchor = f;
            dragging = true; CaptureMouse();
            Select(anchor, f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            double x = e.GetPosition(this).X;
            if (x < 0) Start -= 20 * PerPixel; else if (x > ActualWidth) Start += 20 * PerPixel;
            long f = FrameAt(e);
            if (Math.Abs(f - anchor) < 3 * PerPixel) f = anchor;
            Select(anchor, f);
            Clamp();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { dragging = false; ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { dragging = false; }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (Doc == null) return;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) { Start -= e.Delta * PerPixel; Clamp(); }
            else Zoom(e.Delta > 0 ? 0.75 : 1 / 0.75, e.GetPosition(this).X);
            e.Handled = true;
        }

        public static string Time(double frames, bool fraction)
        {
            var t = TimeSpan.FromSeconds(frames / 48000);
            string s = t.TotalHours >= 1 ? ((int)t.TotalHours) + t.ToString(@"\:mm\:ss") : t.ToString(@"m\:ss");
            return fraction ? s + "." + (t.Milliseconds / 10).ToString("00") : s;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, mid = Ruler + (h - Ruler) / 2, half = (h - Ruler) / 2 - 8;
            dc.DrawRectangle(Back, null, new Rect(0, 0, w, h));
            if (Doc == null || w < 1) return;

            // Ruler: smallest step that leaves room for the labels
            double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 };
            double step = 3600;
            foreach (double s in steps) if (s * 48000 / PerPixel >= 76) { step = s; break; }
            for (long i = (long)Math.Ceiling(Start / 48000 / step); ; i++)
            {
                double f = i * step * 48000, x = Math.Round((f - Start) / PerPixel);
                if (x > w || f > Doc.Length) break;
                dc.DrawRectangle(Line, null, new Rect(x, 0, 1, h));
                dc.DrawText(new FormattedText(Time(f, step < 1), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, Text), new Point(x + 5, 5));
            }

            double selL = (A - Start) / PerPixel, selR = (B2 - Start) / PerPixel;
            if (HasSelection && selR > 0 && selL < w)
            {
                double l = Math.Max(0, selL), r = Math.Min(w, selR);
                dc.DrawRectangle(Sel, null, new Rect(l, Ruler, Math.Max(1, r - l), h - Ruler));
            }
            var normal = new StreamGeometry(); var chosen = new StreamGeometry();
            using (var n = normal.Open()) using (var c = chosen.Open())
                for (int x = 0; x < w; x++)
                {
                    long f = (long)(Start + x * PerPixel);
                    if (f >= Doc.Length) break;
                    double v = Math.Max(0.5, Math.Min(1, Doc.Peak(f, (long)Math.Max(f + 1, Start + (x + 1) * PerPixel))) * half);
                    var g = HasSelection && x >= selL && x < selR ? c : n;
                    g.BeginFigure(new Point(x, mid - v), true, true);
                    g.PolyLineTo(new[] { new Point(x + 1, mid - v), new Point(x + 1, mid + v), new Point(x, mid + v) }, false, false);
                }
            dc.DrawGeometry(Wave, null, normal); dc.DrawGeometry(WaveSel, null, chosen);

            long mark = PlayPos >= 0 ? PlayPos : HasSelection ? -1 : Caret;
            if (mark >= 0) dc.DrawRectangle(White, null, new Rect(Math.Min(w - 2, Math.Round((mark - Start) / PerPixel)), Ruler, 2, h - Ruler));
        }
    }

    class EditorWindow
    {
        const string Head = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
  Title='編集' Width='1000' Height='500' MinWidth='780' MinHeight='400' WindowStartupLocation='CenterScreen'
  Background='#F4F5F7' Foreground='#1C2430' FontFamily='Yu Gothic UI, Segoe UI' FontSize='14' UseLayoutRounding='True'>
  <Window.Resources>";
        const string Body = @"
  </Window.Resources>
  <DockPanel>
    <DockPanel DockPanel.Dock='Top' Margin='16,12'>
      <Button x:Name='Save' DockPanel.Dock='Right' Style='{StaticResource Base}' Background='#C9302C' Foreground='White' FontWeight='SemiBold' Padding='22,7' Content='保存…'/>
      <StackPanel Orientation='Horizontal'>
        <Button x:Name='PlayStop' Style='{StaticResource Small}' Margin='0' MinWidth='76' Content='再生' ToolTip='Space'/>
        <Button x:Name='Undo' Style='{StaticResource Small}' Content='元に戻す' ToolTip='Ctrl+Z'/>
        <Button x:Name='Redo' Style='{StaticResource Small}' Content='やり直す' ToolTip='Ctrl+Y'/>
        <Button x:Name='Open' Style='{StaticResource Small}' Content='別のファイルを開く…'/>
      </StackPanel>
    </DockPanel>
    <StackPanel DockPanel.Dock='Bottom' Margin='16,10,16,14'>
      <WrapPanel>
        <Button x:Name='Delete' Style='{StaticResource Small}' Margin='0,0,8,8' Content='選択部分を削除' ToolTip='Delete'/>
        <Button x:Name='Keep' Style='{StaticResource Small}' Margin='0,0,8,8' Content='選択部分だけ残す'/>
        <Button x:Name='Mute' Style='{StaticResource Small}' Margin='0,0,24,8' Content='無音にする'/>
        <Button x:Name='FadeIn' Style='{StaticResource Small}' Margin='0,0,8,8' Content='フェードイン'/>
        <Button x:Name='FadeOut' Style='{StaticResource Small}' Margin='0,0,24,8' Content='フェードアウト'/>
        <Button x:Name='Louder' Style='{StaticResource Small}' Margin='0,0,8,8' Content='音量を上げる'/>
        <Button x:Name='Quieter' Style='{StaticResource Small}' Margin='0,0,8,8' Content='音量を下げる'/>
        <Button x:Name='Max' Style='{StaticResource Small}' Margin='0,0,0,8' Content='音量を最大に' ToolTip='音割れしない範囲で最大にします'/>
      </WrapPanel>
      <TextBlock x:Name='Info' Foreground='#525C6B' TextTrimming='CharacterEllipsis'/>
    </StackPanel>
    <ScrollBar x:Name='Scroll' DockPanel.Dock='Bottom' Orientation='Horizontal'/>
    <Border x:Name='Host'/>
  </DockPanel>
</Window>";

        public readonly Window Win;
        public readonly WaveView View = new WaveView();
        readonly Player player = new Player();
        readonly TextBlock info;
        readonly ScrollBar scroll;
        readonly DispatcherTimer timer;
        AudioDoc doc; string message; bool busy, wasPlaying, updating;

        Button Btn(string name) { return (Button)Win.FindName(name); }

        public EditorWindow(string path)
        {
            Win = (Window)XamlReader.Parse(Head + Theme.Styles + Body);
            info = (TextBlock)Win.FindName("Info"); scroll = (ScrollBar)Win.FindName("Scroll");
            ((Border)Win.FindName("Host")).Child = View;
            View.Changed += UpdateUi;
            scroll.ValueChanged += delegate { if (!updating) { View.Start = scroll.Value; View.Clamp(); } };

            On("PlayStop", TogglePlay);
            On("Undo", delegate { Edit(delegate { doc.Undo(); }); });
            On("Redo", delegate { Edit(delegate { doc.Redo(); }); });
            On("Open", delegate { string f = AskOpen(Win); if (f != null && ConfirmDiscard()) Load(f); });
            On("Save", Save);
            On("Delete", DeleteSelection);
            On("Keep", delegate { Edit(delegate { doc.Keep(View.A, View.B2); View.Select(0, 0); View.Fit(); }); });
            On("Mute", delegate { Edit(delegate { doc.Scale(View.A, View.B2, 0, 0); }); });
            On("FadeIn", delegate { Edit(delegate { doc.Scale(From, View.HasSelection ? View.B2 : Math.Min(48000, doc.Length), 0, 1); }); });
            On("FadeOut", delegate { Edit(delegate { doc.Scale(View.HasSelection ? View.A : Math.Max(0, doc.Length - 48000), To, 1, 0); }); });
            On("Louder", delegate { Volume(1.4125f); });
            On("Quieter", delegate { Volume(1 / 1.4125f); });
            On("Max", delegate { Volume(1000); });

            Win.PreviewKeyDown += Keys;
            Win.Closing += (s, e) => { if (busy || !ConfirmDiscard()) e.Cancel = true; };
            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            timer.Tick += delegate { Tick(); };
            Win.Closed += delegate { timer.Stop(); player.Stop(); if (doc != null) doc.Dispose(); };
            timer.Start();
            Load(path);
        }

        void On(string name, Action a) { Btn(name).Click += delegate { a(); }; }
        long From { get { return View.HasSelection ? View.A : 0; } }
        long To { get { return View.HasSelection ? View.B2 : doc.Length; } }

        public static string AskOpen(Window owner)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "音声・動画|*.mp3;*.wav;*.m4a;*.aac;*.wma;*.flac;*.mp4|すべてのファイル|*.*" };
            if (Directory.Exists(Theme.Folder)) d.InitialDirectory = Theme.Folder;
            return d.ShowDialog(owner) == true ? d.FileName : null;
        }

        bool ConfirmDiscard()
        {
            return doc == null || !doc.Dirty ||
                MessageBox.Show(Win, "保存していない編集があります。破棄しますか？", "編集", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
        }

        void Load(string path)
        {
            player.Stop();
            busy = true; message = "読み込んでいます…"; UpdateUi();
            Task.Factory.StartNew(() =>
            {
                AudioDoc d = null; string error = null;
                try { d = new AudioDoc(path); } catch (Exception e) { error = "開けませんでした: " + e.Message; }
                Win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    busy = false; message = error;
                    if (d != null)
                    {
                        if (doc != null) doc.Dispose();
                        doc = d; View.Doc = d; View.A = View.B2 = View.Caret = 0; View.Fit();
                        Win.Title = Path.GetFileName(path) + " ― 編集";
                    }
                    UpdateUi();
                }));
            });
        }

        void Edit(Action a)
        {
            if (doc == null || busy) return;
            player.Stop(); message = null;
            a();
            View.Clamp();
        }

        void DeleteSelection()
        {
            if (!View.HasSelection || View.B2 - View.A >= doc.Length) return;
            Edit(delegate { long at = View.A; doc.Delete(View.A, View.B2); View.Select(at, at); });
        }

        void Volume(float gain)
        {
            Edit(delegate
            {
                float used = doc.Volume(From, To, gain);
                message = Math.Abs(used - 1) <= 0.001f ? "これ以上は音が割れるため、上げていません" : string.Format("音量を {0:+0.0;-0.0} dB 変えました", 20 * Math.Log10(used));
            });
        }

        void TogglePlay()
        {
            if (doc == null || busy) return;
            if (player.Playing) { player.Stop(); return; }
            message = null;
            long from = View.HasSelection ? View.A : View.Caret >= doc.Length ? 0 : View.Caret;
            player.Play(doc, from, To);
        }

        void Save()
        {
            if (doc == null || busy) return;
            player.Stop();
            string name = Path.GetFileNameWithoutExtension(doc.Path);
            bool wav = doc.Path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
            var d = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "MP3（192kbps）|*.mp3|WAV（無圧縮）|*.wav", FilterIndex = wav ? 2 : 1,
                InitialDirectory = Path.GetDirectoryName(doc.Path), FileName = name + (name.EndsWith("_編集") ? "" : "_編集")
            };
            if (d.ShowDialog(Win) == true) SaveTo(d.FileName);
        }

        void SaveTo(string file)
        {
            busy = true; message = "保存しています…"; UpdateUi();
            var segs = doc.Segments; var target = doc;
            Task.Factory.StartNew(() =>
            {
                string error = null;
                try { target.Save(segs, file); } catch (Exception e) { error = e.Message; }
                Win.Dispatcher.BeginInvoke(new Action(() =>
                {
                    busy = false;
                    if (error == null) target.MarkSaved(segs);
                    message = error == null ? "保存しました: " + Path.GetFileName(file) : "保存できませんでした: " + error;
                    UpdateUi();
                }));
            });
        }

        void Keys(object s, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (e.Key == Key.Space) TogglePlay();
            else if (e.Key == Key.Delete) DeleteSelection();
            else if (ctrl && e.Key == Key.Z) Edit(delegate { doc.Undo(); });
            else if (ctrl && e.Key == Key.Y) Edit(delegate { doc.Redo(); });
            else if (ctrl && e.Key == Key.S) Save();
            else if (ctrl && e.Key == Key.A) { if (doc != null) View.Select(0, doc.Length); }
            else return;
            e.Handled = true;
        }

        void Tick()
        {
            bool playing = player.Playing;
            if (!playing && !wasPlaying) return;
            View.PlayPos = playing ? player.Position : -1;
            // Follow the playhead when it leaves the visible part
            if (playing && (View.PlayPos > View.Start + View.Visible || View.PlayPos < View.Start)) View.Start = View.PlayPos;
            if (player.Error != null) message = player.Error;
            wasPlaying = playing;
            View.Clamp();
        }

        void UpdateUi()
        {
            bool ready = doc != null && !busy, sel = ready && View.HasSelection;
            foreach (var n in new[] { "PlayStop", "Save", "FadeIn", "FadeOut", "Louder", "Quieter", "Max" }) Btn(n).IsEnabled = ready;
            Btn("Open").IsEnabled = !busy;
            Btn("Mute").IsEnabled = Btn("Keep").IsEnabled = sel;
            Btn("Delete").IsEnabled = sel && View.B2 - View.A < doc.Length;
            Btn("Undo").IsEnabled = ready && doc.CanUndo; Btn("Redo").IsEnabled = ready && doc.CanRedo;
            Btn("PlayStop").Content = player.Playing ? "停止" : View.HasSelection ? "選択を再生" : "再生";
            if (doc != null)
            {
                updating = true;
                scroll.Maximum = Math.Max(0, doc.Length - View.Visible); scroll.ViewportSize = scroll.LargeChange = View.Visible;
                scroll.SmallChange = View.Visible / 10; scroll.Value = View.Start; scroll.IsEnabled = scroll.Maximum > 1;
                updating = false;
            }
            info.Text = message != null ? message : doc == null ? "" :
                "全体 " + WaveView.Time(doc.Length, true) + (View.HasSelection
                    ? "　選択 " + WaveView.Time(View.A, true) + " – " + WaveView.Time(View.B2, true) + "（" + WaveView.Time(View.B2 - View.A, true) + "）"
                    : "　ドラッグで範囲を選択、ホイールで拡大・縮小。選択なしの音量変更は全体にかかります");
        }
    }
}
