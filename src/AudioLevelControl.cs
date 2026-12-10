using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BluetoothAudioReceiver
{
    // Bars show recent measured amplitudes, not separate frequency bands.
    internal sealed class AudioLevelControl : Control
    {
        private readonly Timer timer = new Timer { Interval = 60 };
        private readonly float[] levels = new float[32];
        private string phoneName;
        private string caption = "连接手机后显示音量";
        private bool sampling;
        private int generation;
        private float displayed;
        private DateTime lastSignal = DateTime.MinValue;

        internal AudioLevelControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            AccessibleName = "蓝牙音频实时音量";
            timer.Tick += async delegate { await SampleAsync(); };
        }

        internal void SetSource(string name)
        {
            if (phoneName == name) return;
            phoneName = name;
            ResetLevels();
            UpdateTimer();
        }

        private void ResetLevels()
        {
            generation++;
            Array.Clear(levels, 0, levels.Length);
            displayed = 0;
            lastSignal = DateTime.MinValue;
            caption = string.IsNullOrEmpty(phoneName) ? "连接手机后显示音量" : "等待声音";
            AccessibleDescription = caption;
            Invalidate();
        }

        private void UpdateTimer()
        {
            timer.Enabled = Visible && !string.IsNullOrEmpty(phoneName) && !IsDisposed;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            ResetLevels();
            UpdateTimer();
        }

        private async Task SampleAsync()
        {
            if (sampling || string.IsNullOrEmpty(phoneName)) return;
            sampling = true;
            int version = generation;
            string source = phoneName;
            try
            {
                // Device/session enumeration stays off the UI thread; never queue overlapping reads.
                var sample = await Task.Run(delegate { return AudioDiagnostics.ReadPhoneAudio(source); });
                if (IsDisposed || version != generation || !Visible) return;
                float peak = Math.Max(0, Math.Min(1, sample.Peak));
                if (peak > 0.00001f) lastSignal = DateTime.UtcNow;
                float target = peak > 0.00001f ? (float)Math.Sqrt(peak) : 0;
                displayed = target >= displayed ? target : Math.Max(target, displayed * 0.76f - 0.006f);
                Array.Copy(levels, 1, levels, 0, levels.Length - 1);
                levels[levels.Length - 1] = displayed;
                caption = !sample.Eligible ? "暂未检测到可用音频电平" :
                    (DateTime.UtcNow - lastSignal).TotalMilliseconds < 600 ? "正在播放声音" : "等待声音";
                AccessibleDescription = caption;
                Invalidate();
            }
            finally { sampling = false; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var textBrush = new SolidBrush(Color.FromArgb(96, 110, 132)))
                g.DrawString(caption, Font, textBrush, new PointF(10, 5));
            int chartTop = Math.Max(28, Font.Height + 12);
            float chartHeight = Height - chartTop - 8;
            if (chartHeight < 2 || Width < 32) return;
            float step = (Width - 20f) / levels.Length;
            float barWidth = Math.Max(1, step - 3);
            using (var fill = new LinearGradientBrush(new Point(0, chartTop), new Point(0, Height),
                Color.FromArgb(40, 186, 156), Color.FromArgb(41, 100, 217)))
            using (var idle = new SolidBrush(Color.FromArgb(223, 231, 243)))
            {
                for (int i = 0; i < levels.Length; i++)
                {
                    float height = Math.Max(2, levels[i] * chartHeight);
                    g.FillRectangle(levels[i] > 0.001f ? (Brush)fill : idle,
                        10 + i * step, Height - 8 - height, barWidth, height);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                generation++;
                timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
