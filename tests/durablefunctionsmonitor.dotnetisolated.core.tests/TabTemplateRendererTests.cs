// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using DurableFunctionsMonitor.DotNetIsolated;
using Microsoft.DurableTask.Client;
using Newtonsoft.Json.Linq;
using System;

namespace durablefunctionsmonitor.dotnetisolated.core.tests
{
    /// <summary>
    /// The custom tab liquid templates read an instance's details, whose Input, Output, CustomStatus and History are
    /// Newtonsoft JTokens. These pin what such a template can reach, so a change of the Fluid engine cannot quietly
    /// turn a user's tab into an empty page.
    /// </summary>
    [TestClass]
    public class TabTemplateRendererTests
    {
        private static DurableOrchestrationStatus Model() => new DurableOrchestrationStatus
        {
            Name = "ProcessOrder",
            InstanceId = "order-42",
            RuntimeStatus = OrchestrationRuntimeStatus.Completed,
            Input = JObject.Parse("{ \"customer\": { \"name\": \"Ada\", \"tier\": 3 }, \"items\": [ { \"sku\": \"A1\" }, { \"sku\": \"B2\" } ], \"express\": true }"),
            Output = new JValue("shipped"),
            CustomStatus = JObject.Parse("{ \"step\": \"done\" }"),
        };

        [TestMethod]
        public void RendersPlainPropertiesOfTheModel()
        {
            string result = TabTemplateRenderer.Render("{{ Name }}/{{ InstanceId }}", Model());

            Assert.AreEqual("ProcessOrder/order-42", result);
        }

        [TestMethod]
        public void ReadsFieldsOfJObjectsByName()
        {
            string result = TabTemplateRenderer.Render("{{ Input.customer.name }} {{ Input.customer.tier }} {{ CustomStatus.step }}", Model());

            Assert.AreEqual("Ada 3 done", result);
        }

        [TestMethod]
        public void UnwrapsJValuesIntoTheirValues()
        {
            string result = TabTemplateRenderer.Render("{{ Output }}|{% if Input.express %}express{% endif %}|{{ Input.customer.tier | plus: 1 }}", Model());

            Assert.AreEqual("shipped|express|4", result);
        }

        [TestMethod]
        public void IteratesOverJArrays()
        {
            string result = TabTemplateRenderer.Render("{% for item in Input.items %}[{{ item.sku }}]{% endfor %}", Model());

            Assert.AreEqual("[A1][B2]", result);
        }

        [TestMethod]
        public void RendersAMissingFieldAsEmpty()
        {
            string result = TabTemplateRenderer.Render("<{{ Input.nothing.here }}>", Model());

            Assert.AreEqual("<>", result);
        }

        [TestMethod]
        public void ThrowsOnATemplateThatDoesNotParse()
        {
            // The endpoint turns this into a 400 with the message
            Assert.ThrowsExactly<Fluid.ParseException>(() => TabTemplateRenderer.Render("{% if %}", Model()));
        }
    }
}
