using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Semantics.Flow;

public enum BasicBlockKind
{
    Entry,
    Block,
    Condition,
    Exit,
}

public enum ControlFlowBranchKind
{
    Unconditional,
    WhenTrue,
    WhenFalse,
}

public sealed record BasicBlock(
    int Id,
    BasicBlockKind Kind,
    IReadOnlyList<SyntaxNode> Operations);

public sealed record ControlFlowEdge(
    int From,
    int To,
    ControlFlowBranchKind Kind);

public sealed class ControlFlowGraph
{
    private ControlFlowGraph(
        SemanticSymbol function,
        IReadOnlyList<BasicBlock> blocks,
        IReadOnlyList<ControlFlowEdge> edges)
    {
        Function = function;
        Blocks = blocks;
        Edges = edges;
    }

    public SemanticSymbol Function { get; }

    public IReadOnlyList<BasicBlock> Blocks { get; }

    public IReadOnlyList<ControlFlowEdge> Edges { get; }

    internal static ControlFlowGraph Create(
        FunctionDeclarationSyntax function,
        SemanticSymbol symbol)
    {
        var builder = new Builder();
        var entry = builder.Add(BasicBlockKind.Entry, []);
        var exit = builder.Add(BasicBlockKind.Exit, []);
        builder.Exit = exit;
        var exits = builder.BuildSequence(function.Body.Statements, [entry]);
        foreach (var predecessor in exits)
        {
            builder.Connect(predecessor, exit, ControlFlowBranchKind.Unconditional);
        }

        return new ControlFlowGraph(symbol, builder.Blocks, builder.Edges);
    }

    private sealed class Builder
    {
        private readonly List<BasicBlock> _blocks = [];
        private readonly List<ControlFlowEdge> _edges = [];
        private readonly Stack<LoopContext> _loops = [];

        public IReadOnlyList<BasicBlock> Blocks => _blocks;

        public IReadOnlyList<ControlFlowEdge> Edges => _edges;

        public int Exit { get; set; }

        public int Add(BasicBlockKind kind, IReadOnlyList<SyntaxNode> operations)
        {
            var id = _blocks.Count;
            _blocks.Add(new BasicBlock(id, kind, operations));
            return id;
        }

        public void Connect(int from, int to, ControlFlowBranchKind kind) =>
            _edges.Add(new ControlFlowEdge(from, to, kind));

        public List<int> BuildSequence(
            IReadOnlyList<StatementSyntax> statements,
            List<int> predecessors)
        {
            var current = predecessors;
            foreach (var statement in statements)
            {
                current = statement switch
                {
                    IfStatementSyntax ifStatement => BuildIf(ifStatement, current),
                    WhileStatementSyntax whileStatement => BuildWhile(whileStatement, current),
                    ForEachStatementSyntax forEachStatement => BuildForEach(forEachStatement, current),
                    _ => BuildStatement(statement, current),
                };
            }

            return current;
        }

        private List<int> BuildStatement(StatementSyntax statement, List<int> predecessors)
        {
            var block = Add(BasicBlockKind.Block, [statement]);
            foreach (var predecessor in predecessors)
            {
                Connect(predecessor, block, ControlFlowBranchKind.Unconditional);
            }

            if (statement is ReturnStatementSyntax)
            {
                Connect(block, Exit, ControlFlowBranchKind.Unconditional);
                return [];
            }

            if (statement is BreakStatementSyntax && _loops.TryPeek(out var breakLoop))
            {
                Connect(block, breakLoop.BreakTarget, ControlFlowBranchKind.Unconditional);
                return [];
            }

            if (statement is ContinueStatementSyntax && _loops.TryPeek(out var continueLoop))
            {
                Connect(block, continueLoop.ContinueTarget, ControlFlowBranchKind.Unconditional);
                return [];
            }

            return [block];
        }

        private List<int> BuildIf(IfStatementSyntax statement, List<int> predecessors)
        {
            var join = Add(BasicBlockKind.Block, []);
            int? previousCondition = null;
            var branchExits = new List<int>();
            foreach (var clause in statement.Clauses)
            {
                var condition = Add(BasicBlockKind.Condition, [clause.Condition]);
                if (previousCondition is null)
                {
                    foreach (var predecessor in predecessors)
                    {
                        Connect(predecessor, condition, ControlFlowBranchKind.Unconditional);
                    }
                }
                else
                {
                    Connect(previousCondition.Value, condition, ControlFlowBranchKind.WhenFalse);
                }

                var branchEntry = Add(BasicBlockKind.Block, []);
                Connect(condition, branchEntry, ControlFlowBranchKind.WhenTrue);
                branchExits.AddRange(BuildSequence(clause.Body.Statements, [branchEntry]));
                previousCondition = condition;
            }

            if (statement.ElseClause is not null)
            {
                var elseEntry = Add(BasicBlockKind.Block, []);
                Connect(previousCondition!.Value, elseEntry, ControlFlowBranchKind.WhenFalse);
                branchExits.AddRange(BuildSequence(statement.ElseClause.Body.Statements, [elseEntry]));
            }
            else
            {
                Connect(previousCondition!.Value, join, ControlFlowBranchKind.WhenFalse);
            }

            foreach (var branchExit in branchExits)
            {
                Connect(branchExit, join, ControlFlowBranchKind.Unconditional);
            }

            return [join];
        }

        private List<int> BuildWhile(WhileStatementSyntax statement, List<int> predecessors) =>
            BuildLoop([statement.Condition], statement.Body.Statements, predecessors);

        private List<int> BuildForEach(ForEachStatementSyntax statement, List<int> predecessors) =>
            BuildLoop([statement.Variable, statement.Collection], statement.Body.Statements, predecessors);

        private List<int> BuildLoop(
            IReadOnlyList<SyntaxNode> conditionOperations,
            IReadOnlyList<StatementSyntax> body,
            List<int> predecessors)
        {
            var condition = Add(BasicBlockKind.Condition, conditionOperations);
            foreach (var predecessor in predecessors)
            {
                Connect(predecessor, condition, ControlFlowBranchKind.Unconditional);
            }

            var bodyEntry = Add(BasicBlockKind.Block, []);
            var loopExit = Add(BasicBlockKind.Block, []);
            Connect(condition, bodyEntry, ControlFlowBranchKind.WhenTrue);
            Connect(condition, loopExit, ControlFlowBranchKind.WhenFalse);

            _loops.Push(new LoopContext(condition, loopExit));
            List<int> bodyExits;
            try
            {
                bodyExits = BuildSequence(body, [bodyEntry]);
            }
            finally
            {
                _loops.Pop();
            }

            foreach (var bodyExit in bodyExits)
            {
                Connect(bodyExit, condition, ControlFlowBranchKind.Unconditional);
            }

            return [loopExit];
        }

        private sealed record LoopContext(int ContinueTarget, int BreakTarget);
    }
}
