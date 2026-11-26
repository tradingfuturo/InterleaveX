// Copyright (c) 2026 pipflow.com <https://pipflow.com>
//
// This file is part of InterleaveX and is licensed under the GNU General
// Public License v3.0 or later. See LICENSE-GPL for the full text.

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Coyote.Logging;
using Microsoft.Coyote.Specifications;
using Microsoft.Coyote.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.Coyote.Runtime.Tests
{
    /// <summary>
    /// Tests that work arriving after an iteration has ended, typically from a thread the runtime does
    /// not control, is refused instead of being admitted into a runtime that has detached or been disposed.
    /// </summary>
    /// <remarks>
    /// A continuation posted through <see cref="ControlledSynchronizationContext"/> by an uncontrolled
    /// thread reads the runtime and then admits the continuation. The testing engine can detach and
    /// dispose the runtime in between, clearing its operation map. Admitting the continuation then
    /// dereferenced the missing root operation, and the resulting exception escaped the post onto the
    /// thread pool, where it terminated the test host.
    /// </remarks>
    public class LateAdmissionTests : BaseRuntimeTest
    {
        public LateAdmissionTests(ITestOutputHelper output)
            : base(output)
        {
        }

        [Theory(Timeout = 10000)]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TestDisposingActiveRuntimeEndsIterationAndPreservesReport(bool useThreadPool)
        {
            int iterations = 0;
            ICoyoteRuntime first = null;
            var report = await Task.Run(() => this.RunSystematicTest(() =>
            {
                if (++iterations is 1)
                {
                    first = RuntimeProvider.Current;
                    first.Dispose();
                }
                else
                {
                    // A stale reference cannot tear down the next iteration or decrement its counters.
                    first.Dispose();
                    Specification.Assert(CoyoteRuntime.IsExecutionControlled, "The second iteration lost control.");
                }
            },
            this.GetConfiguration().WithTestingIterations(2).WithControlledThreadPoolingEnabled(useThreadPool)));

            Assert.Equal(2, iterations);
            Assert.Equal(2, report.TotalControlledOperations);
            Assert.Empty(report.InternalErrors);
        }

        [Theory(Timeout = 10000)]
        [InlineData(false)]
        [InlineData(true)]
        public void TestDisposingRuntimeWhileUnwindingPreservesException(bool asynchronous)
        {
            var expected = new InvalidOperationException("Failure inside the runtime scope.");
            var configuration = this.GetConfiguration().WithTestingIterations(1).WithTestIterationsRunToCompletion();
            void Fail()
            {
                using (RuntimeProvider.Current)
                {
                    throw expected;
                }
            }

            var report = asynchronous ? this.RunSystematicTest(async () =>
            {
                await Task.Yield();
                Fail();
            }, configuration) : this.RunSystematicTest(Fail, configuration);

            Assert.Equal(1, report.NumOfFoundBugs);
            Assert.Same(expected, report.ThrownException);
            Assert.Empty(report.InternalErrors);
        }

        [Fact]
        public void TestExplicitLifetimeOutsideTesting()
        {
            var standalone = RuntimeProvider.CreateWithConfiguration(this.GetConfiguration(), null, null, null);
            ICoyoteRuntime runtime = standalone;
            try
            {
                runtime.StopIteration();
                Assert.False(standalone.IsRunning);
                Assert.Equal(ExecutionStatus.Running, standalone.ExecutionStatus);
            }
            finally
            {
                runtime.DisposeAfterIteration();
            }

            Assert.Equal(ExecutionStatus.Disposed, standalone.ExecutionStatus);
        }

        [Fact(Timeout = 10000)]
        public void TestCleanupAfterAwaitInFinallyPreservesException()
        {
            var expected = new InvalidOperationException("Failure before asynchronous cleanup.");
            var report = this.RunSystematicTest(async () =>
            {
                try
                {
                    throw expected;
                }
                finally
                {
                    await Task.Yield();
                    RuntimeProvider.Current.DisposeAfterIteration();
                }
            }, this.GetConfiguration().WithTestingIterations(1).WithTestIterationsRunToCompletion());

            Assert.Equal(1, report.NumOfFoundBugs);
            Assert.Same(expected, report.ThrownException);
        }

        [Fact(Timeout = 10000)]
        public void TestStopIterationInCatchInterruptsCaller()
        {
            bool continued = false;
            ICoyoteRuntime runtime = null;
            var report = this.RunSystematicTest(() =>
            {
                runtime = RuntimeProvider.Current;
                try
                {
                    throw new InvalidOperationException("Handled.");
                }
                catch (InvalidOperationException)
                {
                    runtime.StopIteration();
                }

                continued = true;
            }, this.GetConfiguration().WithTestingIterations(1));

            Assert.False(continued);
            Assert.Equal(ExecutionStatus.Stopped, ((CoyoteRuntime)runtime).ExecutionStatus);
            Assert.Equal(0, report.NumOfFoundBugs);
        }

        [Fact(Timeout = 10000)]
        public void TestDisposalAfterHandledExceptionEndsIteration()
        {
            CoyoteRuntime runtime = null;
            bool handled = false;
            this.RunSystematicTest(() =>
            {
                runtime = CoyoteRuntime.Current;
                try
                {
                    using (runtime)
                    {
                        throw new InvalidOperationException("Handled by the test.");
                    }
                }
                catch (InvalidOperationException)
                {
                    handled = true;
                }
            }, this.GetConfiguration().WithTestingIterations(1));

            Assert.True(handled);
            Assert.Equal(ExecutionStatus.Disposed, runtime.ExecutionStatus);
        }

        [Fact(Timeout = 10000)]
        public void TestDisposalFromFailureCallbackPreservesBugReport()
        {
            var report = this.RunSystematicTest(() =>
            {
                var runtime = RuntimeProvider.Current;
                runtime.OnFailure += _ => runtime.Dispose();
                Specification.Assert(false, "Failure observed by the callback.");
            }, this.GetConfiguration().WithTestingIterations(1).WithTestIterationsRunToCompletion());

            Assert.Equal(1, report.NumOfFoundBugs);
            Assert.Contains("Failure observed by the callback.", Assert.Single(report.BugReports));
        }

        [Fact(Timeout = 10000)]
        public void TestRejectedOperationStartPreservesCallerContext()
        {
            using var detached = new ManualResetEventSlim(false);
            Thread caller = null;
            Exception failure = null;
            var original = new SynchronizationContext();
            SynchronizationContext afterStart = null;
            ControlledOperation operationAfterStart = null;
            this.RunSystematicTest(() =>
            {
                ulong id = Operation.CreateNext().Value;
                Operation.Start(id);
                caller = new Thread(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(original);
                    if (detached.Wait(TimeSpan.FromSeconds(5)))
                    {
                        failure = Record.Exception(() => Operation.OnStarted(id));
                        afterStart = SynchronizationContext.Current;
                        operationAfterStart = CoyoteRuntime.GetExecutingOperationUnsynchronized();
                    }
                });
                caller.IsBackground = true;
                caller.Start();
            }, this.GetConfiguration().WithTestingIterations(1), endIterationCallBack: _ =>
            {
                // The iteration has detached, but the engine still retains the registered operation.
                detached.Set();
                Assert.True(caller.Join(TimeSpan.FromSeconds(5)));
            });

            Assert.IsType<ThreadInterruptedException>(failure);
            Assert.Same(original, afterStart);
            Assert.Null(operationAfterStart);
        }

        [Fact(Timeout = 10000)]
        public void TestCapturedSchedulerRejectsTaskAfterDisposal()
        {
            TaskScheduler scheduler = null;
            this.RunSystematicTest(() =>
            {
                scheduler = Rewriting.Types.Threading.Tasks.TaskFactory.get_Scheduler(Task.Factory);
            },
            this.GetConfiguration().WithTestingIterations(1));

            bool hasRun = false;
            var ex = Assert.Throws<TaskSchedulerException>(() =>
            {
                _ = Task.Factory.StartNew(() => hasRun = true, CancellationToken.None, TaskCreationOptions.None, scheduler);
            });
            Assert.IsType<ThreadInterruptedException>(ex.InnerException);

            var inlineTask = new Task(() => hasRun = true);
            ex = Assert.Throws<TaskSchedulerException>(() => inlineTask.RunSynchronously(scheduler));
            Assert.IsType<ThreadInterruptedException>(ex.InnerException);
            Assert.False(hasRun);
        }

        [Fact(Timeout = 10000)]
        public async Task TestCapturedSchedulerRejectsTaskWhenShutdownWinsDispatch()
        {
            using var reserved = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            Task<Exception> submission = null;
            bool hasRun = false;
            try
            {
                this.RunSystematicTest(() =>
                {
                    var scheduler = Rewriting.Types.Threading.Tasks.TaskFactory.get_Scheduler(Task.Factory);
                    // The root is already running. Its only child reservation belongs to the submission below.
                    ControlledThreadPool.ReservationFaultInjector = _ =>
                    {
                        reserved.Set();
                        release.Wait();
                    };

                    submission = Task.Run(() => Record.Exception(() =>
                    {
                        _ = Task.Factory.StartNew(() => hasRun = true, CancellationToken.None, TaskCreationOptions.None, scheduler);
                    }));
                    Specification.Assert(reserved.Wait(TimeSpan.FromSeconds(5)), "The worker was never reserved.");
                },
                this.GetConfiguration().WithTestingIterations(1).WithControlledThreadPoolingEnabled());
            }
            finally
            {
                ControlledThreadPool.ReservationFaultInjector = null;
                release.Set();
            }

            var ex = Assert.IsType<TaskSchedulerException>(await submission);
            Assert.IsType<ThreadInterruptedException>(ex.InnerException);
            Assert.False(hasRun);
        }

        /// <summary>
        /// Holds a post made by an uncontrolled thread just before its continuation is admitted, lets
        /// the iteration end and the engine dispose the runtime, then releases it.
        /// </summary>
        [Fact(Timeout = 10000)]
        public void TestPostFromUncontrolledThreadAfterRuntimeDisposalIsDropped()
        {
            using var reached = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            CoyoteRuntime captured = null;
            Thread poster = null;
            Exception escaped = null;
            bool isHeld = false;
            bool hasContinuationRun = false;

            try
            {
                this.RunSystematicTest(() =>
                {
                    CoyoteRuntime runtime = CoyoteRuntime.Current;
                    captured = runtime;
                    SynchronizationContext context = runtime.GetAntiInlineSyncContext();

                    // Only the post made by the uncontrolled thread below is held.
                    runtime.ContinuationAdmissionCallback = () =>
                    {
                        if (Thread.CurrentThread == poster)
                        {
                            isHeld = true;
                            reached.Set();
                            release.Wait(TimeSpan.FromSeconds(10));
                        }
                    };

                    // This test assembly is not rewritten, so this is a thread the runtime does not
                    // control, exactly like the thread-pool thread that completes an awaited task.
                    poster = new Thread(() =>
                    {
                        try
                        {
                            context.Post(_ => hasContinuationRun = true, null);
                        }
                        catch (Exception ex)
                        {
                            escaped = ex;
                        }
                        finally
                        {
                            // Never leave the body waiting if the post returns without being held.
                            reached.Set();
                        }
                    });

                    poster.IsBackground = true;
                    poster.Start();

                    // Return only once the post has read this runtime and is about to admit its
                    // continuation, so the iteration ends while the post is in flight.
                    Specification.Assert(reached.Wait(TimeSpan.FromSeconds(5)), "The post never reached admission.");
                    Specification.Assert(isHeld, "The post returned without reaching admission.");
                },
                configuration: this.GetConfiguration().WithTestingIterations(1));

                // The engine has detached and disposed the runtime while the post is still held: the
                // root operation that admitting it needs is gone.
                Assert.NotNull(captured);
                Assert.False(poster.Join(0), "The post was expected to still be held.");
                Assert.True(captured.HasExecutionEnded);
                Assert.Null(captured.GetOperationWithId(0));
            }
            finally
            {
                release.Set();
            }

            Assert.True(poster.Join(TimeSpan.FromSeconds(5)), "The held post did not return.");
            Assert.Null(escaped);
            Assert.False(hasContinuationRun, "A continuation posted after the iteration ended must not run.");
        }

        /// <summary>
        /// Every way of admitting new work refuses it, with the same signal, once the engine has disposed
        /// the runtime of the iteration.
        /// </summary>
        [Fact(Timeout = 10000)]
        public void TestNoWorkIsAdmittedAfterRuntimeDisposal()
        {
            CoyoteRuntime captured = null;
            ControlledOperation completed = null;
            this.RunSystematicTest(() =>
            {
                captured = CoyoteRuntime.Current;
                completed = captured.GetExecutingOperation();
            },
            configuration: this.GetConfiguration().WithTestingIterations(1));

            Assert.NotNull(captured);
            Assert.True(captured.HasExecutionEnded);
            Assert.Null(captured.GetOperationWithId(0));
            AssertNoWorkIsAdmitted(captured);

            // A task that carries an existing operation must be refused before that operation is reset,
            // which would make it schedulable again in the stopped runtime. This is the root operation
            // of the iteration, which had completed.
            Assert.NotNull(completed);
            Assert.Equal(OperationStatus.Completed, completed.Status);
            Assert.Throws<ThreadInterruptedException>(() => captured.Schedule(new Task(_ => { }, completed)));
            Assert.Equal(OperationStatus.Completed, completed.Status);
        }

        /// <summary>
        /// A runtime disposed before its execution ever detached counts as ended, so the same refusal
        /// applies to it.
        /// </summary>
        /// <remarks>
        /// The testing engine disposes the runtime of an iteration in a finally block, so it can dispose a
        /// runtime whose test failed to start, and that therefore never detached.
        /// </remarks>
        [Fact(Timeout = 10000)]
        public void TestNoWorkIsAdmittedAfterDisposalWithoutDetaching()
        {
            Configuration configuration = this.GetConfiguration();
            var scheduler = OperationScheduler.Setup(configuration, ExecutionTrace.Create());
            using var logWriter = new LogWriter(configuration);
            CoyoteRuntime runtime = CoyoteRuntime.Create(configuration, scheduler, logWriter, new LogManager(),
                NullRuntimeExtension.Instance);
            Assert.False(runtime.HasExecutionEnded);

            runtime.Dispose();

            Assert.True(runtime.HasExecutionEnded);
            AssertNoWorkIsAdmitted(runtime);
        }

        private static void AssertNoWorkIsAdmitted(CoyoteRuntime runtime)
        {
            bool hasRun = false;
            Assert.Throws<ThreadInterruptedException>(() => runtime.Schedule(() => hasRun = true));
            Assert.Throws<ThreadInterruptedException>(() => runtime.Schedule(new Task(() => hasRun = true)));
            Assert.Throws<ThreadInterruptedException>(() => runtime.CreateControlledOperation());
            Assert.Throws<ThreadInterruptedException>(() => runtime.CreateUserDefinedOperation(new OperationBuilder()));
            Assert.False(hasRun, "Work admitted after the iteration ended must not run.");
        }

        private sealed class OperationBuilder : IOperationBuilder
        {
            public string Name => "late";

            public Guid? GroupId => null;

            public Func<int> HashedStateCallback => null;
        }
    }
}
