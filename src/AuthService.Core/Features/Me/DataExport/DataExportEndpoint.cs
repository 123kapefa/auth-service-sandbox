using System.Text.Json;
using AuthService.Contracts.Me;
using AuthService.Core.Features.Auth;
using CSharpFunctionalExtensions;
using Framework.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;
using PlatformAuth;
using SharedKernel;
using IResult = Microsoft.AspNetCore.Http.IResult;

namespace AuthService.Core.Features.Me.DataExport;

/// <summary>
/// GET /me/data-export — выгрузка своих данных (152-ФЗ, 15.2): JSON-файл <c>my-data-ГГГГ-ММ-ДД.json</c> (состав — DataExportContents).
/// Любой вошедший, только свои данные: идентификатор берётся из токена. Достаточно действующей сессии — недавний вход не
/// нужен (файл не содержит секретов), но частота ограничена (политика data_export, 5 в час на человека) и каждая выгрузка
/// пишется в журнал аудита. Ответ не кэшируется. Ошибки — обычный ApiError.
/// </summary>
public sealed class DataExportEndpoint : IEndpoint
{
    // Файл читает человек: кириллица и «+» без \uXXXX. Для вложения с nosniff и application/json HTML-экранирование не нужно.
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void MapEndpoint(IEndpointRouteBuilder app) =>
        app.MapGet("/me/data-export", HandleAsync)
            .RequireUser()
            .Produces<DataExportResponse>(StatusCodes.Status200OK, "application/json")
            .Produces<Envelope>(StatusCodes.Status401Unauthorized, "application/json")
            .Produces<Envelope>(StatusCodes.Status403Forbidden, "application/json")
            .Produces<Envelope>(StatusCodes.Status404NotFound, "application/json")
            .Produces<Envelope>(StatusCodes.Status429TooManyRequests, "application/json")
            .Produces<Envelope>(StatusCodes.Status500InternalServerError, "application/json");

    private static async Task<IResult> HandleAsync(
        [FromServices] CurrentUser user,
        [FromServices] DataExportHandler handler,
        CancellationToken cancellationToken)
    {
        if (user.Id is not { } id)
        {
            return new EndpointResult<DataExportResponse>(Result.Failure<DataExportResponse, Error>(AuthErrors.SessionMissing()));
        }

        Result<DataExportResponse, Error> export = await handler.BuildAsync(id, user.SessionId, cancellationToken);
        return export.IsSuccess
            ? new DataExportFile(export.Value)
            : new EndpointResult<DataExportResponse>(export);
    }

    /// <summary>Файл-вложение: не кэшируется, браузер сохраняет под именем с датой.</summary>
    private sealed class DataExportFile(DataExportResponse export) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);

            HttpResponse response = httpContext.Response;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "application/json; charset=utf-8";
            response.Headers[HeaderNames.CacheControl] = "no-store";
            response.Headers[HeaderNames.Pragma] = "no-cache";
            response.Headers[HeaderNames.ContentDisposition] = $"attachment; filename=\"{DataExportContents.FileName(export.GeneratedAt)}\"";
            response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
            // Сначала целиком в память: сбой сериализации после заголовков отдал бы человеку обрезанный файл со статусом 200.
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(export, _json);
            response.ContentLength = body.Length;
            await response.Body.WriteAsync(body, httpContext.RequestAborted);
        }
    }
}
