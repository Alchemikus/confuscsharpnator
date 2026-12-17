using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace confuscsharpnator.Core.Passes.ControlFlow
{

    /// <summary>
    /// Robi Variable Hoisting: zbiera zmienne lokalne z ciała metody,
    /// rozwiązuje konflikty nazw na poziomie symboli Roslyna i zamienia deklaracje na przypisania.
    /// </summary>
    internal static class VariableHoister
    {
        public static bool TryHoist(
             MethodDeclarationSyntax method,
             BlockSyntax body,
             SemanticModel semanticModel,
             HashSet<string> usedNames,
             out List<HoistedVariable> hoistedVariables,
             out BlockSyntax rewrittenBody)
        {
            hoistedVariables = new List<HoistedVariable>();
            rewrittenBody = body;

            var hoistedSymbols = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
            var renameMap = new Dictionary<ILocalSymbol, string>(SymbolEqualityComparer.Default);

            //Nazwy zajęte w najwyższym zasięgu metody np parametry
            var topLevelNames = new HashSet<string>(StringComparer.Ordinal);

           
            foreach(ParameterSyntax parameter in method.ParameterList.Parameters)
            {
                topLevelNames.Add(parameter.Identifier.Text);
            }

            var declarators = new List<VariableDeclaratorSyntax>();

            CollectHoistableDeclarators(body, declarators);

            foreach(VariableDeclaratorSyntax declarator in declarators)
            {

                if (semanticModel.GetDeclaredSymbol(declarator) is not ILocalSymbol localSymbol)
                {
                    return false;
                }

                ITypeSymbol type = localSymbol.Type;

                //Pomiń typy anonimowe, ref struct (np. Span<T>), ref
                if (type.TypeKind == TypeKind.Error
                    || type.IsAnonymousType
                    || type.IsRefLikeType
                    || localSymbol.IsRef)
                {
                    return false;
                }

                string originalName = declarator.Identifier.Text;
                string finalName = originalName;

                //Kolizja nazw (np. dwie pętle for (int i = 0; ...))
                if(topLevelNames.Contains(originalName))
                {
                    finalName = ControlFlowIdentifiers.GenerateUnique(usedNames, $"{originalName}_cf");

                    renameMap[localSymbol] = finalName;
                }

                topLevelNames.Add(finalName);
                hoistedSymbols.Add(localSymbol);


                string fullTypeName = type.ToDisplayString(
                    SymbolDisplayFormat.FullyQualifiedFormat
                        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

                //Dla typów referencyjnych i generycznych
                hoistedVariables.Add(new HoistedVariable(fullTypeName, finalName, UseNullForgiving: !type.IsValueType));


            }

            var rewriter = new HoistingRewriter(semanticModel, hoistedSymbols, renameMap);
            rewrittenBody = (BlockSyntax?)rewriter.Visit(body) ?? body;
            return true;
        }


        private static void CollectHoistableDeclarators(SyntaxNode node, List<VariableDeclaratorSyntax> target)
        {
            //Pomiń foreach
            if (node is ForEachStatementSyntax)
            {
                return;
            }

            if (node is LocalDeclarationStatementSyntax localDecl)
            {
                target.AddRange(localDecl.Declaration.Variables);
                return;
            }


            if (node is ForStatementSyntax forStmt)
            {
                if (forStmt.Declaration != null)
                {
                    target.AddRange(forStmt.Declaration.Variables);
                }

                CollectHoistableDeclarators(forStmt.Statement, target);
                return;
            }


            foreach (SyntaxNode child in node.ChildNodes())
            {
                CollectHoistableDeclarators(child, target);
            }
        }



        /// <summary>
        /// Działa na oryginalnym AST (zgodnym z SemanticModel),
        /// zamienia deklaracje na przypisania i aktualizuje odwołania po symbolu ILocalSymbol.
        /// </summary
        private sealed class HoistingRewriter : CSharpSyntaxRewriter
        {
            private readonly SemanticModel _semanticModel;
            private readonly HashSet<ILocalSymbol> _hoistedSymbols;
            private readonly Dictionary<ILocalSymbol, string> _renameMap;

            public HoistingRewriter(
                SemanticModel semanticModel,
                HashSet<ILocalSymbol> hoistedSymbols,
                Dictionary<ILocalSymbol, string> renameMap)
            {
                _semanticModel = semanticModel;
                _hoistedSymbols = hoistedSymbols;
                _renameMap = renameMap;
            }


            public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
            {
                if (_semanticModel.GetSymbolInfo(node).Symbol is ILocalSymbol localSymbol && _renameMap.TryGetValue(localSymbol, out string? newName))
                {
                    return SyntaxFactory.IdentifierName(newName)
                        .WithLeadingTrivia(node.GetLeadingTrivia())
                        .WithTrailingTrivia(node.GetTrailingTrivia());
                }

                return base.VisitIdentifierName(node);
            }


            public override SyntaxNode? VisitLocalDeclarationStatement(LocalDeclarationStatementSyntax node)
            {
                bool isHoisted = node.Declaration.Variables.Any(v =>
                   _semanticModel.GetDeclaredSymbol(v) is ILocalSymbol sym && _hoistedSymbols.Contains(sym));

                if (!isHoisted)
                {
                    //Aktualizuj odwołania wewnątrz
                    return base.VisitLocalDeclarationStatement(node);
                }

                var assignments = new List<StatementSyntax>();

                foreach (VariableDeclaratorSyntax declarator in node.Declaration.Variables)
                {
                    if (declarator.Initializer == null)
                    {
                        continue;
                    }

                    assignments.Add(SyntaxFactory.ExpressionStatement(CreateAssignmentFromDeclarator(declarator)));
                }

                return assignments.Count switch
                {
                    0 => SyntaxFactory.EmptyStatement(),
                    1 => assignments[0],
                    //deklaracja typu int a = 1, b = a + 2;
                    _ => SyntaxFactory.Block(assignments)
                };
            }

            public override SyntaxNode? VisitForStatement(ForStatementSyntax node)
            {
                var visitedCondition = (ExpressionSyntax?)Visit(node.Condition);
                var visitedIncrementors = VisitList(node.Incrementors); 
                var visitedStatement = (StatementSyntax?)Visit(node.Statement) ?? node.Statement;

                if (node.Declaration == null)
                {
                    return node
                        .WithCondition(visitedCondition)
                        .WithIncrementors(visitedIncrementors)
                        .WithStatement(visitedStatement);
                }


                // for (int i = 0; ...) -> for (i = 0; ...), ponieważ 'int i' jest już na górze metody
                var initializers = new List<ExpressionSyntax>();

                foreach (VariableDeclaratorSyntax declarator in node.Declaration.Variables)
                {
                    if (declarator.Initializer != null)
                    {
                        initializers.Add(CreateAssignmentFromDeclarator(declarator));
                    }
                }

                return node
                    .WithDeclaration(null)
                    .WithInitializers(SyntaxFactory.SeparatedList(initializers))
                    .WithCondition(visitedCondition)
                    .WithIncrementors(visitedIncrementors)
                    .WithStatement(visitedStatement);
            }



            private AssignmentExpressionSyntax CreateAssignmentFromDeclarator(VariableDeclaratorSyntax declarator)
            {
                var symbol = _semanticModel.GetDeclaredSymbol(declarator) as ILocalSymbol;
                string targetName = symbol != null && _renameMap.TryGetValue(symbol, out string? renamed)
                    ? renamed
                    : declarator.Identifier.Text;

                ExpressionSyntax visitedValue = (ExpressionSyntax?)Visit(declarator.Initializer!.Value)
                    ?? declarator.Initializer.Value;

                ExpressionSyntax rhs = ConvertInitializerValue(visitedValue, symbol?.Type); 

                return SyntaxFactory.AssignmentExpression(
                    SyntaxKind.SimpleAssignmentExpression,
                    SyntaxFactory.IdentifierName(targetName),
                    rhs);
            }



            private static ExpressionSyntax ConvertInitializerValue(ExpressionSyntax value, ITypeSymbol? type)
            {
                if (value is InitializerExpressionSyntax initExpr
                    && initExpr.IsKind(SyntaxKind.ArrayInitializerExpression)
                    && type is IArrayTypeSymbol)
                {
                    string arrayTypeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

                    if (SyntaxFactory.ParseTypeName(arrayTypeName) is ArrayTypeSyntax arrayTypeSyntax)
                    {
                        return SyntaxFactory.ArrayCreationExpression(arrayTypeSyntax, initExpr);
                    }
                }

                return value;
            }
        }
    }
}
