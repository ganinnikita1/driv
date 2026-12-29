using System;
using System.Threading;
using System.Threading.Tasks;

namespace DriverScope
{
    // A COM query may finish after the UI timeout. Do not apply a late result
    // or start another native operation until the previous call has returned.
    internal sealed class ScanQuery<T>
    {
        readonly object gate=new object();
        Task<T> running;
        internal async Task<T> Run(Func<T> query, TimeSpan timeout, string name,
            CancellationToken cancel=default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            Task<T> work;
            lock (gate)
            {
                if (running!=null && !running.IsCompleted)
                    throw new InvalidOperationException(name+" ещё не завершён. Повторите проверку позже.");
                work=running=Task.Run(query,cancel);
            }
            ObserveCompletion(work);
            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                var delay=Task.Delay(timeout,limit.Token);
                var finished=await Task.WhenAny(work,delay).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                if (finished!=work)
                    throw new TimeoutException(name+" не завершён за отведённое время. Повторите проверку позже.");
                limit.Cancel();
                return await work;
            }
        }

        void ObserveCompletion(Task<T> work)
        {
            // Hold the gate through a timeout, but release a discarded result as soon
            // as its worker finishes. A newer query may already have taken its place.
            work.ContinueWith(t=>{
                if (t.IsFaulted) { var ignored=t.Exception; }
                lock (gate) if (running==t) running=null;
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
    }
}
