using System.Globalization;
using WordGame.Web.Data;
using WordGame.Web.Models;
using WordGame.Web.Services;

namespace WordGame.Web.Endpoints;

public static class PracticeEndpoints
{
    public static IEndpointRouteBuilder MapPracticeEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/practice");
        group.MapGet("/options", GetOptionsAsync);
        group.MapGet("/daily-summary", GetDailySummaryAsync);
        group.MapGet("/history", GetHistoryAsync);
        group.MapPost("/sessions", StartSessionAsync);
        group.MapPost("/sessions/{sessionId:guid}/answer", SubmitAnswerAsync);
        group.MapPost("/sessions/{sessionId:guid}/reveal", RevealAnswerAsync);
        group.MapPost("/sessions/{sessionId:guid}/mark-wrong", MarkAnswerWrongAsync);
        group.MapPost("/sessions/{sessionId:guid}/next", GetNextQuestionAsync);
        group.MapDelete("/sessions/{sessionId:guid}", EndSession);
        return endpoints;
    }

    static async Task<IResult> GetDailySummaryAsync(
        DateTimeOffset start,
        DateTimeOffset end,
        IUserProgressRepository repository,
        CancellationToken cancellationToken)
    {
        if (end <= start || end - start > TimeSpan.FromHours(25))
            return Results.BadRequest(new ApiErrorResponse("日期範圍無效。"));

        try
        {
            int count = await repository.CountAnswersAsync(start, end, cancellationToken);
            return Results.Ok(new DailyPracticeSummary(count));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> GetHistoryAsync(
        DateTimeOffset start,
        DateTimeOffset end,
        string? before,
        string? beforeId,
        HttpResponse response,
        IUserProgressRepository repository,
        CancellationToken cancellationToken)
    {
        if (end <= start || end - start > TimeSpan.FromHours(25))
            return Results.BadRequest(new ApiErrorResponse("日期範圍無效。"));
        if ((before is null) != (beforeId is null) ||
            (before is not null && (before.Length > 64 ||
                !DateTimeOffset.TryParse(before, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _) ||
                !long.TryParse(beforeId, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))))
            return Results.BadRequest(new ApiErrorResponse("分頁位置無效。"));

        try
        {
            response.Headers.CacheControl = "no-store";
            var cursor = before is null ? null : new PracticeHistoryCursor(before, beforeId!);
            return Results.Ok(await repository.GetHistoryAsync(start, end, cursor, cancellationToken));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> GetOptionsAsync(
        IPracticeVocabularyRepository repository,
        CancellationToken cancellationToken)
    {
        try
        {
            PracticeOptionsResponse options = await repository.GetOptionsAsync(cancellationToken);
            return Results.Ok(options with
            {
                NewCandidateSelectionRate = ProficiencyQuestionSelector.NewCandidateSelectionRate
            });
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> StartSessionAsync(
        StartPracticeRequest request,
        IPracticeSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.StartAsync(request, cancellationToken));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> SubmitAnswerAsync(
        Guid sessionId,
        SubmitPracticeAnswerRequest request,
        IPracticeSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.SubmitAnswerAsync(
                sessionId,
                request,
                cancellationToken));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> RevealAnswerAsync(
        Guid sessionId,
        IPracticeSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.RevealAnswerAsync(
                sessionId,
                cancellationToken));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> GetNextQuestionAsync(
        Guid sessionId,
        IPracticeSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.GetNextQuestionAsync(
                sessionId,
                cancellationToken));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> EndSession(
        Guid sessionId,
        IPracticeSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            await service.EndAsync(sessionId, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static async Task<IResult> MarkAnswerWrongAsync(
        Guid sessionId,
        MarkPracticeAnswerWrongRequest request,
        IPracticeSessionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.MarkAnswerWrongAsync(sessionId, request, cancellationToken));
        }
        catch (Exception exception)
        {
            return MapException(exception);
        }
    }

    static IResult MapException(Exception exception)
    {
        return exception switch
        {
            _ when SqliteDatabaseErrors.IsBusyOrLocked(exception) => Results.Json(
                new ApiErrorResponse(
                    "WordGame.db 正在被其他程式使用。請關閉 Unity 或 SQLite Browser 後再試。"),
                statusCode: StatusCodes.Status503ServiceUnavailable),
            PracticeValidationException => Results.BadRequest(
                new ApiErrorResponse(exception.Message)),
            PracticeSessionNotFoundException => Results.NotFound(
                new ApiErrorResponse(exception.Message)),
            PracticeStateException => Results.Conflict(
                new ApiErrorResponse(exception.Message)),
            _ => Results.Json(
                new ApiErrorResponse("無法讀取練習資料。"),
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }
}
