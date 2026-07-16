using System.Text;
using Pwr.Language.Runtime;
using Pwr.Language.Syntax;
using Pwr.Language.Text;

namespace Pwr.Language.Tests;

public sealed class Utf8SourceTests
{
    [Test]
    public async Task Parse_Utf8IdentifierAndString_PreservesValues()
    {
        var source = SourceText.FromUtf8(Encoding.UTF8.GetBytes("$café = '雪'\n$café"));

        var result = Compilation.CreateScript(source).Evaluate(new EvaluationSession());

        await Assert.That(result.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(result.Value).IsEqualTo("雪");
    }

    [Test]
    public async Task Parse_Utf8Bom_IsIgnoredAsSourceTrivia()
    {
        var content = Encoding.UTF8.GetBytes("1 + 2");
        var bytes = new byte[content.Length + 3];
        bytes[0] = 0xEF;
        bytes[1] = 0xBB;
        bytes[2] = 0xBF;
        content.CopyTo(bytes, 3);

        var tree = SyntaxTree.Parse(SourceText.FromUtf8(bytes));

        await Assert.That(tree.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(tree.Root.Statements).Count().IsEqualTo(1);
    }

    [Test]
    public async Task GetLinePosition_CountsRunesRatherThanUtf8Bytes()
    {
        var source = SourceText.From("é\nx");
        var xOffset = source.AsUtf8Span().IndexOf((byte)'x');

        var position = source.GetLinePosition(xOffset);

        await Assert.That(position).IsEqualTo(new LinePosition(2, 1));
    }
}
