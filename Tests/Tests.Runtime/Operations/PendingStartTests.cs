// Copyright (c) 2026 pipflow.com <https://pipflow.com>
//
// This file is part of InterleaveX and is licensed under the GNU General
// Public License v3.0 or later. See LICENSE-GPL for the full text.

using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Coyote.Logging;
using Microsoft.Coyote.Specifications;
using Microsoft.Coyote.SystematicTesting;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.Coyote.Runtime.Tests
{
    /// <summary>
    /// Tests that a thread waiting for a newly created operation to start is released when the runtime
    /// detaches before that operation ever reports its start.
    /// </summary>
    /// <remarks>
    /// After creating an operation, the creating thread waits in the scheduling point that follows until
    /// the new operation reports that it started. Only the new operation itself reports that. If the
    /// runtime detaches first, it interrupts the new operation's thread, which then never reports its
    /// start. A controlled creator is interrupted too and unwinds, but a creator the runtime does not
    /// control, such as a thread-pool thread posting an await continuation, waited for good.
    /// </remarks>
    public class PendingStartTests : BaseRuntimeTest
    {
        public PendingStartTests(ITestOutputHelper output)
            : base(output)
        {
        }

        [Fact(Timeout = 10000)]
        public async Task TestUncontrolledCreatorIsReleasedWhenTheRuntimeDetachesBeforeTheOperationStarts()
        {
            using var workerHeld = new ManualResetEventSlim(false);
            using var neverReleased = new ManualResetEventSlim(false);
            var posterParked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var posterDone = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread poster = null;
            var workerInterrupted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            TestReport report = this.RunSystematicTest(() =>
            {
                CoyoteRuntime runtime = CoyoteRuntime.Current;
                ulong rootId = runtime.GetExecutingOperation().Id;
                SynchronizationContext context = runtime.GetAntiInlineSyncContext();

                // The runtime announces, while it still holds its lock, that the creating thread is about
                // to wait for the new operation to start. Once that line has been written, the creator
                // waits as soon as the lock is free.
                var signal = new ParkedLineWriter(() => poster, posterParked);
                runtime.LogWriter.SetLogger(new TextWriterLogger(signal, VerbosityLevel.Debug));

                // Hold the new operation after it was dispatched and before it reports its start. The
                // runtime interrupts this wait when it detaches, exactly as it interrupts a thread that is
                // blocked on its lock at that point.
                runtime.OperationStartingCallback = op =>
                {
                    if (op.Id != rootId)
                    {
                        workerHeld.Set();
                        try
                        {
                            neverReleased.Wait();
                        }
                        catch (ThreadInterruptedException)
                        {
                            workerInterrupted.TrySetResult(true);
                            throw;
                        }
                    }
                };

                // This test assembly is not rewritten, so this is a thread the runtime does not control.
                poster = new Thread(() =>
                {
                    try
                    {
                        context.Post(_ => { }, null);
                        posterDone.TrySetResult(null);
                    }
                    catch (Exception ex)
                    {
                        posterDone.TrySetResult(ex);
                    }
                });

                poster.IsBackground = true;
                poster.Start();

                Specification.Assert(workerHeld.Wait(TimeSpan.FromSeconds(5)), "The new operation never started.");
                Specification.Assert(posterParked.Task.Wait(TimeSpan.FromSeconds(5)), "The creator never waited.");

                // Detach while the creator waits and the new operation has not reported its start.
                Specification.Assert(false, "Detach on purpose.");
            },
            configuration: this.GetConfiguration().WithTestingIterations(1).WithTestIterationsRunToCompletion());

            Assert.Equal(1, report.NumOfFoundBugs);
            Assert.Contains(report.BugReports, bug => bug.Contains("Detach on purpose."));

            // The engine does not join the interrupted worker, so wait for it rather than read a flag it may not have
            // written yet. Bounded by the timeout of this test.
            Assert.True(await workerInterrupted.Task, "The new operation was expected to be interrupted before it started.");

            // Bounded by the timeout of this test: the creator must not wait for a start that never comes.
            Exception escaped = await posterDone.Task;
            Assert.Null(escaped);
        }

        /// <summary>
        /// Completes a task once the runtime logs that the specified thread is about to wait for an
        /// operation to start.
        /// </summary>
        private sealed class ParkedLineWriter : TextWriter
        {
            private readonly Func<Thread> GetThread;
            private readonly TaskCompletionSource<bool> Parked;
            private readonly StringBuilder Line = new StringBuilder();

            internal ParkedLineWriter(Func<Thread> getThread, TaskCompletionSource<bool> parked)
            {
                this.GetThread = getThread;
                this.Parked = parked;
            }

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                lock (this.Line)
                {
                    if (value is '\n')
                    {
                        this.Check(this.Line.ToString());
                        this.Line.Clear();
                    }
                    else
                    {
                        this.Line.Append(value);
                    }
                }
            }

            public override void Write(string value)
            {
                if (value != null)
                {
                    foreach (char c in value)
                    {
                        this.Write(c);
                    }
                }
            }

            private void Check(string line)
            {
                Thread thread = this.GetThread();
                if (thread != null && line.Contains($"Sleeping thread '{thread.ManagedThreadId}' until operation"))
                {
                    this.Parked.TrySetResult(true);
                }
            }
        }
    }
}
