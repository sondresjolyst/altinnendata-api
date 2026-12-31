using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using altinnendata_api.Services;
using SjolystInnovation.AppKit.Storage;
using Xunit;

namespace altinnendata_api.Tests;

public class GlobalExceptionHandlerTests
{
    private static (GlobalExceptionHandler handler, DefaultHttpContext ctx, List<ProblemDetailsContext> written) Build()
    {
        var written = new List<ProblemDetailsContext>();
        var problemDetails = new Mock<IProblemDetailsService>();
        problemDetails.Setup(p => p.TryWriteAsync(It.IsAny<ProblemDetailsContext>()))
            .Callback<ProblemDetailsContext>(written.Add)
            .ReturnsAsync(true);
        var handler = new GlobalExceptionHandler(problemDetails.Object, NullLogger<GlobalExceptionHandler>.Instance);
        return (handler, new DefaultHttpContext(), written);
    }

    [Fact]
    public async Task FileRefused_MapsTo400_WithItsMessage()
    {
        var (handler, ctx, written) = Build();
        await handler.TryHandleAsync(ctx, new AppKitFileRefusedException("bad file"), default);
        Assert.Equal(StatusCodes.Status400BadRequest, ctx.Response.StatusCode);
        Assert.Equal((400, "bad file"), (Assert.Single(written).ProblemDetails.Status, written[0].ProblemDetails.Title));
    }

    [Fact]
    public async Task UnexpectedException_MapsTo500_WithoutItsMessage()
    {
        var (handler, ctx, written) = Build();
        await handler.TryHandleAsync(ctx, new InvalidOperationException("connection string Host=db;Password=secret"), default);
        Assert.Equal(StatusCodes.Status500InternalServerError, ctx.Response.StatusCode);
        var problem = Assert.Single(written).ProblemDetails;
        Assert.Equal(500, problem.Status);
        Assert.DoesNotContain("secret", problem.Title);
        Assert.Null(problem.Detail);
    }
}
