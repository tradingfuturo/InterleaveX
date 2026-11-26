// Copyright (c) 2026 pipflow.com <https://pipflow.com>
//
// This file is part of InterleaveX and is licensed under the GNU General
// Public License v3.0 or later. See LICENSE-GPL for the full text.

#if NET
using System.Collections.Generic;
using System.Threading;
using Microsoft.Coyote.Rewriting.Types.Net.Http;
using Microsoft.Coyote.Rewriting.Types.Web;
using Microsoft.Coyote.Web;
using Microsoft.Extensions.Primitives;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.Coyote.Runtime.Tests
{
    public class HttpOperationAdmissionTests : BaseRuntimeTest
    {
        public HttpOperationAdmissionTests(ITestOutputHelper output)
            : base(output)
        {
        }

        [Fact(Timeout = 10000)]
        public void TestHttpAdmissionRacingRuntimeCleanup()
        {
            var headers = new Dictionary<string, StringValues>();
            CoyoteRuntime captured = null;
            this.RunSystematicTest(() =>
            {
                var runtime = CoyoteRuntime.Current;
                headers.Add(HttpRequestHeader.RuntimeId, runtime.Id.ToString());
                Assert.True(RequestControllerMiddleware.TryExtractRuntime(headers, out captured));
                Assert.Same(runtime, captured);
                Assert.Empty(headers);
            }, this.GetConfiguration().WithTestingIterations(1), endIterationCallBack: _ =>
            {
                // The request resolved a live runtime, then the iteration ended. Its root still exists here.
                Assert.NotNull(captured.GetOperationWithId(0));
                Assert.Throws<ThreadInterruptedException>(() => HttpOperation.Create(HttpMethod.Get, "/late", captured, null));
            });

            // The first request can also resume after the operation map was cleared.
            Assert.Null(captured.GetOperationWithId(0));
            Assert.Throws<ThreadInterruptedException>(() => HttpOperation.Create(HttpMethod.Get, "/late", captured, null));

            // A second request carrying the same header can arrive after deregistration.
            headers.Add(HttpRequestHeader.RuntimeId, captured.Id.ToString());
            Assert.Throws<ThreadInterruptedException>(() => RequestControllerMiddleware.TryExtractRuntime(headers, out _));
            Assert.Empty(headers);
            Assert.False(RequestControllerMiddleware.TryExtractRuntime(headers, out _));
        }
    }
}
#endif
