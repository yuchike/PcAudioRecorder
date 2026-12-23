using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: System.Reflection.AssemblyTitle("PC音声レコーダー")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]

namespace PcRecorder
{
    /// <summary>Scrolling view of the last few seconds of sound.</summary>
    class Waveform : FrameworkElement
    {
        readonly List<float> peaks = new List<float>();
        public Brush Bar = Brushes.White;

        public void Add(float p)
        {
            peaks.Add(p);
            if (peaks.Count > 400) peaks.RemoveAt(0);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double mid = ActualHeight / 2, x = ActualWidth - 3;
            for (int i = peaks.Count - 1; i >= 0 && x >= 0; i--, x -= 5)
            {
                // -50 dB .. 0 dB
                double level = peaks[i] <= 0 ? 0 : Math.Max(0, Math.Min(1, 1 + 20 * Math.Log10(peaks[i]) / 50));
                double h = Math.Max(2, level * (ActualHeight - 24));
                dc.DrawRoundedRectangle(Bar, null, new Rect(x, mid - h / 2, 3, h), 1.5, 1.5);
            }
        }
    }

    class MainWindow
    {
        const string Xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
  Title='PC音声レコーダー' Width='500' SizeToContent='Height' ResizeMode='CanMinimize' WindowStartupLocation='CenterScreen'
  Background='#F4F5F7' Foreground='#1C2430' FontFamily='Yu Gothic UI, Segoe UI' FontSize='14' UseLayoutRounding='True'>
  <Window.Resources>" + Theme.Styles + @"  </Window.Resources>
  <StackPanel>
    <Border x:Name='Stage' Background='#1C2430' Padding='20,16,20,18'>
      <StackPanel>
        <TextBlock x:Name='Timer' Text='00:00:00' Foreground='White' FontFamily='Bahnschrift, Consolas' FontSize='46' HorizontalAlignment='Center'/>
        <Border x:Name='WaveHost' Height='84'/>
        <TextBlock x:Name='Status' Foreground='#C3CBD8' HorizontalAlignment='Center' TextAlignment='Center' TextWrapping='Wrap' MinHeight='20'/>
      </StackPanel>
    </Border>
    <StackPanel Margin='20,18,20,20'>
      <Button x:Name='Record' Style='{StaticResource Base}' Background='#C9302C' Foreground='White' FontSize='17' FontWeight='SemiBold' Height='50' Margin='0,0,0,18' Content='録音する'/>
      <Grid x:Name='Options'>
        <Grid.ColumnDefinitions><ColumnDefinition Width='92'/><ColumnDefinition/></Grid.ColumnDefinitions>
        <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
        <TextBlock Text='録る音' Margin='0,6,0,0'/>
        <ComboBox x:Name='Sys' Grid.Column='1' AutomationProperties.Name='録る音'/>
        <TextBlock Text='マイク' Grid.Row='1' Margin='0,6,0,0'/>
        <ComboBox x:Name='Mic' Grid.Row='1' Grid.Column='1' AutomationProperties.Name='マイク'/>
        <TextBlock Text='保存形式' Grid.Row='2' Margin='0,6,0,0'/>
        <ComboBox x:Name='Format' Grid.Row='2' Grid.Column='1' AutomationProperties.Name='保存形式' SelectedIndex='0'>
          <ComboBoxItem Content='MP3（軽い・192kbps）'/><ComboBoxItem Content='WAV（無圧縮・編集向き）'/>
        </ComboBox>
      </Grid>
      <DockPanel Margin='0,8,0,0'>
        <Button x:Name='Folder' DockPanel.Dock='Right' Style='{StaticResource Small}' Content='フォルダー'/>
        <Button x:Name='Edit' DockPanel.Dock='Right' Style='{StaticResource Small}' Content='編集'/>
        <Button x:Name='Play' DockPanel.Dock='Right' Style='{StaticResource Small}' Content='再生' IsEnabled='False'/>
        <TextBlock x:Name='Saved' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' Foreground='#525C6B' Text='まだ録音はありません'/>
      </DockPanel>
      <DockPanel x:Name='UpdateBar' Margin='0,14,0,0' Visibility='Collapsed'>
        <Button x:Name='Restart' DockPanel.Dock='Right' Style='{StaticResource Small}' Content='再起動'/>
        <TextBlock x:Name='UpdateText' VerticalAlignment='Center' TextWrapping='Wrap'/>
      </DockPanel>
    </StackPanel>
  </StackPanel>
</Window>";

