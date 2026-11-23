using System.Text;
using WordGame.Web.Data;
using WordGame.Web.Models;
using WordGame.Web.Services;

namespace WordGame.Web.Endpoints;

internal static class VocabularyUploadEndpoints
{
    const int MaxCsvBytes = 8 * 1024 * 1024;
    static readonly UTF8Encoding CsvEncoding = new(false, true);

    public static void MapVocabularyUploadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vocabulary/import");
        group.MapPost("/preview", PreviewAsync);
        group.MapPost("/apply", ApplyAsync);
    }

    static async Task<IResult> PreviewAsync(
        HttpRequest request,
        VocabularyUploadService service,
        ILogger<VocabularyUploadService> logger,
        CancellationToken cancellationToken)
    {
        // Require a non-simple request content type for browser uploads.
        if (!string.Equals(request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);

        try
        {
            using var csv = new MemoryStream();
            byte[] buffer = new byte[64 * 1024];
            int bytesRead;
            while ((bytesRead = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (csv.Length + bytesRead > MaxCsvBytes)
                    return Results.Json(new ApiErrorResponse("CSV 大小上限為 8 MB。"), statusCode: 413);
                csv.Write(buffer, 0, bytesRead);
            }
            string text = CsvEncoding.GetString(csv.GetBuffer(), 0, (int)csv.Length);
            return Results.Ok(await service.PreviewAsync(text, cancellationToken));
        }
        catch (DecoderFallbackException)
        {
            return Results.BadRequest(new ApiErrorResponse("CSV 必須使用 UTF-8 編碼。"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return MapError(exception, logger);
        }
    }

    static async Task<IResult> ApplyAsync(
        ApplyVocabularyUpload request,
        VocabularyUploadService service,
        ILogger<VocabularyUploadService> logger,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.ApplyAsync(request.PreviewId, cancellationToken));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return MapError(exception, logger);
        }
    }

    static IResult MapError(Exception exception, ILogger<VocabularyUploadService> logger)
    {
        if (exception is VocabularyUploadConflict)
            return Results.Conflict(new ApiErrorResponse(exception.Message));
        if (exception is InvalidDataException)
            return Results.BadRequest(new ApiErrorResponse(exception.Message));

        logger.LogWarning("Vocabulary upload failed ({ErrorType}).", exception.GetType().Name);
        string message = exception switch
        {
            VocabularyCloudSyncFailure => exception.Message,
            _ when SqliteDatabaseErrors.IsBusyOrLocked(exception) => "本機資料庫使用中，請稍後再試。",
            _ => "無法完成單字匯入，請確認本機資料庫與 Turso 的連線及讀寫權限。"
        };
        return Results.Json(new ApiErrorResponse(message), statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}

internal sealed record ApplyVocabularyUpload(Guid PreviewId);
