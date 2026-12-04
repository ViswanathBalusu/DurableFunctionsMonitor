// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System.Collections;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json.Linq;
using HttpRequestData = Microsoft.Azure.Functions.Worker.Http.HttpRequestData;

namespace DurableFunctionsMonitor.DotNetIsolated
{
    /// <summary>
    /// Defines whether a Function only reads data or makes modifications.
    /// Used for applying authorization rules.
    /// </summary>
    public enum OperationKind
    {
        Read,
        Write,

        /// <summary>
        /// Rewrites Task Hub storage or destroys data that cannot be recovered. Refused unless
        /// <see cref="DfmSettings.DangerousOperationsEnabled"/> is set, and (like Write) always refused in read-only mode.
        /// </summary>
        Dangerous
    }

    internal static class Auth
    {
        // Magic constant for turning auth off
        public const string ISureKnowWhatIAmDoingNonce = "i_sure_know_what_i_am_doing";

        // Value of WEBSITE_AUTH_UNAUTHENTICATED_ACTION config setting, when server-directed login flow is configured
        public const string UnauthenticatedActionRedirectToLoginPage = "RedirectToLoginPage";

        // Default user name claim name
        public const string PreferredUserNameClaim = "preferred_username";

        // Roles claim name
        public const string RolesClaim = "roles";

        // Tries to get Easy Auth Issuer setting from env variables
        public static string GetEasyAuthIssuer()
        {
            string result = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER);
            if (!string.IsNullOrEmpty(result))
            {
                return result;
            }

            // Now trying Auth V2 settings
            string authv2ConfigJsonString = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_V2_CONFIG_JSON);
            dynamic authV2ConfigJson = JObject.Parse(string.IsNullOrEmpty(authv2ConfigJsonString) ? "{}" : authv2ConfigJsonString);

            result = authV2ConfigJson?.identityProviders?.azureActiveDirectory?.registration?.openIdIssuer;

