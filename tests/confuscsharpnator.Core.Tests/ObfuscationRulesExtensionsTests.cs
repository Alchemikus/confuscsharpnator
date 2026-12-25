using confuscsharpnator.Core.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace confuscsharpnator.Core.Tests
{
    public class ObfuscationRulesExtensionsTests
    {
        #region Happy Path

        [Fact]
        [Trait("Category", "HappyPath")]
        public void HappyPath_ShouldApplyFeature_WhenNoAttributes_FollowsUiSelection()
        {
            var compilation = CreateCompilation("""
                namespace Demo;
                public class Sample { public void Run() { } }
                """);

            Assert.True(compilation.Assembly.ShouldApplyFeature("Packing_and_Compression", isEnabledInUi: true));
            Assert.False(compilation.Assembly.ShouldApplyFeature("Packing_and_Compression", isEnabledInUi: false));
        }

        [Fact]
        [Trait("Category", "HappyPath")]
        public void HappyPath_GetFeatureOption_ReadsSelfContainedOption_WithoutTriggeringExclusion()
        {
            var compilation = CreateCompilation("""
                using System.Reflection;
                [assembly: Obfuscation(Feature = "Packing_and_Compression:SelfContained=false")]
                namespace Demo;
                public class Sample { }
                """);

            Assert.Equal("false", compilation.Assembly.GetFeatureOption("Packing_and_Compression", "SelfContained"));
            // Default Exclude = true on the option attribute must NOT disable the pass itself.
            Assert.Null(compilation.Assembly.GetFeatureExclusionOverride("Packing_and_Compression"));
            Assert.True(compilation.Assembly.ShouldApplyFeature("Packing_and_Compression", isEnabledInUi: true));
        }

        #endregion

        #region Edge Cases & Precedence Rules

        [Fact]
        public void ShouldApplyFeature_WhenAssemblyExcludesAll_ButIncludesSpecificFeature_SpecificWins()
        {
            var compilation = CreateCompilation("""
                using System.Reflection;
                [assembly: Obfuscation(Feature = "all", Exclude = true)]
                [assembly: Obfuscation(Feature = "Packing_and_Compression", Exclude = false)]
                namespace Demo;
                public class Sample { }
                """);

            Assert.True(compilation.Assembly.ShouldApplyFeature("Packing_and_Compression", isEnabledInUi: false));
            Assert.False(compilation.Assembly.ShouldApplyFeature("Rename", isEnabledInUi: true));
        }

        [Fact]
        public void ShouldApplyFeature_WhenExcludedAtHigherLevel_AndIncludedAtLowerLevel_LowerOverrides()
        {
            var compilation = CreateCompilation("""
                using System.Reflection;
                [assembly: Obfuscation(Feature = "all", Exclude = true, ApplyToMembers = true)]
                namespace Demo;

                [Obfuscation(Feature = "Rename", Exclude = false, ApplyToMembers = true)]
                public class Sample
                {
                    public void IncludedMethod() { }

                    [Obfuscation(Feature = "Rename", Exclude = true)]
                    public void ExcludedMethod() { }
                }
                """);

            var sampleType = compilation.GetTypeByMetadataName("Demo.Sample")!;
            var includedMethod = sampleType.GetMembers("IncludedMethod").Single();
            var excludedMethod = sampleType.GetMembers("ExcludedMethod").Single();

            Assert.False(compilation.Assembly.ShouldApplyFeature("Rename", isEnabledInUi: true));
            Assert.True(sampleType.ShouldApplyFeature("Rename", isEnabledInUi: false));
            Assert.True(includedMethod.ShouldApplyFeature("Rename", isEnabledInUi: false));
            Assert.False(excludedMethod.ShouldApplyFeature("Rename", isEnabledInUi: true));
        }

        [Fact]
        public void ShouldApplyFeature_WhenApplyToMembersIsFalse_AppliesOnlyToDirectSymbol()
        {
            var compilation = CreateCompilation("""
                using System.Reflection;
                namespace Demo;

                [Obfuscation(Feature = "Rename", Exclude = true, ApplyToMembers = false)]
                public class Sample
                {
                    public void ChildMethod() { }
                }
                """);

            var sampleType = compilation.GetTypeByMetadataName("Demo.Sample")!;
            var childMethod = sampleType.GetMembers("ChildMethod").Single();

            Assert.False(sampleType.ShouldApplyFeature("Rename", isEnabledInUi: true));
            Assert.True(childMethod.ShouldApplyFeature("Rename", isEnabledInUi: true));
            Assert.False(childMethod.ShouldApplyFeature("Rename", isEnabledInUi: false));
        }

        [Fact]
        public void ShouldApplyFeature_SpecificAncestorRule_BeatsGeneralAllRuleOnChild()
        {
            var compilation = CreateCompilation("""
                using System.Reflection;
                [assembly: Obfuscation(Feature = "Rename", Exclude = true, ApplyToMembers = true)]
                namespace Demo;

                [Obfuscation(Feature = "all", Exclude = false, ApplyToMembers = true)]
                public class Sample { }
                """);

            var sampleType = compilation.GetTypeByMetadataName("Demo.Sample")!;

            // Specific feature rule always has precedence over "all".
            Assert.False(sampleType.ShouldApplyFeature("Rename", isEnabledInUi: true));
            Assert.True(sampleType.ShouldApplyFeature("StringEncryption", isEnabledInUi: false));
        }

        [Fact]
        public void ShouldApplyFeature_WhenSymbolOrFeatureIsNullOrEmpty_FallsBackToUiSelection()
        {
            ISymbol? nullSymbol = null;

            Assert.True(nullSymbol.ShouldApplyFeature("Rename", isEnabledInUi: true));
            Assert.False(nullSymbol.ShouldApplyFeature("Rename", isEnabledInUi: false));
            Assert.Null(nullSymbol.GetFeatureOption("Rename", "Key"));
        }

        #endregion

        #region Helper Methods

        private static CSharpCompilation CreateCompilation(string sourceCode)
        {
            var syntaxTree = CSharpSyntaxTree.ParseText(sourceCode);
            var references = new MetadataReference[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Reflection.ObfuscationAttribute).Assembly.Location)
            };

            return CSharpCompilation.Create(
                "TestAssembly",
                [syntaxTree],
                references,
                new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        }

        #endregion
    }
}
