namespace Pwr.Corpus;

internal sealed record CorpusCase(
    int Id,
    string ExpressionFamily,
    string RuntimeShape,
    string Source,
    long ExpectedValue);
