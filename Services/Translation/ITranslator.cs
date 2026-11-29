namespace GameScreenTranslator.Services.Translation;

public interface ITranslator
{
    string Name { get; }

    Task<IReadOnlyList<string>> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string sourceLangTag,
        string targetLang,
        IReadOnlyDictionary<string, string>? glossary,
        CancellationToken ct = default);
}
