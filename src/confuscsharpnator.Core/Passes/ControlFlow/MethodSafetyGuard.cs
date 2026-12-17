using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace confuscsharpnator.Core.Passes.ControlFlow
{

    /// <summary>
    /// Weryfikuje, czy metodę można przekształcić w maszynę stanów bez łamania reguł kompilatora C#.
    /// </summary>

    internal static class MethodSafetyGuard
    {
        public static bool CanObfuscate(MethodDeclarationSyntax node, IMethodSymbol methodSymbol)
        {
            //Metody abstrakcyjne, extern, interfejsowe i partial bez implementacji
            if(node.Body == null && node.ExpressionBody == null)
            {
                return false;
            }

            //Metody asynchroniczne, unsafe
            if (node.Modifiers.Any(SyntaxKind.AsyncKeyword) || node.Modifiers.Any(SyntaxKind.UnsafeKeyword))
            {
                return false;
            }

            //Parametry out
            if (node.ParameterList.Parameters.Any(p => p.Modifiers.Any(SyntaxKind.OutKeyword)))
            {
                return false;
            }

            if (node.Body != null && node.Body.Statements.Count == 0)
            {
                return false;
            }

            SyntaxNode syntaxToInspect = (SyntaxNode?)node.Body ?? node.ExpressionBody!;

            foreach(SyntaxNode descendant in syntaxToInspect.DescendantNodesAndSelf())
            {

                switch(descendant)
                {
                    case TryStatementSyntax:
                    case LockStatementSyntax:
                    case UsingStatementSyntax:
                    case FixedStatementSyntax:
                    case CheckedStatementSyntax:
                    case UnsafeStatementSyntax:
                        return false;


                    //Deklaracje using var oraz lokalne const
                    case LocalDeclarationStatementSyntax local when local.UsingKeyword != default || local.Modifiers.Any(SyntaxKind.ConstKeyword):
                        return false;

                    //Generatory (yield return / yield break)
                    case YieldStatementSyntax:
                        return false;


                    //Istniejące goto/etykiety oraz wewnętrzne switch
                    case GotoStatementSyntax:
                    case LabeledStatementSyntax:
                    case SwitchStatementSyntax:
                        return false;


                    //Funkcje lokalne i lambdy
                    case LocalFunctionStatementSyntax:
                    case AnonymousFunctionExpressionSyntax:
                        return false;


                    //await, stackalloc, zmienne referencyjne
                    case AwaitExpressionSyntax:
                    case StackAllocArrayCreationExpressionSyntax:
                    case ImplicitStackAllocArrayCreationExpressionSyntax:
                    case RefTypeSyntax:
                    case RefExpressionSyntax:
                        return false;


                    //Deklaracje wewnątrz wyrażeń (np. out var x, is string s)
                    case DeclarationExpressionSyntax:
                    case DeclarationPatternSyntax:
                    case VarPatternSyntax:
                        return false;

                    //nameof(zmienna)
                    case InvocationExpressionSyntax inv
                        when inv.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" }:
                        return false;

                }
            }

            return !methodSymbol.IsAsync;
        }


        /// <summary>
        /// Zamienia metodę (=> expr) na blok z return/throw/wyrażeniem,
        /// aby kolejne etapy działały tak samo na BlockSyntax.
        /// </summary>
        public static BlockSyntax WrapExpressionBodyInBlock(ExpressionSyntax expression, bool returnsVoid)
        {
            StatementSyntax statement = expression switch
            {
                ThrowExpressionSyntax throwExpr => SyntaxFactory.ThrowStatement(throwExpr.Expression),
                _ when returnsVoid => SyntaxFactory.ExpressionStatement(expression),
                _ => SyntaxFactory.ReturnStatement(expression)
            };

            return SyntaxFactory.Block(statement);
        }
    }
}
