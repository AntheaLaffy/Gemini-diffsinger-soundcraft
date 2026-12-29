using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace OpenUtau.Cli.Runtime {
    public sealed class SingleThreadDispatcher : IDisposable {
        private sealed class PumpSynchronizationContext : SynchronizationContext {
            private readonly BlockingCollection<Action> queue;

            public PumpSynchronizationContext(BlockingCollection<Action> queue) {
                this.queue = queue;
            }

            public override void Post(SendOrPostCallback d, object? state) {
                try {
                    queue.Add(() => d(state));
                } catch (InvalidOperationException) {
                    // Dispatcher disposed during shutdown.
                }
            }

            public override void Send(SendOrPostCallback d, object? state) {
                using var done = new ManualResetEventSlim(false);
                Exception? captured = null;
                queue.Add(() => {
                    try {
                        d(state);
                    } catch (Exception ex) {
                        captured = ex;
                    } finally {
                        done.Set();
                    }
                });
                done.Wait();
                if (captured != null) {
                    throw new AggregateException(captured);
                }
            }
        }

        private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        private readonly ManualResetEventSlim ready = new ManualResetEventSlim(false);
        private bool disposed;

        public Thread Thread { get; }
        public TaskScheduler Scheduler { get; private set; } = TaskScheduler.Default;

        public SingleThreadDispatcher() {
            Thread = new Thread(RunLoop) {
                Name = "OpenUtau.Cli.Dispatcher",
                IsBackground = true
            };
            Thread.Start();
            ready.Wait();
        }

        private void RunLoop() {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            var syncCtx = new PumpSynchronizationContext(queue);
            SynchronizationContext.SetSynchronizationContext(syncCtx);
            Scheduler = TaskScheduler.FromCurrentSynchronizationContext();
            ready.Set();

            foreach (var action in queue.GetConsumingEnumerable()) {
                try {
                    action();
                } catch (Exception ex) {
                    Serilog.Log.Error(ex, "Unhandled exception on CLI dispatcher thread.");
                }
            }
        }

        public void Post(Action action) {
            if (disposed) return;
            try {
                queue.Add(action);
            } catch (InvalidOperationException) {
            }
        }

        public Task InvokeAsync(Action action) {
            if (Thread.CurrentThread == Thread) {
                action();
                return Task.CompletedTask;
            }
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() => {
                try {
                    action();
                    tcs.TrySetResult(null);
                } catch (Exception ex) {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public Task<T> InvokeAsync<T>(Func<T> func) {
            if (Thread.CurrentThread == Thread) {
                return Task.FromResult(func());
            }
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() => {
                try {
                    tcs.TrySetResult(func());
                } catch (Exception ex) {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        public Task DrainAsync() => InvokeAsync(() => { });

        public void Dispose() {
            if (disposed) return;
            disposed = true;
            queue.CompleteAdding();
            if (Thread.CurrentThread != Thread && Thread.IsAlive) {
                Thread.Join(TimeSpan.FromSeconds(2));
            }
            ready.Dispose();
            queue.Dispose();
        }
    }
}
