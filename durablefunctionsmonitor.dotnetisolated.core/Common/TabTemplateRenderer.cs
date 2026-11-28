// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

using Fluid;
using Fluid.Values;
using Newtonsoft.Json.Linq;

namespace DurableFunctionsMonitor.DotNetIsolated
{
    /// <summary>
    /// Renders the custom tab liquid templates ("[Tab Name].[EntityTypeName].liquid") against an instance's details.
    /// </summary>
    internal static class TabTemplateRenderer
    {
        // Both are thread-safe and expensive to create (Fluid 3 made TemplateOptions immutable), so they are built once.
        private static readonly FluidParser Parser = new FluidParser();

        // An instance's Input, Output, CustomStatus and History are Newtonsoft JTokens: JObjects are walked by field name,
        // and JValues are unwrapped into the .NET value they hold, so that "{{ Input.foo.bar }}" reads like any other model.
        private static readonly TemplateOptions Options = new TemplateOptionsBuilder()
            .ConfigureMemberAccess(strategy => strategy.Register<JObject, object>((obj, fieldName) => obj[fieldName]))
            .AddValueConverter(x => x is JObject obj ? new JObjectValue(obj) : null)
            .AddValueConverter(x => x is JValue val ? val.Value : null)
            .Build();

        // Without it a JObject, being an IEnumerable of its JProperties, would become a Liquid array. As an object it gets
        // its fields through the accessor registered above. (Fluid 3 made ObjectValue's constructor internal; this is the
        // wrapper it documents for that.)
        private sealed class JObjectValue : ObjectValueBase
        {
            public JObjectValue(JObject value) : base(value)
            {
            }
        }

        /// <summary>
        /// Parses <paramref name="templateCode"/> and renders it with <paramref name="model"/> as the template's root.
        /// Throws <see cref="ParseException"/> when the template does not parse.
        /// </summary>
        internal static string Render(string templateCode, object model)
        {
            var template = Parser.Parse(templateCode);
            return template.Render(new TemplateContext(model, Options));
        }
    }
}
