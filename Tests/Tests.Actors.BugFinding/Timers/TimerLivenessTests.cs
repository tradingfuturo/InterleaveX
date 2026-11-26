// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using Microsoft.Coyote.Actors.Timers;
using Microsoft.Coyote.Logging;
using Microsoft.Coyote.Runtime;
using Microsoft.Coyote.Specifications;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.Coyote.Actors.BugFinding.Tests
{
    public class TimerLivenessTests : BaseActorBugFindingTest
    {
        public TimerLivenessTests(ITestOutputHelper output)
            : base(output)
        {
        }

        private class Client : StateMachine
        {
            [Start]
            [OnEntry(nameof(Initialize))]
            [OnEventDoAction(typeof(TimerElapsedEvent), nameof(HandleTimeout))]
            private class Init : State
            {
            }

            private void Initialize()
            {
                this.StartTimer(TimeSpan.FromMilliseconds(10));
            }

            private void HandleTimeout()
            {
                this.Monitor<LivenessMonitor>(new LivenessMonitor.TimeoutReceivedEvent());
            }
        }

        private class LivenessMonitor : Monitor
        {
            internal class TimeoutReceivedEvent : Event
            {
            }

            [Start]
            [Hot]
            [OnEventGotoState(typeof(TimeoutReceivedEvent), typeof(TimeoutReceived))]
            private class NoTimeoutReceived : State
            {
            }

            [Cold]
            private class TimeoutReceived : State
            {
            }
        }

        private sealed class TimerChoiceLog : RuntimeLogTextFormatter
        {
            internal int Choices;

            public override void OnRandom(int result, string callerName, string callerType)
            {
                if (callerType == typeof(Timers.Mocks.MockStateMachineTimer).FullName)
                {
                    this.Choices++;
                }
            }
        }

        [Theory(Timeout = 10000)]
        [InlineData(false)]
        [InlineData(true)]
        public void TestLargestTimerBoundReachesSchedulingDecision(bool useQLearning)
        {
            var log = new TimerChoiceLog();
            var configuration = this.GetConfiguration().WithTimeoutDelay(uint.MaxValue)
                .WithTestingIterations(1).WithMaxSchedulingSteps(80).WithLivenessTemperatureThreshold(0);
            this.Test(r =>
            {
                r.RegisterLog(log);
                r.RegisterMonitor<LivenessMonitor>();
                r.CreateActor(typeof(Client));
            }, useQLearning ? configuration.WithQLearningStrategy() : configuration.WithDFSStrategy());

            Assert.True(log.Choices > 0);
        }

        [Fact(Timeout = 5000)]
        public void TestTimerLiveness()
        {
            this.Test(r =>
            {
                r.RegisterMonitor<LivenessMonitor>();
                r.CreateActor(typeof(Client));
            },
            // Info rather than the default Debug: a passing run logs every one of its 1000 iterations into a single test
            // output, the shape that made the test platform abort a run on an oversized message.
            configuration: this.GetConfiguration().WithVerbosityEnabled(VerbosityLevel.Info).WithMaxSchedulingSteps(300).
                WithTestingIterations(1000).WithLivenessTemperatureThreshold(150).WithTimeoutDelay(1));
        }
    }
}
