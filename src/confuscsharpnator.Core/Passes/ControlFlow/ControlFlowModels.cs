using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace confuscsharpnator.Core.Passes.ControlFlow
{


    /// <summary>
    /// Zmienna lokalna przenoszona na samą górę metody (Variable Hoisting).
    /// </summary>
    internal sealed record HoistedVariable(string type, string Name, bool UseNullForgiving);



    /// <summary>
    /// Blok podstawowy (Basic Block) - ciąg instrukcji wykonywanych liniowo
    /// bez skoków w środku.
    /// </summary>
    internal sealed class BasicBlock
    {
        public int StateId { get; }
        public List<StatementSyntax> Statements { get; } = new();
        public BlockTerminator Terminator { get; set; } = new TerminatedTerminator();

        public BasicBlock(int stateId)
        {
            StateId = stateId;
        }
    }



    internal abstract class BlockTerminator { }



    internal sealed class UnconditionalJumpTerminator: BlockTerminator
    {
        public int TargetState { get; }
        public UnconditionalJumpTerminator(int targetState) => TargetState = targetState;
    }


    internal sealed class ConditionalJumpTerminator: BlockTerminator
    {
        public ExpressionSyntax Condition { get; }
        public int TrueState { get; }
        public int FalseState { get; }


        public ConditionalJumpTerminator(ExpressionSyntax condition, int trueState, int falseState)
        {
            Condition = condition;
            TrueState = trueState;
            FalseState = falseState;
        }
    }




    /// <summary>
    /// Blok kończy się instrukcją return lub throw (nie ma skoku do kolejnego stanu).
    /// </summary>
    internal sealed class TerminatedTerminator : BlockTerminator { }




    /// <summary>
    /// Pilnuje, aby nowe nazwy zmiennych nie kolidowały z istniejącymi identyfikatorami wewnątrz metody.
    /// </summary>
    internal static class ControlFlowIdentifiers
    {
        public static HashSet<string> CollectFrom(MethodDeclarationSyntax node)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);

            foreach(SyntaxToken token in node.DescendantTokens())
            {   
                if(token.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.IdentifierToken))
                {
                    names.Add(token.Text);
                }
            }

            return names;
        }





        public static string GenerateUnique(HashSet<string> usedNames, string prefix)
        {
            int counter = 0;
            string candidate;
            do
            {
                candidate = counter == 0 ? prefix : $"{prefix}_{counter}";
                counter++;
            }
            while (!usedNames.Add(candidate));

            return candidate;
        }
    }


}
