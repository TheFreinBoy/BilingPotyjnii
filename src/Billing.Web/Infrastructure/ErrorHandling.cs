using Billing.Core.Administration;
using Billing.Core.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Billing.Web.Infrastructure;

/// <summary>
/// Фіксує необроблені помилки (зокрема збої БД) як критичні події моніторингу з алертом
/// адміністраторам (FR 1.3.5, Spec #26), після чого передає їх стандартному обробнику.
/// </summary>
public sealed class MonitoringMiddleware(RequestDelegate next, ILogger<MonitoringMiddleware> log)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex) when (ex is not BillingException && !context.RequestAborted.IsCancellationRequested)
        {
            log.LogError(ex, "Unhandled error at {Path}", context.Request.Path);
            try
            {
                using var scope = context.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateScope();
                var monitoring = scope.ServiceProvider.GetRequiredService<MonitoringService>();
                await monitoring.RaiseAsync(Severity.Critical, "web", $"{ex.GetType().Name}: {ex.Message}",
                    $"{context.Request.Method} {context.Request.Path}\n{ex}");
            }
            catch (Exception monitoringError)
            {
                log.LogCritical(monitoringError, "Monitoring is unavailable");
            }
            throw;
        }
    }
}

/// <summary>Перетворює бізнес-помилки API на ProblemDetails з машинним кодом.</summary>
public sealed class ApiExceptionFilter(Text text) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not BillingException e) return;
        var status = e switch
        {
            NotFoundException => StatusCodes.Status404NotFound,
            ValidationException => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = status, Title = e.Code, Detail = text.Error(e), Extensions = { ["code"] = e.Code },
        }) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}

/// <summary>Автентифікація зовнішніх систем (мережеві елементи, термінальний сервіс) за ключем X-Api-Key.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ApiKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string Header = "X-Api-Key";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var expected = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Integrations:ApiKey"];
        var provided = context.HttpContext.Request.Headers[Header].ToString();
        if (string.IsNullOrEmpty(expected) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(expected), System.Text.Encoding.UTF8.GetBytes(provided)))
            context.Result = new UnauthorizedObjectResult(new ProblemDetails { Status = 401, Title = "INVALID_API_KEY", Detail = "Невірний або відсутній X-Api-Key." });
    }
}
