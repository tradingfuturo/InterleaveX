// Copyright (c) 2026 pipflow.com <https://pipflow.com>
// Licensed under the GNU General Public License v3.0 or later.

using System;

namespace Microsoft.Coyote.Runtime
{
    /// <summary>Explicit lifetime operations for runtimes used in systematic tests.</summary>
    public static class RuntimeLifecycleExtensions
    {
        /// <summary>
        /// Leaves cleanup of a testing iteration to the engine after it has observed the test outcome.
        /// Use this in a finally block, including after an await. Outside engine-owned iterations,
        /// disposes the supplied runtime immediately.
        /// </summary>
        public static void DisposeAfterIteration(this ICoyoteRuntime runtime)
        {
            if (runtime is null)
            {
                throw new ArgumentNullException(nameof(runtime));
            }

            if (!(runtime is IRuntimeOwner owner && owner.Runtime.IsEngineOwned))
            {
                runtime.Dispose();
            }
        }

        /// <summary>
        /// Ends the supplied runtime's current testing iteration, including from a catch block.
        /// The engine interrupts controlled operations and retains their report. Outside engine-owned
        /// iterations, invokes the runtime's ordinary stop operation.
        /// </summary>
        public static void StopIteration(this ICoyoteRuntime runtime)
        {
            if (runtime is null)
            {
                throw new ArgumentNullException(nameof(runtime));
            }

            if (runtime is IRuntimeOwner owner && owner.Runtime.IsEngineOwned)
            {
                owner.Runtime.StopTestIteration();
            }
            else
            {
                runtime.Stop();
            }
        }
    }
}
