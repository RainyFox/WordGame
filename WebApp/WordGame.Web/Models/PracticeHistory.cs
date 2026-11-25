namespace WordGame.Web.Models;

public sealed record PracticeHistoryCursor(string AnsweredAt, string Id);

public sealed record PracticeHistoryEntry(
    string Id,
    int Number,
    DateTimeOffset AnsweredAt,
    PracticeDirection? Direction,
    bool IsCorrect,
    string? Word,
    string? Reading,
    string? Translation);

public sealed record PracticeHistorySummary(int CompletedQuestions, int CorrectAnswers)
{
    public int WrongAnswers => CompletedQuestions - CorrectAnswers;
}

public sealed record PracticeHistoryResponse(
    IReadOnlyList<PracticeHistoryEntry> Entries,
    PracticeHistoryCursor? NextCursor,
    PracticeHistorySummary? Today);
