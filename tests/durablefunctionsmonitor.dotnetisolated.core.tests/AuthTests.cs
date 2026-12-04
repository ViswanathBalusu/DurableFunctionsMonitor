// Copyright (c) Microsoft Corporation.
// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DurableFunctionsMonitor.DotNetIsolated;
using Newtonsoft.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    [TestClass]
    public class AuthTests
    {
        [TestInitialize]
        public void TestInit()
        {
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_NONCE, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_USER_NAMES, null);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_APP_ROLES, null);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_FULL_ACCESS_APP_ROLES, null);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_READ_ONLY_APP_ROLES, null);
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, null);
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, null);
            Auth.MockedJwtSecurityTokenHandler = null;
            Auth.AlternativeConnectionStringNames = Array.Empty<string>();
        }

        [TestMethod]
        public void AllDfMonFunctionsHaveCtorThatTakesDfmSettingsAndDfmExtensionPoints()
        {
            // Arrange

            var allFunctionClasses = typeof(DfmSettings).Assembly.DefinedTypes
                .Where(
                    t => t.IsClass && 
                    t.GetMethods().Any(m => m.CustomAttributes.Any(a => a.AttributeType == typeof(FunctionAttribute)))
                );

            // Act

            // This ensures that DfMon's endpoints cannot be called without prior initializing DfMon with .UseDurableFunctionsMonitor()
            bool allHaveProperCtor = allFunctionClasses
                .All(c =>
                {
                    var ctorParams = c.GetConstructors().Single().GetParameters();

                    return 
                        ctorParams.Any(p => p.ParameterType == typeof(DfmSettings))
                        &&
                        ctorParams.Any(p => p.ParameterType == typeof(DfmExtensionPoints))
                    ;
                });

            // Assert

            Assert.IsTrue(allHaveProperCtor);
        }

        [TestMethod]
        public void AllNonPublicDfMonFunctionsAreMarkedWithOperationKindAttribute()
        {
            // Arrange

            var allFunctionMethods = typeof(DfmSettings).Assembly.DefinedTypes
                .Where(t => t.IsClass)
                .SelectMany(c => c.GetMethods().Where(m => m.CustomAttributes.Any(a => a.AttributeType == typeof(FunctionAttribute))))
            ;

            // Act

            // Only these two methods should be publicly accessible as of today
            var publicFunctions = new[] 
            { 
                nameof(ServeStatics.DfmServeStaticsFunction),
                nameof(EasyAuthConfig.DfmGetEasyAuthConfigFunction),
            };

            bool allMarkedWithOperationKindAttribute = allFunctionMethods
                .Where(m => !publicFunctions.Contains(m.Name))
                .All(m => m.CustomAttributes.Any(a => a.AttributeType == typeof(OperationKindAttribute)));

            // Assert

            Assert.IsTrue(allMarkedWithOperationKindAttribute);
        }


        [TestMethod]
        public void AllModifyingFunctionsAreMarkedAsOperationKindWriteOrDangerous()
        {
            // Arrange

            var allFunctionMethods = typeof(DfmSettings).Assembly.DefinedTypes
                .Where(t => t.IsClass)
                .SelectMany(c => c.GetMethods().Where(m => m.CustomAttributes.Any(a => a.AttributeType == typeof(FunctionAttribute))))
            ;

            // Act

            // These are reading methods
            var publicFunctions = new[]
            {
                nameof(ServeStatics.DfmServeStaticsFunction),
                nameof(EasyAuthConfig.DfmGetEasyAuthConfigFunction),
                nameof(About.DfmAboutFunction),
                nameof(Audit.DfmGetAuditFunction),
                nameof(Entities.DfmGetEntitiesFunction),
                nameof(Failures.DfmGetFailuresFunction),
                nameof(FunctionMap.DfmGetFunctionMap),
                nameof(IdSuggestions.DfmGetIdSuggestionsFunction),
                nameof(ManageConnection.DfmGetConnectionInfoFunction),
                nameof(Orchestration.DfmGetOrchestrationFunction),
                nameof(Orchestration.DfmGetOrchestrationHistoryFunction),
                nameof(Orchestration.DfmGetOrchestrationTabMarkupFunction),
                nameof(InputEvents.DfmGetInputEventsFunction),
                nameof(Orchestrations.DfmGetOrchestrationsFunction),
                nameof(Children.DfmGetOrchestrationChildrenFunction),
                nameof(Spans.DfmGetOrchestrationSpansFunction),
                nameof(Stats.DfmGetStatsFunction),
                nameof(Storage.DfmGetStorageFunction),
                nameof(TaskHubNames.DfmGetTaskHubNamesFunction),

                // The MCP endpoint only reads by itself (tools/list, server/discover). Each of its tools that
                // writes is authorized for the OperationKind of the API function behind it when it is called:
                // McpToolsTests.EveryToolStandsForAnApiRouteOfItsOwnKind and McpToolRunnerTests pin that down.
                nameof(McpEndpoint.DfmMcpFunction)
            };

            var allWritingMethods = allFunctionMethods
                .Where(m => !publicFunctions.Contains(m.Name))
                .ToList();

            var list = allWritingMethods
                .SelectMany(m => m.CustomAttributes.Where(a => a.AttributeType == typeof(OperationKindAttribute)))
                .Select(a => (OperationKind)a.NamedArguments.Single(n => n.MemberName == nameof(OperationKindAttribute.Kind)).TypedValue.Value)
                .ToList();

            var allMarkedWithOperationKindWrite = allWritingMethods
                .All(m => m.CustomAttributes.Any(a =>
                    a.AttributeType == typeof(OperationKindAttribute) &&
                    (OperationKind)a.NamedArguments.Single(n => n.MemberName == nameof(OperationKindAttribute.Kind)).TypedValue.Value != OperationKind.Read
                ));

            // Assert

            Assert.IsTrue(allMarkedWithOperationKindWrite);
        }

        // The batch endpoint (B3-S3-T2) is a Write operation: it drives the same eight instance actions as
        // DfmPostOrchestrationFunction, just against many instances at once. It is already covered by the
        // generic sweep above (it isn't in the read-only 'publicFunctions' list there), but this test pins
        // it down explicitly so a future refactor of that sweep cannot silently stop covering it.
        [TestMethod]
        public void DfmBatchFunctionIsMarkedAsOperationKindWrite()
        {
            var method = typeof(Batch).GetMethod(nameof(Batch.DfmBatchFunction));

            var attribute = method.CustomAttributes.SingleOrDefault(a => a.AttributeType == typeof(OperationKindAttribute));

            Assert.IsNotNull(attribute, "DfmBatchFunction must carry [OperationKind]");
            Assert.AreEqual(OperationKind.Write, (OperationKind)attribute.NamedArguments.Single().TypedValue.Value);
        }

        // The MCP endpoint (BearerSkipsXsrf): an agent that brings a bearer token needs no XSRF cookie,
        // a caller that only brings cookies still does, and every other endpoint still wants it from everyone
        [TestMethod]
        [DataRow(true, "Bearer some-token", true, DisplayName = "MCP endpoint, bearer token: no XSRF needed")]
        [DataRow(true, null, false, DisplayName = "MCP endpoint, cookies only: XSRF needed")]
        [DataRow(true, "Bearer ", false, DisplayName = "MCP endpoint, empty bearer token: XSRF needed")]
        [DataRow(true, "Basic dXNlcjpwYXNz", false, DisplayName = "MCP endpoint, basic auth: XSRF needed")]
        [DataRow(false, "Bearer some-token", false, DisplayName = "API endpoint, bearer token: XSRF needed")]
        public async Task OnlyABearerTokenToAnAgentEndpointSkipsTheXsrfCheck(bool bearerSkipsXsrf, string authorization, bool expectedToPass)
        {
            // Arrange

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_NONCE, null);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);

            var request = new FakeHttpRequestData(new Uri("http://localhost/a/p/i/--Hub/mcp"), "POST");

            if (authorization != null)
            {
                request.Headers.Add("Authorization", authorization);
            }

            // Easy Auth has vouched for the caller
            request.AddIdentity(new ClaimsIdentity(new Claim[] { new Claim("preferred_username", "agent@contoso.com") }, "easy-auth"));

            var settings = new DfmSettings
            {
                AllowedUserNames = null,
                AllowedAppRoles = null,
                AllowedFullAccessAppRoles = null,
                AllowedReadOnlyAppRoles = null
            };

            // Act

            Exception failure = null;
            string userName = null;
            try
            {
                (_, userName, _) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Read, settings, null, bearerSkipsXsrf);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            // Assert

            if (expectedToPass)
            {
                Assert.IsNull(failure, failure?.Message);
                Assert.AreEqual("agent@contoso.com", userName);
            }
            else
            {
                Assert.IsInstanceOfType(failure, typeof(DfmUnauthorizedException));
                Assert.AreEqual("XSRF token is missing.", failure.Message);
            }
        }

        [TestMethod]
        public void TheMcpEndpointLetsBearerTokensSkipTheXsrfCheck()
        {
            var attribute = typeof(McpEndpoint).GetMethod(nameof(McpEndpoint.DfmMcpFunction)).GetCustomAttribute<OperationKindAttribute>();

            Assert.AreEqual(OperationKind.Read, attribute.Kind);
            Assert.IsTrue(attribute.BearerSkipsXsrf);

            // And no other function does
            var others = typeof(DfmSettings).Assembly.DefinedTypes
                .SelectMany(t => t.GetMethods())
                .Where(m => m.GetCustomAttribute<OperationKindAttribute>()?.BearerSkipsXsrf == true)
                .Select(m => m.Name)
                .ToArray();

            CollectionAssert.AreEqual(new[] { nameof(McpEndpoint.DfmMcpFunction) }, others);
        }

        [TestMethod]
        public void ReturnsUnauthorizedResultIfTaskHubNotAllowed()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost/a/p/i/--InvalidHubName/about"));

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, "Hub1,Hub2,Hub3");

            // Act

            var task = Auth.ThrowIfUriTaskHubNameIsInvalid(request.Url.ToString(), new DfmExtensionPoints());

            // Assert

            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));
            Assert.AreEqual(task.Exception.InnerException.Message, "Task Hub 'InvalidHubName' is not allowed.");
        }

        [TestMethod]
        public void ReturnsBadRequestResultIfTaskHubNameIsInvalid()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost/a/p/i/--bad'hub|name/about"));

            // Act
            var task = Auth.ThrowIfUriTaskHubNameIsInvalid(request.Url.ToString(), new DfmExtensionPoints());

            // Assert
            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));
            Assert.AreEqual(task.Exception.InnerException.Message, "Task Hub name is invalid.");
        }

        [TestMethod]
        public async Task RespectsTaskHubNameFromHostJson()
        {
            // Arrange

            var hubName = $"HubName{DateTime.Now.Ticks}";

            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/--{hubName}/about"));

            await File.WriteAllTextAsync("../host.json", $"{{\"extensions\":{{\"durableTask\": {{\"hubName\": \"{hubName}\"}}}}}}");

            // Act
            var task = Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert

            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));
            Assert.AreEqual(task.Exception.InnerException.Message, "XSRF token is missing.");

            File.Delete("../host.json");
        }

        [TestMethod]
        public async Task RespectsTaskHubNameEnvVariableFromHostJson()
        {
            // Arrange

            var hubName = $"HubName{DateTime.Now.Ticks}";
            var hubNameVariable = $"HubNameEnvVariable{DateTime.Now.Ticks}";

            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/--{hubName}/about"));
            request.Headers.Add("Authorization", "Bearer blah-blah");

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            await File.WriteAllTextAsync("../host.json", $"{{\"extensions\":{{\"durableTask\": {{\"hubName\": \"%{hubNameVariable}%\"}}}}}}");
            Environment.SetEnvironmentVariable(hubNameVariable, hubName);

            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, $"SomeClientId{DateTime.Now}");
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, string.Empty);

            // Act

            var task = Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert

            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));
            Assert.AreEqual(
                "Specify the Valid Issuer value via 'WEBSITE_AUTH_OPENID_ISSUER' config setting. Typically it looks like 'https://login.microsoftonline.com/<your-aad-tenant-id>/v2.0'.",
                task.Exception.InnerException.Message
            );

            File.Delete("../host.json");
        }

        [TestMethod]
        public void ReturnsUnauthorizedResultIfUserNotWhitelisted()
        {
            // Arrange

            var request = new FakeHttpRequestData(new Uri($"http://localhost"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            string userName = "tino@contoso.com";

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_USER_NAMES, "user1@contoso.com,user2@contoso.com");

            request.AddIdentity(new ClaimsIdentity(new Claim[] {
                new Claim("preferred_username", userName)
            }, "tino-test-auth-type"));

            // Act
            var task = Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert
            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));

            Assert.AreEqual(
                $"User {userName} is not mentioned in {EnvVariableNames.DFM_ALLOWED_USER_NAMES} config setting. Call is rejected",
                task.Exception.InnerException.Message
            );
        }

        [TestMethod]
        [DataRow("role1,role2", "", "", DisplayName = "DFM_ALLOWED_APP_ROLES")]
        [DataRow("", "role1,role2", "", DisplayName = "DFM_ALLOWED_FULL_ACCESS_APP_ROLES")]
        [DataRow("", "", "role1,role2", DisplayName = "DFM_ALLOWED_READ_ONLY_APP_ROLES")]
        public void ReturnsUnauthorizedResultIfUserIsNotInAppRole(string appRoles, string fullAccessAppRoles, string readOnlyAppRoles)
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/--TestHub/about"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            string userName = "tino@contoso.com";

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_USER_NAMES, "");
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_APP_ROLES, appRoles);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_FULL_ACCESS_APP_ROLES, fullAccessAppRoles);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_READ_ONLY_APP_ROLES, readOnlyAppRoles);

            request.AddIdentity(new ClaimsIdentity(new Claim[] {
                new Claim("preferred_username", userName)
            }, "tino-test-auth-type"));

            // Act

            var task = Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert

            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));

            Assert.AreEqual(
                $"User {userName} doesn't have any of roles mentioned in {EnvVariableNames.DFM_ALLOWED_APP_ROLES}, {EnvVariableNames.DFM_ALLOWED_FULL_ACCESS_APP_ROLES} or {EnvVariableNames.DFM_ALLOWED_READ_ONLY_APP_ROLES} config setting. Call is rejected",
                task.Exception.InnerException.Message
            );
        }

        [TestMethod]
        [DataRow("role1,role2", "", "", DfmMode.Normal, DisplayName = "DFM_ALLOWED_APP_ROLES")]
        [DataRow("", "role1,role2", "", DfmMode.Normal, DisplayName = "DFM_ALLOWED_FULL_ACCESS_APP_ROLES")]
        [DataRow("", "", "role1,role2", DfmMode.ReadOnly, DisplayName = "DFM_ALLOWED_READ_ONLY_APP_ROLES")]
        public async Task ReturnsAuthorizedIfUserIsInAppRole(string appRoles, string fullAccessAppRoles, string readOnlyAppRoles, DfmMode expectedMode)
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/--TestHub/about"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            string userName = "tino@contoso.com";

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_USER_NAMES, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_APP_ROLES, appRoles);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_FULL_ACCESS_APP_ROLES, fullAccessAppRoles);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_READ_ONLY_APP_ROLES, readOnlyAppRoles);

            var identity = new ClaimsIdentity(new Claim[] {
                new Claim("preferred_username", userName),
                new Claim("roles", "role1")
            }, "tino-test-auth-type");

            request.AddIdentity(identity);

            // Act

            var result = await Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert

            Assert.AreEqual(expectedMode, result);
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_ReportsTheWholeIdentityOfTheCaller()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost/a/p/i/--TestHub/about"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            request.AddIdentity(new ClaimsIdentity(new Claim[] {
                new Claim("preferred_username", "tino@contoso.com"),
                new Claim("name", "Tino Hager"),
                new Claim("oid", "11111111-2222-3333-4444-555555555555"),
                new Claim("tid", "66666666-7777-8888-9999-000000000000"),
                new Claim("roles", "role1")
            }, "tino-test-auth-type"));

            var settings = new DfmSettings { AllowedUserNames = null, AllowedAppRoles = null, AllowedFullAccessAppRoles = null, AllowedReadOnlyAppRoles = null };

            // Act
            var (_, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Read, settings);

            // Assert
            Assert.AreEqual("tino@contoso.com", userName);
            Assert.AreEqual("tino@contoso.com", identity.UserName);
            Assert.AreEqual("Tino Hager", identity.Name);
            Assert.AreEqual("11111111-2222-3333-4444-555555555555", identity.ObjectId);
            Assert.AreEqual("66666666-7777-8888-9999-000000000000", identity.TenantId);
            CollectionAssert.AreEqual(new[] { "role1" }, identity.Roles.ToArray());
            Assert.AreEqual(DfmIdentity.EasyAuth, identity.AuthMethod);
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_NamesTheCallerEvenWhenTheCallIsRefused()
        {
            // Arrange: a known user who is not on the allow-list
            var request = new FakeHttpRequestData(new Uri("http://localhost/a/p/i/--TestHub/about"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            request.AddIdentity(new ClaimsIdentity(new Claim[] {
                new Claim("preferred_username", "mallory@contoso.com"),
                new Claim("oid", "99999999-2222-3333-4444-555555555555")
            }, "tino-test-auth-type"));

            var settings = new DfmSettings { AllowedUserNames = new[] { "tino@contoso.com" } };

            DfmIdentity reported = null;

            // Act
            await Assert.ThrowsExactlyAsync<DfmUnauthorizedException>(
                () => Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, settings, known => reported = known));

            // Assert: the audit log gets to say who was turned away, not just that somebody was
            Assert.IsNotNull(reported);
            Assert.AreEqual("mallory@contoso.com", reported.UserName);
            Assert.AreEqual("99999999-2222-3333-4444-555555555555", reported.ObjectId);
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_IdentifiesTheVsCodeExtensionByItsNonce()
        {
            // Arrange
            string originalNonce = Environment.GetEnvironmentVariable(EnvVariableNames.DFM_NONCE);
            try
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.DFM_NONCE, "my-nonce");

                var request = new FakeHttpRequestData(new Uri("http://localhost/a/p/i/--TestHub/about"));
                request.Headers.Add("x-dfm-nonce", "my-nonce");

                // Act
                var (_, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Read, new DfmSettings());

                // Assert
                Assert.AreEqual(Globals.VsCodeUserName, userName);
                Assert.AreEqual(DfmIdentity.VsCode, identity.AuthMethod);
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.DFM_NONCE, originalNonce);
            }
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_XMsClientPrincipalHeader_KeepsTheClaimsThatDescribeTheUser()
        {
            string originalSiteName = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME);
            string originalClientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            try
            {
                // Arrange
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, "test-site");
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, "test-client-id");

                var request = new FakeHttpRequestData(new Uri("http://localhost"));

                var clientPrincipal = new
                {
                    auth_typ = "aad",
                    claims = new[]
                    {
                        new { typ = "preferred_username", val = "testuser@example.com" },
                        new { typ = "name", val = "Test User" },
                        new { typ = "http://schemas.microsoft.com/identity/claims/objectidentifier", val = "11111111-2222-3333-4444-555555555555" },
                        new { typ = "http://schemas.microsoft.com/identity/claims/tenantid", val = "66666666-7777-8888-9999-000000000000" },
                        new { typ = "roles", val = "somerole" },
                        // Not described anywhere in the contract, so not copied
                        new { typ = "aio", val = "some-opaque-blob" }
                    }
                };

                request.Headers.Add("x-ms-client-principal", Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(clientPrincipal))));

                var settings = new DfmSettings();

                // Act
                var (principal, authMethod) = await Auth.ResolveClaimsPrincipal(request, settings);
                var identity = DfmIdentity.FromPrincipal(principal, settings, authMethod);

                // Assert
                Assert.AreEqual("easyauth", authMethod);
                Assert.AreEqual("Test User", identity.Name);
                Assert.AreEqual("11111111-2222-3333-4444-555555555555", identity.ObjectId);
                Assert.AreEqual("66666666-7777-8888-9999-000000000000", identity.TenantId);
                CollectionAssert.AreEqual(new[] { "somerole" }, identity.Roles.ToArray());
                Assert.IsFalse(principal.HasClaim(c => c.Type == "aio"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, originalSiteName);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, originalClientId);
            }
        }

        // A site that is protected by Easy Auth runs DfMon with its own authentication turned off
        // (DFM_NONCE=i_sure_know_what_i_am_doing). Nobody is rejected then, but the audit log still has to say who it was.

        private static async Task WithEasyAuthEnvironment(string siteName, string clientId, Func<Task> body)
        {
            string originalSiteName = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME);
            string originalClientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            try
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, siteName);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, clientId);

                await body();
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, originalSiteName);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, originalClientId);
            }
        }

        private static FakeHttpRequestData EasyAuthRequest(params (string Type, string Value)[] claims)
        {
            var request = new FakeHttpRequestData(new Uri("http://localhost"));

            var clientPrincipal = new
            {
                auth_typ = "aad",
                claims = claims.Select(c => new { typ = c.Type, val = c.Value }).ToArray()
            };

            request.Headers.Add("x-ms-client-principal", Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(clientPrincipal))));

            return request;
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_AuthenticationDisabledBehindEasyAuth_NamesTheSignedInUser()
        {
            await WithEasyAuthEnvironment("test-site", "test-client-id", async () =>
            {
                // Arrange
                var request = EasyAuthRequest(
                    ("preferred_username", "alice@contoso.com"),
                    ("name", "Alice Smith"),
                    ("http://schemas.microsoft.com/identity/claims/objectidentifier", "11111111-2222-3333-4444-555555555555"),
                    ("roles", "Operator"));

                // The allow-list does not mention Alice: with authentication off nothing is checked, so she still gets in
                var settings = new DfmSettings { DisableAuthentication = true, AllowedUserNames = new[] { "somebody.else@contoso.com" } };

                DfmIdentity reported = null;

                // Act
                var (mode, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, settings, known => reported = known);

                // Assert
                Assert.AreEqual(DfmMode.Normal, mode);
                Assert.AreEqual("alice@contoso.com", userName);
                Assert.AreEqual("Alice Smith", identity.Name);
                Assert.AreEqual("11111111-2222-3333-4444-555555555555", identity.ObjectId);
                Assert.AreEqual("easyauth", identity.AuthMethod);
                CollectionAssert.AreEqual(new[] { "Operator" }, identity.Roles.ToArray());
                Assert.AreSame(identity, reported);
            });
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_AuthenticationDisabledWithoutEasyAuth_IgnoresAForgedHeader()
        {
            // Not on App Service with Easy Auth configured: nothing strips the header from the incoming request, so anybody could send it
            await WithEasyAuthEnvironment(null, null, async () =>
            {
                // Arrange
                var request = EasyAuthRequest(("preferred_username", "mallory@contoso.com"));
                var settings = new DfmSettings { DisableAuthentication = true };

                // Act
                var (_, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, settings);

                // Assert
                Assert.AreEqual(Globals.AnonymousUserName, userName);
                Assert.AreEqual("anonymous", identity.AuthMethod);
            });
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_AuthenticationDisabledAndNobodySignedIn_IsAnonymous()
        {
            await WithEasyAuthEnvironment("test-site", "test-client-id", async () =>
            {
                // Arrange
                var request = new FakeHttpRequestData(new Uri("http://localhost"));
                var settings = new DfmSettings { DisableAuthentication = true };

                // Act
                var (_, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, settings);

                // Assert
                Assert.AreEqual(Globals.AnonymousUserName, userName);
                Assert.AreEqual("anonymous", identity.AuthMethod);
            });
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_AuthenticationDisabledAndHeaderIsUnusable_IsAnonymousAndStillLetsTheCallIn()
        {
            await WithEasyAuthEnvironment("test-site", "test-client-id", async () =>
            {
                // Arrange
                var request = new FakeHttpRequestData(new Uri("http://localhost"));
                request.Headers.Add("x-ms-client-principal", "this-is-not-base64");
                var settings = new DfmSettings { DisableAuthentication = true };

                // Act
                var (mode, userName, _) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, settings);

                // Assert
                Assert.AreEqual(DfmMode.Normal, mode);
                Assert.AreEqual(Globals.AnonymousUserName, userName);
            });
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_AuthenticationDisabledAndUserNameClaimIsMissing_NamesTheUserByEmail()
        {
            await WithEasyAuthEnvironment("test-site", "test-client-id", async () =>
            {
                // Arrange
                var request = EasyAuthRequest(("email", "bob@contoso.com"), ("name", "Bob Brown"));
                var settings = new DfmSettings { DisableAuthentication = true };

                // Act
                var (_, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, settings);

                // Assert
                Assert.AreEqual("bob@contoso.com", userName);
                Assert.AreEqual("Bob Brown", identity.Name);
                Assert.AreEqual("easyauth", identity.AuthMethod);
            });
        }

        [TestMethod]
        public async Task ValidateIdentityAndGetUser_NonceOfTheVsCodeExtension_StaysVsCodeEvenWithAnEasyAuthHeader()
        {
            string originalNonce = Environment.GetEnvironmentVariable(EnvVariableNames.DFM_NONCE);
            try
            {
                await WithEasyAuthEnvironment("test-site", "test-client-id", async () =>
                {
                    // Arrange
                    Environment.SetEnvironmentVariable(EnvVariableNames.DFM_NONCE, "a-real-nonce");

                    var request = EasyAuthRequest(("preferred_username", "alice@contoso.com"));
                    request.Headers.Add("x-dfm-nonce", "a-real-nonce");

                    // Act
                    var (_, userName, identity) = await Auth.ValidateIdentityAndGetUserAsync(request, OperationKind.Write, new DfmSettings());

                    // Assert
                    Assert.AreEqual(Globals.VsCodeUserName, userName);
                    Assert.AreEqual("vscode", identity.AuthMethod);
                });
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.DFM_NONCE, originalNonce);
            }
        }

        // The only way to define a callback for ValidateToken() method
        delegate void ValidateTokenDelegate(string a, TokenValidationParameters p, out SecurityToken t);

        [TestMethod]
        public async Task ValidatesTokenWithoutEasyAuthsHelp()
        {
            // Arrange

            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/--TestHub/about"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            string userName = "tino@contoso.com";
            string roleName = "my-app-role";
            string audience = "my-audience";
            string issuer = "my-issuer";
            string token = "blah-blah";

            var principal = new ClaimsPrincipal(new ClaimsIdentity[] { new ClaimsIdentity( new Claim[] {
                new Claim("preferred_username", userName),
                new Claim("roles", roleName)
            }, "tino-test-auth-type")});

            ICollection<SecurityKey> securityKeys = new SecurityKey[0];

            ValidateTokenDelegate validateTokenDelegate = (string t, TokenValidationParameters p, out SecurityToken st) =>
            {
                st = null;

                Assert.AreEqual(token, t);
                Assert.AreEqual(audience, p.ValidAudiences.Single());
                Assert.AreEqual(issuer, p.ValidIssuers.Single());
                Assert.AreEqual(securityKeys, p.IssuerSigningKeys);
            };

            SecurityToken st = null;
            var jwtHandlerMoq = new Mock<JwtSecurityTokenHandler>();
            jwtHandlerMoq.Setup(h => h.ValidateToken(It.IsAny<string>(), It.IsAny<TokenValidationParameters>(), out st))
                .Callback(validateTokenDelegate)
                .Returns(principal);

            Auth.MockedJwtSecurityTokenHandler = jwtHandlerMoq.Object;
            Auth.GetSigningKeysTask = Task.FromResult(securityKeys);

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, audience);
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, issuer);

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_USER_NAMES, "user1@contoso.com,user2@contoso.com," + userName);
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALLOWED_APP_ROLES, roleName);
            Environment.SetEnvironmentVariable(EnvVariableNames.AzureWebJobsStorage, token);

            request.Headers.Add("Authorization", "Bearer " + token);

            // Act
            var result = await Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert
            Assert.AreEqual(DfmMode.Normal, result);
        }

        [TestMethod]
        public async Task LoadsListOfTablesFromTableStorage()
        {
            // Arrange

            string hubName = "InvalidHubName";

            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/--{hubName}/about"));

            string xsrfToken = $"xsrf-token-{DateTime.Now.Ticks}";
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);
            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, xsrfToken);

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);

            var tableClientMoq = new Mock<ITableClient>();

            tableClientMoq.Setup(c => c.ListTableNamesAsync())
                .Returns(Task.FromResult<IEnumerable<string>>(new string[] {
                    "Hub1Instances","Hub1History",
                    "Hub2Instances","Hub2History"
                }));

            // Act

            // Now initializing TableClient
            TableClient.MockedTableClient = tableClientMoq.Object;

            var task = Auth.ThrowIfUriTaskHubNameIsInvalid(request.Url.ToString(), new DfmExtensionPoints());
            Thread.Sleep(100);
            task = Auth.ThrowIfUriTaskHubNameIsInvalid(request.Url.ToString(), new DfmExtensionPoints());

            TableClient.MockedTableClient = null;

            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));

            // Now when MockedTableClient is set, we should get 'Task Hub is not allowed'.
            // This also validates that queries against table storage are properly retried.
            Assert.AreEqual(
                $"Task Hub '{hubName}' is not allowed.",
                task.Exception.InnerException.Message
            );
        }


        [TestMethod]
        public void LoadsListOfTablesFromAlternativeStorage()
        {
            // Arrange

            string connName = "MyConnStringName";
            string hubName = "Hub2";

            var request = new FakeHttpRequestData(new Uri($"http://localhost/a/p/i/{connName}-{hubName}/about"));

            request.Headers.Add(Globals.XsrfTokenCookieAndHeaderName, $"xsrf-token-one-{DateTime.Now.Ticks}");
            request.AddCookie(Globals.XsrfTokenCookieAndHeaderName, $"xsrf-token-two-{DateTime.Now.Second}");

            Auth.AlternativeConnectionStringNames = new[] { connName };

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);

            var tableClientMoq = new Mock<ITableClient>();

            tableClientMoq.Setup(c => c.ListTableNamesAsync())
                .Returns(Task.FromResult<IEnumerable<string>>(new string[] {
                    "Hub1Instances","Hub1History",
                    "Hub2Instances","Hub2History"
                }));

            TableClient.MockedTableClient = tableClientMoq.Object;

            // Act

            var task = Auth.ValidateIdentityAsync(request, OperationKind.Read, new DfmSettings());

            // Assert

            Assert.IsInstanceOfType(task.Exception.InnerException, typeof(DfmUnauthorizedException));
            Assert.AreEqual(
                "XSRF tokens do not match.",
                task.Exception.InnerException.Message
            );

            TableClient.MockedTableClient = null;
        }

        [TestMethod]
        public void RetriesGettingSigningKeys()
        {
            // Arrange
            var initialFailedTask = Task.FromException<ICollection<SecurityKey>>(new Exception("Something failed"));
            Auth.GetSigningKeysTask = initialFailedTask;

            // Act
            var resultTask = Auth.InitGetSigningKeysTask(1, 1);
            Thread.Sleep(100);

            // Assert
            Assert.AreNotEqual(initialFailedTask, resultTask);
            Assert.AreNotEqual(initialFailedTask, Auth.GetSigningKeysTask);
        }

        [TestMethod]
        public void RetriesGettingSigningKeysNoMoreThan2Times()
        {
            // Arrange
            var initialFailedTask = Task.FromException<ICollection<SecurityKey>>(new Exception("Something failed"));
            Auth.GetSigningKeysTask = initialFailedTask;

            // Act
            var resultTask = Auth.InitGetSigningKeysTask(1, 2);
            Thread.Sleep(100);

            // Assert
            Assert.AreNotEqual(initialFailedTask, resultTask);
            Assert.AreEqual(initialFailedTask, Auth.GetSigningKeysTask);
        }

        [TestMethod]
        public void CachesSigningKeysAndAutomaticallyRefreshesTheCache()
        {
            // Arrange

            // Just using a shared metadata endpoint, to make the first task succeed
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, "https://login.microsoftonline.com/common");

            // Initializing the key retrieval task so, that it resets itself in 1 second
            var initialTask = Auth.InitGetSigningKeysTask(1);
            Auth.GetSigningKeysTask = initialTask;

            // Resetting the issuer to an invalid value, to make second task fail
            Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, "invalid-issuer");

            // Act
            Thread.Sleep(3000);
            var finalTask = Auth.GetSigningKeysTask;

            // Assert
            Assert.AreNotEqual(initialTask, finalTask);
            Assert.IsTrue(initialTask.IsCompletedSuccessfully);
            Assert.IsTrue(finalTask.IsFaulted);
        }

        [TestMethod]
        public void ExtractsAlternativeConnectionStringNamesFromEnvironmentVariables()
        {
            // Arrange

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALTERNATIVE_CONNECTION_STRING_PREFIX + "one", "123");
            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_ALTERNATIVE_CONNECTION_STRING_PREFIX + "two", "456");
            Environment.SetEnvironmentVariable("NOT_" + EnvVariableNames.DFM_ALTERNATIVE_CONNECTION_STRING_PREFIX + "one", "789");

            // Act

            var connStringNames = Auth.GetAlternativeConnectionStringNames().ToArray();

            // Assert
            Assert.AreEqual(2, connStringNames.Length);
            Assert.IsTrue(connStringNames.Contains("one"));
            Assert.IsTrue(connStringNames.Contains("two"));
        }

        [TestMethod]
        public async Task GetAllowedTaskHubNamesAsyncReturnsNullIfNamesCannotBeFetchedFromStorage()
        {
            // Arrange

            var extensionPoints = new DfmExtensionPoints();

            // Act

            var hubNames = await Auth.GetAllowedTaskHubNamesAsync(extensionPoints);

            // Assert
            Assert.IsNull(hubNames);
        }

        [TestMethod]
        public async Task ReturnsTaskHubNamesAsCaseInsensitiveHashSet()
        {
            // Arrange

            var extensionPoints = new DfmExtensionPoints();

            extensionPoints.GetTaskHubNamesRoutine = async unused => new[] { "MyTaskHub" };

            // Act

            var hubNames = await Auth.GetAllowedTaskHubNamesAsync(extensionPoints);

            // Assert

            Assert.IsTrue(hubNames.Contains("mYtASKhUB"));
        }

        [TestMethod]
        public async Task Returns_DFM_HUB_NAME_AsCaseInsensitiveHashSet()
        {
            // Arrange

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, "MyTaskHub");

            var extensionPoints = new DfmExtensionPoints();

            // Act

            var hubNames = await Auth.GetAllowedTaskHubNamesAsync(extensionPoints);

            // Assert

            Environment.SetEnvironmentVariable(EnvVariableNames.DFM_HUB_NAME, string.Empty);

            Assert.IsTrue(hubNames.Contains("mYtASKhUB"));
        }

        [TestMethod]
        public async Task ReturnsHubNameFromHostJsonAsCaseInsensitiveHashSet()
        {
            // Arrange

            await File.WriteAllTextAsync("./host.json", $"{{\"extensions\":{{\"durableTask\": {{\"hubName\": \"MyTaskHub\"}}}}}}");

            var extensionPoints = new DfmExtensionPoints();

            // Act

            var hubNames = await Auth.GetAllowedTaskHubNamesAsync(extensionPoints);

            // Assert

            File.Delete("./host.json");

            Assert.IsTrue(hubNames.Contains("mYtASKhUB"));
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_ReturnsPrincipalFromRequestIdentities()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost"));
            var identity = new ClaimsIdentity(new[] {
                new Claim("preferred_username", "testuser@example.com")
            }, "TestAuthType");

            request.AddIdentity(identity);
            var settings = new DfmSettings();

            // Act
            var principal = await Auth.GetClaimsPrincipal(request, settings);

            // Assert
            Assert.IsNotNull(principal);
            Assert.IsTrue(principal.Identity.IsAuthenticated);
            Assert.AreEqual("TestAuthType", principal.Identity.AuthenticationType);
            Assert.IsTrue(principal.HasClaim("preferred_username", "testuser@example.com"));
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_IdentityIsNotAuthenticated_ThrowsDfmUnauthorizedException()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost"));
            // Create identity, but don't specify auth type, so it is not authenticated
            var identity = new ClaimsIdentity(new[] {
                new Claim("preferred_username", "testuser@example.com")
            });

            request.AddIdentity(identity);
            var settings = new DfmSettings();

            // Act & Assert
            var ex = await Assert.ThrowsExactlyAsync<DfmUnauthorizedException>(() => Auth.GetClaimsPrincipal(request, settings));
            Assert.AreEqual("No access token provided. Call is rejected.", ex.Message);
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_IdentityIsMissingUserNameClaim_ThrowsDfmUnauthorizedException()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost"));
            // Authenticated identity, but without the required claim
            var identity = new ClaimsIdentity(new[] {
                new Claim("some_other_claim", "some_value")
            }, "TestAuthType");

            request.AddIdentity(identity);
            var settings = new DfmSettings();

            // Act & Assert
            var ex = await Assert.ThrowsExactlyAsync<DfmUnauthorizedException>(() => Auth.GetClaimsPrincipal(request, settings));
            Assert.AreEqual("No access token provided. Call is rejected.", ex.Message);
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_XMsClientPrincipalHeader_ReturnsPrincipalFromHeader()
        {
            string originalSiteName = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME);
            string originalClientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            try
            {
                // Arrange
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, "test-site");
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, "test-client-id");

                var request = new FakeHttpRequestData(new Uri("http://localhost"));

                var clientPrincipal = new
                {
                    auth_typ = "aad",
                    claims = new[]
                    {
                        new { typ = "preferred_username", val = "testuser@example.com" },
                        new { typ = "roles", val = "somerole" }
                    }
                };

                var clientPrincipalJson = JsonConvert.SerializeObject(clientPrincipal);
                var headerValue = Convert.ToBase64String(Encoding.UTF8.GetBytes(clientPrincipalJson));

                request.Headers.Add("x-ms-client-principal", headerValue);

                var settings = new DfmSettings();

                // Act
                var principal = await Auth.GetClaimsPrincipal(request, settings);

                // Assert
                Assert.IsNotNull(principal);
                Assert.AreEqual("aad", principal.Identity.AuthenticationType);
                Assert.IsTrue(principal.HasClaim("preferred_username", "testuser@example.com"));
                Assert.IsTrue(principal.HasClaim("roles", "somerole"));
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, originalSiteName);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, originalClientId);
            }
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_XMsClientPrincipalHeaderNotValid_ThrowsDfmUnauthorizedException()
        {
            string originalSiteName = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME);
            string originalClientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            try
            {
                // Arrange
                // Ensure env vars are not set
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, null);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, null);

                var request = new FakeHttpRequestData(new Uri("http://localhost"));

                request.Headers.Add("x-ms-client-principal", "not-empty");

                var settings = new DfmSettings();

                // Act & Assert
                var ex = await Assert.ThrowsExactlyAsync<DfmUnauthorizedException>(() => Auth.GetClaimsPrincipal(request, settings));
                Assert.AreEqual("The incoming 'x-ms-client-principal' header is not legitimate. Call is rejected.", ex.Message);
            }
            finally
            {
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, originalSiteName);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, originalClientId);
            }
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_XMsClientPrincipalHeaderMalformed_ThrowsDfmUnauthorizedException()
        {
            string originalSiteName = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME);
            string originalClientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            try
            {
                // Arrange
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, "test-site");
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, "test-client-id");

                var request = new FakeHttpRequestData(new Uri("http://localhost"));

                request.Headers.Add("x-ms-client-principal", "this-is-not-base64");

                var settings = new DfmSettings();

                // Act & Assert
                var ex = await Assert.ThrowsExactlyAsync<DfmUnauthorizedException>(() => Auth.GetClaimsPrincipal(request, settings));
                Assert.IsTrue(ex.Message.StartsWith("Failed to parse the 'x-ms-client-principal' header."));
            }
            finally
            {
                // Cleanup
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_SITE_NAME, originalSiteName);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, originalClientId);
            }
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_AuthorizationHeader_ReturnsPrincipalFromToken()
        {
            var originalJwtHandler = Auth.MockedJwtSecurityTokenHandler;
            var originalSigningKeysTask = Auth.GetSigningKeysTask;
            string originalClientId = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID);
            string originalIssuer = Environment.GetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER);
            try
            {
                // Arrange
                var request = new FakeHttpRequestData(new Uri("http://localhost"));

                string userName = "tino@contoso.com";
                string roleName = "my-app-role";
                string audience = "my-audience";
                string issuer = "my-issuer";
                string token = "blah-blah";

                var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] {
                new Claim("preferred_username", userName),
                new Claim("roles", roleName)
            }, "TestAuthType"));

                ICollection<SecurityKey> securityKeys = new SecurityKey[0];
                ValidateTokenDelegate validateTokenDelegate = (string t, TokenValidationParameters p, out SecurityToken st) =>
                {
                    st = null;
                    Assert.AreEqual(token, t);
                };

                SecurityToken st = null;
                var jwtHandlerMoq = new Mock<JwtSecurityTokenHandler>();
                jwtHandlerMoq.Setup(h => h.ValidateToken(It.IsAny<string>(), It.IsAny<TokenValidationParameters>(), out st))
                    .Callback(validateTokenDelegate)
                    .Returns(principal);

                Auth.MockedJwtSecurityTokenHandler = jwtHandlerMoq.Object;
                Auth.GetSigningKeysTask = Task.FromResult(securityKeys);

                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, audience);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, issuer);

                request.Headers.Add("Authorization", "Bearer " + token);
                var settings = new DfmSettings();

                // Act
                var resultPrincipal = await Auth.GetClaimsPrincipal(request, settings);

                // Assert
                Assert.IsNotNull(resultPrincipal);
                Assert.AreSame(principal, resultPrincipal);
                Assert.IsTrue(resultPrincipal.HasClaim("preferred_username", userName));
                Assert.IsTrue(resultPrincipal.HasClaim("roles", roleName));
            }
            finally
            {
                // Cleanup
                Auth.MockedJwtSecurityTokenHandler = originalJwtHandler;
                Auth.GetSigningKeysTask = originalSigningKeysTask;
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_CLIENT_ID, originalClientId);
                Environment.SetEnvironmentVariable(EnvVariableNames.WEBSITE_AUTH_OPENID_ISSUER, originalIssuer);
            }
        }

        [TestMethod]
        public async Task GetClaimsPrincipal_ThrowsWhenNoAuthInfoProvided()
        {
            // Arrange
            var request = new FakeHttpRequestData(new Uri("http://localhost"));
            var settings = new DfmSettings();

            // Act & Assert
            var ex = await Assert.ThrowsExactlyAsync<DfmUnauthorizedException>(() => Auth.GetClaimsPrincipal(request, settings));
            Assert.AreEqual("No access token provided. Call is rejected.", ex.Message);
        }
    }
}
