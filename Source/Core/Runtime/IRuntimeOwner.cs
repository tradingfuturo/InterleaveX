// Copyright (c) 2026 pipflow.com <https://pipflow.com>
// Licensed under the GNU General Public License v3.0 or later.

namespace Microsoft.Coyote.Runtime
{
    /// <summary>Provides the owning runtime behind a core or actor runtime handle.</summary>
    internal interface IRuntimeOwner
    {
        /// <summary>Gets the runtime that owns this handle.</summary>
        CoyoteRuntime Runtime { get; }
    }
}
