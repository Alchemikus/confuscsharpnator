using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Extensions
{
    /// <summary>
    /// Evaluates <c>[Obfuscation]</c> (<see cref="System.Reflection.ObfuscationAttribute"/>) rules
    /// across the Roslyn symbol hierarchy (assembly, containing types, and target members).
    /// </summary>
    public static class ObfuscationRulesExtensions
    {
        private const string ObfuscationAttributeMetadataName = "System.Reflection.ObfuscationAttribute";
        private const string AllFeatureName = "all";

        private readonly record struct ParsedObfuscationRule(
            string Feature,
            bool Exclude,
            bool ApplyToMembers);

        /// <summary>
        /// Evaluates whether a specific obfuscation feature should be excluded for a given symbol,
        /// based on the <c>[Obfuscation]</c> attributes applied to it or its parent structures.
        /// </summary>
        /// <param name="symbol">The Roslyn <see cref="ISymbol"/> (assembly, type, method, property, etc.) to evaluate.</param>
        /// <param name="featureName">The name of the obfuscation feature (e.g., <c>"Packing_and_Compression"</c>, <c>"Rename"</c>).</param>
        /// <returns>
        /// <see langword="true"/> if the feature is explicitly excluded by the developer in code; otherwise, <see langword="false"/>.
        /// </returns>
        public static bool IsFeatureExcluded(this ISymbol? symbol, string featureName)
        {
            return symbol.GetFeatureExclusionOverride(featureName) == true;
        }

        /// <summary>
        /// Determines whether an obfuscation feature should be applied to the specified symbol,
        /// combining the UI checkbox selection with any code-level <c>[Obfuscation]</c> overrides.
        /// </summary>
        /// <param name="symbol">The Roslyn <see cref="ISymbol"/> to evaluate.</param>
        /// <param name="featureName">The name of the obfuscation feature.</param>
        /// <param name="isEnabledInUi">Whether the feature checkbox was enabled by the user in the UI.</param>
        /// <returns>
        /// <see langword="true"/> if the feature should be applied to <paramref name="symbol"/>; otherwise, <see langword="false"/>.
        /// Code-level <c>Exclude = false</c> enables the feature even when <paramref name="isEnabledInUi"/> is <see langword="false"/>.
        /// </returns>
        public static bool ShouldApplyFeature(this ISymbol? symbol, string featureName, bool isEnabledInUi)
        {
            bool? exclusionOverride = symbol.GetFeatureExclusionOverride(featureName);
            return exclusionOverride.HasValue ? !exclusionOverride.Value : isEnabledInUi;
        }

        /// <summary>
        /// Computes the tri-state exclusion override from <c>[Obfuscation]</c> attributes on <paramref name="symbol"/>
        /// and its enclosing hierarchy.
        /// </summary>
        /// <remarks>
        /// Precedence rules:
        /// <list type="number">
        ///   <item>
        ///     <description>
        ///       Attributes targeting a specific <paramref name="featureName"/> always take precedence over
        ///       general <c>Feature = "all"</c> attributes.
        ///     </description>
        ///   </item>
        ///   <item>
        ///     <description>
        ///       Within the same specificity (<paramref name="featureName"/> or <c>"all"</c>),
        ///       innermost (closest) symbols override enclosing ancestors.
        ///     </description>
        ///   </item>
        ///   <item>
        ///     <description>
        ///       Ancestor attributes are inherited only when <c>ApplyToMembers = true</c> (the default).
        ///       Direct attributes on <paramref name="symbol"/> always apply regardless of <c>ApplyToMembers</c>.
        ///     </description>
        ///   </item>
        /// </list>
        /// </remarks>
        /// <param name="symbol">The Roslyn <see cref="ISymbol"/> to evaluate.</param>
        /// <param name="featureName">The name of the obfuscation feature.</param>
        /// <returns>
        /// <see langword="true"/> if explicitly excluded (<c>Exclude = true</c>),
        /// <see langword="false"/> if explicitly included (<c>Exclude = false</c>),
        /// or <see langword="null"/> if no applicable attribute matches.
        /// </returns>
        public static bool? GetFeatureExclusionOverride(this ISymbol? symbol, string featureName)
        {
            if (symbol == null || string.IsNullOrWhiteSpace(featureName))
            {
                return null;
            }

            string normalizedFeature = featureName.Trim();
            var hierarchy = BuildSymbolHierarchy(symbol);

            bool? specificMatch = null;
            bool? allMatch = null;

            for (int level = 0; level < hierarchy.Count; level++)
            {
                bool isDirectTarget = level == 0;
                var rules = GetApplicableRules(hierarchy[level], isDirectTarget);

                // Search for the closest specific match (last attribute wins if multiple exist on the same symbol).
                if (!specificMatch.HasValue)
                {
                    bool? levelSpecific = null;
                    foreach (var rule in rules)
                    {
                        if (rule.Feature.Equals(normalizedFeature, StringComparison.OrdinalIgnoreCase))
                        {
                            levelSpecific = rule.Exclude;
                        }
                    }

                    if (levelSpecific.HasValue)
                    {
                        specificMatch = levelSpecific;
                        // A specific match at the closest level cannot be beaten by any ancestor or "all" rule.
                        break;
                    }
                }

                // Track the closest general "all" match as a fallback if no specific match is found anywhere.
                if (!allMatch.HasValue)
                {
                    bool? levelAll = null;
                    foreach (var rule in rules)
                    {
                        if (rule.Feature.Equals(AllFeatureName, StringComparison.OrdinalIgnoreCase))
                        {
                            levelAll = rule.Exclude;
                        }
                    }

                    if (levelAll.HasValue)
                    {
                        allMatch = levelAll;
                    }
                }
            }

            return specificMatch ?? allMatch;
        }

        /// <summary>
        /// Reads an option value encoded in a <c>[Obfuscation(Feature = ...)]</c> attribute on <paramref name="symbol"/>
        /// or its enclosing hierarchy.
        /// Supported formats: <c>"&lt;featureName&gt;:&lt;optionKey&gt;=&lt;value&gt;"</c>,
        /// <c>"all:&lt;optionKey&gt;=&lt;value&gt;"</c>, or <c>"&lt;optionKey&gt;=&lt;value&gt;"</c>.
        /// </summary>
        /// <param name="symbol">The Roslyn <see cref="ISymbol"/> to inspect.</param>
        /// <param name="featureName">The name of the obfuscation feature.</param>
        /// <param name="optionKey">The option key to look up (e.g., <c>"SelfContained"</c>).</param>
        /// <returns>The option value if specified; otherwise, <see langword="null"/>.</returns>
        public static string? GetFeatureOption(this ISymbol? symbol, string featureName, string optionKey)
        {
            if (symbol == null || string.IsNullOrWhiteSpace(featureName) || string.IsNullOrWhiteSpace(optionKey))
            {
                return null;
            }

            string normalizedFeature = featureName.Trim();
            string normalizedKey = optionKey.Trim();
            var hierarchy = BuildSymbolHierarchy(symbol);

            string? specificOption = null;
            string? generalOption = null;

            for (int level = 0; level < hierarchy.Count; level++)
            {
                bool isDirectTarget = level == 0;
                var rules = GetApplicableRules(hierarchy[level], isDirectTarget);

                if (specificOption == null)
                {
                    string? levelSpecific = null;
                    foreach (var rule in rules)
                    {
                        if (TryParseOption(rule.Feature, out string? targetFeature, out string key, out string value) &&
                            key.Equals(normalizedKey, StringComparison.OrdinalIgnoreCase) &&
                            targetFeature != null &&
                            targetFeature.Equals(normalizedFeature, StringComparison.OrdinalIgnoreCase))
                        {
                            levelSpecific = value;
                        }
                    }

                    if (levelSpecific != null)
                    {
                        specificOption = levelSpecific;
                        break;
                    }
                }

                if (generalOption == null)
                {
                    string? levelGeneral = null;
                    foreach (var rule in rules)
                    {
                        if (TryParseOption(rule.Feature, out string? targetFeature, out string key, out string value) &&
                            key.Equals(normalizedKey, StringComparison.OrdinalIgnoreCase) &&
                            (targetFeature == null || targetFeature.Equals(AllFeatureName, StringComparison.OrdinalIgnoreCase)))
                        {
                            levelGeneral = value;
                        }
                    }

                    if (levelGeneral != null)
                    {
                        generalOption = levelGeneral;
                    }
                }
            }

            return specificOption ?? generalOption;
        }

        private static List<ISymbol> BuildSymbolHierarchy(ISymbol symbol)
        {
            var hierarchy = new List<ISymbol>();
            ISymbol? current = symbol;

            while (current != null)
            {
                if (current is not INamespaceSymbol && current is not IModuleSymbol)
                {
                    hierarchy.Add(current);
                }

                if (current is IAssemblySymbol)
                {
                    break;
                }

                current = current.ContainingSymbol ?? current.ContainingAssembly;
            }

            if (hierarchy.Count == 0 || hierarchy[^1] is not IAssemblySymbol)
            {
                if (symbol.ContainingAssembly != null)
                {
                    hierarchy.Add(symbol.ContainingAssembly);
                }
            }

            return hierarchy;
        }

        private static List<ParsedObfuscationRule> GetApplicableRules(ISymbol symbol, bool isDirectTarget)
        {
            var rules = new List<ParsedObfuscationRule>();

            foreach (AttributeData attribute in symbol.GetAttributes())
            {
                if (!IsObfuscationAttribute(attribute))
                {
                    continue;
                }

                string feature = AllFeatureName;
                bool exclude = true;
                bool applyToMembers = true;

                foreach (var namedArg in attribute.NamedArguments)
                {
                    if (namedArg.Key.Equals("Feature", StringComparison.Ordinal) &&
                        namedArg.Value.Value is string featureValue &&
                        !string.IsNullOrWhiteSpace(featureValue))
                    {
                        feature = featureValue.Trim();
                    }
                    else if (namedArg.Key.Equals("Exclude", StringComparison.Ordinal) &&
                             namedArg.Value.Value is bool excludeValue)
                    {
                        exclude = excludeValue;
                    }
                    else if (namedArg.Key.Equals("ApplyToMembers", StringComparison.Ordinal) &&
                             namedArg.Value.Value is bool applyValue)
                    {
                        applyToMembers = applyValue;
                    }
                }

                if (isDirectTarget || applyToMembers)
                {
                    rules.Add(new ParsedObfuscationRule(feature, exclude, applyToMembers));
                }
            }

            return rules;
        }

        private static bool IsObfuscationAttribute(AttributeData attribute)
        {
            var attributeClass = attribute.AttributeClass;
            if (attributeClass == null)
            {
                return false;
            }

            return attributeClass.ToDisplayString().Equals(ObfuscationAttributeMetadataName, StringComparison.Ordinal);
        }

        private static bool TryParseOption(string featureString, out string? targetFeature, out string key, out string value)
        {
            targetFeature = null;
            key = string.Empty;
            value = string.Empty;

            int equalsIndex = featureString.IndexOf('=');
            if (equalsIndex <= 0 || equalsIndex >= featureString.Length - 1)
            {
                return false;
            }

            string leftSide = featureString[..equalsIndex].Trim();
            string rightSide = featureString[(equalsIndex + 1)..].Trim();

            if (string.IsNullOrEmpty(leftSide) || string.IsNullOrEmpty(rightSide))
            {
                return false;
            }

            int colonIndex = leftSide.IndexOf(':');
            if (colonIndex >= 0)
            {
                string prefix = leftSide[..colonIndex].Trim();
                string optionKey = leftSide[(colonIndex + 1)..].Trim();

                if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(optionKey))
                {
                    return false;
                }

                targetFeature = prefix;
                key = optionKey;
                value = rightSide;
                return true;
            }

            key = leftSide;
            value = rightSide;
            return true;
        }
    }
}
