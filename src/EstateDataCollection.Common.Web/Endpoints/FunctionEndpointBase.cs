using System.Text.Json;
using EstateDataCollection.Application.Abstraction;
using EstateDataCollection.Application.UseCases;
using EstateDataCollection.Application.Workflow.Dispatch.Interfaces;
using EstateDataCollection.Application.Workflow.Dispatch.Models;
using EstateDataCollection.Application.Workflow.Pipelines.Models;
using EstateDataCollection.Common.Results;
using EstateDataCollection.Common.Web.Extensions;
using EstateDataCollection.Common.Web.Models.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace EstateDataCollection.Common.Web.Endpoints;

/// <summary>
/// Shared execution pipeline for HTTP-triggered Azure Function endpoints.
/// Standardises invocation logging, request binding, use-case dispatch,
/// Result-to-IActionResult mapping, and completion telemetry.
/// </summary>
public abstract class FunctionEndpointBase(
    FunctionEndpointInstrumentation? instrumentation = null
) : IFunctionEndpoint
{
    protected static readonly JsonSerializerOptions DefaultJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly FunctionEndpointInstrumentation _instrumentation =
        instrumentation ?? new FunctionEndpointInstrumentation(NullLogger<FunctionEndpointInstrumentation>.Instance);

    protected Task<IActionResult> ExecuteAsync<TRequest, TResult>(
        string endpointName,
        IUseCase<TResult, TRequest> useCase,
        Func<Task<Result<TRequest>>> bindRequestAsync,
        int successStatusCode = StatusCodes.Status200OK,
        string? context = null,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(
            endpointName,
            useCase,
            bindRequestAsync,
            static value => Result<TResult>.Success(value),
            successStatusCode,
            context,
            cancellationToken);
    }

    protected async Task<IActionResult> ExecuteAsync<TRequest, TUseCaseResult, TResponse>(
        string endpointName,
        IUseCase<TUseCaseResult, TRequest> useCase,
        Func<Task<Result<TRequest>>> bindRequestAsync,
        Func<TUseCaseResult, Result<TResponse>> mapResult,
        int successStatusCode = StatusCodes.Status200OK,
        string? context = null,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.EndpointInvoked(endpointName, context ?? "default");

        Result<TRequest> bindResult;
        try
        {
            bindResult = await bindRequestAsync();
        }
        catch (RequestBodyTooLargeException ex)
        {
            _instrumentation.EndpointBindingFailed(endpointName, "Payload.TooLarge", ex.Message);
            var problem = HttpRequestExtensions.CreatePayloadTooLargeProblem(ex.MaxSizeBytes, PathString.Empty);
            _instrumentation.EndpointCompleted(endpointName, StatusCodes.Status413PayloadTooLarge);
            return new ObjectResult(ApiResponse<TResponse>.Failure(problem))
            {
                StatusCode = StatusCodes.Status413PayloadTooLarge
            };
        }

        if (bindResult.IsFailure)
        {
            _instrumentation.EndpointBindingFailed(
                endpointName,
                bindResult.Error.Code,
                bindResult.Error.Description);

            var bindErrorResult = Result<TResponse>.Failure(bindResult.Error).ToActionResult(successStatusCode);
            _instrumentation.EndpointCompleted(
                endpointName,
                (bindErrorResult as ObjectResult)?.StatusCode ?? StatusCodes.Status400BadRequest);
            return bindErrorResult;
        }

        var result = await useCase.ExecuteAsync(bindResult.Value, cancellationToken);
        var mapped = result.IsFailure
            ? Result<TResponse>.Failure(result.Error)
            : mapResult(result.Value);

        var actionResult = mapped.ToActionResult(successStatusCode);
        _instrumentation.EndpointCompleted(
            endpointName,
            (actionResult as ObjectResult)?.StatusCode ?? successStatusCode);

        return actionResult;
    }

    /// <summary>
    /// Executes a use case while allowing the endpoint to apply custom HTTP response headers
    /// (<c>Location</c>, <c>Retry-After</c>, <c>ETag</c>, <c>Cache-Control</c>) and optionally short-circuit
    /// with <c>304 Not Modified</c> when conditional-GET caching matches.
    /// </summary>
    protected async Task<IActionResult> ExecuteWithHeadersAsync<TRequest, TUseCaseResult, TResponse>(
        string endpointName,
        HttpRequest http,
        IUseCase<TUseCaseResult, TRequest> useCase,
        Func<Task<Result<TRequest>>> bindRequestAsync,
        Func<TUseCaseResult, Result<TResponse>> mapResult,
        int successStatusCode = StatusCodes.Status200OK,
        Action<HttpResponse, TUseCaseResult>? applyHeaders = null,
        Func<TUseCaseResult, bool>? isNotModified = null,
        string? context = null,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.EndpointInvoked(endpointName, context ?? "default");

        Result<TRequest> bindResult;
        try
        {
            bindResult = await bindRequestAsync();
        }
        catch (RequestBodyTooLargeException ex)
        {
            _instrumentation.EndpointBindingFailed(endpointName, "Payload.TooLarge", ex.Message);
            var problem = HttpRequestExtensions.CreatePayloadTooLargeProblem(ex.MaxSizeBytes, PathString.Empty);
            _instrumentation.EndpointCompleted(endpointName, StatusCodes.Status413PayloadTooLarge);
            return new ObjectResult(ApiResponse<TResponse>.Failure(problem))
            {
                StatusCode = StatusCodes.Status413PayloadTooLarge
            };
        }

        if (bindResult.IsFailure)
        {
            _instrumentation.EndpointBindingFailed(
                endpointName,
                bindResult.Error.Code,
                bindResult.Error.Description);

            var bindErrorResult = Result<TResponse>.Failure(bindResult.Error).ToActionResult(successStatusCode);
            _instrumentation.EndpointCompleted(
                endpointName,
                (bindErrorResult as ObjectResult)?.StatusCode ?? StatusCodes.Status400BadRequest);
            return bindErrorResult;
        }

        var result = await useCase.ExecuteAsync(bindResult.Value, cancellationToken);
        if (result.IsFailure)
        {
            var failureResult = Result<TResponse>.Failure(result.Error).ToActionResult(successStatusCode);
            _instrumentation.EndpointCompleted(
                endpointName,
                (failureResult as ObjectResult)?.StatusCode ?? StatusCodes.Status400BadRequest);
            return failureResult;
        }

        applyHeaders?.Invoke(http.HttpContext.Response, result.Value);

        if (isNotModified is not null && isNotModified(result.Value))
        {
            _instrumentation.EndpointCompleted(endpointName, StatusCodes.Status304NotModified);
            return new StatusCodeResult(StatusCodes.Status304NotModified);
        }

        var mapped = mapResult(result.Value);
        var actionResult = mapped.ToActionResult(successStatusCode);
        _instrumentation.EndpointCompleted(
            endpointName,
            (actionResult as ObjectResult)?.StatusCode ?? successStatusCode);

        return actionResult;
    }

    /// <summary>
    /// Executes a use case returning a non-buffered binary stream and writes a hardened attachment
    /// <see cref="FileStreamResult"/> (<c>Content-Disposition: attachment</c>, <c>X-Content-Type-Options: nosniff</c>,
    /// <c>Cache-Control: no-store</c>) without buffering the payload into memory.
    /// </summary>
    protected async Task<IActionResult> ExecuteFileStreamAsync<TRequest, TUseCaseResult>(
        string endpointName,
        HttpRequest http,
        IUseCase<TUseCaseResult, TRequest> useCase,
        Func<Task<Result<TRequest>>> bindRequestAsync,
        Func<TUseCaseResult, (Stream Stream, string ContentType, string FileName, long? ContentLength, string? ETag)> extractStream,
        string? context = null,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.EndpointInvoked(endpointName, context ?? "default");

        var bindResult = await bindRequestAsync();
        if (bindResult.IsFailure)
        {
            _instrumentation.EndpointBindingFailed(
                endpointName,
                bindResult.Error.Code,
                bindResult.Error.Description);

            var bindErrorResult = Result<object>.Failure(bindResult.Error).ToActionResult(StatusCodes.Status200OK);
            _instrumentation.EndpointCompleted(
                endpointName,
                (bindErrorResult as ObjectResult)?.StatusCode ?? StatusCodes.Status400BadRequest);
            return bindErrorResult;
        }

        var result = await useCase.ExecuteAsync(bindResult.Value, cancellationToken);
        if (result.IsFailure)
        {
            var failureResult = Result<object>.Failure(result.Error).ToActionResult(StatusCodes.Status200OK);
            _instrumentation.EndpointCompleted(
                endpointName,
                (failureResult as ObjectResult)?.StatusCode ?? StatusCodes.Status400BadRequest);
            return failureResult;
        }

        var (stream, contentType, fileName, contentLength, etag) = extractStream(result.Value);
        var response = http.HttpContext.Response;
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Download-Options"] = "noopen";
        response.Headers["Content-Security-Policy"] = "sandbox";
        response.Headers["Cache-Control"] = "no-store";
        if (!string.IsNullOrWhiteSpace(etag))
        {
            response.Headers.ETag = etag;
        }

        if (contentLength.HasValue && contentLength.Value >= 0)
        {
            response.ContentLength = contentLength.Value;
        }

        _instrumentation.EndpointCompleted(endpointName, StatusCodes.Status200OK);
        return new FileStreamResult(stream, contentType)
        {
            FileDownloadName = fileName,
            EnableRangeProcessing = false
        };
    }

    protected static string? GetIfNoneMatchHeader(HttpRequest http)
    {
        return http.Headers.TryGetValue("If-None-Match", out var values)
            ? values.ToString()
            : null;
    }

    protected async Task<IActionResult> ExecuteAsync<TResponse>(
        string endpointName,
        Func<CancellationToken, Task<Result<TResponse>>> handlerAsync,
        int successStatusCode = StatusCodes.Status200OK,
        string? context = null,
        CancellationToken cancellationToken = default)
    {
        _instrumentation.EndpointInvoked(endpointName, context ?? "default");

        var result = await handlerAsync(cancellationToken);
        var actionResult = result.ToActionResult(successStatusCode);
        _instrumentation.EndpointCompleted(
            endpointName,
            (actionResult as ObjectResult)?.StatusCode ?? successStatusCode);

        return actionResult;
    }

    /// <summary>
    /// Dispatches an <see cref="IEvent"/> trigger to subscribed <see cref="WorkflowExecutionMode.Queued"/> pipelines via
    /// <see cref="IPipelineDispatcher"/>, returning <paramref name="successStatusCode"/> (defaults to <c>202 Accepted</c>)
    /// with a <see cref="PipelineDispatchReceipt"/>.
    /// </summary>
    protected Task<IActionResult> DispatchPipelineEventAsync<TEvent>(
        string endpointName,
        IPipelineDispatcher dispatcher,
        Func<Task<Result<TEvent>>> bindEventAsync,
        int successStatusCode = StatusCodes.Status202Accepted,
        string? context = null,
        CancellationToken cancellationToken = default) where TEvent : IEvent
    {
        return ExecuteAsync(
            endpointName,
            async ct =>
            {
                var bound = await bindEventAsync();
                return bound.IsFailure
                    ? Result<PipelineDispatchReceipt>.Failure(bound.Error)
                    : await dispatcher.DispatchEventAsync(bound.Value, ct);
            },
            successStatusCode,
            context,
            cancellationToken);
    }

    protected static Result<TDto> DeserialiseJson<TDto>(
        string rawBody,
        string malformedMessage,
        JsonSerializerOptions? jsonOptions = null) where TDto : class
    {
        try
        {
            var dto = JsonSerializer.Deserialize<TDto>(rawBody, jsonOptions ?? DefaultJsonOptions);
            return dto is null
                ? Error.Failure(ErrorCodes.PayloadEmpty)
                : dto;
        }
        catch (JsonException)
        {
            return Error.Failure(ErrorCodes.JsonMalformed, new { Message = malformedMessage });
        }
    }
}
