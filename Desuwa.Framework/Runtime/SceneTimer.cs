using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Microsoft.Win32.SafeHandles;

namespace Desuwa.Framework.Runtime;

// One lazy, replaceable alarm per session. No media work or scene state crosses
// the UI thread boundary, and no process-wide timer resolution change is needed.
internal abstract class SceneTimer : IDisposable {
    internal abstract bool IsPrecise { get; }
    internal abstract void Arm(TimeSpan delay);
    internal abstract void Stop();
    public abstract void Dispose();

    internal static SceneTimer Create(Action wake) => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)
        ? new WindowsTimer(wake) : new DispatcherAlarm(wake);

    sealed class DispatcherAlarm : SceneTimer {
        readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
        internal override bool IsPrecise => false;

        internal DispatcherAlarm(Action wake) {
            _timer.Tick += (_, _) => {
                Stop();
                wake();
            };
        }

        internal override void Arm(TimeSpan delay) {
            _timer.Interval = TimeSpan.FromMilliseconds(Math.Min(int.MaxValue, Math.Ceiling(delay.TotalMilliseconds)));
            _timer.Start();
        }

        internal override void Stop() => _timer.Stop();
        public override void Dispose() => Stop();
    }

    sealed class WindowsTimer : SceneTimer {
        const uint HighResolution = 0x2;
        const uint Synchronize = 0x100000;
        const uint TimerModifyState = 0x2;
        readonly WaitHandle _timer;
        readonly RegisteredWaitHandle _wait;
        internal override bool IsPrecise => true;

        sealed class TimerHandle : WaitHandle {
            internal TimerHandle() {
                SafeWaitHandle = CreateWaitableTimerExW(0, 0, HighResolution, Synchronize | TimerModifyState);
                if (SafeWaitHandle.IsInvalid)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        internal WindowsTimer(Action wake) {
            _timer = new TimerHandle();
            _wait = ThreadPool.UnsafeRegisterWaitForSingleObject(_timer,
                static (state, _) => Dispatcher.UIThread.Post((Action)state!, DispatcherPriority.Render),
                wake, Timeout.Infinite, executeOnlyOnce: false);
        }

        internal override void Arm(TimeSpan delay) {
            // A negative value specifies a relative time in 100 ns units.
            long relative = -delay.Ticks;
            if (!SetWaitableTimer(_timer.SafeWaitHandle, in relative, 0, 0, 0, false))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        internal override void Stop() => CancelWaitableTimer(_timer.SafeWaitHandle);

        public override void Dispose() {
            _wait.Unregister(null);
            _timer.Dispose();
        }

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, nint callback, nint state, bool resume);
        [DllImport("kernel32.dll")]
        static extern bool CancelWaitableTimer(SafeWaitHandle timer);
    }
}
