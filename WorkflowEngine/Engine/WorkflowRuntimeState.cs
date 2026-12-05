using System;
using System.Threading;

namespace XY_Deepening_Toolbox.WorkflowEngine.Engine
{
    /// <summary>
    /// 工作流全局运行时互斥锁（防止回放/批处理期间触发旧监听器的输入法切换、工时误记或事件重入死循环）
    /// </summary>
    public static class WorkflowRuntimeState
    {
        private static int _replayDepth = 0;

        /// <summary>
        /// 当前是否处于工作流回放或后台批处理状态
        /// </summary>
        public static bool IsReplaying
        {
            get { return Thread.VolatileRead(ref _replayDepth) > 0; }
        }

        /// <summary>
        /// 进入受保护的回放作用域，配合 using (...) try-finally 绝对保证异常时自动复位
        /// </summary>
        public static IDisposable EnterReplayScope()
        {
            Interlocked.Increment(ref _replayDepth);
            return new ReplayScope();
        }

        private sealed class ReplayScope : IDisposable
        {
            private int _disposed = 0;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    int val = Interlocked.Decrement(ref _replayDepth);
                    if (val < 0)
                    {
                        Interlocked.Exchange(ref _replayDepth, 0);
                    }
                }
            }
        }
    }
}
