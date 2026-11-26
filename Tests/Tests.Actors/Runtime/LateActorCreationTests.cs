// Copyright (c) 2026 pipflow.com <https://pipflow.com>
//
// This file is part of InterleaveX and is licensed under the GNU General
// Public License v3.0 or later. See LICENSE-GPL for the full text.

using System.Threading;
using Microsoft.Coyote.Runtime;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.Coyote.Actors.Tests
{
    /// <summary>
    /// Tests that an actor created after its iteration has ended is refused like any other late work,
    /// rather than having its operation constructed against a disposed runtime.
    /// </summary>
    public class LateActorCreationTests : BaseActorTest
    {
        public LateActorCreationTests(ITestOutputHelper output)
            : base(output)
        {
        }

        private protected override SchedulingPolicy SchedulingPolicy => SchedulingPolicy.Interleaving;

        private class A : Actor
        {
            internal static int ConstructorCalls;

            public A()
            {
                Interlocked.Increment(ref ConstructorCalls);
            }
        }

        [Theory(Timeout = 10000)]
        [InlineData(false)]
        [InlineData(true)]
        public void TestActorRuntimeExplicitLifetime(bool fuzzing)
        {
            bool reachedStop = false;
            bool continued = false;
            this.Test(runtime =>
            {
                runtime.DisposeAfterIteration();
                reachedStop = true;
                runtime.StopIteration();
                continued = true;
            }, this.GetConfiguration().WithTestingIterations(1).WithSystematicFuzzingEnabled(fuzzing));

            Assert.True(reachedStop);
            Assert.False(continued);
        }

        [Theory(Timeout = 10000)]
        [InlineData(false)]
        [InlineData(true)]
        public void TestDisposingActorRuntimeEndsActiveIteration(bool fuzzing)
        {
            int iterations = 0;
            bool continued = false;
            IActorRuntime previous = null;
            this.Test(runtime =>
            {
                ++iterations;
                previous?.Dispose();
                previous = runtime;
                runtime.Dispose();
                continued = true;
            }, this.GetConfiguration().WithTestingIterations(2).WithSystematicFuzzingEnabled(fuzzing));

            Assert.Equal(2, iterations);
            Assert.False(continued);
        }

        [Theory(Timeout = 10000)]
        [InlineData(false)]
        [InlineData(true)]
        public void TestActorCreatedAfterRuntimeDisposalIsRefused(bool fuzzing)
        {
            A.ConstructorCalls = 0;
            IActorRuntime captured = null;
            this.Test(runtime => captured = runtime,
                this.GetConfiguration().WithTestingIterations(1).WithSystematicFuzzingEnabled(fuzzing));

            // The engine has detached and disposed the runtime of the only iteration. This thread is
            // not controlled by it, like a thread-pool thread that creates an actor late.
            Assert.NotNull(captured);
            Assert.Throws<ThreadInterruptedException>(() => captured.CreateActor(typeof(A)));
            Assert.Equal(0, A.ConstructorCalls);
        }
    }
}
