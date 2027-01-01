using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace LegendaryExplorer.SourceGenerators
{
    /// <summary>
    /// Automatically intercepts every call to <c>System.Windows.MessageBox.Show</c> and
    /// <c>System.Windows.Forms.MessageBox.Show</c> at compile time and redirects it to
    /// <c>LegendaryExplorer.SharedUI.ThemedMessageBox</c> (or <c>LE1GalaxyMapEditor.Theming.EditorMessageBox</c>),
    /// so Light, Dark, and Modern Dark themes apply universally without per-file <c>using</c> aliases.
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class MessageBoxInterceptorGenerator : IIncrementalGenerator
    {
        public const string GeneratedNamespace = "LegendaryExplorer.Generated";
        private const string WpfMessageBoxMetadataName = "System.Windows.MessageBox";
        private const string WinFormsMessageBoxMetadataName = "System.Windows.Forms.MessageBox";
        private const string ThemedMessageBoxMetadataName = "LegendaryExplorer.SharedUI.ThemedMessageBox";
        private const string EditorMessageBoxMetadataName = "LE1GalaxyMapEditor.Theming.EditorMessageBox";

        private static readonly SymbolDisplayFormat FullyQualifiedTypeFormat =
            SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            IncrementalValuesProvider<InterceptedCall> calls = context.SyntaxProvider
                .CreateSyntaxProvider(
                    predicate: static (node, _) => IsPotentialMessageBoxShow(node),
                    transform: static (ctx, ct) => TryCreateInterceptedCall(ctx, ct))
                .Where(static call => call.HasValue)
                .Select(static (call, _) => call!.Value);

            IncrementalValueProvider<TargetHandler> targetHandler = context.CompilationProvider
                .Select(static (compilation, _) => DetectTargetHandler(compilation));

            IncrementalValueProvider<bool> interceptorsEnabled = context.ParseOptionsProvider
                .Combine(context.AnalyzerConfigOptionsProvider)
                .Select(static (pair, _) => IsInterceptorNamespaceEnabled(pair.Left, pair.Right.GlobalOptions));

            IncrementalValueProvider<((ImmutableArray<InterceptedCall> Calls, TargetHandler Target) Left, bool Enabled)> combined =
                calls.Collect().Combine(targetHandler).Combine(interceptorsEnabled);

            context.RegisterSourceOutput(combined, static (spc, source) =>
            {
                if (!source.Enabled || source.Left.Target == TargetHandler.None || source.Left.Calls.IsDefaultOrEmpty)
                {
                    return;
                }

                string? generated = EmitSource(source.Left.Calls, source.Left.Target);
                if (generated is not null)
                {
                    spc.AddSource("MessageBoxInterceptors.g.cs", SourceText.From(generated, Encoding.UTF8));
                }
            });
        }

        private static bool IsPotentialMessageBoxShow(SyntaxNode node) =>
            node is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Show" }
                    or IdentifierNameSyntax { Identifier.ValueText: "Show" }
            };

        private static InterceptedCall? TryCreateInterceptedCall(
            GeneratorSyntaxContext context,
            CancellationToken cancellationToken)
        {
            if (context.Node is not InvocationExpressionSyntax invocation)
            {
                return null;
            }

            if (context.SemanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method
                || !method.IsStatic
                || !string.Equals(method.Name, "Show", StringComparison.Ordinal))
            {
                return null;
            }

            string? containingTypeName = method.ContainingType?.ToDisplayString();
            MessageBoxKind kind;
            if (string.Equals(containingTypeName, WpfMessageBoxMetadataName, StringComparison.Ordinal))
            {
                kind = MessageBoxKind.Wpf;
            }
            else if (string.Equals(containingTypeName, WinFormsMessageBoxMetadataName, StringComparison.Ordinal))
            {
                kind = MessageBoxKind.WinForms;
            }
            else
            {
                return null;
            }

            // Never intercept inside the themed message box implementations themselves.
            ISymbol? enclosingSymbol = context.SemanticModel.GetEnclosingSymbol(invocation.SpanStart, cancellationToken);
            string? enclosingTypeName = enclosingSymbol?.ContainingType?.ToDisplayString();
            if (string.Equals(enclosingTypeName, ThemedMessageBoxMetadataName, StringComparison.Ordinal)
                || string.Equals(enclosingTypeName, EditorMessageBoxMetadataName, StringComparison.Ordinal))
            {
                return null;
            }

#pragma warning disable RSEXPERIMENTAL002
            InterceptableLocation? location = context.SemanticModel.GetInterceptableLocation(invocation, cancellationToken);
#pragma warning restore RSEXPERIMENTAL002
            if (location is null)
            {
                return null;
            }

            string returnType = method.ReturnType.ToDisplayString(FullyQualifiedTypeFormat);
            var paramBuilder = new StringBuilder();
            var paramTypes = new StringBuilder();
            for (int i = 0; i < method.Parameters.Length; i++)
            {
                IParameterSymbol parameter = method.Parameters[i];
                string paramType = parameter.Type.ToDisplayString(FullyQualifiedTypeFormat);
                string paramName = EscapeIdentifier(parameter.Name, i);
                if (i > 0)
                {
                    paramBuilder.Append('|');
                    paramTypes.Append(',');
                }
                paramBuilder.Append(paramType).Append('=').Append(paramName);
                paramTypes.Append(paramType);
            }

            return new InterceptedCall(
                kind,
                location.Version,
                location.Data,
                location.GetDisplayLocation(),
                returnType,
                paramTypes.ToString(),
                paramBuilder.ToString());
        }

        private static TargetHandler DetectTargetHandler(Compilation compilation)
        {
            if (compilation.GetTypeByMetadataName(ThemedMessageBoxMetadataName) is not null)
            {
                return TargetHandler.ThemedMessageBox;
            }

            if (compilation.GetTypeByMetadataName(EditorMessageBoxMetadataName) is not null)
            {
                return TargetHandler.EditorMessageBox;
            }

            return TargetHandler.None;
        }

        private static bool IsInterceptorNamespaceEnabled(
            ParseOptions parseOptions,
            Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions globalOptions)
        {
            if (parseOptions.Features is { Count: > 0 } features)
            {
                if ((features.TryGetValue("InterceptorsNamespaces", out string? featureValue) && ContainsGeneratedNamespace(featureValue))
                    || (features.TryGetValue("InterceptorsPreviewNamespaces", out string? previewValue) && ContainsGeneratedNamespace(previewValue)))
                {
                    return true;
                }
            }

            if (HasNamespace(globalOptions, "build_property.InterceptorsNamespaces"))
            {
                return true;
            }

            return HasNamespace(globalOptions, "build_property.InterceptorsPreviewNamespaces");
        }

        private static bool HasNamespace(
            Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions globalOptions,
            string propertyKey)
        {
            if (!globalOptions.TryGetValue(propertyKey, out string? value))
            {
                return false;
            }

            return ContainsGeneratedNamespace(value);
        }

        private static bool ContainsGeneratedNamespace(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            foreach (string entry in value!.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(entry.Trim(), GeneratedNamespace, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? EmitSource(ImmutableArray<InterceptedCall> calls, TargetHandler targetHandler)
        {
            var grouped = new Dictionary<OverloadKey, List<InterceptedCall>>();
            foreach (InterceptedCall call in calls)
            {
                if (call.Kind == MessageBoxKind.WinForms && targetHandler != TargetHandler.ThemedMessageBox)
                {
                    continue;
                }

                var key = new OverloadKey(call.Kind, call.ReturnType, call.ParameterTypesKey, call.ParametersEncoded);
                if (!grouped.TryGetValue(key, out List<InterceptedCall>? list))
                {
                    list = new List<InterceptedCall>();
                    grouped[key] = list;
                }
                list.Add(call);
            }

            if (grouped.Count == 0)
            {
                return null;
            }

            var sb = new StringBuilder(4096);
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable disable");
            sb.AppendLine();
            sb.AppendLine("namespace System.Runtime.CompilerServices");
            sb.AppendLine("{");
            sb.AppendLine("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]");
            sb.AppendLine("    file sealed class InterceptsLocationAttribute : global::System.Attribute");
            sb.AppendLine("    {");
            sb.AppendLine("        public InterceptsLocationAttribute(int version, string data)");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.Append("namespace ").AppendLine(GeneratedNamespace);
            sb.AppendLine("{");
            sb.AppendLine("    internal static class MessageBoxInterceptors");
            sb.AppendLine("    {");

            int methodIndex = 0;
            foreach (KeyValuePair<OverloadKey, List<InterceptedCall>> pair in grouped
                         .OrderBy(static kvp => kvp.Key.Kind)
                         .ThenBy(static kvp => kvp.Key.ParameterTypesKey, StringComparer.Ordinal))
            {
                OverloadKey key = pair.Key;
                List<InterceptedCall> sites = pair.Value;
                sites.Sort(static (a, b) =>
                {
                    int cmp = string.CompareOrdinal(a.DisplayLocation, b.DisplayLocation);
                    return cmp != 0 ? cmp : string.CompareOrdinal(a.Data, b.Data);
                });

                // Deduplicate identical locations (defensive against partial/duplicate syntax trees).
                var emittedData = new HashSet<string>(StringComparer.Ordinal);
                foreach (InterceptedCall site in sites)
                {
                    string dedupKey = site.Version + ":" + site.Data;
                    if (!emittedData.Add(dedupKey))
                    {
                        continue;
                    }

                    sb.Append("        // ").AppendLine(site.DisplayLocation);
                    sb.Append("        [global::System.Runtime.CompilerServices.InterceptsLocation(")
                      .Append(site.Version)
                      .Append(", \"")
                      .Append(EscapeStringLiteral(site.Data))
                      .AppendLine("\")]");
                }

                List<(string Type, string Name)> parameters = ParseParameters(key.ParametersEncoded);
                string methodName = (key.Kind == MessageBoxKind.Wpf ? "ShowWpf_" : "ShowWinForms_") + methodIndex++;

                sb.Append("        internal static ")
                  .Append(key.ReturnType)
                  .Append(' ')
                  .Append(methodName)
                  .Append('(');

                for (int i = 0; i < parameters.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(parameters[i].Type).Append(' ').Append(parameters[i].Name);
                }
                sb.AppendLine(")");
                sb.AppendLine("        {");

                if (key.Kind == MessageBoxKind.Wpf)
                {
                    string targetType = targetHandler == TargetHandler.ThemedMessageBox
                        ? "global::LegendaryExplorer.SharedUI.ThemedMessageBox"
                        : "global::LE1GalaxyMapEditor.Theming.EditorMessageBox";

                    sb.Append("            return ").Append(targetType).Append(".Show(");
                    for (int i = 0; i < parameters.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(parameters[i].Name);
                    }
                    sb.AppendLine(");");
                }
                else
                {
                    EmitWinFormsForwardCall(sb, parameters);
                }

                sb.AppendLine("        }");
                sb.AppendLine();
            }

            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static void EmitWinFormsForwardCall(StringBuilder sb, List<(string Type, string Name)> parameters)
        {
            string ownerArg = "null";
            string textArg = "string.Empty";
            string captionArg = "string.Empty";
            string buttonsArg = "global::System.Windows.Forms.MessageBoxButtons.OK";
            string iconArg = "global::System.Windows.Forms.MessageBoxIcon.None";
            string defaultButtonArg = "global::System.Windows.Forms.MessageBoxDefaultButton.Button1";
            string optionsArg = "(global::System.Windows.Forms.MessageBoxOptions)0";

            int stringCount = 0;
            foreach ((string type, string name) in parameters)
            {
                if (type == "global::System.Windows.Forms.IWin32Window")
                {
                    ownerArg = name;
                }
                else if (type == "string")
                {
                    if (stringCount == 0) textArg = name;
                    else if (stringCount == 1) captionArg = name;
                    stringCount++;
                }
                else if (type == "global::System.Windows.Forms.MessageBoxButtons")
                {
                    buttonsArg = name;
                }
                else if (type == "global::System.Windows.Forms.MessageBoxIcon")
                {
                    iconArg = name;
                }
                else if (type == "global::System.Windows.Forms.MessageBoxDefaultButton")
                {
                    defaultButtonArg = name;
                }
                else if (type == "global::System.Windows.Forms.MessageBoxOptions")
                {
                    optionsArg = name;
                }
            }

            sb.Append("            return global::LegendaryExplorer.SharedUI.ThemedMessageBox.ShowWinForms(")
              .Append(ownerArg).Append(", ")
              .Append(textArg).Append(", ")
              .Append(captionArg).Append(", ")
              .Append(buttonsArg).Append(", ")
              .Append(iconArg).Append(", ")
              .Append(defaultButtonArg).Append(", ")
              .Append(optionsArg)
              .AppendLine(");");
        }

        private static List<(string Type, string Name)> ParseParameters(string encoded)
        {
            var result = new List<(string Type, string Name)>();
            if (string.IsNullOrEmpty(encoded))
            {
                return result;
            }

            foreach (string part in encoded.Split('|'))
            {
                int sep = part.LastIndexOf('=');
                if (sep > 0 && sep < part.Length - 1)
                {
                    result.Add((part.Substring(0, sep), part.Substring(sep + 1)));
                }
            }

            return result;
        }

        private static string EscapeIdentifier(string name, int index)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "arg" + index;
            }

            return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
        }

        private static string EscapeStringLiteral(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"");

        private enum MessageBoxKind
        {
            Wpf = 0,
            WinForms = 1
        }

        private enum TargetHandler
        {
            None = 0,
            ThemedMessageBox = 1,
            EditorMessageBox = 2
        }

        private readonly struct InterceptedCall : IEquatable<InterceptedCall>
        {
            public InterceptedCall(
                MessageBoxKind kind,
                int version,
                string data,
                string displayLocation,
                string returnType,
                string parameterTypesKey,
                string parametersEncoded)
            {
                Kind = kind;
                Version = version;
                Data = data;
                DisplayLocation = displayLocation;
                ReturnType = returnType;
                ParameterTypesKey = parameterTypesKey;
                ParametersEncoded = parametersEncoded;
            }

            public MessageBoxKind Kind { get; }
            public int Version { get; }
            public string Data { get; }
            public string DisplayLocation { get; }
            public string ReturnType { get; }
            public string ParameterTypesKey { get; }
            public string ParametersEncoded { get; }

            public bool Equals(InterceptedCall other) =>
                Kind == other.Kind
                && Version == other.Version
                && string.Equals(Data, other.Data, StringComparison.Ordinal)
                && string.Equals(DisplayLocation, other.DisplayLocation, StringComparison.Ordinal)
                && string.Equals(ReturnType, other.ReturnType, StringComparison.Ordinal)
                && string.Equals(ParameterTypesKey, other.ParameterTypesKey, StringComparison.Ordinal)
                && string.Equals(ParametersEncoded, other.ParametersEncoded, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is InterceptedCall other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)Kind;
                    hash = (hash * 397) ^ Version;
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Data);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(DisplayLocation);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ReturnType);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ParameterTypesKey);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ParametersEncoded);
                    return hash;
                }
            }
        }

        private readonly struct OverloadKey : IEquatable<OverloadKey>
        {
            public OverloadKey(MessageBoxKind kind, string returnType, string parameterTypesKey, string parametersEncoded)
            {
                Kind = kind;
                ReturnType = returnType;
                ParameterTypesKey = parameterTypesKey;
                ParametersEncoded = parametersEncoded;
            }

            public MessageBoxKind Kind { get; }
            public string ReturnType { get; }
            public string ParameterTypesKey { get; }
            public string ParametersEncoded { get; }

            public bool Equals(OverloadKey other) =>
                Kind == other.Kind
                && string.Equals(ReturnType, other.ReturnType, StringComparison.Ordinal)
                && string.Equals(ParameterTypesKey, other.ParameterTypesKey, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is OverloadKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)Kind;
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ReturnType);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ParameterTypesKey);
                    return hash;
                }
            }
        }
    }
}