        readonly Window win;
        readonly Engine engine = new Engine();
        readonly Waveform wave = new Waveform();
        readonly TextBlock timer, status, saved;
        readonly Button record, play;
        readonly ComboBox sys, mic, format;
        readonly Grid options;
        readonly string folder = Theme.Folder;
        readonly Brush idle = new SolidColorBrush(Color.FromRgb(0x8F, 0xA3, 0xBF)), live = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x61));
        string wavPath, lastFile, notice;
        bool recording, saving, closeAfterSave, restart;
        DateTime lastSound = DateTime.MinValue;
        float barPeak; int tick;

        T Get<T>(string name) where T : class { return (T)win.FindName(name); }

        public MainWindow()
        {
            win = (Window)XamlReader.Parse(Xaml);
            timer = Get<TextBlock>("Timer"); status = Get<TextBlock>("Status"); saved = Get<TextBlock>("Saved");
            record = Get<Button>("Record"); play = Get<Button>("Play");
            sys = Get<ComboBox>("Sys"); mic = Get<ComboBox>("Mic"); format = Get<ComboBox>("Format");
            options = Get<Grid>("Options");
            Get<Border>("WaveHost").Child = wave;
            wave.Bar = idle;

            win.Title += " " + Updater.Current;
            Get<Button>("Restart").Click += delegate { Restart(); };
            win.Loaded += delegate { CheckUpdate(); };
            FillDevices();
            sys.DropDownOpened += delegate { FillDevices(); };
            mic.DropDownOpened += delegate { FillDevices(); };
            sys.SelectionChanged += delegate { var d = sys.SelectedItem as Device; if (d != null) engine.SystemId = d.Id; };
            mic.SelectionChanged += delegate { var d = mic.SelectedItem as Device; if (d != null) engine.MicId = d.Id; };
            record.Click += delegate { if (recording) StopRecording(); else StartRecording(); };
            Get<Button>("Edit").Click += delegate
            {
                string f = lastFile != null && File.Exists(lastFile) ? lastFile : EditorWindow.AskOpen(win);
                if (f != null) new EditorWindow(f).Win.Show();
            };
            play.Click += delegate { Open(lastFile); };
            Get<Button>("Folder").Click += delegate { Try(delegate { Directory.CreateDirectory(folder); }); Open(folder); };
            win.StateChanged += delegate { engine.Active = win.WindowState != WindowState.Minimized; };
            win.Closing += (s, e) =>
            {
                if (!recording && !saving) return;
                e.Cancel = true; closeAfterSave = true;
                if (recording) StopRecording();
            };
            win.Closed += delegate { engine.Dispose(); };

            var t = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            t.Tick += delegate { Refresh(); };
            t.Start();
        }

        static string Exe { get { return typeof(MainWindow).Assembly.Location; } }

        public void Run()
        {
            Updater.CleanUp(Exe);
            new Application().Run(win);
            if (restart) Process.Start(Exe);
        }

        void CheckUpdate()
        {
            Task.Factory.StartNew(() =>
            {
                Version v;
                // Being offline or in a read-only folder must never get in the way of recording
                try { v = Updater.Run(Exe); } catch { return; }
                if (v != null) win.Dispatcher.BeginInvoke(new Action(() => ShowUpdate(v)));
            });
        }

        void ShowUpdate(Version v)
        {
            Get<TextBlock>("UpdateText").Text = "新しいバージョン " + v + " を入れました。次の起動から使えます";
            Get<DockPanel>("UpdateBar").Visibility = Visibility.Visible;
        }

        void Restart()
        {
            if (recording || saving) { notice = "録音を停止してから再起動してください"; return; }
            // Editors first: each may ask about unsaved changes and stay open
            foreach (Window w in Application.Current.Windows) if (w != win) w.Close();
            foreach (Window w in Application.Current.Windows) if (w != win && w.IsVisible) return;
            restart = true;
            win.Close();
        }

        void Try(Action a) { try { a(); } catch (Exception e) { notice = e.Message; } }
        void Open(string path) { Try(delegate { Process.Start(path); }); }

        void FillDevices()
        {
            var sources = AppList.List();
            foreach (var d in Device.List(0)) { d.Name = "出力先: " + d.Name; sources.Add(d); }
            Fill(sys, new Device { Id = "", Name = "PCの音すべて（今の出力先に自動で合わせる）" }, sources);
            Fill(mic, new Device { Id = null, Name = "録音しない" }, Device.List(1));
        }

        static void Fill(ComboBox box, Device first, List<Device> rest)
        {
            var old = box.SelectedItem as Device;
            rest.Insert(0, first);
            int index = old == null ? 0 : Math.Max(0, rest.FindIndex(d => d.Id == old.Id));
            box.ItemsSource = rest;
            box.SelectedIndex = index;
        }

        void StartRecording()
        {
            notice = null;
            try
            {
                Directory.CreateDirectory(folder);
                wavPath = Path.Combine(folder, "録音_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".wav");
                engine.Start(wavPath);
            }
            catch (Exception e) { notice = "録音を始められませんでした: " + e.Message; return; }
            recording = true;
            options.IsEnabled = false;
            record.Content = "停止して保存";
            wave.Bar = live;
        }

        void StopRecording()
        {
            recording = false; saving = true;
            record.IsEnabled = false;
            wave.Bar = idle;
            string wav = wavPath, stopError = engine.WriteError;
            bool mp3 = format.SelectedIndex == 0;
            Task.Factory.StartNew(() =>
            {
                string file = wav, problem = stopError;
                try { engine.Stop(); }
                catch (Exception e) { problem = problem ?? "保存中に問題が起きました: " + e.Message; }
                if (mp3)
                {
                    string target = Path.ChangeExtension(wav, ".mp3");
                    try { Mp3.FromWav(wav, target); file = target; }
                    catch (Exception e)
                    {
                        problem = "MP3にできなかったため、WAVのまま残しました: " + e.Message;
                        try { File.Delete(target); } catch { }
                    }
                    if (file == target) { try { File.Delete(wav); } catch { } }
                }
                win.Dispatcher.BeginInvoke(new Action(() => Finished(file, problem)));
            });
        }

        void Finished(string file, string problem)
        {
            saving = false; lastFile = file; notice = problem;
            saved.Text = Path.GetFileName(file); saved.ToolTip = file;
            play.IsEnabled = true; record.IsEnabled = true; options.IsEnabled = true;
            record.Content = "録音する";
            if (closeAfterSave && problem == null) win.Close();
            closeAfterSave = false;
        }

        void Refresh()
        {
            float p = engine.TakePeak();
            if (p > 0.0005f) lastSound = DateTime.Now;
            barPeak = Math.Max(barPeak, p);
            if (++tick % 2 == 0) { wave.Add(barPeak); barPeak = 0; }

            if (recording)
            {
                timer.Text = engine.Recorded.ToString(@"hh\:mm\:ss");
                if (engine.WriteError != null) StopRecording();
            }
            bool sound = (DateTime.Now - lastSound).TotalSeconds < 1.5;
            status.Text =
                saving ? "保存しています…" :
                engine.AppExited ? "選んだアプリは終了しました" + (recording ? "（録音は続いています）" : "。録る音を選び直してください") :
                engine.DeviceError != null ? "音声デバイスに接続できません。再接続しています…" :
                engine.MicError != null ? "マイクに接続できません。Windowsのマイク設定を確認してください" :
                notice != null ? notice :
                recording ? (sound ? "録音中" : "録音中（今は無音です）") :
                sound ? "音が届いています。録音できます" : "録りたい音を鳴らすと、ここに波形が出ます";
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // PC音声レコーダー.exe --record 出力.mp3|wav 秒数 [プロセスID]
            if (args.Length >= 3 && args[0] == "--record")
            {
                try
                {
                    string output = Path.GetFullPath(args[1]), wav = Path.ChangeExtension(output, ".wav");
                    using (var e = new Engine())
                    {
                        if (args.Length > 3) { e.SystemId = "pid:" + args[3]; Thread.Sleep(600); }
                        e.Start(wav);
                        Thread.Sleep(TimeSpan.FromSeconds(double.Parse(args[2])));
                        e.Stop();
                        if (e.DeviceError != null || e.WriteError != null) return 2;
                    }
                    if (output != wav) Mp3.FromWav(wav, output); // the WAV is kept in this mode
                    return 0;
                }
                catch (Exception e) { File.WriteAllText(args[1] + ".error.txt", e.ToString()); return 1; }
            }
            new MainWindow().Run();
            return 0;
        }
    }
}