            return result ?? string.Empty;
        }

        // If DFM_NONCE was passed as env variable, validates that the incoming request contains it. Throws UnauthorizedAccessException, if it doesn't.
        public static bool IsNonceSetAndValid(DfmSettings settings, HttpHeadersCollection headers)
        {
            // From now on it is the only way to skip auth
            if (settings.DisableAuthentication)
            {
                return true;
            }

            string nonce = Environment.GetEnvironmentVariable(EnvVariableNames.DFM_NONCE);

            if (!string.IsNullOrEmpty(nonce))
            {
                headers.TryGetValues("x-dfm-nonce", out var headerValues);

                // Checking the nonce header
                if (nonce == headerValues?.First())
                {
                    return true;
                }

                throw new DfmUnauthorizedException("Invalid nonce. Call is rejected.");
            }

            return false;
        }

        /// <summary>
        /// Validates that the incoming request is properly authenticated. Throws if not.
        /// </summary>
        /// <returns><see cref="DfmMode"/> value for current request (so that it can be returned to the calling code) </returns>
        /// <exception cref="DfmAccessViolationException"></exception>
        /// <exception cref="DfmUnauthorizedException"></exception>
        public static async Task<DfmMode> ValidateIdentityAsync(HttpRequestData request, OperationKind operationKind, DfmSettings settings)
        {
            return (await ValidateIdentityAndGetUserAsync(request, operationKind, settings)).Mode;
        }

        /// <summary>
        /// Same as <see cref="ValidateIdentityAsync"/>, and also reports who the caller is: the user-name
        /// claim of the validated identity, 'vscode' when the VS Code extension's nonce authenticated the
        /// call, or 'anonymous' when authentication is disabled. The audit log (B5) records that name, and
        /// nothing else in DfMon needs to look the identity up a second time.
        /// </summary>
        /// <param name="request">The incoming request</param>
        /// <param name="operationKind">What the call is going to do</param>
        /// <param name="settings">DfMon settings</param>
        /// <param name="onIdentified">Told who the caller is as soon as that is known, before any check that may refuse them</param>
        /// <param name="bearerSkipsXsrf">
        /// True for an endpoint that agents call with a token (the MCP endpoint): a request with an
        /// 'Authorization: Bearer' header is then let through without the XSRF cookie and header pair, which only
        /// a browser holding DfMon's page has. A browser cannot attach a bearer token to a cross-site request,
        /// so there is nothing to forge; a cookie-only request still has to bring the XSRF token.
        /// </param>
        public static async Task<(DfmMode Mode, string UserName, DfmIdentity Identity)> ValidateIdentityAndGetUserAsync(HttpRequestData request, OperationKind operationKind, DfmSettings settings, Action<DfmIdentity> onIdentified = null, bool bearerSkipsXsrf = false)
        {
            // Dangerous operations are off unless this deployment explicitly opted in
            if (operationKind == OperationKind.Dangerous && !settings.DangerousOperationsEnabled)
            {
                throw new DfmAccessViolationException($"Dangerous operations are disabled. Set {EnvVariableNames.DFM_DANGEROUS_OPERATIONS_ENABLED} to 'true' (or DfmSettings.DangerousOperationsEnabled) to enable them.");
            }

            // Checking if the endpoint is in ReadOnly mode
            if (operationKind != OperationKind.Read && settings.Mode == DfmMode.ReadOnly)
            {
                throw new DfmAccessViolationException("Endpoint is in ReadOnly mode");
            }

            // Starting with nonce (used when running as a VsCode extension)
            if (IsNonceSetAndValid(settings, request.Headers))
            {
                // DisableAuthentication means DfMon checks nobody - but a site that is protected by Easy Auth
                // still knows who signed in, and the audit log should say so rather than 'anonymous'. A matching
                // DFM_NONCE means the call came through the VS Code extension (or the local harness that impersonates it).
                var nonceIdentity = settings.DisableAuthentication
                    ? (TryGetEasyAuthIdentity(request, settings) ?? DfmIdentity.ForAnonymous())
                    : DfmIdentity.ForVsCode();
                onIdentified?.Invoke(nonceIdentity);

                return (settings.Mode, nonceIdentity.UserName, nonceIdentity);
            }

            // Then validating anti-forgery token
            if (!(bearerSkipsXsrf && HasBearerToken(request.Headers)))
            {
                ThrowIfXsrfTokenIsInvalid(request.Headers, request.Cookies);
            }

            var (principal, authMethod) = await ResolveClaimsPrincipal(request, settings);
            var userNameClaim = principal.FindAll(settings.UserNameClaimName).SingleOrDefault();

            if (userNameClaim == null)
            {
                throw new DfmUnauthorizedException($"'{settings.UserNameClaimName}' claim is missing in the incoming identity. Call is rejected.");
            }

            // Reporting who this is before deciding whether they may do it, so that a call which is then
            // refused is still recorded under the name of the one who made it
            var identity = DfmIdentity.FromPrincipal(principal, settings, authMethod);
            onIdentified?.Invoke(identity);

            if (settings.AllowedUserNames?.Contains(userNameClaim.Value) == false)
            {
                throw new DfmUnauthorizedException($"User {userNameClaim.Value} is not mentioned in {EnvVariableNames.DFM_ALLOWED_USER_NAMES} config setting. Call is rejected");
            }

            // Also validating App Roles, but only if any of relevant setting is set
            var allowedAppRoles = settings.AllowedAppRoles;
            var allowedFullAccessAppRoles = settings.AllowedFullAccessAppRoles;
            var allowedReadOnlyAppRoles = settings.AllowedReadOnlyAppRoles;

            if (allowedAppRoles != null || allowedFullAccessAppRoles != null || allowedReadOnlyAppRoles != null)
            {
                var roleClaims = principal.FindAll(settings.RolesClaimName);

                bool userIsInAppRole = allowedAppRoles != null && roleClaims.Any(claim => allowedAppRoles.Contains(claim.Value));
                bool userIsInFullAccessRole = allowedFullAccessAppRoles != null && roleClaims.Any(claim => allowedFullAccessAppRoles.Contains(claim.Value));
                bool userIsInReadonlyRole =  allowedReadOnlyAppRoles != null && roleClaims.Any(claim =>allowedReadOnlyAppRoles.Contains(claim.Value));

                // If user belongs _neither_ to AllowedAppRoles _nor_ to AllowedReadOnlyAppRoles
                if (!(userIsInAppRole || userIsInFullAccessRole || userIsInReadonlyRole))
                {
                    throw new DfmUnauthorizedException($"User {userNameClaim.Value} doesn't have any of roles mentioned in {EnvVariableNames.DFM_ALLOWED_APP_ROLES}, {EnvVariableNames.DFM_ALLOWED_FULL_ACCESS_APP_ROLES} or {EnvVariableNames.DFM_ALLOWED_READ_ONLY_APP_ROLES} config setting. Call is rejected");
                }

                if (userIsInFullAccessRole)
                {
                    return (settings.Mode, userNameClaim.Value, identity);
                }

                // If current operation modifies any data, then validating that user is _not_ in ReadOnly mode
                if (operationKind != OperationKind.Read && userIsInReadonlyRole)
                {
                    throw new DfmAccessViolationException($"User {userNameClaim.Value} is in read-only mode");
                }

                return (userIsInReadonlyRole ? DfmMode.ReadOnly : settings.Mode, userNameClaim.Value, identity);
            }

            return (settings.Mode, userNameClaim.Value, identity);
        }

        public static async Task<IEnumerable<string>> GetTaskHubNamesFromStorage(string connStringName)
        {
            var tableClient = TableClient.GetTableClient(connStringName);
            var tableNames = await tableClient.ListTableNamesAsync();

            var hubNames = new HashSet<string>(tableNames
                .Where(n => n.EndsWith("Instances"))
                .Select(n => n.Remove(n.Length - "Instances".Length)),
                StringComparer.InvariantCultureIgnoreCase);

            hubNames.IntersectWith(tableNames
                .Where(n => n.EndsWith("History"))
                .Select(n => n.Remove(n.Length - "History".Length)));

            return hubNames;
        }

        // Lists all allowed Task Hubs. The returned HashSet is configured to ignore case.
        public static async Task<HashSet<string>> GetAllowedTaskHubNamesAsync(DfmExtensionPoints extensionPoints)
        {
            // Respecting DFM_HUB_NAME, if it is set
            string dfmHubName = Environment.GetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME);
            if (!string.IsNullOrEmpty(dfmHubName))
            {
                return new HashSet<string>(dfmHubName.Split(','), StringComparer.InvariantCultureIgnoreCase);
            }

            // Also respecting host.json setting, when set
            dfmHubName = TryGetHubNameFromHostJson();
            if (!string.IsNullOrEmpty(dfmHubName))
            {
                return new HashSet<string>(new string[] { dfmHubName }, StringComparer.InvariantCultureIgnoreCase);
            }

            // Otherwise trying to load table names from the Storage
            try
            {
                var hubNames = new HashSet<string>(
                    await extensionPoints.GetTaskHubNamesRoutine(Globals.StorageConnStringEnvVarName),
                    StringComparer.InvariantCultureIgnoreCase
                );

                // Also checking alternative connection strings
                foreach (var connName in AlternativeConnectionStringNames)
                {
                    var connAndHubNames = (await extensionPoints.GetTaskHubNamesRoutine(Globals.GetFullConnectionStringEnvVariableName(connName)))
                        .Select(hubName => Globals.CombineConnNameAndHubName(connName, hubName));

                    hubNames.UnionWith(connAndHubNames);
                }

                return hubNames;
            }
            catch (Exception)
            {
                // Intentionally returning null. Need to skip validation, if for some reason list of tables
                // cannot be loaded from Storage. But only in that case.
                return null;
            }
        }

        private static readonly Regex ValidTaskHubNameRegex = new Regex(@"^[\w-]{3,128}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ConnNameAndHubNameRegex = new Regex(@"/a/p/i/([^/]+)-([^/]+)/", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static Task<HashSet<string>> HubNamesTask = null;

        // Checks that a Task Hub name looks like a Task Hub name
        public static void ThrowIfTaskHubNameHasInvalidSymbols(string hubName)
        {
            if (!ValidTaskHubNameRegex.Match(hubName).Success)
            {
                throw new DfmUnauthorizedException($"Task Hub name is invalid.");
            }
        }

        // Checks that a path does not look malicious
        public static void ThrowIfPathHasInvalidSymbols(string path)
        {
            if (!string.IsNullOrEmpty(path))
            {
                string invalidSymbols = "{}()<>:;=";

                if (invalidSymbols.Any(path.Contains) || invalidSymbols.Any(HttpUtility.UrlDecode(path).Contains))
                {
                    throw new DfmUnauthorizedException($"Path contains invalid characters.");
                }
            }
        }

        // Checks that a Task Hub name is valid for this instance if it can be found in the URI.
        public static async Task ThrowIfUriTaskHubNameIsInvalid(string uri, DfmExtensionPoints extensionPoints)
        {
            var connNameAndHubNameMatch = ConnNameAndHubNameRegex.Match(uri);
            if (!connNameAndHubNameMatch.Success)
            {
                return;
            }

            var hubName = Globals.CombineConnNameAndHubName(connNameAndHubNameMatch.Groups[1].Value, connNameAndHubNameMatch.Groups[2].Value);

            // Two bugs away. Validating that the incoming Task Hub name looks like a Task Hub name
            ThrowIfTaskHubNameHasInvalidSymbols(hubName);

            var hubNames = HubNamesTask == null ? null : (await HubNamesTask);

            if (hubNames == null || !hubNames.Contains(hubName))
            {
                // doing double-check, by reloading hub names
                HubNamesTask = GetAllowedTaskHubNamesAsync(extensionPoints);
                hubNames = await HubNamesTask;
            }

            // If existing Task Hub names cannot be read from Storage, we can only skip validation and return true.
            // Note, that it will never be null, if DFM_HUB_NAME is set. So authZ is always in place.
            if (hubNames == null)
            {
                return;
            }

            if (!hubNames.Contains(hubName))
            {
                throw new DfmUnauthorizedException($"Task Hub '{hubName}' is not allowed.");
            }
        }

        // Whether the request carries 'Authorization: Bearer <something>'
        internal static bool HasBearerToken(HttpHeadersCollection headers)
        {
            if (!headers.TryGetValues("Authorization", out var values))
            {
                return false;
            }

            string value = values?.SingleOrDefault()?.Trim();

            return value != null && value.Length > BearerPrefix.Length && value.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private const string BearerPrefix = "Bearer ";

        // Compares our XSRF tokens, that come from cookies and headers
        public static void ThrowIfXsrfTokenIsInvalid(HttpHeadersCollection headers, IReadOnlyCollection<IHttpCookie> cookies)
        {
            headers.TryGetValues(Globals.XsrfTokenCookieAndHeaderName, out var xsrfTokenHeaderValues);
            string tokenFromHeaders = xsrfTokenHeaderValues?.SingleOrDefault();

            var tokenFromCookies = cookies.SingleOrDefault(c => c.Name == Globals.XsrfTokenCookieAndHeaderName)?.Value;

            if (string.IsNullOrEmpty(tokenFromHeaders) || string.IsNullOrEmpty(tokenFromCookies))
            {
                throw new DfmUnauthorizedException("XSRF token is missing.");
            }

            // For some reason, in Isolated mode cookies come URL-encoded
            tokenFromCookies = Uri.UnescapeDataString(tokenFromCookies);

            if (tokenFromCookies != tokenFromHeaders)
            {
                throw new DfmUnauthorizedException("XSRF tokens do not match.");
            }
        }

        public static string[] AlternativeConnectionStringNames = GetAlternativeConnectionStringNames().ToArray();

        public static IEnumerable<string> GetAlternativeConnectionStringNames()
        {
            var envVars = Environment.GetEnvironmentVariables();
            foreach (DictionaryEntry kv in envVars)
            {
                string variableName = kv.Key.ToString();
                if (variableName.StartsWith(EnvVariableNames.DFM_ALTERNATIVE_CONNECTION_STRING_PREFIX))
                {
                    yield return variableName[EnvVariableNames.DFM_ALTERNATIVE_CONNECTION_STRING_PREFIX.Length..];
                }
            }
        }

        private static string TryGetHubNameFromHostJson()
        {
            try
            {
                string hostJsonFileName = Globals.GetHostJsonPath();
                dynamic hostJson = JObject.Parse(File.ReadAllText(hostJsonFileName));

                string hubName = hostJson.extensions.durableTask.hubName;
                if (hubName != null && hubName.StartsWith('%') && hubName.EndsWith('%'))
                {
                    hubName = Environment.GetEnvironmentVariable(hubName.Trim('%'));
                }

                return hubName;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        public static async Task<ClaimsPrincipal> GetClaimsPrincipal(HttpRequestData request, DfmSettings settings)
        {
            return (await ResolveClaimsPrincipal(request, settings)).Principal;
        }

        /// <summary>
        /// <see cref="GetClaimsPrincipal"/>, and also how the principal was obtained: the audit log records
        /// whether Easy Auth or DfMon itself vouched for the caller.
        /// </summary>
        internal static async Task<(ClaimsPrincipal Principal, string AuthMethod)> ResolveClaimsPrincipal(HttpRequestData request, DfmSettings settings)
        {
            var easyAuthPrincipal = ResolveEasyAuthPrincipal(request, settings);
            if (easyAuthPrincipal != null)
            {
                return (easyAuthPrincipal, DfmIdentity.EasyAuth);
            }

            // Validating and parsing the access token ourselves
            request.Headers.TryGetValues("Authorization", out var authHeaderValues);
            return (await ValidateToken(authHeaderValues?.SingleOrDefault()), DfmIdentity.Bearer);
        }

        // The principal that Easy Auth vouched for: first the one the Functions runtime built from the request,
        // then the x-ms-client-principal header. Null when Easy Auth did not authenticate this request.
        private static ClaimsPrincipal ResolveEasyAuthPrincipal(HttpRequestData request, DfmSettings settings)
        {
            // First trying the request object
            var easyAuthPrincipal = new ClaimsPrincipal(request.Identities);

            if (easyAuthPrincipal.Identity != null && easyAuthPrincipal.Identity.IsAuthenticated && easyAuthPrincipal.HasClaim(c => c.Type == settings.UserNameClaimName))
            {
                // Authentication was done by EasyAuth and converted into a ClaimsPrincipal by the Functions runtime. Returning immediately.
                return easyAuthPrincipal;
            }

            // Then trying to parse the x-ms-client-principal header
            if (request.Headers.TryGetValues("x-ms-client-principal", out var clientPrincipalHeaderValues))
            {
                return ParseMsClientPrincipalHeader(clientPrincipalHeaderValues.Single(), settings);
            }

            return null;
        }

        /// <summary>
        /// Who Easy Auth says is calling, for a deployment that turned DfMon's own authentication off
        /// (DFM_NONCE=i_sure_know_what_i_am_doing) because the site is protected by Easy Auth instead. Used only to
        /// say who made a call in the audit log: it never lets a call in or keeps one out. The header is trusted only
        /// where ParseMsClientPrincipalHeader trusts it, and anything unusable simply means 'nobody was identified'.
        /// </summary>
        internal static DfmIdentity TryGetEasyAuthIdentity(HttpRequestData request, DfmSettings settings)
        {
            try
            {
                var principal = ResolveEasyAuthPrincipal(request, settings);

                if (principal == null)
                {
                    return null;
                }

                var identity = DfmIdentity.FromPrincipal(principal, settings, DfmIdentity.EasyAuth);

                return string.IsNullOrEmpty(identity.UserName) ? null : identity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // parsing header directly as per the guidance here: https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-http-webhook-trigger?tabs=python-v2%2Cisolated-process%2Cnodejs-v4%2Cfunctionsv2&pivots=programming-language-csharp#working-with-client-identities
        private  static ClaimsPrincipal ParseMsClientPrincipalHeader(string headerValue, DfmSettings settings)
        {
            // First need to make sure Easy Auth is in effect. Otherwise we must never trust the x-ms-client-principal header.
            string siteName = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME);
            string clientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);

            if (string.IsNullOrWhiteSpace(siteName) || string.IsNullOrWhiteSpace(clientId))
            {
                throw new DfmUnauthorizedException($"The incoming 'x-ms-client-principal' header is not legitimate. Call is rejected.");
            }

            // Now parsing the header value
            try
            {
                string clientPrincipalJson = Encoding.UTF8.GetString(Convert.FromBase64String(headerValue));

                dynamic clientPrincipal = JObject.Parse(clientPrincipalJson);

                var identity = new ClaimsIdentity((string)clientPrincipal.auth_typ);
                var claims = (IEnumerable<dynamic>)clientPrincipal.claims;

                var userNameClaim = claims.SingleOrDefault(c => c.typ == settings.UserNameClaimName);
                if (userNameClaim != null)
                {
                    string userNameClaimValue = userNameClaim.val;

                    identity.AddClaim(new Claim(settings.UserNameClaimName, userNameClaimValue));
                }

                var roles = claims.Where(c => c.typ == settings.RolesClaimName).Select(c => (string)c.val);
                identity.AddClaims(roles.Select(r => new Claim(settings.RolesClaimName, r)));

                // And the claims that describe the user. Only these: the header is not a bag to copy wholesale.
                foreach (var claim in claims.Where(c => DfmIdentity.DescriptiveClaimTypes.Contains((string)c.typ)))
                {
                    identity.AddClaim(new Claim((string)claim.typ, (string)claim.val));
                }

                return new ClaimsPrincipal(identity);
            }
            catch(Exception ex)
            {
                throw new DfmUnauthorizedException($"Failed to parse the 'x-ms-client-principal' header. {ex.Message}. Call is rejected.");
            }
        }

        internal static JwtSecurityTokenHandler MockedJwtSecurityTokenHandler = null;

        private static async Task<ClaimsPrincipal> ValidateToken(string authorizationHeader)
        {
            if (string.IsNullOrEmpty(authorizationHeader))
            {
                throw new DfmUnauthorizedException("No access token provided. Call is rejected.");
            }

            string clientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            if (string.IsNullOrEmpty(clientId))
            {
                throw new DfmUnauthorizedException($"Specify the Valid Audience value via '{EnvVariableNames.WEBSITE_AUTH_CLIENT_ID}' config setting. Typically it is the ClientId of your AAD application.");
            }

            string openIdIssuer = GetEasyAuthIssuer();
            if (string.IsNullOrEmpty(openIdIssuer))
            {
                throw new DfmUnauthorizedException($"Specify the Valid Issuer value via '{EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER}' config setting. Typically it looks like 'https://login.microsoftonline.com/<your-aad-tenant-id>/v2.0'.");
            }

            string token = authorizationHeader["Bearer ".Length..];

            var validationParameters = new TokenValidationParameters
            {
                ValidAudiences = new[] { clientId },
                ValidIssuers = new[] { openIdIssuer },
                // Yes, it is OK to await a Task multiple times like this
                IssuerSigningKeys = await GetSigningKeysTask,
                // According to internet, this should not be needed (despite the fact that the default value is false)
                // But better to be two-bugs away
                ValidateIssuerSigningKey = true
            };

            var handler = MockedJwtSecurityTokenHandler ?? new JwtSecurityTokenHandler();
            return handler.ValidateToken(token, validationParameters, out _);
        }

        // Caching the keys for 24 hours
        internal static Task<ICollection<SecurityKey>> GetSigningKeysTask = InitGetSigningKeysTask(86400, 0);

        internal static Task<ICollection<SecurityKey>> InitGetSigningKeysTask(int cacheTtlInSeconds, int retryCount = 0)
        {
            // If you ever use this code in Asp.Net, don't forget to wrap this line with Task.Run(), to decouple from SynchronizationContext
            var task = GetSigningKeysAsync();

            // Adding cache-flushing continuation
            task.ContinueWith(async t =>
            {
                // If the data retrieval failed, then retrying immediately, but no more than 3 times.
                // Otherwise re-populating the cache in cacheTtlInSeconds.
                if (t.IsFaulted)
                {
                    if (retryCount > 1)
                    {
                        return;
                    }
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(cacheTtlInSeconds));
                }

                GetSigningKeysTask = InitGetSigningKeysTask(cacheTtlInSeconds, t.IsFaulted ? retryCount + 1 : 0);
            });

            return task;
        }

        private static async Task<ICollection<SecurityKey>> GetSigningKeysAsync()
        {
            string openIdIssuer = GetEasyAuthIssuer();
            if (string.IsNullOrEmpty(openIdIssuer))
            {
                throw new DfmUnauthorizedException($"Specify the Valid Issuer value via '{EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER}' config setting. Typically it looks like 'https://login.microsoftonline.com/<your-aad-tenant-id>/v2.0'.");
            }

            if (openIdIssuer.EndsWith("/v2.0"))
            {
                openIdIssuer = openIdIssuer[..^"/v2.0".Length];
            }

            string stsDiscoveryEndpoint = $"{openIdIssuer}/.well-known/openid-configuration";
            var configManager = new ConfigurationManager<OpenIdConnectConfiguration>(stsDiscoveryEndpoint, new OpenIdConnectConfigurationRetriever());
            var config = await configManager.GetConfigurationAsync();

            return config.SigningKeys;
        }
    }
}