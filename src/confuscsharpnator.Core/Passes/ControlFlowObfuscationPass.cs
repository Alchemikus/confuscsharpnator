using confuscsharpnator.Core.Abstractions;
using confuscsharpnator.Core.Models;
using Microsoft.CodeAnalysis;

namespace confuscsharpnator.Core.Passes
{
    internal class ControlFlowObfuscationPass : IObfuscatorStep
    {
        public string Name => "ControlFlow";
        public string DisplayName => "Zaciemnienie przepływu sterowania";
        public bool IsEnabledByDefault => true;
        public uint ExecutionOrder => 30;

        private readonly int?  _seed;



        public ControlFlowObfuscationPass() : this(seed: null)
        {
        }


        //Seed do unit testów
        public ControlFlowObfuscationPass(int? seed)
        {
            _seed = seed;
        }



        public Solution Process(Solution solution, ObfuscationContext context)
        {
            ArgumentNullException.ThrowIfNull(solution);
            ArgumentNullException.ThrowIfNull(context);

            Solution updatedSolution = solution;


            //Generowanie losowego seed
            Random? seedGenerator = _seed.HasValue ? new Random(_seed.Value) : null;

            //Przejdź po oryginalnym solution
            foreach(Project project in solution.Projects)
            {
                if(project.Language != LanguageNames.CSharp)
                {
                    continue;
                }

                foreach(Document document in project.Documents)
                {

                    if (!document.SupportsSyntaxTree)
                    {
                        continue;
                    }

                    SyntaxNode? root = document.GetSyntaxRootAsync().GetAwaiter().GetResult();
                    SemanticModel? semanticModel = document.GetSemanticModelAsync().GetAwaiter().GetResult();

                    if(root == null || semanticModel == null)
                    {
                        continue;
                    }

                    int? documentSeed = seedGenerator?.Next();


                    var rewriter = new ControlFlowObfuscationRewriter(context, semanticModel, documentSeed);

                    SyntaxNode? transformedRoot = rewriter.Visit(root);

                    //Update solution
                    if (transformedRoot != null && !ReferenceEquals(transformedRoot, root))
                    {
                        updatedSolution = updatedSolution.WithDocumentSyntaxRoot(document.Id, transformedRoot);
                    }

                }
            }
            return updatedSolution;
        }
    }
}
