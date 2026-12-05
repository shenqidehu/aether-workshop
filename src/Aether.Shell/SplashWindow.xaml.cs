using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Aether.Shell
{
    /// <summary>
    /// 开屏窗口。无边框居中，展示 splash.png，入场淡入 + 0.96→1 缩放（180 ms）。
    /// 任意鼠标按下 / 按键 → 立即跳过（入场动画停止并隐藏窗口）。
    /// 动画固定最轻一档（只有淡入 + 缩放，不引用 Effects.*），因为它在 Host 之前创建，
    /// 此时还不知道 QualityTier。
    /// </summary>
    public partial class SplashWindow : Window
    {
        /// <summary>入场动画时长（毫秒），与 XAML 中 SplashIn 一致，≤ 200 ms。</summary>
        private const int EntryDurationMs = 180;

        /// <summary>
        /// 开屏最短可见时长（毫秒）。硬上限是 800，这里取 600 留余量。
        ///
        /// 为什么需要「最短」而不是「固定」：入场动画只占 180 ms，而 AppHost.Create()
        /// 实测只要 165 ms —— 加起来 345 ms，开屏一闪而过，用户根本来不及看清画面。
        /// 所以初始化完成后要补等到这个时长；反过来若初始化本身就很慢，则直接放行，不再额外等。
        /// </summary>
        private const int MinVisibleMs = 600;

        private readonly System.Diagnostics.Stopwatch _visibleWatch =
            System.Diagnostics.Stopwatch.StartNew();

        private DispatcherTimer _entryTimer;
        private DispatcherFrame _frame;

        public SplashWindow()
        {
            InitializeComponent();

            PreviewMouseDown += OnSkipInput;
            PreviewMouseUp += OnSkipInput;
            PreviewKeyDown += OnSkipInput;
            PreviewTouchDown += OnSkipInput;
            PreviewStylusDown += OnSkipInput;
        }

        /// <summary>是否已被用户跳过。</summary>
        public bool Skipped { get; private set; }

        /// <summary>
        /// 显示开屏并等入场动画播完（或被用户跳过）。
        /// 用嵌套消息泵（DispatcherFrame）而非 Thread.Sleep：动画能真的跑起来，
        /// 输入事件也能被处理，跳过才有效。
        /// 返回后初始化期间画面静止，没有运行中的 Storyboard。
        /// </summary>
        public void ShowAndWaitEntry()
        {
            Show();

            _frame = new DispatcherFrame();
            _entryTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(EntryDurationMs)
            };

            _entryTimer.Tick += (s, e) => EndEntryWait();
            Closed += (s, e) => EndEntryWait();

            _entryTimer.Start();
            Dispatcher.PushFrame(_frame);
        }

        private void EndEntryWait()
        {
            if (_entryTimer != null) _entryTimer.Stop();
            if (_frame != null) _frame.Continue = false;
        }

        /// <summary>
        /// 补足最短可见时长。必须在初始化完成之后、主窗口 Show 之前调用。
        ///
        /// 用 DispatcherFrame + DispatcherTimer 而不是 Thread.Sleep：
        /// Sleep 会卡死 UI 线程，窗口变成「未响应」白屏；PushFrame 让画面保持绘制，
        /// 用户看到的是一张静止的开屏图（静止态无运行中 Storyboard，符合性能硬约束）。
        ///
        /// 用户已跳过时直接返回 —— 跳过就该立刻进主窗口，不许再拦 600 ms。
        /// </summary>
        public void HoldUntilMinVisible()
        {
            if (Skipped) return;

            var remain = MinVisibleMs - (int)_visibleWatch.ElapsedMilliseconds;
            if (remain <= 0) return;

            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(remain)
            };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private void OnSkipInput(object sender, InputEventArgs e)
        {
            Skipped = true;
            EndEntryWait();
            Hide();
        }
    }
}
