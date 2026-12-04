// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

namespace DurableFunctionsMonitor.DotNetIsolated
{
    /// <summary>
    /// Marks Function as DfMon's Function and specifies OperationKind (read or write) for it
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal class OperationKindAttribute : Attribute
    {
        public OperationKind Kind { get; set; }

        /// <summary>
        /// The Function is called by agents rather than by DfMon's own page (the MCP endpoint): a call that
        /// carries 'Authorization: Bearer' needs no XSRF token. See Auth.ValidateIdentityAndGetUserAsync.
        /// </summary>
        public bool BearerSkipsXsrf { get; set; }
    }
}