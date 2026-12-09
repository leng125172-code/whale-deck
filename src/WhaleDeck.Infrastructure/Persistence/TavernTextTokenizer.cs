using Microsoft.ML.Tokenizers;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernTextTokenizer : ITavernTextTokenizer
{
    private static readonly Lazy<Tokenizer> Cl100k = new(() => TiktokenTokenizer.CreateForEncoding("cl100k_base"));
    private static readonly Lazy<Tokenizer> O200k = new(() => TiktokenTokenizer.CreateForEncoding("o200k_base"));

    public int Count(string text, TavernTokenizer encoding) => Measure(text, encoding);

    internal static int Measure(string? text, TavernTokenizer encoding) => string.IsNullOrEmpty(text) ? 0 :
        (encoding == TavernTokenizer.Cl100kBase ? Cl100k.Value : O200k.Value).CountTokens(text);
}
