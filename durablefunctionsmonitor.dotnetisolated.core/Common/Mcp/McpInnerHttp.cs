// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace DurableFunctionsMonitor.DotNetIsolated.Mcp
{
    /// <summary>
    /// The request an MCP tool hands to a DfMon API function: the very request DfMon's page would have sent to
    /// that route (method, URL with query, body), made in-process. It carries none of the caller's headers or
    /// cookies: who the caller is was settled before the function is invoked (see McpToolRunner), and an
    /// If-None-Match or the like must not leak from the MCP call into the API call.
    /// </summary>
    internal sealed class McpInnerHttpRequest : HttpRequestData
    {
        public McpInnerHttpRequest(FunctionContext context, string method, Uri url, string body, IEnumerable<ClaimsIdentity> identities) : base(context)
        {
            this.Method = method;
            this.Url = url;
            this.Identities = identities ?? Array.Empty<ClaimsIdentity>();
            this.Headers = new HttpHeadersCollection();

            this._body = body ?? string.Empty;

            if (body != null)
            {
                this.Headers.Add("Content-Type", "application/json");
            }
        }

        public override Stream Body => this._bodyStream ??= new MemoryStream(Encoding.UTF8.GetBytes(this._body), false);

        public override HttpHeadersCollection Headers { get; }

        public override IReadOnlyCollection<IHttpCookie> Cookies => Array.Empty<IHttpCookie>();

        public override Uri Url { get; }

        public override IEnumerable<ClaimsIdentity> Identities { get; }

        public override string Method { get; }

        public override HttpResponseData CreateResponse()
        {
            return new McpInnerHttpResponse(this.FunctionContext);
        }

        private readonly string _body;
        private Stream _bodyStream;
    }

    /// <summary>
    /// What a DfMon API function answers an <see cref="McpInnerHttpRequest"/> with: kept in memory, read back
    /// by the tool.
    /// </summary>
    internal sealed class McpInnerHttpResponse : HttpResponseData
    {
        public McpInnerHttpResponse(FunctionContext context) : base(context)
        {
            this.StatusCode = HttpStatusCode.OK;
            this.Headers = new HttpHeadersCollection();
            this.Body = new MemoryStream();
            this.Cookies = new NoCookies();
        }

        public override HttpStatusCode StatusCode { get; set; }

        public override HttpHeadersCollection Headers { get; set; }

        public override Stream Body { get; set; }

        public override HttpCookies Cookies { get; }

        /// <summary>
        /// The body, as text. Leaves the stream where it was.
        /// </summary>
        public string ReadBody()
        {
            if (this.Body == null || !this.Body.CanSeek)
            {
                return null;
            }

            long position = this.Body.Position;
            try
            {
                this.Body.Position = 0;
                using var reader = new StreamReader(this.Body, Encoding.UTF8, false, 1024, leaveOpen: true);
                return reader.ReadToEnd();
            }
            finally
            {
                this.Body.Position = position;
            }
        }

        /// <summary>
        /// Whether the function said the body is JSON
        /// </summary>
        public bool IsJson => this.Headers.TryGetValues("Content-Type", out var values) && values.Any(v => v.Contains("json", StringComparison.OrdinalIgnoreCase));

        // No API function sets cookies, and an MCP result could not carry them anyway
        private sealed class NoCookies : HttpCookies
        {
            public override void Append(string name, string value) { }

            public override void Append(IHttpCookie cookie) { }

            public override IHttpCookie CreateNew() => new HttpCookie(string.Empty, string.Empty);
        }
    }
}
